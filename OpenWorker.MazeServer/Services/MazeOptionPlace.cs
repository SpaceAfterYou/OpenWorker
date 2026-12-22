using Arch.Core;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Gameplay.Modules.MyRoom;

namespace OpenWorker.MazeServer.Services;

/// <summary>
/// A player on the maze server is in a battle, unless it stands in a my room: the options of its gear tell the two apart.
/// </summary>
public sealed class MazeOptionPlace(IMyRoomPlace rooms) : IOptionPlace
{
    public OptionPlace PlaceOf(Entity player) => rooms.RoomOf(player) is null ? OptionPlace.Battle : OptionPlace.Home;
}
