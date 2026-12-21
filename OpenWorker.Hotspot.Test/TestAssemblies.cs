using OpenWorker.Extensions;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The assemblies the tests of this project make handler tables and component sets from: the project's own, and with
/// them every server it reaches.
/// </summary>
internal static class TestAssemblies
{
    public static ServerAssemblies All { get; } = ServerAssemblies.Of(typeof(TestAssemblies).Assembly);
}
