using System.Numerics;
using Microsoft.Extensions.Options;
using OpenWorker.Batch;
using OpenWorker.DistrictServer.Trade;
using OpenWorker.Extensions;
using OpenWorker.Hotspot;

namespace OpenWorker.DistrictServer.Server;

/// <summary>
/// The shop areas of the district this server runs, read from the boxes of its map once, at the first question. A district
/// without a map has none, and no shop can be opened in it.
/// </summary>
public sealed class DistrictPrivateShopZone(IOptions<InstanceOptions> instance, BatchManager batches) : IPrivateShopZone
{
    private PrivateShopZone? _zone;

    public bool Contains(Vector3 position)
    {
        return (_zone ??= Load()).Contains(position);
    }

    private PrivateShopZone Load()
    {
        var areas = batches.TryGetAndCache(instance.Value.Location, out var batch, BatchType.District)
            ? batch.EventBox.PersonalShopAreas.Select(e => new PrivateShopArea(e.PosTopLeft, e.PosBottomRight, e.Rotation))
            : [];

        return new PrivateShopZone(areas);
    }
}
