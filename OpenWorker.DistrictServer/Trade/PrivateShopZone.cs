using System.Numerics;

namespace OpenWorker.DistrictServer.Trade;

/// <summary>
/// Where a private shop may be opened.
/// </summary>
public interface IPrivateShopZone
{
    /// <summary>
    /// Whether a player standing at the position may open a shop there.
    /// </summary>
    bool Contains(Vector3 position);
}

/// <summary>
/// A shop area of the map as its batch file gives it: the corners of the box before it is turned, and its turn about the
/// vertical axis in degrees.
/// </summary>
public readonly record struct PrivateShopArea(Vector3 TopLeft, Vector3 BottomRight, float Rotation);

/// <summary>
/// The shop areas of a district. The height of a player does not matter. A player is in an area when it stands between the
/// corners of the box as the file writes them, as the original tests it, or inside the box turned about its centre, which is
/// the place the client marks and lets a permit be used in.
/// </summary>
public sealed class PrivateShopZone(IEnumerable<PrivateShopArea> areas) : IPrivateShopZone
{
    private readonly PrivateShopArea[] _areas = areas.ToArray();

    public bool Contains(Vector3 position)
    {
        return _areas.Any(e => Between(e, position) || InsideTurned(e, position));
    }

    private static bool Between(in PrivateShopArea area, Vector3 position)
    {
        return position.X >= area.TopLeft.X && position.X <= area.BottomRight.X &&
               position.Y >= area.TopLeft.Y && position.Y <= area.BottomRight.Y;
    }

    private static bool InsideTurned(in PrivateShopArea area, Vector3 position)
    {
        var half = new Vector2(area.BottomRight.X - area.TopLeft.X, area.BottomRight.Y - area.TopLeft.Y) / 2f;
        var offset = new Vector2(position.X - (area.TopLeft.X + half.X), position.Y - (area.TopLeft.Y + half.Y));

        // The player's offset from the centre, turned back by the turn of the box.
        var (sin, cos) = MathF.SinCos(-area.Rotation * MathF.PI / 180f);
        var local = new Vector2(offset.X * cos - offset.Y * sin, offset.X * sin + offset.Y * cos);

        return MathF.Abs(local.X) <= MathF.Abs(half.X) && MathF.Abs(local.Y) <= MathF.Abs(half.Y);
    }
}
