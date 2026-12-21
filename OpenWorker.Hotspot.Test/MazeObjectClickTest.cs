using System.Buffers.Binary;
using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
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

    private static InteractionObjectRow Of(short mostUses, int check = 0, int checkCount = 0, int take = 0, int takeCount = 0, int give = 0, int giveCount = 0, int coolTime = 0) =>
        TestRows.Build<InteractionObjectRow>(
            ("Id", RowId),
            ("EnableState", 1),
            ("ShowSight", 1),
            ("CountMax", mostUses),
            ("CoolTime", coolTime),
            ("CheckItem", check),
            ("CheckItemCount", checkCount),
            ("RemoveItem", take),
            ("RemoveItemCount", takeCount),
            ("AddItem", give),
            ("AddItemCount", giveCount));

    /// <summary>
    /// A maze with one object and a player standing at it, with a bag of the given number of slots.
    /// </summary>
    private sealed class Stage : IDisposable
    {
        private readonly MazeInteractionClickRequest _click = new(new BinaryReader(new MemoryStream(BitConverter.GetBytes(Box))));

        public Stage(InteractionObjectRow row, int slots = 4, FakeTimeProvider? time = null)
        {
            var items = new ItemCatalog(
                new([.. new[] { Needed, Gift, Filler }.Select(e => TestRows.Build<ItemRow>(("Id", e), ("Stack", 6)))]),
                TestMazes.None<ItemClassifyRow>(),
                TestMazes.None<InvenSlotExtendRow>(),
                TestMazes.None<BankSlotExtendRow>());

            var bag = new Inventory(1);

            bag.Add(StorageGroup.Common, slots);

            Inventory = new InventoryService(World, items, new LocalItemSerials());
            Player = World.Create(
                new ActorComponent(1, ActorType.User),
                new ServerSessionComponent(Connection),
                new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
                new InventoryComponent(bag));

            var quests = TestMazes.Quests(World);
            var reports = new MazeReporter(null!, null!, null!, null!, quests, NullLogger<MazeReporter>.Instance);

            Maze = TestMazes.Create(World, Player, map: Map, quests: quests, interactions: new([row]), reports: reports, clock: TestMazes.Clock(time));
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
    /// How long an object cools down after a use: the time its row gives while it has uses left, and for when a script turns it
    /// on again after a use of one with a negative number; none after the last use, for one without a number (a single use) or
    /// in the open world.
    /// </summary>
    [TestMethod]
    public void AnObjectCoolsDownOnlyWhileItHasUsesLeft()
    {
        var cool = TimeSpan.FromMilliseconds(5000);
        var left = new MazeInteractionValue(true, true, Box, 2);
        var spent = left with { CallCount = 0, Enable = false };

        Assert.AreEqual(cool, MazeObjectRules.CoolingAfter(left, 3, 5000, false), "uses left");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(spent, 3, 5000, false), "the last use");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(left, 3, 5000, true), "the open world");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(left, 3, 0, false), "a row with no time");
        Assert.AreEqual(TimeSpan.Zero, MazeObjectRules.CoolingAfter(spent, 0, 5000, false), "no number of uses: a single use");
        Assert.AreEqual(cool, MazeObjectRules.CoolingAfter(spent, -1, 5000, false), "a negative number of uses");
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
