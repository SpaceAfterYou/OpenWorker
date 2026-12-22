using System.Buffers.Binary;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Hotspot.Modules.Items.Enums;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Maze.Types;
using OpenWorker.Lua;
using OpenWorker.MazeServer.Services;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// What a click on an object does with the bags of the player and with time, driven through the click handler of the maze:
/// the items the row of the object asks the player to hold, takes and gives, and the cooling after a use.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MazeObjectClickTest
{
    private const int Needed = 926000001;
    private const int Gift = 916000001;
    private const int Filler = 916000002;
    private const int RowId = 5001;
    private const int Box = 701;
    private const ushort Busy = 54015;

    private static readonly string Map = FormattableString.Invariant(
        $"""<root><Batchs eventtype="EventBox"><VInterActionBox boxtype="eEventBoxType_InteractionObjectBox"> <m_ID type="0" value="{Box}" /> <m_iGenerateID type="0" value="{Box}" /> <iLayerBitmask type="4" value="Common" /> <m_vPosTopLeft type="7" value="0.000,0.000,0.000" /> <m_vPosBottomRight type="7" value="100.000,100.000,100.000" /> <m_fRotation type="2" value="0.0000" /> <m_vSize type="7" value="100.000,100.000,100.000" /> <m_bShowCustomEntity type="5" value="TRUE" /> <m_ColorLDR type="132" value="0,0,0,255" /> <m_iInteractionID type="0" value="{RowId}" /> <m_sObjectKey type="12" value="Laptop" /> </VInterActionBox></Batchs><Batchs eventtype="EventPoint"/></root>""");

    private static InteractionObjectRow Of(short mostUses, int check = 0, int checkCount = 0, int take = 0, int takeCount = 0, int give = 0, int giveCount = 0, int coolTime = 0,
        byte staysInSight = 0, int aura = 0, byte isPrivate = 0) =>
        TestRows.Build<InteractionObjectRow>(
            ("Id", RowId),
            ("EnableState", 1),
            ("ShowSight", 1),
            ("ChangeShowSights", staysInSight),
            ("CountMax", mostUses),
            ("CoolTime", coolTime),
            ("PrivateActivate", isPrivate),
            ("CheckItem", check),
            ("CheckItemCount", checkCount),
            ("RemoveItem", take),
            ("RemoveItemCount", takeCount),
            ("AddItem", give),
            ("AddItemCount", giveCount),
            ("Aura", aura));

    /// <summary>
    /// Serials that are not ready until the test lets them arrive: what a gift waits for when the supply of the database has
    /// run low. Each waiter has a task of its own, so that they go on one after the other, as the requests do on the world loop.
    /// </summary>
    private sealed class SlowSerials : IItemSerials
    {
        private readonly LocalItemSerials _inner = new();
        private readonly List<TaskCompletionSource> _waiting = [];
        private bool _arrived;

        public void Arrive()
        {
            _arrived = true;

            foreach (var wait in _waiting)
            {
                wait.SetResult();
            }
        }

        public long NextSerial() => _inner.NextSerial();

        public bool TryNextSerial(out long serial) => _inner.TryNextSerial(out serial);

        public bool HasReady(int count) => _arrived;

        public ValueTask EnsureAsync(int count)
        {
            if (_arrived)
            {
                return ValueTask.CompletedTask;
            }

            var wait = new TaskCompletionSource();

            _waiting.Add(wait);

            return new(wait.Task);
        }
    }

    /// <summary>
    /// A maze with one object and a player standing at it, with a bag of the given number of slots.
    /// </summary>
    private sealed class Stage : IDisposable
    {
        private readonly MazeInteractionClickRequest _click = new(new BinaryReader(new MemoryStream(BitConverter.GetBytes(Box))));

        public Stage(InteractionObjectRow row, int slots = 4, FakeTimeProvider? time = null, IItemSerials? serials = null, byte channel = 0, BuffManager? buffs = null)
        {
            var items = new ItemCatalog(
                new([.. new[] { Needed, Gift, Filler }.Select(e => TestRows.Build<ItemRow>(("Id", e), ("Stack", 6)))]),
                TestMazes.None<ItemClassifyRow>(),
                TestMazes.None<InvenSlotExtendRow>(),
                TestMazes.None<BankSlotExtendRow>());

            var bag = new Inventory(1);

            bag.Add(StorageGroup.Common, slots);

            Inventory = new InventoryService(World, items, serials ?? new LocalItemSerials());
            Player = World.Create(
                new ActorComponent(1, ActorType.User),
                new ServerSessionComponent(Connection),
                new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
                new InventoryComponent(bag));

            var quests = TestMazes.Quests(World);
            var reports = new MazeReporter(null!, null!, null!, null!, quests, NullLogger<MazeReporter>.Instance);

            Maze = TestMazes.Create(World, Player, map: Map, quests: quests, interactions: new([row]), reports: reports, clock: TestMazes.Clock(time), channel: channel, buffs: buffs);
            Service = MazeRequestGuardTest.Service(World, inventory: Inventory);

            World.Add(Player, Maze);
            Maze.ObjectsFor(Player);
        }

        public World World { get; } = World.Create();
        public RecordingConnection Connection { get; } = new();
        public InventoryService Inventory { get; }
        public Entity Player { get; }
        public LuaMaze Maze { get; }
        public MazeService Service { get; }

        public void Hold(int item, int count) => Assert.IsTrue(Inventory.TryGive(Player, item, count));

        public long Held(int item) => Inventory.CountOf(Player, item);

        public bool Carries(ushort buff) => BuffBook.Of(World, Player) is { } book && book.IndexOf(buff) >= 0;

        public MazeInteractionValue Current()
        {
            Assert.IsTrue(Maze.TryGetObject(Player, Box, out var value));

            return value;
        }

        private static bool Ran(PlayerFrame frame) => frame.Is(GroupOpcode.Maze, (byte)MazeOpcode.eSUB_CMD_MAZE_INTERACTION_RUN);

        private static bool Refused(PlayerFrame frame) => frame.Is(GroupOpcode.Maze, (byte)MazeOpcode.eSUB_CMD_MAZE_INTERACTION_CLICK_REQ | 0x80);

        private PlayerFrame[] Answers() => [.. Connection.Frames.Select(PlayerFrame.Open).Where(e => Ran(e) || Refused(e))];

        /// <summary>
        /// How many times the maze told the player that the object ran.
        /// </summary>
        public int Runs => Answers().Count(Ran);

        /// <summary>
        /// Whether the player was told the object is on, for each time it was told: after a use (the answer, with the result in
        /// front of the state) and when the maze turned it on again.
        /// </summary>
        public bool[] ToldOn => [.. Connection.Frames.Select(PlayerFrame.Open).Where(e => Ran(e) || Enabled(e)).Select(e => Ran(e) ? e.Body[2] != 0 : e.Body[1] != 0)];

        /// <summary>
        /// How many times the maze turned the object on again.
        /// </summary>
        public int TurnedOn => Connection.Frames.Select(PlayerFrame.Open).Count(Enabled);

        private static bool Enabled(PlayerFrame frame) => frame.Is(GroupOpcode.Maze, (byte)MazeOpcode.eSUB_CMD_INTERACTION_ENABLE);

        /// <summary>
        /// How many answers the player has had to clicks.
        /// </summary>
        public int Answered => Answers().Length;

        /// <summary>
        /// Clicks the object and leaves the click running, for one that waits.
        /// </summary>
        public Task StartClick() => Service.OnHandleAsync(MazeRequestGuardTest.Context(Player), _click).AsTask();

        /// <summary>
        /// Clicks the object and waits for the answer: the code of the refusal, or null when the object ran.
        /// </summary>
        public async Task<ushort?> ClickAsync()
        {
            var before = Answers().Length;

            await Service.OnHandleAsync(MazeRequestGuardTest.Context(Player), _click);
            await MetricAssertions.UntilAsync(() => Answers().Length > before, "The click is answered.");

            var answer = Answers()[^1];

            return Refused(answer) ? BinaryPrimitives.ReadUInt16LittleEndian(answer.Body) : null;
        }

        public void Dispose()
        {
            World.Destroy(World);
        }
    }

    /// <summary>
    /// An object that asks for an item is refused to a player who holds none of it and to one who holds too few, each with
    /// its own code, and used by one who holds enough, who keeps the item.
    /// </summary>
    [TestMethod]
    public async Task AnObjectThatAsksForAnItemNeedsItHeld()
    {
        using var stage = new Stage(Of(3, check: Needed, checkCount: 2));

        Assert.AreEqual(MazeObjectRules.ItemMissing, await stage.ClickAsync(), "holding none");

        stage.Hold(Needed, 1);

        Assert.AreEqual(MazeObjectRules.ItemShort, await stage.ClickAsync(), "holding one of two");

        stage.Hold(Needed, 1);

        Assert.IsNull(await stage.ClickAsync(), "holding two");
        Assert.AreEqual(2, stage.Held(Needed), "asking for an item does not take it");
        Assert.AreEqual(1, stage.Runs, "only the click that was allowed ran the object");
        Assert.AreEqual(2, stage.Current().CallCount, "and only it spent a use");
    }

    /// <summary>
    /// An object that gives an item gives it with the use. A bag with no room refuses the click and the object keeps its use,
    /// so the player can come back with room.
    /// </summary>
    [TestMethod]
    public async Task AnObjectThatGivesAnItemIsRefusedWhenItDoesNotFit()
    {
        using var stage = new Stage(Of(1, give: Gift, giveCount: 1), slots: 1);

        stage.Hold(Filler, 1);

        Assert.AreEqual(MazeObjectRules.NoRoom, await stage.ClickAsync(), "the only slot is taken");
        Assert.AreEqual(0, stage.Held(Gift));
        Assert.AreEqual(1, stage.Current().CallCount, "the refused click spent no use");
        Assert.IsTrue(stage.Inventory.TryTake(stage.Player, Filler, 1));

        Assert.IsNull(await stage.ClickAsync(), "with room");
        Assert.AreEqual(1, stage.Held(Gift), "the use gave the item");
        Assert.AreEqual(1, stage.Runs, "and ran the object once");
        Assert.AreEqual(0, stage.Current().CallCount, "which was its only use");
    }

    /// <summary>
    /// An object whose use takes an item is refused to a player who holds none or too few, and takes the count from one who
    /// holds enough.
    /// </summary>
    [TestMethod]
    public async Task AnObjectWhoseUseTakesAnItemTakesIt()
    {
        using var stage = new Stage(Of(2, take: Needed, takeCount: 2));

        Assert.AreEqual(MazeObjectRules.TakeMissing, await stage.ClickAsync(), "holding none");

        stage.Hold(Needed, 1);

        Assert.AreEqual(MazeObjectRules.TakeShort, await stage.ClickAsync(), "holding one of two");
        Assert.AreEqual(1, stage.Held(Needed), "a refused click takes nothing");

        stage.Hold(Needed, 2);

        Assert.IsNull(await stage.ClickAsync(), "holding three");
        Assert.AreEqual(1, stage.Held(Needed), "two of them were taken");
    }

    /// <summary>
    /// A use that takes an item and gives one asks the room for the gift before it takes: a bag with no room refuses it, takes
    /// nothing and leaves the use, and with room it takes and gives.
    /// </summary>
    [TestMethod]
    public async Task AUseThatTakesAndGivesTakesNothingWhenTheGiftDoesNotFit()
    {
        using var stage = new Stage(Of(1, take: Needed, takeCount: 1, give: Gift, giveCount: 1), slots: 2);

        stage.Hold(Needed, 2);
        stage.Hold(Filler, 1);

        Assert.AreEqual(MazeObjectRules.NoRoom, await stage.ClickAsync(), "both slots are taken");
        Assert.AreEqual(2, stage.Held(Needed), "the item to take stayed");
        Assert.AreEqual(0, stage.Held(Gift));
        Assert.AreEqual(1, stage.Current().CallCount, "the refused click spent no use");
        Assert.IsTrue(stage.Inventory.TryTake(stage.Player, Filler, 1));

        Assert.IsNull(await stage.ClickAsync(), "with room");
        Assert.AreEqual(1, stage.Held(Needed), "one of them was taken");
        Assert.AreEqual(1, stage.Held(Gift), "and the gift given");
    }

    /// <summary>
    /// An object that gives an item waits for the serials of the stacks the gift starts, and reads the object after the wait:
    /// two clicks that wait together spend the one use of the object once.
    /// </summary>
    [TestMethod]
    public async Task ClicksThatWaitForTheSerialsOfAGiftSpendTheUseOnce()
    {
        var serials = new SlowSerials();

        using var stage = new Stage(Of(1, give: Gift, giveCount: 1), serials: serials);

        var first = stage.StartClick();
        var second = stage.StartClick();

        Assert.IsFalse(first.IsCompleted || second.IsCompleted, "both clicks wait for the serials");
        Assert.AreEqual(0, stage.Answered, "nobody is answered before the serials come");

        serials.Arrive();

        await Task.WhenAll(first, second);
        await MetricAssertions.UntilAsync(() => stage.Answered == 2, "Both clicks are answered.");

        Assert.AreEqual(1, stage.Runs, "the object ran for one of them");
        Assert.AreEqual(1, stage.Held(Gift), "and gave once");
        Assert.AreEqual(0, stage.Current().CallCount, "spending its one use");
    }

    /// <summary>
    /// A player who leaves the maze or the game while the click waits for the serials gets nothing, and the click ends
    /// without an error.
    /// </summary>
    [TestMethod]
    public async Task APlayerWhoLeavesWhileTheClickWaitsForSerialsIsLeftAlone()
    {
        var serials = new SlowSerials();

        using var away = new Stage(Of(1, give: Gift, giveCount: 1), serials: serials);

        var click = away.StartClick();

        away.World.Remove<LuaMaze>(away.Player);
        serials.Arrive();

        await click;

        Assert.AreEqual(0, away.Answered, "the player left the maze");
        Assert.AreEqual(0, away.Held(Gift));

        var gone = new SlowSerials();

        using var dead = new Stage(Of(1, give: Gift, giveCount: 1), serials: gone);

        var last = dead.StartClick();

        dead.World.Destroy(dead.Player);
        gone.Arrive();

        await last;
    }

    /// <summary>
    /// An object with uses left cools down after a use: a click inside the time is refused and spends no use, and one after
    /// it is used.
    /// </summary>
    [TestMethod]
    public async Task AClickInsideTheCoolingTimeIsRefused()
    {
        var time = new FakeTimeProvider();

        using var stage = new Stage(Of(3, coolTime: 100), time: time);

        Assert.IsNull(await stage.ClickAsync(), "the first use");
        Assert.AreEqual(Busy, await stage.ClickAsync(), "at once");
        Assert.AreEqual(2, stage.Current().CallCount, "the refused click spent no use");

        time.Advance(TimeSpan.FromMilliseconds(150));

        Assert.IsNull(await stage.ClickAsync(), "after the time");
        Assert.AreEqual(1, stage.Current().CallCount);
        Assert.AreEqual(2, stage.Runs);
    }

    /// <summary>
    /// How long an object cools down after a use in a maze: the time its row gives while it has uses left, and for when a script
    /// turns it on again after a use of one with a negative number; none after the last use or for one without a number (a
    /// single use).
    /// </summary>
    [TestMethod]
    public void AnObjectCoolsDownOnlyWhileItHasUsesLeft()
    {
        var cool = TimeSpan.FromMilliseconds(5000);
        var left = new MazeInteractionValue(true, true, Box, 2);
        var spent = left with { CallCount = 0, Enable = false };

        Assert.AreEqual(cool, MazeObjectRules.CoolingAfter(left, 3, 5000, false), "uses left");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(spent, 3, 5000, false), "the last use");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(left, 3, 0, false), "a row with no time");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(spent, 0, 5000, false), "no number of uses: a single use");
        Assert.AreEqual(cool, MazeObjectRules.CoolingAfter(spent, -1, 5000, false), "a negative number of uses");
    }

    /// <summary>
    /// An object of the open world that cools down is told off after a use and refuses a click while it cools, though it stays on
    /// in the maze; when the cooling is over the maze turns it on again for everybody, and it can be used again. A maze
    /// elsewhere never tells that.
    /// </summary>
    [TestMethod]
    public async Task AnObjectOfTheOpenWorldIsTurnedOnAgainWhenItHasCooled()
    {
        var time = new FakeTimeProvider();

        using var stage = new Stage(Of(0, coolTime: 100, staysInSight: 1), time: time, channel: 1);

        Assert.IsNull(await stage.ClickAsync(), "the first use");
        await MetricAssertions.UntilAsync(() => stage.ToldOn.Length == 1, "The use is told.");
        Assert.IsFalse(stage.ToldOn[0], "off while it cools");
        Assert.IsTrue(stage.Current().Enable, "but on in the maze");
        Assert.AreEqual(Busy, await stage.ClickAsync(), "a click while it cools");

        time.Advance(TimeSpan.FromMilliseconds(60));
        stage.Maze.Advance(TimeSpan.FromMilliseconds(50));
        Assert.AreEqual(0, stage.TurnedOn, "still cooling");

        time.Advance(TimeSpan.FromMilliseconds(90));
        stage.Maze.Advance(TimeSpan.FromMilliseconds(50));
        stage.Maze.Advance(TimeSpan.FromMilliseconds(50));
        await MetricAssertions.UntilAsync(() => stage.TurnedOn == 1, "The object is turned on again, once.");
        Assert.IsTrue(stage.ToldOn[^1]);

        Assert.IsNull(await stage.ClickAsync(), "used again");
        Assert.AreEqual(2, stage.Runs);
    }

    /// <summary>
    /// An object of the open world that is private to each player is not told when its cooling ends, though it can be used
    /// again.
    /// </summary>
    [TestMethod]
    public async Task APrivateObjectOfTheOpenWorldIsNotToldWhenItHasCooled()
    {
        var time = new FakeTimeProvider();

        using var stage = new Stage(Of(0, coolTime: 100, staysInSight: 1, isPrivate: 1), time: time, channel: 1);

        Assert.IsNull(await stage.ClickAsync(), "the first use");

        time.Advance(TimeSpan.FromMilliseconds(150));
        stage.Maze.Advance(TimeSpan.FromMilliseconds(50));

        // The answer to the next click comes after anything the step sent.
        Assert.IsNull(await stage.ClickAsync(), "used again");
        Assert.AreEqual(0, stage.TurnedOn);
    }

    /// <summary>
    /// The click on an object whose row names an aura gives the buff of the aura to the players around the object in the open
    /// world, the one who clicked among them; in a maze the object gives none.
    /// </summary>
    [TestMethod]
    public async Task AnObjectOfTheOpenWorldGivesItsAuraWhenClicked()
    {
        const ushort Regen = 32001;

        var buff = TestRows.Build<BuffRow>(("Id", Regen), ("AllowedPlaces", (byte)10), ("Kind", (byte)BuffKind.Combined), ("Group", Regen), ("SuccessRate", 10000), ("Grade", (byte)1),
            ("DurationMilliseconds", 2000), ("OverlapCount", (byte)1), ("Stat1", (byte)34), ("Value1", 5));
        var aura = TestRows.Build<AuraRow>(("Id", Regen), ("Target", (byte)6), ("Distance", 500), ("CheckMilliseconds", 1000), ("DurationMilliseconds", 10000), ("Buff", Regen));

        foreach (var channel in new byte[] { 1, 0 })
        {
            using var stage = new Stage(Of(0, aura: Regen), channel: channel, buffs: new BuffManager(new([buff]), auras: new([aura])));

            Assert.IsNull(await stage.ClickAsync(), $"channel {channel}");
            Assert.AreEqual(channel == 1, stage.Carries(Regen), $"channel {channel}");
        }
    }

    /// <summary>
    /// The first of what the bags cannot meet names the refusal: the item to hold, then the item taken, then the room for the
    /// item given. A row that names an item with no count asks nothing of it.
    /// </summary>
    [TestMethod]
    public void TheFirstThingTheBagsCannotMeetNamesTheRefusal()
    {
        var everything = new ObjectItems(1, 2, 3, 4, 5, 6);

        Assert.AreEqual(MazeObjectRules.ItemMissing, MazeObjectRules.ItemRefusal(everything, 0, 0, false));
        Assert.AreEqual(MazeObjectRules.ItemShort, MazeObjectRules.ItemRefusal(everything, 1, 0, false));
        Assert.AreEqual(MazeObjectRules.TakeMissing, MazeObjectRules.ItemRefusal(everything, 2, 0, false));
        Assert.AreEqual(MazeObjectRules.TakeShort, MazeObjectRules.ItemRefusal(everything, 2, 3, false));
        Assert.AreEqual(MazeObjectRules.NoRoom, MazeObjectRules.ItemRefusal(everything, 2, 4, false));
        Assert.IsNull(MazeObjectRules.ItemRefusal(everything, 2, 4, true));
        Assert.IsNull(MazeObjectRules.ItemRefusal(default, 0, 0, false), "an object that asks nothing");

        Assert.IsTrue(ObjectItems.Of(Of(1, check: Needed, take: Needed, give: Gift)).IsNone, "items named with no count");
    }
}
