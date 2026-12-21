using OpenWorker.Gameplay.Buffs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenWorker.Extensions;
using OpenWorker.Domain.Enums;
using OpenWorker.Gameplay.Modules.Attendance;
using OpenWorker.Gameplay.Modules.Attendance.Components;
using OpenWorker.Gameplay.Modules.Boosters.Components;
using OpenWorker.Gameplay.Modules.DailyMissions.Components;
using OpenWorker.Gameplay.Modules.Helpers.Components;
using OpenWorker.Gameplay.Modules.Persistence;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Progress;
using OpenWorker.Gameplay.Modules.Ranking;
using OpenWorker.Gameplay.Modules.SoulMetry.Components;
using OpenWorker.Gameplay.Modules.Boosters;
using OpenWorker.Gameplay.Modules.DailyMissions;
using OpenWorker.Gameplay.Modules.Drops;
using OpenWorker.Gameplay.Modules.Helpers;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Maze;
using OpenWorker.Gameplay.Modules.Rewards;
using OpenWorker.Gameplay.Modules.SoulMetry;
using OpenWorker.Gameplay.Modules.State;
using OpenWorker.Gameplay.Modules.Tower;
using OpenWorker.Gameplay.Modules.Vaccum;
using OpenWorker.Hotspot;

namespace OpenWorker.Gameplay.Extensions;

public static class MiscGameplayExtensions
{
    /// <summary>
    /// The services of the features that keep their progress in <see cref="PersonStateStore"/>. Whoever owns the
    /// inventory registers an <see cref="IRewardGranter"/> before this call to give real items.
    /// </summary>
    public static IServiceCollection AddMiscGameplay(this IServiceCollection services)
    {
        services.AddAttendanceOptions();
        services.AddDailyMissionOptions();

        services.TryAddSingleton<IRewardGranter, NoRewardGranter>();
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<PersonStateStore>();
        services.AddSingleton<BuffMemory>();
        services.AddSingleton(BuffMemoryDocument.Source);
        services.AddSingleton<MiscStateLoader>();
        services.AddHostedService<MiscTickService>();

        services.AddSingleton<SoulMetryCatalog>();
        services.AddSingleton<SoulMetryManager>();

        services.AddSingleton<DailyMissionCatalog>();

        // The missions hear of every item that comes into the bags, as the quests do.
        services.AddSingleton(provider =>
        {
            var manager = ActivatorUtilities.CreateInstance<DailyMissionManager>(provider);

            provider.GetService<ItemArrivals>()?.Listen(manager.OnItemsArrived);

            return manager;
        });

        services.AddSingleton<IMiscTick>(provider => provider.GetRequiredService<DailyMissionManager>());

        services.AddSingleton<BoosterCatalog>();
        services.AddSingleton<BoosterManager>();
        services.AddSingleton<IMiscTick>(provider => provider.GetRequiredService<BoosterManager>());

        services.AddSingleton<IVaccumRewards, InteractionRewards>();
        services.AddSingleton<VaccumManager>();

        // The appearances a person owns and wears: a server where players see each other says who is told of a change of look.
        services.TryAddSingleton<IAppearanceAudience, NoAppearanceAudience>();
        services.AddSingleton<AppearanceManager>();
        services.AddSingleton<IMiscTick>(provider => provider.GetRequiredService<AppearanceManager>());
        services.AddSingleton(AppearanceManager.Document);

        services.AddSingleton<HelperCatalog>();
        services.AddSingleton<HelperStats>();
        services.AddSingleton<HelperManager>();
        services.AddSingleton<HelperGear>();
        services.TryAddSingleton<ISummonedHelpers, NoSummonedHelpers>();

        services.AddSingleton<AttendanceCatalog>();
        services.AddSingleton<AttendanceManager>();
        services.AddSingleton<IMiscTick>(provider => provider.GetRequiredService<AttendanceManager>());
        // Before the handler that writes the person: the last seconds played are counted first.
        services.Insert(0, ServiceDescriptor.Singleton<ISessionCloseHandler>(provider => provider.GetRequiredService<AttendanceManager>()));

        services.AddProgressGameplay();

        // What entering a maze asks and spends, and the score of a run.
        services.AddSingleton<FatigueService>();
        services.AddSingleton<IMiscTick>(provider => provider.GetRequiredService<FatigueService>());
        services.AddSingleton<MazeScoring>();
        services.AddSingleton<MazeEntryLimits>();
        services.AddSingleton<IMiscTick>(provider => provider.GetRequiredService<MazeEntryLimits>());
        services.AddSingleton(MazeEntryLimits.Document);
        services.AddSingleton<IMazePortals, BatchMazePortals>();
        services.AddSingleton<MazeAdmission>();
        services.AddInfiniteTower();
        services.AddSingleton<TimeAttackRewards>();
        services.AddSingleton<TimeAttackRanking>();
        services.AddSingleton<TimeAttackPeriods>();

        // What the flush of the person writes when the managers mark their part.
        services.AddSingleton<IPersonDocumentSource>(new PersonDocumentSource<SoulMetryComponent>(PersonStateKind.SoulMetry, PersonSections.MiscState, e => e.State));
        services.AddSingleton<IPersonDocumentSource>(new PersonDocumentSource<DailyMissionComponent>(PersonStateKind.DailyMission, PersonSections.MiscState, e => e.Book));
        services.AddSingleton<IPersonDocumentSource>(new PersonDocumentSource<BoosterComponent>(PersonStateKind.Booster, PersonSections.MiscState, e => e.Book));
        services.AddSingleton<IPersonDocumentSource>(new PersonDocumentSource<AttendanceComponent>(PersonStateKind.Attendance, PersonSections.MiscState, e => e.Book));
        services.AddSingleton<IPersonDocumentSource>(new PersonDocumentSource<HelperComponent>(PersonStateKind.Helper, PersonSections.MiscState, e => e.Book));

        return services;
    }

    /// <summary>
    /// Ends the periods of the time attack ranking on this server when they run out. One kind of server is enough; the
    /// database lets a period end once.
    /// </summary>
    public static IServiceCollection AddRankingPeriods(this IServiceCollection services)
    {
        return services.AddSingleton<IMiscTick>(provider => provider.GetRequiredService<TimeAttackPeriods>());
    }
}
