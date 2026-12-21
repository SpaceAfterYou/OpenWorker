using System.Reflection;

namespace OpenWorker.Extensions;

/// <summary>
/// The assemblies a server is made of: its own and every OpenWorker assembly its code reaches, each loaded here. The
/// handlers, the components and the other types a server finds by attribute are looked for in this set and nowhere else,
/// so what a server finds does not depend on what has been loaded when it looks. An assembly is reached when the code of
/// the server, or of an assembly it reaches, uses a type of it: a project that is only referenced in the project file is
/// not part of the set.
/// </summary>
public sealed class ServerAssemblies
{
    private const string Prefix = "OpenWorker.";

    private ServerAssemblies(IReadOnlyList<Assembly> assemblies)
    {
        Assemblies = assemblies;
    }

    /// <summary>
    /// The assemblies, in the order of their names.
    /// </summary>
    public IReadOnlyList<Assembly> Assemblies { get; }

    /// <summary>
    /// Every type of the assemblies, read once.
    /// </summary>
    public IReadOnlyList<Type> Types => field ??= Assemblies.SelectMany(assembly => assembly.GetTypes()).ToArray();

    /// <summary>
    /// Exactly the given assemblies, for a test or a tool that builds a handler table of its own.
    /// </summary>
    public static ServerAssemblies Only(params Assembly[] assemblies) =>
        new(assemblies.DistinctBy(e => e.GetName().Name).OrderBy(e => e.GetName().Name, StringComparer.Ordinal).ToArray());

    /// <summary>
    /// The set of the server whose own assembly is given.
    /// </summary>
    public static ServerAssemblies Of(Assembly server)
    {
        ArgumentNullException.ThrowIfNull(server);

        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal) { [server.GetName().Name!] = server };
        var pending = new Stack<Assembly>([server]);

        while (pending.TryPop(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name is { } name && name.StartsWith(Prefix, StringComparison.Ordinal) && !found.ContainsKey(name))
                {
                    var loaded = Assembly.Load(reference);

                    found.Add(name, loaded);
                    pending.Push(loaded);
                }
            }
        }

        return new ServerAssemblies(found.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Value).ToArray());
    }
}
