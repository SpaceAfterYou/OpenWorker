using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Lua;
using OpenWorker.Batch.Entities.Basic;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.Hotspot.Modules.Maze.Types;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Lua;

public partial class LuaMaze
{
    // The boxes of the cubes that are taken by holding the click have this in the name of their object.
    private const string CubeKey = "VaccumCube";

    /// <summary>
    /// The objects of soul metries stand in the maze all the time, but only the ones the person is to find this
    /// time are shown. This is called before the client is told what the maze holds.
    /// </summary>
    public void HideUnfoundSoulObjects(Entity player)
    {
        var objects = reports.GetSoulObjects(info.Id);

        if (objects.Count == 0)
        {
            return;
        }

        var shown = reports.GetSoulObjectsToShow(player, info.Id);

        foreach (var box in Batch.EventBox.InterActions.Where(e => objects.Contains(e.Interaction) && !shown.Contains(e.Interaction)))
        {
            Progress.HideInteraction(box.Id);
        }
    }

    /// <summary>
    /// The person clicked an object of the maze: it counts for the quests, for everyone in the maze when the object says so,
    /// and if it is one of a soul metry, the soul metry finds it.
    /// </summary>
    public async ValueTask CollectSoulObjectAsync(Entity player, int box)
    {
        if (Progress.CountsForEveryone(box))
        {
            foreach (var member in _members.Select(e => e.Player).Where(Ecs.IsAlive).ToArray())
            {
                await reports.ObjectUsedAsync(member, box);

                if (Closed)
                {
                    return;
                }
            }
        }

        else
        {
            await reports.ObjectUsedAsync(player, box);
        }

        if (Closed)
        {
            return;
        }

        if (Batch.EventBox.InterActions.Find(box) is { } found)
        {
            await reports.CollectSoulObjectAsync(player, info.Id, found.Interaction);
        }
    }

    /// <summary>
    /// The cubes of the maze, which the person takes by holding the click for the time the table gives the object. The open maze
    /// of the world shows none.
    /// </summary>
    public void RegisterCubes(Entity player)
    {
        if (IsWorld)
        {
            return;
        }

        foreach (var box in Batch.EventBox.InterActions.Where(e => e.ObjectKey.Contains(CubeKey, StringComparison.OrdinalIgnoreCase)))
        {
            var row = interactions.GetOrDefault(box.Interaction);

            reports.RegisterCube(player, box.Id, box.Interaction, TimeSpan.FromMilliseconds(row.ActionDelay));
        }
    }

    /// <summary>
    /// The script turns an object on or off. One that changes for each player alone turns on only for the players who may
    /// use it; any other changes for everybody in the maze.
    /// </summary>
    [LuaMember]
    public void EnableInteractionBox(int box, bool enable)
    {
        if (Progress.SetInteraction(box, enable) is not { } value)
        {
            return;
        }

        if (!Progress.IsPrivate(box) || RowOf(box) is not { } row)
        {
            creatureManager.Broadcast(Told(value));
            return;
        }

        foreach (var member in _members)
        {
            if (member.Objects is not { } objects ||
                !objects.TryGetValue(box, out var own) ||
                own.Enable == enable ||
                (enable && !MayUse(member.Player, row)))
            {
                continue;
            }

            objects[box] = own with { Enable = enable, Show = enable || own.Show };

            Tell(member.Player, objects[box]);
        }
    }

