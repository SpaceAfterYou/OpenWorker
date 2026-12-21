using System.Collections.ObjectModel;
using Arch.Core;
using Microsoft.EntityFrameworkCore;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Gestures;
using OpenWorker.Gameplay.Modules.Gestures.Components;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot;
using OpenWorker.Hotspot.Handler.Abstractions;
using OpenWorker.Hotspot.Handler.Attributes;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Hotspot.Modules.Gestures.Requests;
using OpenWorker.Hotspot.Modules.Gestures.Responses;
using OpenWorker.Hotspot.Modules.Gestures.Types;
using OpenWorker.Hotspot.Modules.System.Responses;
using OpenWorker.Persistence;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Server.Common.Services;

/// <summary>
/// Gestures, in a district and in a maze: showing one to the others, and the six a player keeps ready.
/// </summary>
public sealed class GestureService(
    World world,
    IPlayerAudience audience,
    IDbContextFactory<PersistenceContext> factory,
    ReadOnlyCollection<GestureRow> table,
    ReadOnlyCollection<GestureGainRow> gains
) :
    IHotspotHandler<GestureShowRequest>,
    IHotspotHandler<GestureSlotUpdateRequest>
{
    private GestureOwnership Owned { get; } = new(table, gains);

    /// <summary>
    /// Everybody who sees the player sees the gesture, the one who makes it too: in a district those around it, in a maze the
    /// others of a shared maze. A gesture the player does not own is refused with the error of the request and shown to nobody.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, GestureShowRequest request)
    {
        var session = world.Get<ServerSessionComponent>(context.Player);

        if (!Owned.CanPlay(request.Identifier))
        {
            session.Send(Refusal(GestureOpcode.Show));
            return ValueTask.CompletedTask;
        }

        var gesture = world.Get<GestureComponent>(context.Player);

        world.Set(context.Player, gesture with { Active = request.Identifier });

        var show = new GestureShowResponse
        {
            Gesture = request.Identifier,
            Actor = world.Get<ActorComponent>(context.Player)
        };

        session.Send(show);
        audience.NearbyToOthers(context.Player, show);

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The slots are kept as sent and told back when every gesture in them is one of the player's class that the player owns
    /// and none is in two slots. A gesture the player may not keep refuses the request with its error. One in two slots
    /// changes nothing and the client is told what the slots are, as it only reads the list of slots.
    /// </summary>
    public async ValueTask OnHandleAsync(ServiceHandleContext context, GestureSlotUpdateRequest request)
    {
        var session = world.Get<ServerSessionComponent>(context.Player);
        var hero = world.Get<PersonInfoComponent>(context.Player).Hero;

        var kept = request.GestureList.Where(e => e != 0).ToArray();

        if (!kept.All(e => Owned.CanKeep(e, hero)))
        {
            session.Send(Refusal(GestureOpcode.SlotUpdate));
            return;
        }

        var gesture = world.Get<GestureComponent>(context.Player);

        if (kept.Distinct().Count() != kept.Length)
        {
            session.Send(new GestureSlotLoadResponse { Gestures = gesture.Collection });
            return;
        }

        var slots = request.GestureList.ToArray();

        world.Set(context.Player, gesture with { Collection = slots });

        session.Send(new GestureSlotLoadResponse { Gestures = slots });

        await factory.SaveGesturesAsync(world.Get<ActorComponent>(context.Player).Identifier, slots);
    }

    private static ErrorMessageResponse Refusal(GestureOpcode command)
    {
        return new ErrorMessageResponse(MessageOpcode.From(GroupOpcode.Gesture, command), GesturesModuleDefines.NotOwned);
    }
}
