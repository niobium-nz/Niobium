using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace Niobium.Channel.Blazor
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddChannelBlazor(this IServiceCollection services)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.AddChannel();


            services.AddTransient(services => (IJSInProcessRuntime)services.GetRequiredService<IJSRuntime>());
            services.AddSingleton<IBrowser, BlazorBrowser>();
            services.AddSingleton<INavigator, NavigatorAdaptor>();
            return services;
        }
    }
}
