using System.Numerics;
using Arch.Core;
using Microsoft.Extensions.DependencyInjection;
using OpenWorker.Commands.Abstractions;
using OpenWorker.Commands.Persons;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Modules.Persons.Responses;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// /die is a command of the maze: it brings a player of a maze down, and anywhere else it is refused and tells the client
/// nothing, as a district keeps no life that the player could get up from.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PersonDieCommandTest
{
    [TestMethod]
    public async Task TheDieCommandBringsDownAPlayerOfAMazeAndIsRefusedElsewhere()
    {
        using var world = World.Create();
        var inside = Player(world, 1, out var insideConnection);
        var outside = Player(world, 2, out var outsideConnection);
        var maze = TestMazes.Create(world, inside);

        world.Add(inside, maze);

        await using var services = new ServiceCollection().AddSingleton(world).BuildServiceProvider();
        ICommand command = new PersonDieCommand(services);

        Assert.IsFalse(await command.TryExecute(outside, []), "outside a maze");
        Assert.IsFalse(await command.TryExecute(inside, ["5"]), "a number it has no use for");
        Assert.IsTrue(maze.Creatures.Vitals.IsAlive(inside));

        await QueueMarker.SettleAsync(world.Get<ServerSessionComponent>(outside), outsideConnection);

        Assert.IsFalse(Told(outsideConnection), "the client of a district is not told that its player fell");

        Assert.IsTrue(await command.TryExecute(inside, []));
        Assert.IsFalse(maze.Creatures.Vitals.IsAlive(inside));

        await QueueMarker.SettleAsync(world.Get<ServerSessionComponent>(inside), insideConnection);

        Assert.IsTrue(Told(insideConnection), "the maze is told that the player fell");

        maze.Close();
    }

    private static bool Told(RecordingConnection connection)
    {
        return connection.Frames.Select(PlayerFrame.Open).Any(e => e.Opcode.Value == new PersonDieResponse().Opcode.Value);
    }

    private static Entity Player(World world, int actor, out RecordingConnection connection)
    {
        connection = new RecordingConnection();

        return world.Create(
            new ActorComponent(actor, ActorType.User),
            new ServerSessionComponent(connection),
            new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
            new LevelComponent(10, 0),
            new PersonInfoComponent { Name = "Haru", Hero = Hero.Haru },
            new AbilityComponent
            {
                Health = new AbilityComponentEntry { Current = 100, Max = 100 },
                SoulGain = default,
                SoulVapor = default,
                Stamina = default,
                SuperArmor = default,
                Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f }
            });
    }
}
