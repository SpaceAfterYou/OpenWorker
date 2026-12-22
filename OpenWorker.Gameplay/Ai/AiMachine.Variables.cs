using System.Numerics;

namespace OpenWorker.Gameplay.Ai;

/// <summary>
/// What the conditions of a script read about the monster, its target and the maze.
/// </summary>
public sealed partial class AiMachine
{
    private int HealthPercent()
    {
        return _host.MaxHealth <= 0 ? 0 : (int)(_host.Health * 100f / _host.MaxHealth);
    }

    private AiTarget? Target => _targetId == NoTarget ? null : _host.GetTarget(_targetId);

    private double Read(AiVariable variable, int argument)
    {
        switch (variable)
        {
            case AiVariable.IsTarget:
                return _targetId != NoTarget ? 1 : 0;

            case AiVariable.TargetDistance:
                return Target is { } target ? Vector3.Distance(_host.Position, target.Position) : -1;

            case AiVariable.TargetDistanceCapsule:
                return Target is { } body ? Vector3.Distance(_host.Position, body.Position) - body.Radius : -1;

            case AiVariable.TargetDirection:
                return Target is { } aim ? AiMath.AngleBetween(_host.Yaw, AiMath.YawTo(_host.Position, aim.Position)) : 0;

            case AiVariable.TargetLook:
                return Target is { } look ? AiMath.AngleBetween(look.Yaw, AiMath.YawTo(_host.Position, look.Position)) : 0;

            case AiVariable.CreationPositionDistance:
                return Vector3.Distance(_host.Position, _host.HomePosition);

            case AiVariable.StateTime:
                return _stateTime;

            case AiVariable.MoveDistanceAfterSkill:
                return _travel;

            case AiVariable.IsAttack:
                return _host.IsAttacking ? 1 : 0;

            case AiVariable.Health:
                return HealthPercent();

            case AiVariable.IsHealthChanged:
                return _host.Health != _statePreviousHealth ? 1 : 0;

            case AiVariable.Random:
                _previousRandom = _random.Next(RandomRange);

                return _previousRandom;

            case AiVariable.RandomPreviousValue:
                return _previousRandom;

            case AiVariable.IsMoving:
                return _host.IsMoving ? 1 : 0;

            case AiVariable.TargetHealth:
                return Target is { MaxHealth: > 0 } hurt ? (int)(hurt.Health * 100f / hurt.MaxHealth) : -1;

            case AiVariable.SpawnMonsterCount:
                return _host.CountSpawnedMonsters();

            case AiVariable.SectorMonsterCount:
            case AiVariable.MonsterCount:
                return _host.CountSectorMonsters();

            case AiVariable.PreSkillDamageCount:
                return _preSkillDamageCount;

            case AiVariable.LastSkillTime:
                return _lastSkillTime;

            case AiVariable.LastDamageTime:
                return _lastDamageTime;

            case AiVariable.SpawnTime:
                return _host.Age;

            case AiVariable.ActivateTime:
                return _activeTime;

            case AiVariable.GlobalCooldown:
                return (int)Math.Max(0, _globalCooldownEnd - _now);

            case AiVariable.GroupCooldown:
                return IsGroupCooling(argument) ? 1 : 0;

            case AiVariable.SkillCooldown:
                return IsSkillCooling(argument) ? 1 : 0;

            case AiVariable.StateEndTime:
                return _stateEnded.TryGetValue((AiState)argument, out var ended) ? _now - ended : -1;

            // Both count within the distance the script gives, and nothing without one.
            case AiVariable.EnemyCount:
                return argument > 0 ? _host.CountEnemies(argument) : 0;

            case AiVariable.UserCount:
                return argument > 0 ? _host.CountUsers(argument) : 0;

            case AiVariable.AggroCount:
                return _aggro.Count;

            case AiVariable.HitCount:
                return _hitCount;

            case AiVariable.GuardDistance:
            case AiVariable.GuardDistanceCapsule:
            case AiVariable.GuardHealth:
                return ReadGuard(variable);

            default:
                return 0;
        }
    }
}
