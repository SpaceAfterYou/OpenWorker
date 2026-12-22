using System.Collections.ObjectModel;
using Arch.Core;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// Appearances for a test that has nothing to do with them: the table is empty and nobody sees a change of look.
/// </summary>
internal static class TestAppearances
{
    public static AppearanceManager None(World world) =>
        new(world, new PersonStateStore(null!), new ReadOnlyCollection<AppearanceRow>([]), TimeProvider.System, new NoAppearanceAudience());
}
