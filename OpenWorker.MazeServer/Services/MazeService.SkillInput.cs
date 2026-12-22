using System.Numerics;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes.Enums.Opcodes;
using OpenWorker.Hotspot.Modules.Skill.Requests;
using OpenWorker.Channel;
using OpenWorker.Hotspot.Handler.DataTypes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Lua;
using OpenWorker.Hotspot.Handler;

namespace OpenWorker.MazeServer.Services;

public sealed partial class MazeService
{
    /// <summary>
    /// The player fires a shot of the skill it plays. More shots than the skill lets go count against the error budget, once a
    /// second, as a refused move does.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillProjectileRequest request)
    {
        if (Place.IsValid(request.Position, request.Yaw) &&
            Place.IsValid(request.Right) &&
            Place.IsValid(request.Direction) &&
            ecs.Has<LuaMaze>(context.Player) &&
            ecs.Get<LuaMaze>(context.Player).FireProjectile(context.Player, request) == ClaimVerdict.Refused)
        {
            errors.Charge(context.Player, MessageOpcode.From(GroupOpcode.Skill, SkillOpcode.ProjectileReq), HandlerErrorReason.Violation);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The player holds the key of the skill or lets it go. The others see it hold.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillKeypressRequest request)
    {
        if (!IsFighting(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        if (Place.IsValid(Vector3.Zero, request.Rotation))
        {
            ecs.Set(context.Player, ecs.Get<WorldComponent>(context.Player) with { Rotation = request.Rotation });
        }

        ecs.Get<LuaMaze>(context.Player).PressKey(context.Player, request.IsKeyPressed);
        relay.KeyPressed(context.Player, request.IsKeyPressed);

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The player picks another target for its skills. The others see whom it aims at.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillTargetChangeRequest request)
    {
        if (IsFighting(context.Player))
        {
            relay.TargetChanged(context.Player, request.Actor);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The player follows its skill with the animation of a combo by a button, named by the number the client gives it. It plays
    /// here when a combo of the skill offers it, and its attacks land; the others are told in any case, as the original does.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillSubInputRequest request)
    {
        if (IsFighting(context.Player))
        {
            if (!ecs.Get<LuaMaze>(context.Player).FollowWithCombo(context.Player, request.SubAnimIndex))
            {
                LogComboRefused(request.SubAnimIndex);
            }

            relay.SubInput(context.Player, request.SubAnimIndex);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The player starts charging a skill, or ends it after holding the key for a time. The others see both.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillChargingRequest request)
    {
        if (IsFighting(context.Player))
        {
            relay.Charging(context.Player, request.Released, request.PressTime);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The monsters a skill of the player aims at before it is played. The others see them marked.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillPreTargetListRequest request)
    {
        if (IsFighting(context.Player))
        {
            relay.PreTargets(context.Player, request.ActorList);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillChainRequest request)
    {
        var chain = request.Projectile;

        if (Place.IsValid(chain.Position) && Place.IsValid(chain.Direction) && ecs.Has<LuaMaze>(context.Player) &&
            ecs.Get<LuaMaze>(context.Player).FireChain(context.Player, chain) == ClaimVerdict.Refused)
        {
            errors.Charge(context.Player, MessageOpcode.From(GroupOpcode.Skill, SkillOpcode.ChainReq), HandlerErrorReason.Violation);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The player moves a trap with the mouse. The trap follows; the others see where it hits. A place out of the reach of the
    /// mouse is refused: it counts against the error budget, once a second, and the others are not told.
    /// </summary>
    public ValueTask OnHandleAsync(ServiceHandleContext context, SkillTrapPosUpdateRequest request)
    {
        if (!Place.IsValid(request.Position) || !ecs.Has<LuaMaze>(context.Player))
        {
            return ValueTask.CompletedTask;
        }

        var verdict = ecs.Get<LuaMaze>(context.Player).MoveTrap(context.Player, request.Position, out var taken);

        if (verdict == ClaimVerdict.Taken)
        {
            relay.TrapMoved(context.Player, request.Skill, request.TriggerIndex, taken);
        }
        else if (verdict == ClaimVerdict.Refused)
        {
            errors.Charge(context.Player, MessageOpcode.From(GroupOpcode.Skill, SkillOpcode.TrapPosUpdateReq), HandlerErrorReason.Violation);
        }

        return ValueTask.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Animation {Animation} of a combo asked for when no combo of the skill offers it")]
    private partial void LogComboRefused(int animation);
}
