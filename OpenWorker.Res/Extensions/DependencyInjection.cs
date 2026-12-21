using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using OpenWorker.Extensions.Data;
using OpenWorker.Res.Attributes;

namespace OpenWorker.Res.Extensions;

public static class DependencyInjection
{
    public static void AddRes(this IServiceCollection services)
    {
        // Without this, the first table read would fail with the name of one file and nothing about the folder.
        if (!DataFolders.ClientTables.IsFilledIn(string.Empty))
        {
            throw new InvalidOperationException(
                $"The folder {Path.GetFullPath(DataFolders.ClientTables.Path)} holds no {DataFolders.ClientTables.Holds}: the server reads every client table at start.");
        }

        // The tables are the rows of this assembly, whichever assemblies the server has loaded.
        var types = typeof(BinaryResourceTableAttribute).Assembly
            .GetTypes()
            .Where(e => e.GetCustomAttribute<BinaryResourceTableAttribute>() is not null);

        var stopWatch = new Stopwatch();
        stopWatch.Start();

        foreach (var type in types)
        {
            var attribute = type.GetCustomAttribute<BinaryResourceTableAttribute>();
            Debug.Assert(attribute is not null);

            var path = attribute.PathIn();

            if (path is null)
            {
                services.AddSingleton(typeof(ReadOnlyCollection<>).MakeGenericType(type), BinaryResourceTables.EmptyCollection(type));
                continue;
            }

            var array = BinaryResourceTables.ReadArray(type, path);
            var values = BinaryResourceTables.WrapCollection(type, array);

            services.AddSingleton(typeof(ReadOnlyCollection<>).MakeGenericType(type), values);
        }

        stopWatch.Stop();
        Debug.WriteLine($"Res loaded in {stopWatch.ElapsedMilliseconds} ms");
    }
}
