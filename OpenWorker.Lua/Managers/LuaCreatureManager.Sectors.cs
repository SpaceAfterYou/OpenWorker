using System.Numerics;
using OpenWorker.Batch.Entities;
using OpenWorker.Domain.Batch.Enums;

namespace OpenWorker.Lua.Managers;

public sealed partial class LuaCreatureManager
{
    /// <summary>
    /// The sector whose box holds a place, or 0 when none does.
    /// </summary>
    public int SectorAt(Vector3 position)
    {
        foreach (var box in batch.EventBox.Sectors)
        {
            if (position.X >= Math.Min(box.PosTopLeft.X, box.PosBottomRight.X) && position.X <= Math.Max(box.PosTopLeft.X, box.PosBottomRight.X) &&
                position.Y >= Math.Min(box.PosTopLeft.Y, box.PosBottomRight.Y) && position.Y <= Math.Max(box.PosTopLeft.Y, box.PosBottomRight.Y))
            {
                return box.Id;
            }
        }

        return 0;
    }

    public SectorKillProgress GetKillProgress(int sector)
    {
        if (!KillProgress.TryGetValue(sector, out var progress))
        {
            var box = batch.EventBox.Sectors.Find(sector);

            progress = box is null ? new SectorKillProgress(ClearType.None, 0, []) : new SectorKillProgress(box);

            KillProgress.Add(sector, progress);
        }

        return progress;
    }

    /// <summary>
    /// Boxes of a sector that have not appeared yet and whose monsters have to die with the rest.
    /// </summary>
    public int CountBoxesToCome(int sector)
    {
        return batch.EventBox.SpawnsOf(sector).Count(e => !SpawnedBoxes.Contains(e.Id) && HoldsSector(e));
    }

    private bool HoldsSector(MonsterSpawnBox box)
    {
        return box.MonsterList
            .TakeWhile(e => e.Id is not 0)
            .All(e => e.Type is not MonsterSpawnType.Npc && tables.HoldsSector(e.Id));
    }
}
