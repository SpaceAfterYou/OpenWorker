using System.Buffers.Binary;
using System.Collections.ObjectModel;
using Arch.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWorker.Channel.Community;
using OpenWorker.Commands;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Persistence;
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

    private static TitleBook Book(DistrictHarness district)
    {
        var catalog = new TitleCatalog(new ReadOnlyCollection<TitleInfoRow>([]));

        return new TitleBook(district.Ecs, catalog, Factory, channels: district.Channels);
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