    /// <summary>
    /// The objects of the maze as they are for the player, which the client of the player is told when it has loaded the
    /// maze: an object the table ties to a quest or a class is off or out of sight for a player without it.
    /// </summary>
    public IReadOnlyList<MazeInteractionValue> ObjectsFor(Entity player)
    {
        var member = Find(player);
        var own = new Dictionary<int, MazeInteractionValue>();
        var list = new List<MazeInteractionValue>();

        member?.HeldConditions.Clear();

        foreach (var box in Batch.EventBox.InterActions.DistinctBy(e => e.Id))
        {
            if (!Progress.TryGetInteraction(box.Id, out var value) || !interactions.TryGet(box.Interaction, out var row) || IsCubeOfTheWorld(row))
            {
                continue;
            }

            value = MazeObjectRules.AtEntry(
                value,
                row.EnableState != 1 || !AsksThePlayer(row) || MayUse(player, row),
                row.ShowSight != 1 || MaySee(player, row));

            list.Add(value);

            if (row.PrivateActivate == 1)
            {
                own[box.Id] = value;
            }

            if (row.CheckCondition != 0)
            {
                member?.HeldConditions[box.Id] = questManager.HasOpenCondition(player, row.CheckCondition);
            }
        }

        member?.Objects = own;

        return list;
    }

    /// <summary>
    /// The object as it is for the player: the player's own state of an object that changes for each player alone, the
    /// state of the maze otherwise.
    /// </summary>
    public bool TryGetObject(Entity player, int box, out MazeInteractionValue value)
    {
        if (Find(player)?.Objects is { } objects && objects.TryGetValue(box, out value))
        {
            return true;
        }

        if (RowOf(box) is { } row && IsCubeOfTheWorld(row))
        {
            value = default;
            return false;
        }

        return Progress.TryGetInteraction(box, out value);
    }

    /// <summary>
    /// Whether the object has a use left: one with a number of uses in its row is refused when they are spent.
    /// </summary>
    public bool HasUseLeft(MazeInteractionValue value)
    {
        return MazeObjectRules.HasUseLeft(value, RowOf(value.Box)?.CountMax ?? 0);
    }

    /// <summary>
    /// What a use of the object asks of the bags of the player, by its row: nothing for an object the table does not know.
    /// </summary>
    public ObjectItems ItemsOf(int box)
    {
        return RowOf(box) is { } row ? ObjectItems.Of(row) : default;
    }

    /// <summary>
    /// Whether the object is cooling down after its last use. The cooling is the maze's, not the player's: it holds for
    /// everybody, also for an object that changes for each player alone.
    /// </summary>
    public bool IsCooling(MazeInteractionValue value)
    {
        return Progress.IsCooling(value.Box, Clock.Time);
    }

    /// <summary>
    /// The player used the object: it has one use less, for the player alone or for the maze, and one used up leaves the
    /// sight unless its row keeps it there. An object with uses left cools down for the time its row gives. In the open
    /// world every use cools down and the clients are told the object is off until the cooling ends, though it stays on in the
    /// maze and refuses a click meanwhile, and an object whose row names an aura gives it to the players around. Returns what
    /// the clients are told.
    /// </summary>
    public MazeInteractionValue UseObject(Entity player, MazeInteractionValue value)
    {
        var row = RowOf(value.Box);
        var mostUses = row?.CountMax ?? 0;
        var staysInSight = row is { ChangeShowSights: 1 };
        var used = MazeObjectRules.AfterUse(value, staysInSight, mostUses, IsWorld);
        var cooling = MazeObjectRules.CoolingAfter(used, mostUses, row?.CoolTime ?? 0, IsWorld);

        if (cooling > TimeSpan.Zero)
        {
            Progress.StartCooling(value.Box, Clock.Time + cooling);
        }

        Put(Find(player), used);

        // Only the click of the open world reads the aura of an object: in a maze the object gives none.
        if (IsWorld && row is { Aura: not 0 } giving && Batch.EventBox.InterActions.Find(value.Box) is { } place)
        {
            _buffs.SetObjectAura(value.Box, MiddleOf(place), giving.Aura);
        }

        return IsWorld ? MazeObjectRules.ToldAfterUse(used, staysInSight, cooling) : used;
    }

    /// <summary>
    /// Where an object stands: the middle of its box on the ground, at the height of the box.
    /// </summary>
    private static Vector3 MiddleOf(BasicEntity box)
    {
        return new Vector3((box.PosTopLeft.X + box.PosBottomRight.X) / 2, (box.PosTopLeft.Y + box.PosBottomRight.Y) / 2, box.PosTopLeft.Z);
    }

