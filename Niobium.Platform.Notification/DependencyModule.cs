using Microsoft.Extensions.DependencyInjection;

namespace Niobium.Platform.Notification
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddPlatformNotification(this IServiceCollection services)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.AddPlatform();

            services.AddTransient<INofiticationChannelRepository, NofiticationChannelRepository>();
            services.AddTransient<INotificationService, NotificationService>();
            return services;
        }
    }
}