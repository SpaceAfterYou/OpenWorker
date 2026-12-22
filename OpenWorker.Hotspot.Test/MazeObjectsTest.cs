using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Numerics;
using System.Text;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Modules.Quests;
using OpenWorker.Gameplay.Modules.Quests.Components;
using OpenWorker.Gameplay.Modules.SoulMetry;
using OpenWorker.Gameplay.Modules.SoulMetry.Components;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Maze.Types;
using OpenWorker.Hotspot.Modules.Quests.Enums;
using OpenWorker.Lua;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The objects of a maze that the table ties to a quest condition, on a maze with two players: who may use them, and what
/// the quests of one player do to them. Creating entities registers component types in a registry that does not take two
/// threads at once.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MazeObjectsTest
{
    private const int Episode = 150;
    private const int Condition = 1001;
    private const int PrivateRow = 5001;
    private const int PublicRow = 5002;
    private const int PrivateBox = 701;
    private const int PublicBox = 702;

    private static readonly QuestCatalog Catalog = QuestCatalog.From(
        [new QuestDefinition(Episode, 2, QuestContents.Side, 0, 0, [], false, false, [], [], QuestRewardDefinition.None, [Condition])],
        [new QuestConditionDefinition(Condition, QuestConditionType.Talk, QuestConditionTarget.Npc, 7, 0, 1, 0, [], [])]);

    private static readonly string Map = FormattableString.Invariant(
        $"""<root><Batchs eventtype="EventBox">{Box(PrivateBox, PrivateRow)}{Box(PublicBox, PublicRow)}</Batchs><Batchs eventtype="EventPoint"/></root>""");

    private static string Box(int id, int interaction) => FormattableString.Invariant(
        $"""<VInterActionBox boxtype="eEventBoxType_InteractionObjectBox"> <m_ID type="0" value="{id}" /> <m_iGenerateID type="0" value="{id}" /> <iLayerBitmask type="4" value="Common" /> <m_vPosTopLeft type="7" value="0.000,0.000,0.000" /> <m_vPosBottomRight type="7" value="100.000,100.000,100.000" /> <m_fRotation type="2" value="0.0000" /> <m_vSize type="7" value="100.000,100.000,100.000" /> <m_bShowCustomEntity type="5" value="TRUE" /> <m_ColorLDR type="132" value="0,0,0,255" /> <m_iInteractionID type="0" value="{interaction}" /> <m_sObjectKey type="12" value="Laptop" /> </VInterActionBox>""");

    /// <summary>
    /// A row of an object with <paramref name="mostUses"/> uses that is shown and used only for the condition: on from the
    /// start when <paramref name="enabled"/>, private to each player when <paramref name="isPrivate"/>, and in sight after its
    /// use when <paramref name="staysInSight"/>.
    /// </summary>
    private static InteractionObjectRow Row(int id, bool isPrivate, bool enabled, bool staysInSight = false, short mostUses = 1)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);

        writer.Write(id);
        writer.Write((byte)0);
        writer.Write((short)0);
        writer.Write(isPrivate ? (byte)1 : (byte)0);
        writer.Write(0);
        writer.Write(new byte[3]);
        writer.Write((short)0);
        writer.Write(enabled ? (byte)1 : (byte)0);

        writer.Write((byte)1);
        writer.Write(staysInSight ? (byte)1 : (byte)0);

        // The condition that shows it, then the class that shows it, two more numbers and the quest that is checked; and the
        // condition that is checked.
        writer.Write(0);
        writer.Write(Condition);
        writer.Write(new byte[4 * 4]);
        writer.Write(Condition);

        // The fewest and the most uses, then the columns of the row that follow.
        writer.Write((short)0);
        writer.Write(mostUses);
        writer.Write(new byte[66]);
        writer.Flush();

        stream.Position = 0;

        return new InteractionObjectRow(new BinaryReader(stream, Encoding.Unicode));
    }

    private static ReadOnlyCollection<InteractionObjectRow> Rows(bool enabled) =>
        new([Row(PrivateRow, true, enabled), Row(PublicRow, false, enabled)]);

    private static Entity Player(World world, int person, RecordingConnection? connection = null) =>
        world.Create(
            new ActorComponent(person, ActorType.User),
            new ServerSessionComponent(connection ?? new RecordingConnection()),
            new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
            new QuestComponent { Person = person, Book = new QuestBook() });

    private static void TakeQuest(World world, Entity player) =>
        world.Get<QuestComponent>(player).Book!.Episodes.Add(new QuestEpisodeState { Episode = Episode });

    private static void DropQuest(World world, Entity player) =>
        world.Get<QuestComponent>(player).Book!.Episodes.Clear();

    private static LuaMaze Maze(World world, Entity first, Entity second, ReadOnlyCollection<InteractionObjectRow> rows, byte channel = 0)
    {
        var quests = new QuestManager(world, null!, Catalog, null!, null!, null!, null!, NullLogger<QuestManager>.Instance);
        var reports = new MazeReporter(null!, null!, null!, null!, quests, NullLogger<MazeReporter>.Instance);
        var maze = TestMazes.Create(world, first, map: Map, quests: quests, interactions: rows, channel: channel, reports: reports);

        Assert.IsTrue(maze.Join(second));

        return maze;
    }

    private static MazeInteractionValue Of(LuaMaze maze, Entity player, int box)
    {
        Assert.IsTrue(maze.TryGetObject(player, box, out var value));

        return value;
    }

    /// <summary>
    /// An object that is private to each player and asks for a quest condition is on only for the player who holds the
    /// condition: it comes on for another who takes the quest later, and goes off, still in sight, for the one who is done,
    /// without touching the state of the other.
    /// </summary>
    [TestMethod]
    public void APrivateQuestObjectIsOnOnlyForThePlayerWhoHoldsTheCondition()
    {
        var world = World.Create();

        try
        {
            var holder = Player(world, 1);
            var other = Player(world, 2);

            TakeQuest(world, holder);

            var maze = Maze(world, holder, other, Rows(enabled: true));

            Assert.AreEqual(new MazeInteractionValue(true, true, PrivateBox, 1), maze.ObjectsFor(holder).Single(e => e.Box == PrivateBox), "the holder finds it ready");
            Assert.AreEqual(new MazeInteractionValue(false, false, PrivateBox, 1), maze.ObjectsFor(other).Single(e => e.Box == PrivateBox), "the other finds it off and out of sight");
            Assert.IsFalse(Of(maze, other, PrivateBox).Enable, "the other cannot use it");

            TakeQuest(world, other);
            maze.Advance(TimeSpan.FromMilliseconds(100));

            Assert.AreEqual(new MazeInteractionValue(true, true, PrivateBox, 1), Of(maze, other, PrivateBox), "taking the quest turns it on for the other");

            DropQuest(world, holder);
            maze.Advance(TimeSpan.FromMilliseconds(100));

            Assert.AreEqual(new MazeInteractionValue(true, false, PrivateBox, 1), Of(maze, holder, PrivateBox), "the condition gone turns it off for the holder, in sight");
            Assert.IsTrue(Of(maze, other, PrivateBox).Enable, "and leaves it on for the other");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// An object that belongs to the maze is turned on by the condition of any player for everyone, and the condition of one
    /// player going away does not turn it off for the rest.
    /// </summary>
    [TestMethod]
    public void TheQuestOfOnePlayerNeverTurnsOffAPublicQuestObject()
    {
        var world = World.Create();

        try
        {
            var first = Player(world, 1);
            var second = Player(world, 2);
            var maze = Maze(world, first, second, Rows(enabled: false));

            maze.ObjectsFor(first);
            maze.ObjectsFor(second);

            Assert.IsFalse(Of(maze, second, PublicBox).Enable, "off for the maze at the start");

            TakeQuest(world, first);
            maze.Advance(TimeSpan.FromMilliseconds(100));

            Assert.IsTrue(Of(maze, second, PublicBox).Enable, "the condition of the first player turns it on for the maze");

            DropQuest(world, first);
            maze.Advance(TimeSpan.FromMilliseconds(100));

            Assert.IsTrue(Of(maze, second, PublicBox).Enable, "it stays on when the condition goes");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A player who uses up an object that is private to each player loses it alone, out of sight unless its row keeps it
    /// in sight; the same object of another player stays as it is.
    /// </summary>
    [TestMethod]
    public void UsingUpAPrivateObjectHidesItForThePlayerWhoUsedIt()
    {
        var world = World.Create();

        try
        {
            var user = Player(world, 1);
            var other = Player(world, 2);

            TakeQuest(world, user);
            TakeQuest(world, other);

            var maze = Maze(world, user, other, new([Row(PrivateRow, true, true), Row(PublicRow, true, true, staysInSight: true)]));

            maze.ObjectsFor(user);
            maze.ObjectsFor(other);

            Assert.AreEqual(new MazeInteractionValue(false, false, PrivateBox, 0), maze.UseObject(user, Of(maze, user, PrivateBox)), "used up, it leaves the sight");
            Assert.AreEqual(new MazeInteractionValue(true, false, PublicBox, 0), maze.UseObject(user, Of(maze, user, PublicBox)), "used up, its row keeps it in sight");
            Assert.AreEqual(new MazeInteractionValue(true, true, PrivateBox, 1), Of(maze, other, PrivateBox), "the other player still has it");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The script turning on an object of the maze brings it into sight, also one that left the sight after its last use;
    /// turning it off leaves it where it is, and an object that is on already, out of sight by its table, is not shown.
    /// </summary>
    [TestMethod]
    public void AScriptTurningOnAnObjectOfTheMazeBringsItBackIntoSight()
    {
        var world = World.Create();

        try
        {
            var user = Player(world, 1);
            var other = Player(world, 2);
            var maze = Maze(world, user, other, new([Row(PrivateRow, true, true), Row(PublicRow, false, true)]));

            maze.ObjectsFor(user);
            maze.ObjectsFor(other);

            Assert.AreEqual(new MazeInteractionValue(false, false, PublicBox, 0), maze.UseObject(user, Of(maze, user, PublicBox)), "used up, it leaves the sight for everyone");
            Assert.AreEqual(new MazeInteractionValue(false, false, PublicBox, 0), Of(maze, other, PublicBox), "the other player does not see it either");

            maze.EnableInteractionBox(PublicBox, false);

            Assert.AreEqual(new MazeInteractionValue(false, false, PublicBox, 0), Of(maze, other, PublicBox), "turned off, it stays out of sight");

            maze.EnableInteractionBox(PublicBox, true);

            Assert.AreEqual(new MazeInteractionValue(true, true, PublicBox, 0), Of(maze, other, PublicBox), "turned on, it is in sight again");

            maze.EnableInteractionBox(PublicBox, false);

            Assert.AreEqual(new MazeInteractionValue(true, false, PublicBox, 0), Of(maze, other, PublicBox), "turned off, it stays in sight");

            Assert.IsTrue(maze.Progress.PutInteraction(new MazeInteractionValue(false, true, PublicBox, 1)));

            maze.EnableInteractionBox(PublicBox, true);

            Assert.AreEqual(new MazeInteractionValue(false, true, PublicBox, 1), Of(maze, other, PublicBox), "on already, it stays out of sight");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// What the table says about the number of uses reaches the use: in a maze an object with none is off after its use and
    /// one with a negative number is off after each use, in the open world both stay on; the count told is the table's.
    /// </summary>
    [TestMethod]
    public void AnObjectWithoutANumberOfUsesIsOffAfterTheUseOnlyInAMaze()
    {
        var world = World.Create();

        try
        {
            foreach (var channel in new byte[] { 0, 1 })
            {
                var user = Player(world, 1);
                var other = Player(world, 2);

                TakeQuest(world, user);
                TakeQuest(world, other);

                var maze = Maze(world, user, other, new([Row(PrivateRow, true, true, mostUses: 0), Row(PublicRow, false, true, mostUses: -1)]), channel);
                var isMaze = channel == 0;

                maze.ObjectsFor(user);
                maze.ObjectsFor(other);

                var single = maze.UseObject(user, Of(maze, user, PrivateBox));
                var repeated = maze.UseObject(user, Of(maze, user, PublicBox));

                Assert.AreEqual(!isMaze, single.Enable, $"no number of uses, channel {channel}");
                Assert.AreEqual(!isMaze, repeated.Enable, $"a negative number, channel {channel}");
                Assert.AreEqual(0, single.CallCount);
                Assert.AreEqual(-1, repeated.CallCount);
                Assert.IsTrue(Of(maze, other, PrivateBox).Enable, "the object of the other player is as it was");
                Assert.AreEqual(!isMaze, Of(maze, other, PublicBox).Enable, "an object of the maze is off for everyone");
            }
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// An object the script turned on again after its uses were spent has no use left; one whose row gives no number of uses
    /// has none to count.
    /// </summary>
    [TestMethod]
    public void AnObjectTurnedOnAgainAfterItsLastUseHasNoUseLeft()
    {
        var world = World.Create();

        try
        {
            var user = Player(world, 1);
            var other = Player(world, 2);
            var maze = Maze(world, user, other, new([Row(PrivateRow, true, true, mostUses: 0), Row(PublicRow, false, true)]));

            maze.ObjectsFor(user);
            maze.ObjectsFor(other);

            Assert.IsTrue(maze.HasUseLeft(Of(maze, user, PublicBox)), "unused");

            maze.UseObject(user, Of(maze, user, PublicBox));
            maze.EnableInteractionBox(PublicBox, true);

            Assert.IsTrue(Of(maze, user, PublicBox).Enable, "the script turned it on again");
            Assert.IsFalse(maze.HasUseLeft(Of(maze, user, PublicBox)), "but its one use is spent");

            maze.UseObject(user, Of(maze, user, PrivateBox));

            Assert.IsTrue(maze.HasUseLeft(Of(maze, user, PrivateBox)), "no number of uses");
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A click on an object whose uses are spent is refused with the error of the request even when a script turned it on
    /// again, and the maze is not told that the object ran a second time.
    /// </summary>
    [TestMethod]
    public async Task AClickOnAnObjectWhoseUsesAreSpentIsRefused()
    {
        const ushort UsedUp = 54015;

        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var user = Player(world, 1, connection);
            var other = Player(world, 2);
            var maze = Maze(world, user, other, new([Row(PrivateRow, true, true), Row(PublicRow, false, true)]));
            var service = MazeRequestGuardTest.Service(world);
            var click = new MazeInteractionClickRequest(new BinaryReader(new MemoryStream(BitConverter.GetBytes(PublicBox))));

            PlayerFrame[] Seen() => [.. connection.Frames.Select(PlayerFrame.Open)];
            static bool Ran(PlayerFrame frame) => frame.Is(GroupOpcode.Maze, (byte)MazeOpcode.eSUB_CMD_MAZE_INTERACTION_RUN);
            static bool Refused(PlayerFrame frame) => frame.Is(GroupOpcode.Maze, (byte)MazeOpcode.eSUB_CMD_MAZE_INTERACTION_CLICK_REQ | 0x80);

            world.Add(user, maze);
            maze.ObjectsFor(user);
            maze.ObjectsFor(other);

            await service.OnHandleAsync(MazeRequestGuardTest.Context(user), click);
            await MetricAssertions.UntilAsync(() => Seen().Any(Ran), "The first click runs the object.");

            maze.EnableInteractionBox(PublicBox, true);

            await service.OnHandleAsync(MazeRequestGuardTest.Context(user), click);
            await MetricAssertions.UntilAsync(() => Seen().Any(Refused) || Seen().Count(Ran) > 1, "The second click is answered.");

            var seen = Seen();
            var refusals = seen.Where(Refused).ToArray();

            Assert.AreEqual(1, seen.Count(Ran), "The object ran once.");
            Assert.HasCount(1, refusals, "The second click is answered with the error of the request.");
            Assert.AreEqual(UsedUp, BinaryPrimitives.ReadUInt16LittleEndian(refusals[0].Body));
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The object of a soul metry is on only for the player whose soul metry still misses it, in the harder maze of the
    /// episode as well as in the one the table names; for any other it is off. Of two objects in one maze only the first not
    /// found is on: the click finds it for the soul metry, and the player who comes in again has the second.
    /// </summary>
    [TestMethod]
    public async Task TheObjectOfASoulMetryIsOnOnlyForThePlayerWhoMissesIt()
    {
        const short Soul = 32;
        const short NamedMaze = 21241;

        var world = World.Create();

        try
        {
            foreach (var difficulty in new byte[] { 0, 1 })
            {
                var finder = Player(world, 1);
                var other = Player(world, 2);
                var catalog = SoulMetryCatalog.From([new SoulMetryDefinition(Soul, 1, [new SoulMetryObject(PrivateRow, NamedMaze, 10000), new SoulMetryObject(PublicRow, NamedMaze, 10000)], [])]);
                var state = new SoulMetryState();

                Assert.IsTrue(catalog.TryGet(Soul, out var soul));
                Assert.IsTrue(state.TryAdd(soul, out _));

                world.Add(finder, new SoulMetryComponent { Person = 1, State = state });
                world.Add(other, new SoulMetryComponent { Person = 2, State = new SoulMetryState() });

                var quests = TestMazes.Quests(world);
                var souls = new SoulMetryManager(world, null!, catalog, TestMazes.None<QuestRewardRow>(), null!, NullLogger<SoulMetryManager>.Instance);
                var reports = new MazeReporter(null!, souls, catalog, null!, quests, NullLogger<MazeReporter>.Instance);
                var rows = new[] { PrivateRow, PublicRow }
                    .Select(e => TestRows.Build<InteractionObjectRow>(("Id", e), ("ObjectType", 1), ("PrivateActivate", 1), ("EnableState", 1), ("ShowSight", 1), ("CountMax", 1)))
                    .ToArray();
                var info = TestRows.Build<MazeInfoRow>(("Id", NamedMaze + difficulty), ("Group", Soul), ("Difficulty", difficulty));
                var maze = TestMazes.Create(world, finder, map: Map, quests: quests, interactions: new(rows), reports: reports, info: info);

                Assert.IsTrue(maze.Join(other));

                bool[] On(Entity player) => [.. maze.ObjectsFor(player).Select(e => e.Enable)];

                CollectionAssert.AreEqual(new[] { false, false }, On(other), $"off for the other, difficulty {difficulty}");
                CollectionAssert.AreEqual(new[] { true, false }, On(finder), $"the first is on for the finder, difficulty {difficulty}");
                Assert.IsTrue(maze.ObjectsFor(other).All(e => e.Show), "one that is off is told as in sight");
                Assert.IsFalse(Of(maze, other, PrivateBox).Enable, "and the other cannot use it");

                await maze.CollectSoulObjectAsync(finder, PrivateBox);

                CollectionAssert.AreEqual(new[] { false, true }, On(finder), "the first is found, the second is on");

                await maze.CollectSoulObjectAsync(finder, PublicBox);

                Assert.IsTrue(state.IsReady(soul), $"the clicks found both, difficulty {difficulty}");
                CollectionAssert.AreEqual(new[] { false, false }, On(finder), "and nothing is left to find");
            }
        }

        finally
        {
            World.Destroy(world);
        }
    }
}
