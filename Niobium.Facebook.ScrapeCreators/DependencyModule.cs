using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;

namespace Niobium.Facebook.ScrapeCreators
{
    public static class DependencyModule
    {
        public static IServiceCollection AddScrapeCreatorsFacebook(this IServiceCollection services, string apiKey)
        {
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
                    client.Timeout = TimeSpan.FromSeconds(20);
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
                .AddTypedClient<IFacebookPageReader>(client => new PageReader(client, apiKey));

            return services;
        }
    }
}
