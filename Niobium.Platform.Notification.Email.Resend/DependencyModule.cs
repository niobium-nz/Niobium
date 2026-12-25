using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Niobium.Platform.Notification.Email.Resend
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }
        private sealed class HostRegistration { }

        public static void AddNotification(this IHostApplicationBuilder builder)
        {
            if (!builder.Services.TryBeginModuleRegistration<HostRegistration>())
                return;

            builder.Services.AddNotification(builder.Configuration.GetSection(nameof(ResendServiceOptions)).Bind);


            if (builder.Configuration.IsDevelopmentEnvironment())
            {
                builder.Services.AddTransient<IEmailNotificationClient, DevelopmentEmailNotificationClient>();
            }
        }

        public static IServiceCollection AddNotification(
            this IServiceCollection services,
            Action<ResendServiceOptions>? options)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.AddPlatform();

            services.Configure<ResendServiceOptions>(o => { options?.Invoke(o); o.Validate(); });

            services.AddHttpClient<IEmailNotificationClient, ResendEmailNotificationClient>((serviceProvider, httpClient) =>
            {
                httpClient.BaseAddress = new Uri("https://api.resend.com/");
            })
            .AddStandardResilienceHandler();

            return services;
        }
    }
}