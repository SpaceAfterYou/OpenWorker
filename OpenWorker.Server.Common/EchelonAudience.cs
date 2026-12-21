using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Hotspot.Modules.Persons.Responses;

namespace OpenWorker.Server.Common;

/// <summary>
/// Those who see a player are told the echelon level the player has come to.
/// </summary>
public sealed class EchelonAudience(World world, IPlayerAudience audience) : IEchelonAudience
{
    public void Changed(Entity player)
    {
        if (!world.IsAlive(player) || !world.TryGet<ActorComponent>(player, out var actor) || !world.TryGet<RankComponent>(player, out var rank))
        {
            return;
        }

        audience.NearbyToOthers(player, new PersonUpdateEchelonBroadcastResponse { Actor = actor, Level = rank.Level });
    }
}
