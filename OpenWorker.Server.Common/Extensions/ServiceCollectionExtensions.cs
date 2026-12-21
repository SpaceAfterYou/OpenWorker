using OpenWorker.Channel;
using OpenWorker.Channel.Community;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenWorker.Gameplay.Modules.Gestures;
using OpenWorker.Gameplay.Modules.Items;
using OpenWorker.Gameplay.Modules.Persons;
using OpenWorker.Gameplay.Modules.Quests;
using OpenWorker.Hotspot.Cache;
using OpenWorker.Server.Common.Services;

namespace OpenWorker.Server.Common.Extensions;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// What the district and the maze share: the person of a player read from its row, the audience of the server, which
    /// the shared handlers tell what a player does and the services of Channel ask who sees a player, and the titles of a
    /// person for the quests that reward them. The handlers themselves are found with the other handlers of the server
    /// (<c>AddHotspot</c>): calling this is what makes the server's own assembly reach this one.
    /// </summary>
    public static IServiceCollection AddServerCommon<TAudience>(this IServiceCollection services)
        where TAudience : class, IPlayerAudience
    {
        services.Replace(ServiceDescriptor.Singleton<IQuestTitles, QuestTitles>());
        services.Replace(ServiceDescriptor.Singleton<IItemTitles, ItemTitles>());
        services.Replace(ServiceDescriptor.Singleton<IEchelonAudience, EchelonAudience>());
        services.Replace(ServiceDescriptor.Singleton<IAppearanceAudience, AppearanceAudience>());

        return services
            .AddSingleton<GestureOwnership>()
            .AddSingleton<PersonRegistry>()
            .AddSingleton<HelperSupports>()
            .AddSingleton<CommandAccess>()
            .AddSingleton<SkillInputRelay>()
            .AddSingleton<OpenWorker.Gameplay.Modules.Maze.WorldMazes>()
            .AddSingleton<OpenWorker.Channel.WorldMazeRoutes>()
            .AddHostedService<KeepAliveService>()
            .AddSingleton<IServerContentListener, ServerContentNotifier>()
            .AddSingleton<IPlayerAudience, TAudience>()
            .AddSingleton<ISightAudience, PlayerSight>();
    }
}
