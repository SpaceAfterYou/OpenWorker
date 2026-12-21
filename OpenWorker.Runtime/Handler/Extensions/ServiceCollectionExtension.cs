using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenWorker.Extensions;

namespace OpenWorker.Hotspot.Handler.Extensions;

public static class ServiceCollectionExtension
{
    /// <summary>
    /// Registers the handlers found in the assemblies of a server, and the set itself for the table that is made from it.
    /// </summary>
    public static IServiceCollection AddHotspotHandlers(this IServiceCollection @this, ServerAssemblies assemblies)
    {
        @this.TryAddSingleton(assemblies);

        foreach (var handler in HandlerTableBuilder.HandlersIn(assemblies))
        {
            @this.AddSingleton(handler);
        }

        // The limits of the error budget come from the Hotspot:ErrorBudget section, those of the rate from Hotspot:RateLimits.
        @this.TryAddSingleton(TimeProvider.System);
        @this.AddHandlerErrorBudgetOptions();
        @this.AddPacketRateLimitOptions();

        return @this
            .AddTransient<HandlerBuilder>()
            .AddTransient<HandlerTableBuilder>()

            .AddSingleton<EmptyHandler>()
            .AddSingleton<HandlerErrorBudget>()
            .AddSingleton<PacketRateLimiter>()
            .AddSingleton<HandlerExecutor>()
            .AddSingleton<HandlerTable>();
    }
}