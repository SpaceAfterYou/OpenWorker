using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Numerics;
using Arch.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWorker.Channel;
using OpenWorker.Channel.Community;
using OpenWorker.Commands;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.DistrictServer.Server;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Persons.Enums;
using OpenWorker.Hotspot.Modules.Persons.Requests;
using OpenWorker.Lua;
using OpenWorker.MazeServer.Services;
using OpenWorker.Persistence;
using OpenWorker.Server.Common;
using OpenWorker.Server.Common.Services;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Taking titles away, in a real Postgres: set OPENWORKER_TEST_POSTGRES to a connection string without a database. The run
/// makes a database of its own from the model and drops it after.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TitleRemovalTest
{
    private const string Variable = "OPENWORKER_TEST_POSTGRES";

    private static int _people;

    private static IDbContextFactory<PersistenceContext> Factory { get; set; } = null!;

    private static ServiceProvider? Services { get; set; }

    [ClassInitialize]
    public static async Task InitializeAsync(TestContext _)
    {
        var connection = Environment.GetEnvironmentVariable(Variable);

        if (string.IsNullOrEmpty(connection))
        {
            Assert.Inconclusive($"{Variable} is not set.");
        }

        Services = new ServiceCollection()
            .AddPooledDbContextFactory<PersistenceContext>(builder => builder
                .UseNpgsql(connection + ";Database=openworker_test_" + Guid.NewGuid().ToString("N"))
                .UsePersistenceDefaults())
            .BuildServiceProvider();

        Factory = Services.GetRequiredService<IDbContextFactory<PersistenceContext>>();

        await using var context = await Factory.CreateDbContextAsync();

        await context.Database.EnsureCreatedAsync();

        context.Add(new GatePersistent { Id = 1, Name = "Test" });

        await context.SaveChangesAsync();
    }

    [ClassCleanup]
    public static async Task CleanupAsync()
    {
        if (Services is null)
        {
            return;
        }

        await using (var context = await Factory.CreateDbContextAsync())
        {
            await context.Database.EnsureDeletedAsync();
        }

        await Services.DisposeAsync();
    }

    /// <summary>
    /// A person who has the titles and wears the ones the component says, and the player of it.
    /// </summary>
    private static async Task<int> PersonAsync(TitleComponent titles)
    {
        var number = Interlocked.Increment(ref _people);

        await using var database = await Factory.CreateDbContextAsync();

        var owner = new AccountPersistent { Username = "title" + number, PasswordHash = [], SaltHash = [] };
        var gate = await database.Gates.SingleAsync(e => e.Id == 1);

        database.Attach(gate);

        var person = new PersonPersistent
        {
            Name = "Titler" + number, Hero = Hero.Haru, DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0, Location = 10003,
            PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0, FatiguePointCommon = 0, Account = owner, Gate = gate,
            TitleList = titles.Owned ?? [],
            TitleAbilityPrimary = titles.AbilityPrimary,
            TitleAbilitySecondary = titles.AbilitySecondary,
            TitlePrimary = titles.Primary,
            TitleSecondary = titles.Secondary
        };

        database.AddRange(owner, person);

        await database.SaveChangesAsync();

        return person.Id;
    }

    private static async Task<PersonPersistent> StoredAsync(int person)
    {
        await using var database = await Factory.CreateDbContextAsync();

        return await database.Persons.AsNoTracking().SingleAsync(e => e.Id == person);
    }

    private static TitleBook Book(World ecs, ISightAudience sight, params TitleInfoRow[] rows)
    {
        return new TitleBook(ecs, new TitleCatalog(new ReadOnlyCollection<TitleInfoRow>(rows)), Factory, sight: sight);
    }

    private static TitleBook Book(DistrictHarness district)
    {
        return Book(district.Ecs, new PlayerSight(new ChannelAudience(district.Ecs, district.Channels)));
    }

    /// <summary>
    /// A player of a maze with the titles, and a second one in the same maze; the connections are theirs.
    /// </summary>
    private static (LuaMaze Maze, Entity Player) MazeOfTwo(World world, int person, TitleComponent titles, RecordingConnection own, RecordingConnection viewer)
    {
        Entity Create(int actor, RecordingConnection connection, TitleComponent worn)
        {
            return world.Create(
                new ActorComponent(actor, ActorType.User),
                new ServerSessionComponent(connection),
                new WorldComponent { Location = 0, Position = new Vector3(100f, 100f, 0f), Rotation = 0f, Jump = 0 },
                new PersonInfoComponent { Name = "Titler" + actor, Hero = Hero.Haru },
                worn);
        }

        var player = Create(person, own, titles);
        var other = Create(person + 1, viewer, new TitleComponent { Primary = 0, Secondary = 0 });
        var maze = TestMazes.Create(world, player);

        Assert.IsTrue(maze.Join(other));

        world.Add(player, maze);
        world.Add(other, maze);

        return (maze, player);
    }

    private static PlayerFrame[] Seen(RecordingConnection connection)
    {
        return connection.Frames.Select(PlayerFrame.Open).Where(e => e.Is(GroupOpcode.Character, (byte)CharacterOpcode.UpdateTitleBt)).ToArray();
    }

    private static PlayerFrame[] Titles(Player player)
    {
        return player.Received().Where(e => e.Opcode.Group == (byte)GroupOpcode.Character).ToArray();
    }

    /// <summary>
    /// A title that is worn stays and so does one the person has not got; the one that goes is told to the client and is
    /// gone from the stored list.
    /// </summary>
    [TestMethod]
    public async Task ATitleThatIsNotWornIsTakenAwayAndTheClientIsToldWhichOne()
    {
        using var district = new DistrictHarness();

        var titles = new TitleComponent { Primary = 10, Secondary = 0, AbilityPrimary = 0, AbilitySecondary = 20, Owned = [10, 20, 30, 40] };
        var person = await PersonAsync(titles);
        var player = district.Join(100f, 100f);

        district.Ecs.Set(player.Entity, new ActorComponent(person, ActorType.User));
        district.Ecs.Set(player.Entity, titles);

        await district.ResetAsync(player);

        var book = Book(district);

        Assert.IsFalse(await book.RemoveAsync(player.Entity, 10), "the title over the head stays");
        Assert.IsFalse(await book.RemoveAsync(player.Entity, 20), "the title of the abilities stays");
        Assert.IsFalse(await book.RemoveAsync(player.Entity, 99), "a title the person has not got is not theirs to lose");
        Assert.IsTrue(await book.RemoveAsync(player.Entity, 30));

        await district.SettleAsync(player);

        var told = Titles(player).Single();

        Assert.IsTrue(told.Is(GroupOpcode.Character, (byte)CharacterOpcode.DeleteTitle));
        CollectionAssert.AreEqual(new byte[] { 30, 0, 0, 0 }, told.Body);
        CollectionAssert.AreEqual(new[] { 10, 20, 40 }, district.Ecs.Get<TitleComponent>(player.Entity).Owned);
        CollectionAssert.AreEqual(new[] { 10, 20, 40 }, (await StoredAsync(person)).TitleList);
    }

    /// <summary>
    /// Everything goes with a clear: the list, the titles that are chosen, and the title over the head of the person, which
    /// those who see them are told is gone.
    /// </summary>
    [TestMethod]
    public async Task ClearingTakesEveryTitleAndTheChosenOnesAndTellsTheClientAndThoseWhoSeeThePerson()
    {
        using var district = new DistrictHarness();

        var titles = new TitleComponent { Primary = 10, Secondary = 0, AbilityPrimary = 20, AbilitySecondary = 0, Owned = [10, 20, 30] };
        var person = await PersonAsync(titles);
        var player = district.Join(100f, 100f);
        var viewer = district.Join(200f, 100f);

        district.Ecs.Set(player.Entity, new ActorComponent(person, ActorType.User));
        district.Ecs.Set(player.Entity, titles);

        await district.ResetAsync(player, viewer);

        var book = Book(district);

        Assert.IsTrue(await book.ClearAsync(player.Entity));
        Assert.IsFalse(await book.ClearAsync(player.Entity), "there is nothing left to lose");

        await district.SettleAsync(player, viewer);

        var told = Titles(player);

        CollectionAssert.AreEqual(
            new[] { (byte)CharacterOpcode.ClearTitle, (byte)CharacterOpcode.LoadTitle, (byte)CharacterOpcode.UpdateTitle },
            told.Select(e => e.Opcode.Command).ToArray(),
            "the client forgets its titles, gets its list again, and is told that none is chosen");
        Assert.IsEmpty(told[0].Body);
        CollectionAssert.AreEqual(new byte[] { 1, 0, 0 }, told[1].Body);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 }, told[2].Body);

        var seen = Titles(viewer).Single();

        Assert.IsTrue(seen.Is(GroupOpcode.Character, (byte)CharacterOpcode.UpdateTitleBt));
        CollectionAssert.AreEqual(new byte[8], seen.Body[..8]);
        Assert.AreEqual(person, new ActorComponent(BinaryPrimitives.ReadInt32LittleEndian(seen.Body.AsSpan(8))).Identifier);

        var kept = district.Ecs.Get<TitleComponent>(player.Entity);

        Assert.IsTrue(kept.Owned is null or { Length: 0 });
        Assert.AreEqual(0, kept.Primary + kept.Secondary + kept.AbilityPrimary + kept.AbilitySecondary);

        var stored = await StoredAsync(person);

        Assert.IsEmpty(stored.TitleList);
        Assert.AreEqual(0, stored.TitlePrimary + stored.TitleSecondary + stored.TitleAbilityPrimary + stored.TitleAbilitySecondary);
    }

    /// <summary>
    /// A maze tells the other players of the instance, as a channel does, that the title over the head of a player is gone;
    /// the player is not told it twice.
    /// </summary>
    [TestMethod]
    public async Task ClearingInAMazeTellsTheOtherPlayersOfTheMaze()
    {
        var world = World.Create();

        try
        {
            var titles = new TitleComponent { Primary = 10, Secondary = 0, Owned = [10] };
            var person = await PersonAsync(titles);
            var own = new RecordingConnection();
            var viewer = new RecordingConnection();
            var (maze, player) = MazeOfTwo(world, person, titles, own, viewer);

            Assert.IsTrue(await Book(world, new PlayerSight(new MazeAudience(world))).ClearAsync(player));

            await MetricAssertions.UntilAsync(() => Seen(viewer).Length == 1, "The other player of the maze is told.");

            var seen = Seen(viewer).Single();

            CollectionAssert.AreEqual(new byte[8], seen.Body[..8]);
            Assert.AreEqual(person, new ActorComponent(BinaryPrimitives.ReadInt32LittleEndian(seen.Body.AsSpan(8))).Identifier);
            await QueueMarker.SettleAsync(world.Get<ServerSessionComponent>(player), own);

            Assert.IsEmpty(Seen(own), "The player is not told what it did.");

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// A title the player puts on in a maze is told to the other players of the instance with the pair that is worn now.
    /// </summary>
    [TestMethod]
    public async Task APutOnTitleInAMazeIsToldToTheOtherPlayersOfTheMaze()
    {
        var world = World.Create();

        try
        {
            var titles = new TitleComponent { Primary = 0, Secondary = 0, Owned = [10, 20] };
            var person = await PersonAsync(titles);
            var own = new RecordingConnection();
            var viewer = new RecordingConnection();
            var (maze, player) = MazeOfTwo(world, person, titles, own, viewer);
            var audience = new MazeAudience(world);
            var book = Book(
                world,
                new PlayerSight(audience),
                TestRows.Build<TitleInfoRow>(("Id", 10), ("Type", (byte)TitleKind.Prefix)),
                TestRows.Build<TitleInfoRow>(("Id", 20), ("Type", (byte)TitleKind.Suffix)));
            var service = new PersonProfileService(world, book, Factory, null!, null!, audience);

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);

            writer.Write(new int[] { 0, 0, 10, 20 }.SelectMany(BitConverter.GetBytes).ToArray());
            writer.Flush();
            stream.Position = 0;

            await service.OnHandleAsync(new ServiceHandleContext(player, CancellationToken.None), new PersonUpdateTitleRequest(new BinaryReader(stream)));

            await MetricAssertions.UntilAsync(() => Seen(viewer).Length == 1, "The other player of the maze is told.");

            var seen = Seen(viewer).Single();

            Assert.AreEqual(10, BinaryPrimitives.ReadInt32LittleEndian(seen.Body.AsSpan(0)));
            Assert.AreEqual(20, BinaryPrimitives.ReadInt32LittleEndian(seen.Body.AsSpan(4)));
            Assert.AreEqual(person, new ActorComponent(BinaryPrimitives.ReadInt32LittleEndian(seen.Body.AsSpan(8))).Identifier);
            Assert.AreEqual(10, world.Get<TitleComponent>(player).Primary);

            maze.Close();
        }

        finally
        {
            World.Destroy(world);
        }
    }

    /// <summary>
    /// The commands of a game master name the title to take away by its number, or take them all.
    /// </summary>
    [TestMethod]
    public async Task TheCommandsTakeOneTitleByItsNumberOrAllOfThem()
    {
        using var district = new DistrictHarness();

        var titles = new TitleComponent { Primary = 0, Secondary = 0, Owned = [10, 20, 30] };
        var person = await PersonAsync(titles);
        var player = district.Join(100f, 100f);

        district.Ecs.Set(player.Entity, new ActorComponent(person, ActorType.User));
        district.Ecs.Set(player.Entity, titles);

        using var services = new ServiceCollection().AddSingleton(Book(district)).BuildServiceProvider();
        ICommand delete = new TitleDeleteCommand(services);
        ICommand clear = new TitleClearCommand(services);

        Assert.IsFalse(await delete.TryExecute(player.Entity, []));
        Assert.IsFalse(await delete.TryExecute(player.Entity, ["twenty"]));
        Assert.IsTrue(await delete.TryExecute(player.Entity, ["20"]));
        CollectionAssert.AreEqual(new[] { 10, 30 }, (await StoredAsync(person)).TitleList);

        Assert.IsTrue(await clear.TryExecute(player.Entity, []));
        Assert.IsEmpty((await StoredAsync(person)).TitleList);
    }
}
