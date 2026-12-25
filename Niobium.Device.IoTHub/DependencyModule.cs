using Microsoft.Extensions.DependencyInjection;
using Niobium.Platform;

namespace Niobium.Device.IoTHub
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddDevice(this IServiceCollection services)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.AddPlatform();
            services.AddSingleton<IIoTCommander, AzureIoTHubCommander>();

            return services;
        }
    }
}