using Arch.Core;
using Lua;
using OpenWorker.Batch.Actions;
using OpenWorker.Domain.Components;
using OpenWorker.Gameplay.Buffs;
using OpenWorker.Gameplay.Combat;
using OpenWorker.Lua.Buffs;
using OpenWorker.Lua.Managers;

namespace OpenWorker.Lua;

/// <summary>
/// The buffs of a maze: who carries them, what a hit and a script give, what a buff that kills does.
/// </summary>
public partial class LuaMaze
{
    private static MazeBuffs CreateBuffs(World ecs, LuaCreatureManager creatures, BuffManager manager, CombatTables combat, Entity first)
    {
        var buffs = new MazeBuffs(ecs, creatures, manager.Catalog, combat, creatures.Services?.Gauges, manager);

        buffs.Attach(first);

        return buffs;
    }

    /// <summary>
    /// The effects the options of the gear put on the players end when their time is out; a player whose stats changed with it is
    /// told them.
    /// </summary>
    private void StepOptions()
    {
        if (creatureManager.Services is not { Options: { Any: true } options } services)
        {
            return;
        }

        for (var index = 0; index < _members.Count && !Closed; index++)
        {
            if (_members[index] is { Loaded: true, Gone: false } member && options.Expire(member.Player, Clock.Time))
            {
                services.Stats?.Send(member.Player);
            }
        }
    }

    /// <summary>
    /// A blow of the player lands on a monster, or misses it: the options of its gear that answer to it work, and the player is told
    /// the stats they changed.
    /// </summary>
    private void AnswerOptions(Entity player, Entity target, HitResults flags, int damage)
    {
        if (creatureManager.Services is not { Options: { Any: true } options } services)
        {
            return;
        }

        if (options.AnswerBlowDealt(player, flags, target, Clock.Time, () => combat.GetPlayer(Ecs, player), damage))
        {
            services.Stats?.Send(player);
        }
    }

    /// <summary>
    /// A player leaves the maze: what the options of its gear put on it stays behind.
    /// </summary>
    private void LeaveOptions(Entity player)
    {
        creatureManager.Services?.Options?.Leave(player);
    }

    /// <summary>
    /// The buffs of the players and monsters of the maze, for whatever gives one outside the attacks of a skill.
    /// </summary>
    [LuaIgnoreMember]
    public MazeBuffs Buffs => _buffs;

    /// <summary>
    /// An attack for the side of the player gives its buff to those of that side in its area; an attack whose only effect is
    /// a buff gives it to the monsters it reached. Neither hurts anybody. False for an attack that hurts.
    /// </summary>
    /// <param name="card">The body that strikes for the player, when it is not the player.</param>
    private bool GivesBuffOnly(Fighter member, in AttackTrigger trigger, Entity[] targets, CardStrike? card)
    {
        if (!trigger.ForAllies && !((trigger.Buff > 0 || trigger.Aura > 0) && trigger.DamageRate <= 0f))
        {
            return false;
        }

        if (member.Gone || !Ecs.IsAlive(member.Player))
        {
            return true;
        }

        if (!trigger.ForAllies)
        {
            _buffs.GiveFromHit(member.Player, trigger, targets);
        }
        else if (IsWorld && PartyOf is not null && trigger.TargetType is AttackTrigger.SelfAndParty or AttackTrigger.Party)
        {
            Run(GiveToWorldPartyAsync(member.Player, trigger, card));
        }
        else
        {
            GiveToSide(member.Player, trigger, card, Party != 0 ? creatureManager.Members : null);
        }

        return true;
    }

    private void GiveToSide(Entity player, in AttackTrigger trigger, CardStrike? card, IReadOnlyList<Entity>? party)
    {
        if (card is { } body && trigger.TargetType != AttackTrigger.Self)
        {
            _buffs.GiveToAlliesOfBody(player, trigger, body.Place, body.Yaw, party);
        }
        else
        {
            _buffs.GiveToAllies(player, trigger, party);
        }
    }

    /// <summary>
    /// The open maze of the world holds strangers: a buff for the party waits to hear who of them is in it.
    /// </summary>
    private async ValueTask GiveToWorldPartyAsync(Entity player, AttackTrigger trigger, CardStrike? card)
    {
        var party = await PartyOf!(player);

        if (!Closed && Ecs.IsAlive(player) && Find(player) is not null)
        {
            GiveToSide(player, trigger, card, party.Count > 0 ? party : null);
        }
    }

    /// <summary>
    /// A script gives a buff to an actor of the maze, a player or a monster: for sure, with the actor as its owner.
    /// </summary>
    private bool ApplyScriptBuff(int actor, int buff)
    {
        foreach (var member in _members)
        {
            if (Ecs.IsAlive(member.Player) && Ecs.Get<ActorComponent>(member.Player) == actor)
            {
                return _buffs.Give(member.Player, buff, actor, roll: false);
            }
        }

        return creatureManager.FindMonster(((ActorComponent)actor).Identifier) is { } monster && _buffs.Give(monster, buff, actor, roll: false);
    }

    private void OnBuffKill(Entity monster, int owner)
    {
        Run(KillByBuffAsync(monster, owner));
    }

    /// <summary>
    /// A monster died of a buff: it counts as the kill of the player who gave the buff, or of the first player when the one
    /// who gave it is gone or was not a player.
    /// </summary>
    private async ValueTask KillByBuffAsync(Entity monster, int owner)
    {
        if (Closed || !Ecs.IsAlive(monster) || _members.Count == 0)
        {
            return;
        }

        var killer = _members[0].Player;

        foreach (var member in _members)
        {
            if (Ecs.IsAlive(member.Player) && Ecs.Get<ActorComponent>(member.Player) == owner)
            {
                killer = member.Player;
            }
        }

        var (identifier, place, fell) = RemoveDead(monster);

        MonsterKilled?.Invoke(killer, identifier, fell);

        if (Ecs.IsAlive(killer))
        {
            await ReportKillAsync(killer, identifier, MazeReporter.GetKillConditions(0, false));
        }

        if (Closed)
        {
            return;
        }

        await State.OnDie(identifier, place.SpawnBox, this);

        if (!Closed)
        {
            await CheckSectorAsync(place.Sector);
        }
    }

    [LuaMember]
    public void ApplyBuff(int actor, int buff)
    {
        Logger.CallApplyBuff(actor, buff);

        if (!_buffs.Knows(buff))
        {
            Logger.UnknownBuff(actor, buff);

            return;
        }

        // Everybody in the maze sees the buff on the one it is for.
        if (!ApplyScriptBuff(actor, buff))
        {
            Logger.ScriptBuffNotGiven(actor, buff);
        }
    }
}
