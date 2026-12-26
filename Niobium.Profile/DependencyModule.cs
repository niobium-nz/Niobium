using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;

namespace Niobium.Profile
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static TBuilder AddProfile<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
        {
            builder.Services.AddProfile(
                builder.Configuration.GetSection(nameof(ProfileOptions)).Bind,
                builder.Environment.IsDevelopment());
            return builder;
        }

        public static IServiceCollection AddProfile(this IServiceCollection services, Action<ProfileOptions>? options, bool testMode = false)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.Configure<ProfileOptions>(o => { options?.Invoke(o); o.Validate(); });

            IHttpClientBuilder httpClientBuilder = services.AddHttpClient(Constants.DefaultHttpClientName, (sp, httpClient) =>
            {
                IOptions<ProfileOptions> options = sp.GetRequiredService<IOptions<ProfileOptions>>();
                httpClient.BaseAddress = new Uri(options.Value.ProfileServiceHost);
            });

            if (!testMode)
            {
                httpClientBuilder.AddStandardResilienceHandler();
            }

            services.AddHttpClient(Constants.AuthoritativeHttpClientName, (sp, httpClient) =>
            {
                IOptions<ProfileOptions> options = sp.GetRequiredService<IOptions<ProfileOptions>>();
                httpClient.BaseAddress = new Uri(options.Value.ProfileServiceHost);
            })
                .ConfigureAutoRedirect(false)
                .ConfigurePrimaryHttpMessageHandler((handler, _) =>
                {
                    switch (handler)
                    {
                        case SocketsHttpHandler sockets: sockets.UseCookies = false; break;
                        case HttpClientHandler http: http.UseCookies = false; break;
                        default: throw new NotSupportedException("An authoritative profile client requires a supported primary HTTP handler.");
                    }
                })
                .ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
                {
                    for (int i = handlers.Count - 1; i >= 0; i--)
                        if (handlers[i] is ResilienceHandler)
                            handlers.RemoveAt(i);
                })
                .RemoveAllLoggers();

            return services;
        }
    }
}
