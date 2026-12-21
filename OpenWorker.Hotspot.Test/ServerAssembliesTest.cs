using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OpenWorker.DependencyInjection;
using OpenWorker.DistrictServer;
using OpenWorker.Domain.Enums;
using OpenWorker.Extensions;
using OpenWorker.Hotspot.Handler;
using OpenWorker.Hotspot.Handler.Abstractions;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Persons.Requests;
using OpenWorker.MazeServer;
using OpenWorker.Server.Common;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// A server finds its handlers and components in the assemblies its own assembly reaches, and in no other, whatever
/// else the process has loaded.
/// </summary>
[TestClass]
public sealed class ServerAssembliesTest
{
    /// <summary>
    /// The maze is loaded here; the district does not reach it, so none of its handlers is the district's. What the
    /// district shares with the maze (the assembly of both) is the district's.
    /// </summary>
    [TestMethod]
    public void AServerFindsTheHandlersOfItsOwnAssembliesOnly()
    {
        var maze = typeof(MazeServerHost).Assembly;
        var assemblies = ServerAssemblies.Of(typeof(DistrictServerHost).Assembly);

        var handlers = HandlerTableBuilder.HandlersIn(assemblies).Select(e => e.Assembly).Distinct().ToArray();

        CollectionAssert.DoesNotContain(handlers, maze);
        CollectionAssert.Contains(handlers, typeof(DistrictServerHost).Assembly);
        CollectionAssert.Contains(handlers, typeof(KeepAliveComponent).Assembly);
    }

    /// <summary>
    /// A cutscene update and a script box are answered in a maze only. In a district the request is dropped and nothing
    /// is sent back, as the original does; no district handler stands in for the maze.
    /// </summary>
    [TestMethod]
    public void TheDistrictHasNoHandlerForTheCutsceneUpdateAndTheScriptBox()
    {
        var handlers = HandlerTableBuilder.HandlersIn(ServerAssemblies.Of(typeof(DistrictServerHost).Assembly)).ToArray();

        Assert.DoesNotContain(e => typeof(IHotspotHandler<PersonUpdateCutsceneRequest>).IsAssignableFrom(e), handlers);
        Assert.DoesNotContain(e => typeof(IHotspotHandler<MazeLuaFunctionRequest>).IsAssignableFrom(e), handlers);
    }

    [TestMethod]
    public void AServerFindsTheComponentsOfTheAssembliesItReaches()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ConfigurationUtils.InstanceTargetKey] = nameof(EntityComponentService.District) })
            .Build();

        var provider = new ArchComponentProvider(configuration, ServerAssemblies.Of(typeof(DistrictServerHost).Assembly), NullLogger<ArchComponentProvider>.Instance);
        var components = provider.GetComponents().Select(e => e.Type).ToArray();

        CollectionAssert.Contains(components, typeof(KeepAliveComponent));
        CollectionAssert.Contains(components, typeof(ForcedStaffOptionsComponent));
    }
}
