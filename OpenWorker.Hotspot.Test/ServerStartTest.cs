using System.Reflection;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenWorker.AuthServer;
using OpenWorker.Domain.Attributes;
using OpenWorker.DistrictServer;
using OpenWorker.Extensions;
using OpenWorker.GateServer;
using OpenWorker.Hotspot.Handler.Extensions;
using OpenWorker.MazeServer;
using OpenWorker.RelayServer;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Every server builds the services it starts with: no cycle, no scoped service in a singleton, no service it cannot
/// make. The host of each server is built from its own builder and settings, in a folder laid out like the one it runs
/// in, and every hosted service, handler and singleton is made; nothing is started and no port is opened.<br/>
/// Needs OPENWORKER_TEST_REDIS and OPENWORKER_TEST_POSTGRES, and OPENWORKER_TEST_RES for the servers that read tables;
/// the folders of the other test data are linked when their variables are set.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ServerStartTest
{
    private const string Redis = "OPENWORKER_TEST_REDIS";
    private const string Postgres = "OPENWORKER_TEST_POSTGRES";
    private const string Res = "OPENWORKER_TEST_RES";
    private const string ServerRes = "OPENWORKER_TEST_SERVER_RES";
    private const string Batch = "OPENWORKER_TEST_BATCH";
    private const string Action = "OPENWORKER_TEST_ACTION";
    private const string Ai = "OPENWORKER_TEST_AI";
    private const string NavMesh = "OPENWORKER_TEST_NAVMESH";

    [TestMethod]
    public void AuthServerBuildsItsServices() => Build("AuthServer", AuthServerHost.CreateBuilder, []);

    [TestMethod]
    public void GateServerBuildsItsServices() => Build("GateServer", GateServerHost.CreateBuilder, [Res]);

    [TestMethod]
    public void DistrictServerBuildsItsServices() =>
        Build("DistrictServer", DistrictServerHost.CreateBuilder, [Res], ("Instance:Location", "10003"), ("Instance:PublicPort", "10011"));

    [TestMethod]
    public void MazeServerBuildsItsServices() => Build("MazeServer", MazeServerHost.CreateBuilder, [Res]);

    [TestMethod]
    public void RelayServerBuildsItsServices() =>
        Build("RelayServer", RelayServerHost.CreateBuilder, [Res], ("Credentials:DiscordToken", "test"));

    /// <summary>
    /// A server finds its handlers and components in the assemblies its code reaches. A project its project file
    /// references that holds some, and that its code does not reach, would give it none of them, and nothing else would
    /// show it: this process has every assembly loaded, so a scan of the loaded assemblies would find them all.
    /// </summary>
    [TestMethod]
    public void EveryServerReachesTheProjectsItReferencesThatHoldHandlersOrComponents()
    {
        foreach (var server in new[] { typeof(AuthServerHost), typeof(GateServerHost), typeof(DistrictServerHost), typeof(MazeServerHost) }.Select(e => e.Assembly))
        {
            var name = server.GetName().Name!;
            var reached = ServerAssemblies.Of(server).Assemblies.Select(e => e.GetName().Name!).ToHashSet();

            var missed = ReferencedProjects(name)
                .Where(project => !reached.Contains(project) && HoldsHandlersOrComponents(project))
                .Order(StringComparer.Ordinal)
                .ToArray();

            Assert.IsEmpty(missed, $"{name} references {string.Join(", ", missed)} with handlers or components its code does not reach.");
        }
    }

    /// <param name="data">The variables of the data the server reads while it is built.</param>
    /// <param name="settings">What the stand sets for the server besides its own settings.</param>
    private static void Build(string server, Func<string[], IHostBuilder> create, string[] data, params (string Key, string Value)[] settings)
    {
        foreach (var variable in (string[])[Redis, Postgres, .. data])
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
            {
                Assert.Inconclusive($"{variable} is not set.");
            }
        }

        var folder = Directory.CreateTempSubdirectory("openworker-start-");
        var previous = Directory.GetCurrentDirectory();

        try
        {
            LayOut(folder.FullName, server);

            // The servers read their tables, scripts and settings from the folder they run in.
            Directory.SetCurrentDirectory(folder.FullName);

            BuildIn(create, settings);
        }

        finally
        {
            Directory.SetCurrentDirectory(previous);
            folder.Delete(recursive: true);
        }
    }

    private static void BuildIn(Func<string[], IHostBuilder> create, (string Key, string Value)[] settings)
    {
        IServiceCollection? registered = null;

        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Redis"] = Environment.GetEnvironmentVariable(Redis),
            ["ConnectionStrings:Postgres"] = Environment.GetEnvironmentVariable(Postgres) + ";Database=openworker_server_start",
            ["Telemetry:Endpoint"] = string.Empty
        };

        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        var builder = create([])
            .ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(values))
            .ConfigureServices(services => registered = services)
            .UseDefaultServiceProvider(options =>
            {
                options.ValidateOnBuild = true;
                options.ValidateScopes = true;
            });

        using var host = builder.Build();

        _ = host.Services.GetServices<IHostedService>().ToArray();

        foreach (var type in registered!
                     .Where(e => e is { Lifetime: ServiceLifetime.Singleton, IsKeyedService: false } && !e.ServiceType.ContainsGenericParameters)
                     .Select(e => e.ServiceType)
                     .Distinct())
        {
            _ = host.Services.GetServices(type).ToArray();
        }
    }

    private static bool HoldsHandlersOrComponents(string project) =>
        Assembly.Load(project).GetTypes().Any(type => type.IsHotspotHandler() || type.GetCustomAttributes<EntityComponentAttribute>().Any());

    /// <summary>
    /// The projects the project file of a project references.
    /// </summary>
    private static string[] ReferencedProjects(string project)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);

        while (root is not null && !File.Exists(Path.Join(root.FullName, "OpenWorker.slnx")))
        {
            root = root.Parent;
        }

        Assert.IsNotNull(root, "The solution folder was not found.");

        return XDocument.Load(Path.Join(root.FullName, project, project + ".csproj"))
            .Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(((string)e.Attribute("Include")!).Replace('\\', '/')))
            .ToArray();
    }

    /// <summary>
    /// The folder a server runs in: its settings, and its data folders linked to the test data.
    /// </summary>
    private static void LayOut(string folder, string server)
    {
        File.Copy(Path.Join(AppContext.BaseDirectory, "ServerSettings", server + ".json"), Path.Join(folder, "appsettings.json"));

        Link(folder, "res", Environment.GetEnvironmentVariable(Res));
        Link(folder, "res-server", Environment.GetEnvironmentVariable(ServerRes));
        Link(folder, "batch", Environment.GetEnvironmentVariable(Batch));
        Link(folder, "action", Environment.GetEnvironmentVariable(Action));
        Link(folder, "scripts", Path.GetDirectoryName(Environment.GetEnvironmentVariable(Ai)?.TrimEnd('/', '\\')));
        Link(folder, "navmesh", Environment.GetEnvironmentVariable(NavMesh));
    }

    private static void Link(string folder, string name, string? target)
    {
        if (!string.IsNullOrEmpty(target))
        {
            Directory.CreateSymbolicLink(Path.Join(folder, name), target);
        }
    }
}
