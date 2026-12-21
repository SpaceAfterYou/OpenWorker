using System.Globalization;
using System.Numerics;
using Arch.Core;
using OpenWorker.Domain.Components;
using OpenWorker.Domain.Enums;
using OpenWorker.GameServer.SoulWorker.Network.DataTypes;
using OpenWorker.Gameplay.Messages.Response.Person;
using OpenWorker.Gameplay.Messages.Response.Person.Components;
using OpenWorker.Gameplay.Modules.Channels.Components;
using OpenWorker.Gameplay.Modules.Persons.Components;
using OpenWorker.Gameplay.Modules.Skill.Components;
using OpenWorker.Hotspot.Cache.Types;
using OpenWorker.Hotspot.Modules.Maze.Requests;
using OpenWorker.Hotspot.Modules.Maze.Responses;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Hotspot.Test;

/// <summary>
/// The scene script of a player who comes into a maze late learns of the monsters that fell before: the spawn boxes that name
/// an object for it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MazeFallenBoxesTest
{
    private const int Keyed = 7;
    private const int Sector = 1;

    /// <summary>
    /// A map with two boxes of the first sector that show their monsters at once: the first one two and names an object, the
    /// second one and names none.
    /// </summary>
    private static string Map(int monster)
    {
        var map = PartyMazeTest.MapWithMonster(monster);
        var start = map.IndexOf("<VMonsterSpawnBox", StringComparison.Ordinal);
        var end = map.IndexOf("</VMonsterSpawnBox>", StringComparison.Ordinal) + "</VMonsterSpawnBox>".Length;
        var box = map[start..end];
        var keyed = box
            .Replace("<m_szObjectKey type=\"12\" value=\"\" />", "<m_szObjectKey type=\"12\" value=\"Trap\" />", StringComparison.Ordinal)
            .Replace("<m_iMonsterID2 type=\"0\" value=\"0\" />", "<m_iMonsterID2 type=\"0\" value=\"" + monster.ToString(CultureInfo.InvariantCulture) + "\" />", StringComparison.Ordinal);
        var plain = box
            .Replace("<m_ID type=\"0\" value=\"7\" />", "<m_ID type=\"0\" value=\"8\" />", StringComparison.Ordinal)
            .Replace("<m_iGenerateID type=\"0\" value=\"140000\" />", "<m_iGenerateID type=\"0\" value=\"140001\" />", StringComparison.Ordinal);

        return map[..start] + keyed + plain + map[end..];
    }

    private static Entity Player(World world, RecordingConnection connection)
    {
        var life = new AbilityComponentEntry { Current = 100, Max = 100 };

        return world.Create(
            new ActorComponent(1, ActorType.User),
            new ServerSessionComponent(connection),
            new WorldComponent { Location = 0, Position = Vector3.Zero, Rotation = 0f, Jump = 0 },
            new LevelComponent(20, 0),
            new PersonInfoComponent { Name = "Member", Hero = Hero.Haru },
            new AbilityComponent { Health = life, SoulGain = life, SoulVapor = life, Stamina = life, SuperArmor = life, Speed = new SpeedComponentEntry { Move = 1f, Attack = 1f } });
    }

    /// <summary>
    /// Both monsters of a box that names an object fall, and so does the one of a box that names none. A player who finishes
    /// loading is told the first box only, and once.
    /// </summary>
    [TestMethod]
    public async Task APlayerWhoFinishesLoadingIsToldTheBoxesThatNameAnObjectOnceEach()
    {
        var monster = TestTables.Load<MonsterRow>("tb_Monster").First(e => e.Level is > 1 and < 20 && e.Type == 0 && e.Rank <= 6);
        var world = World.Create();

        try
        {
            var connection = new RecordingConnection();
            var player = Player(world, connection);
            var maze = TestMazes.Create(world, player, map: Map(monster.Id));

            world.Add(player, maze);

            // The maze runs already: the player comes into it where it stands.
            Assert.IsTrue(maze.TryStart());

            maze.SpawnSector(Sector);
            Assert.HasCount(3, maze.Creatures.FindMonsters((_, _) => true), "Two monsters of the first box and one of the second");

            await maze.ClearSectorAsync(Sector);

            await MazeRequestGuardTest.Service(world).OnHandleAsync(MazeRequestGuardTest.Context(player), new MazeCompleteRequest());

            var told = new MazeDieMonstersResponse().Opcode;

            await MetricAssertions.UntilAsync(() => connection.Frames.Select(PlayerFrame.Open).Any(e => e.Opcode.Value == told.Value), "The player is told the fallen boxes.");

            var frames = connection.Frames.Select(PlayerFrame.Open).Where(e => e.Opcode.Value == told.Value).ToArray();

            Assert.HasCount(1, frames);
            CollectionAssert.AreEqual(new byte[] { 1, 0, 0, 0, Keyed, 0, 0, 0 }, frames[0].Body, "One box: its count, then its id");
        }

        finally
        {
            World.Destroy(world);
        }
    }
}
