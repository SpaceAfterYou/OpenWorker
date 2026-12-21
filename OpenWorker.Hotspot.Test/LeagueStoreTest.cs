using System.Collections.ObjectModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenWorker.Channel.Community;
using OpenWorker.Domain.Enums;
using OpenWorker.Domain.Persistent;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Gameplay.Modules.Names;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Shop.Components;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.League.Requests;
using OpenWorker.Persistence;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Leagues against a real Postgres: their growth, and a founding the database fails. Each run migrates a database of its
/// own and drops it after. Set OPENWORKER_TEST_POSTGRES to a connection string without a database. The levels are made here.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class LeagueStoreTest
{
    private const string Variable = "OPENWORKER_TEST_POSTGRES";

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

        var database = "openworker_test_" + Guid.NewGuid().ToString("N");

        Services = new ServiceCollection()
            .AddPooledDbContextFactory<PersistenceContext>(builder => builder
                .UseNpgsql(connection + ";Database=" + database)
                .UsePersistenceDefaults())
            .BuildServiceProvider();

        Factory = Services.GetRequiredService<IDbContextFactory<PersistenceContext>>();

        await using var context = await Factory.CreateDbContextAsync();

        await context.Database.MigrateAsync();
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

    private static async Task<int> CreatePersonAsync(string name)
    {
        await using var database = await Factory.CreateDbContextAsync();

        var person = new PersonPersistent
        {
            Name = name,
            Hero = Hero.Haru,
            DefaultHairStyle = 0, DefaultHairColor = 0, DefaultEyeColor = 0, DefaultSkinColor = 0,
            EquippedHairStyle = 0, EquippedHairColor = 0, EquippedEyeColor = 0, EquippedSkinColor = 0,
            Location = 10003, PositionX = 0, PositionY = 0, PositionZ = 0, RotationX = 0,
            FatiguePointCommon = 200,
            Level = 31,
            Account = new AccountPersistent { Username = name, PasswordHash = [], SaltHash = [] },
            Gate = new GatePersistent { Name = name }
        };

        database.Add(person);

        await database.SaveChangesAsync();

        return person.Id;
    }

    private static LeagueInfoRow Level(int level, int exp, int members)
    {
        var bytes = new byte[6 * sizeof(int)];

        BitConverter.TryWriteBytes(bytes, level);
        BitConverter.TryWriteBytes(bytes.AsSpan(sizeof(int)), level);
        BitConverter.TryWriteBytes(bytes.AsSpan(2 * sizeof(int)), exp);
        BitConverter.TryWriteBytes(bytes.AsSpan(3 * sizeof(int)), members);

        return new LeagueInfoRow(new BinaryReader(new MemoryStream(bytes)));
    }

    [TestMethod]
    public async Task ReachingTheExperienceOfTheNextLevelRaisesTheLevelAndTheRoomForMembers()
    {
        var levels = new LeagueLevels(new ReadOnlyCollection<LeagueInfoRow>([Level(1, 0, 20), Level(2, 1000, 25), Level(3, 2000, 30)]));

        var master = await CreatePersonAsync("growmaster");
        var (_, _, league) = await Factory.CreateAsync("Growing", master, LeagueServiceBase.DefaultAuth);

        Assert.IsNotNull(league);
        Assert.AreEqual(20, levels.MemberLimit(league.Rating));

        var first = await Factory.GrowAsync(league.Id, master, 600, 12, levels.Next);

        Assert.AreEqual((byte)1, first!.League.Rating);
        Assert.AreEqual(600, first.League.Exp);

        // 2100 in all: 1000 goes to the second level, the rest is short of the 2000 the third asks for.
        var second = await Factory.GrowAsync(league.Id, master, 1500, 30, levels.Next);

        Assert.AreEqual((byte)1, second!.LevelBefore);
        Assert.AreEqual((byte)2, second.League.Rating);
        Assert.AreEqual(1100, second.League.Exp);
        Assert.AreEqual(42, second.League.Money);
        Assert.AreEqual(1, second.League.Rank);
        Assert.AreEqual(25, levels.MemberLimit(second.League.Rating));

        // The member keeps the whole of what they brought, and the list shows the level of the person.
        var member = await Factory.MemberAsync(master);

        Assert.AreEqual(2100, member!.Exp);
        Assert.AreEqual((byte)31, member.Level);
    }

    /// <summary>
    /// The gold of a founding is taken before the league is written; when the database fails and no league is made, the
    /// founder has it back and is told the founding failed.
    /// </summary>
    [TestMethod]
    public async Task AFoundingTheDatabaseFailsGivesTheGoldBack()
    {
        const long gold = LeagueRules.CreateCost + 5;

        var founder = await CreatePersonAsync("failfounder");

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(founder, "failfounder");

        server.World.Add(player.Entity, new LevelComponent(LeagueRules.MinLevel, 0), new CurrencyComponent { Gold = gold });
        player.Read();

        // The handler asks whether the founder is in a league, then founds it: the founding is what fails.
        var service = new Founding(server, new FailingAt(Factory, 2));
        var request = Create("Failing");

        Assert.ThrowsExactly<TimeoutException>(() => server.Run(() => service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None), request).AsTask()));

        Assert.AreEqual(gold, server.World.Get<CurrencyComponent>(player.Entity).Gold);
        Assert.IsNull(await Factory.MemberAsync(founder));

        var error = player.Read().Single(e => e.Group == (byte)GroupOpcode.League && e.Command == ((byte)LeagueOpcode.Create | 0x80));

        Assert.AreEqual(LeagueServiceBase.Text.CreateFailed, BitConverter.ToUInt16(error.Content, 0));
    }

    /// <summary>
    /// A league name that holds a word of the name filter, in any case, is told forbidden when its freedom is asked; a clean
    /// name goes on to the database and is told free.
    /// </summary>
    [TestMethod]
    public async Task AskingWhetherALeagueNameIsFreeRefusesAWordOfTheNameFilter()
    {
        var person = await CreatePersonAsync("askperson");

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, "askperson");
        var service = new Founding(server, Factory);
        var context = new ServiceHandleContext(player.Entity, CancellationToken.None);

        player.Read();

        using (var reader = Request(w => Text(w, "xBADx")))
        {
            server.Run(() => service.OnHandleAsync(context, new LeagueOverlapNameRequest(reader)).AsTask());
        }

        Assert.AreEqual(LeagueServiceBase.Text.ForbiddenText, ErrorOf(player.Read(), LeagueOpcode.OverlapName));

        using (var reader = Request(w => Text(w, "Fine")))
        {
            server.Run(() => service.OnHandleAsync(context, new LeagueOverlapNameRequest(reader)).AsTask());
        }

        var answers = player.Read();

        Assert.IsNull(ErrorOf(answers, LeagueOpcode.OverlapName));
        Assert.HasCount(1, answers.Where(e => e.Group == (byte)GroupOpcode.League && e.Command == (byte)LeagueOpcode.OverlapName));
    }

    /// <summary>
    /// A founding with a name that holds a word of the name filter is refused before the gold is taken or a league is made.
    /// </summary>
    [TestMethod]
    public async Task FoundingALeagueRefusesAWordOfTheNameFilter()
    {
        const long gold = LeagueRules.CreateCost + 5;

        var founder = await CreatePersonAsync("namefounder");

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(founder, "namefounder");

        server.World.Add(player.Entity, new LevelComponent(LeagueRules.MinLevel, 0), new CurrencyComponent { Gold = gold });
        player.Read();

        var service = new Founding(server, Factory);

        server.Run(() => service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None), Create("Bad1")).AsTask());

        Assert.AreEqual(LeagueServiceBase.Text.ForbiddenText, ErrorOf(player.Read(), LeagueOpcode.Create));
        Assert.AreEqual(gold, server.World.Get<CurrencyComponent>(player.Entity).Gold);
        Assert.IsNull(await Factory.MemberAsync(founder));
    }

    /// <summary>
    /// A position name that holds a word of the name filter is refused before the league of the person is looked at: a person
    /// in no league is told the name is forbidden, not that they are in no league.
    /// </summary>
    [TestMethod]
    public async Task RenamingAPositionRefusesAWordOfTheNameFilter()
    {
        Assert.AreEqual(LeagueServiceBase.Text.ForbiddenText, await RenameAPositionOfAPersonInNoLeagueAsync("posfilter", "aBAd"));
    }

    /// <summary>
    /// A position name with a character that is not a letter or a digit is refused before the league of the person is looked
    /// at, with the same code as a word of the name filter.
    /// </summary>
    [TestMethod]
    public async Task RenamingAPositionRefusesACharacterThatIsNoLetterOrDigit()
    {
        Assert.AreEqual(LeagueServiceBase.Text.ForbiddenText, await RenameAPositionOfAPersonInNoLeagueAsync("posmark", "a!"));
    }

    /// <summary>
    /// An empty position name or one of more than four characters is refused before the league of the person is looked at:
    /// a person in no league is told the name is bad, not that they are in no league.
    /// </summary>
    [TestMethod]
    public async Task RenamingAPositionRefusesAnEmptyOrALongNameBeforeLookingAtTheLeague()
    {
        Assert.AreEqual(LeagueServiceBase.Text.BadPositionName, await RenameAPositionOfAPersonInNoLeagueAsync("posempty", string.Empty));
        Assert.AreEqual(LeagueServiceBase.Text.BadPositionName, await RenameAPositionOfAPersonInNoLeagueAsync("poslong", "abcde"));
    }

    /// <summary>
    /// The code of the error a person who is in no league is answered when they rename the first position, or null when
    /// there is no error.
    /// </summary>
    private static async Task<int?> RenameAPositionOfAPersonInNoLeagueAsync(string account, string name)
    {
        var person = await CreatePersonAsync(account);

        using var server = new TestServer(new MemoryCommunity());
        using var player = server.Join(person, account);
        var service = new Founding(server, Factory);

        player.Read();

        using var reader = Request(w =>
        {
            w.Write(1);
            Text(w, name);
            w.Write(0);
            Text(w, string.Empty);
        });

        server.Run(() => service.OnHandleAsync(new ServiceHandleContext(player.Entity, CancellationToken.None), new LeaguePositionNameChangeRequest(reader)).AsTask());

        return ErrorOf(player.Read(), LeagueOpcode.PositionNameChange);
    }

    private static LeagueCreateRequest Create(string name)
    {
        using var reader = Request(w =>
        {
            Text(w, name);
            w.Write(0);
            w.Write(0);
            w.Write(0);
        });

        return new LeagueCreateRequest(reader);
    }

    private static BinaryReader Request(Action<BinaryWriter> write)
    {
        var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, System.Text.Encoding.Unicode, leaveOpen: true))
        {
            write(writer);
        }

        stream.Position = 0;

        return new BinaryReader(stream);
    }

    private static void Text(BinaryWriter writer, string text)
    {
        writer.Write((short)(2 * text.Length + 1));
        writer.Write(System.Text.Encoding.Unicode.GetBytes(text));
        writer.Write((byte)0);
    }

    private static NameFilterRow FilterRow(string word)
    {
        using var reader = Request(w =>
        {
            w.Write(1);
            w.Write((short)word.Length);
            w.Write(System.Text.Encoding.Unicode.GetBytes(word));
        });

        return new NameFilterRow(reader);
    }

    /// <summary>
    /// The code of the error answer to the request of the command, or null when there is none.
    /// </summary>
    private static int? ErrorOf(IEnumerable<ReceivedFrame> frames, LeagueOpcode command)
    {
        var error = frames.SingleOrDefault(e => e.Group == (byte)GroupOpcode.League && e.Command == ((byte)command | 0x80));

        return error is null ? null : BitConverter.ToUInt16(error.Content, 0);
    }

    /// <summary>
    /// The handlers of leagues; founding and naming need none of the services given here as null. The name filter holds the
    /// word "bad".
    /// </summary>
    private sealed class Founding(TestServer server, IDbContextFactory<PersistenceContext> factory) :
        LeagueServiceBase(server.World, server.Network, factory, null!, null!, null!, null!, null!, new NameFilter(new ReadOnlyCollection<NameFilterRow>([FilterRow("bad")])));

    /// <summary>
    /// The database, until the context with the given number (from 1) is asked for: that one fails as a lost connection does.
    /// </summary>
    private sealed class FailingAt(IDbContextFactory<PersistenceContext> inner, int failing) : IDbContextFactory<PersistenceContext>
    {
        private int _asked;

        public PersistenceContext CreateDbContext()
        {
            return ++_asked == failing ? throw new TimeoutException("The database did not answer.") : inner.CreateDbContext();
        }

        public Task<PersistenceContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            return ++_asked == failing ? throw new TimeoutException("The database did not answer.") : inner.CreateDbContextAsync(cancellationToken);
        }
    }
}
