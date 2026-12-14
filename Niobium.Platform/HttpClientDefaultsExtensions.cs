using Microsoft.Extensions.DependencyInjection;

namespace Niobium.Platform
{
    internal static class HttpClientDefaultsExtensions
    {
        internal static IServiceCollection AddPlatformHttpClientDefaults(this IServiceCollection services)
        {
            bool registered = services.Any(descriptor => descriptor.ServiceType == typeof(Registration));
            if (registered)
            {
                return services;
            }

            services.AddSingleton(new Registration());
            services.ConfigureHttpClientDefaults(http =>
            {
                http.AddStandardResilienceHandler();
                http.AddServiceDiscovery();
            });
            return services;
        }

        private sealed class Registration;
    }
}