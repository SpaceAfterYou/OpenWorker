using OpenWorker.Hotspot;
using Microsoft.Extensions.DependencyInjection;
using OpenWorker.Extensions;
using OpenWorker.Gameplay.Modules.Names;

namespace OpenWorker.GateServer.Gameplay.Extensions;

public static class DependencyInjection
{
    public static void AddGameplay(this IServiceCollection services)
    {
        services.AddGateOptions();

        services.AddSingleton<LoginGameplay>();
        services.AddSingleton<PersonCreationCatalog>();
        services.AddSingleton<NameFilter>();
        services.AddSingleton<PersonGameplay>();
        services.AddSingleton<OptionGameplay>();
        services.AddSingleton<SecondPasswordGameplay>();
        services.AddSingleton<PrologueEntry>();
        
        services.AddSingleton<PersonRegistry>();
        services.AddSingleton<ISessionCloseHandler>(e => e.GetRequiredService<PersonRegistry>());
    }
}