    /// <summary>
    /// An object of the open world whose cooling is over is turned on again for those who see it. One that changes for
    /// each player alone is not told: it was told to the player who used it, and nobody is told when it can be used again.
    /// </summary>
    private void StepCooling()
    {
        if (!IsWorld)
        {
            return;
        }

        foreach (var box in Progress.TakeCooled(Clock.Time))
        {
            if (RowOf(box) is { PrivateActivate: 0 } && Progress.TryGetInteraction(box, out var value) &&
                Batch.EventBox.InterActions.Find(box) is { } place)
            {
                creatureManager.BroadcastAt(MiddleOf(place), Told(value with { Enable = true }), Entity.Null);
            }
        }
    }

    /// <summary>
    /// An object that asks for a quest condition turns on for a player who comes to hold it and off for one who no longer
    /// does, whichever part of the game changed the quests.
    /// </summary>
    private void StepObjects()
    {
        foreach (var member in _members)
        {
            if (member.Objects is null || member.HeldConditions.Count == 0 || !Ecs.IsAlive(member.Player))
            {
                continue;
            }

            foreach (var box in member.HeldConditions.Keys.ToArray())
            {
                if (RowOf(box) is not { } row)
                {
                    continue;
                }

                var held = questManager.HasOpenCondition(member.Player, row.CheckCondition);

                if (member.HeldConditions[box] == held)
                {
                    continue;
                }

                member.HeldConditions[box] = held;

                if (TryGetObject(member.Player, box, out var value) &&
                    MazeObjectRules.OnCondition(value, held, row.CountMax, Progress.IsPrivate(box)) is { } changed)
                {
                    Tell(member.Player, Put(member, changed));
                }
            }
        }
    }

    private MazeInteractionValue Put(Fighter? member, MazeInteractionValue value)
    {
        if (member?.Objects is { } objects && objects.ContainsKey(value.Box))
        {
            objects[value.Box] = value;
        }

        else
        {
            Progress.PutInteraction(value);
        }

        return value;
    }

    private InteractionObjectRow? RowOf(int box)
    {
        return Batch.EventBox.InterActions.Find(box) is { } found && interactions.TryGet(found.Interaction, out var row) ? row : null;
    }

    // The objects of soul metries and the cubes are given out by their own rules, not by the quests of the player.
    private static bool AsksThePlayer(InteractionObjectRow row) => row.ObjectType is 0 or 3;

    /// <summary>
    /// Whether the player may use the object: the player holds the quest condition it asks for, or the quest when it names
    /// no condition, and is of the class it is for.
    /// </summary>
    private bool MayUse(Entity player, InteractionObjectRow row)
    {
        return Holds(player, row.CheckCondition, row.CheckQuest) && IsOfClass(player, row.ShowClass);
    }

    private bool MaySee(Entity player, InteractionObjectRow row)
    {
        return Holds(player, row.ShowCondition, row.ShowQuest) && IsOfClass(player, row.ShowClass);
    }

    private bool Holds(Entity player, int condition, int quest)
    {
        if (condition != 0)
        {
            return questManager.HasOpenCondition(player, condition);
        }

        return quest == 0 || questManager.HasActiveEpisode(player, quest);
    }

    // The table names a class by a thousand times its number.
    private bool IsOfClass(Entity player, int classId)
    {
        return classId == 0 ||
               (Ecs.IsAlive(player) && Ecs.TryGet<PersonInfoComponent>(player, out var info) && (int)info.Hero == classId / 1000);
    }

    private void Tell(Entity player, MazeInteractionValue value)
    {
        if (TrySession(player, out var session))
        {
            session.Send(Told(value));
        }
    }

    private static MazeInteractionEnableResponse Told(MazeInteractionValue value)
    {
        return new MazeInteractionEnableResponse
        {
            Show = value.Show,
            Enable = value.Enable,
            BoxIndex = value.Box,
            CallCount = value.CallCount
        };
    }
}
