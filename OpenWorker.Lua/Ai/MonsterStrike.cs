using System.Numerics;
using Arch.Core;
using OpenWorker.Batch.Actions;

namespace OpenWorker.Lua.Ai;

/// <summary>
/// A blow of a monster that lands on monsters, dealt by the maze once all minds have thought: one of the escorted on its
/// enemies, or one of any monster on its own side.
/// </summary>
/// <param name="Parts">The part each target was struck on when the blow landed, in the order of the targets.</param>
/// <param name="From">Where the blow comes from when it is not the attacker: the place of its trap or where its shot burst.</param>
internal readonly record struct MonsterStrike(Entity Attacker, int Skill, AttackTrigger Trigger, Entity[] Targets, byte[] Parts, Vector3? From = null);
