using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;

namespace Niobium.SNS.Facebook
{
    public enum FacebookPageProvider
    {
        ScrapeCreators = 1,
        LurkApi = 2
    }

    public static class DependencyModule
    {
        public static IServiceCollection AddFacebookSocialFeed(this IServiceCollection services, FacebookPageProvider provider, string apiKey)
        {
            services.AddFacebookPageReader(provider, apiKey);
            services.AddTransient<ISocialFeedReader>(sp => new FacebookSocialFeed(sp.GetRequiredService<IFacebookPageReader>()));
            services.AddTransient<ISocialCapability>(sp => sp.GetRequiredService<ISocialFeedReader>());
            return services;
        }

        public static IServiceCollection AddFacebookPageReader(this IServiceCollection services, FacebookPageProvider provider, string apiKey)
        {
            if (provider is not (FacebookPageProvider.ScrapeCreators or FacebookPageProvider.LurkApi))
            {
                throw new ArgumentOutOfRangeException(nameof(provider));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
            if (apiKey.Any(c => c is < '!' or > '~'))
            {
                throw new ArgumentException("Invalid key format.", nameof(apiKey));
            }

            if (services.Any(s => s.ServiceType == typeof(IFacebookPageReader)))
            {
                throw new InvalidOperationException("A Facebook Page reader is already registered.");
            }

            services.AddHttpClient(typeof(IFacebookPageReader).FullName!, client =>
                {
                    client.Timeout = TimeSpan.FromSeconds(provider == FacebookPageProvider.LurkApi ? 35 : 20);
                })
                .ConfigureAutoRedirect(false)
                .RemoveAllLoggers()
                .ConfigurePrimaryHttpMessageHandler((handler, _) =>
                {
                    switch (handler)
                    {
                        case SocketsHttpHandler sockets:
                            sockets.UseCookies = false;
                            break;
                        case HttpClientHandler http:
                            http.UseCookies = false;
                            break;
                        default:
                            throw new InvalidOperationException("A cookie-free transport is required.");
                    }
                })
                .ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
                {
                    foreach (ResilienceHandler retry in handlers.OfType<ResilienceHandler>().ToArray())
                    {
                        handlers.Remove(retry);
                    }
                })
                .AddTypedClient<IFacebookPageReader>((client, providerServices) =>
                {
                    if (client.DefaultRequestHeaders.Contains("x-api-key")
                        || client.DefaultRequestHeaders.Authorization is not null || client.DefaultRequestHeaders.Contains("Cookie"))
                    {
                        throw new InvalidOperationException("Set Page reader credentials per request, not as default headers.");
                    }

                    TimeProvider clock = providerServices.GetService<TimeProvider>() ?? TimeProvider.System;
                    return provider == FacebookPageProvider.ScrapeCreators
                        ? new ScrapeCreatorsPageReader(client, apiKey, clock)
                        : new LurkApiPageReader(client, apiKey, clock);
                });

            return services;
        }
    }
}
