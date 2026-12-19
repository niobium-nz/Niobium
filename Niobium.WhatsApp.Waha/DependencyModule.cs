using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;

namespace Niobium.WhatsApp.Waha
{
    public static class DependencyModule
    {
        public static IServiceCollection AddWahaReader(this IServiceCollection services, string apiKey, int port = 3000) =>
            AddClient<IWahaReader>(services, apiKey, port, (client, key) => new WahaReader(client, key));

        public static IServiceCollection AddWahaSender(this IServiceCollection services, string apiKey, int port = 3000) =>
            AddClient<IWahaSender>(services, apiKey, port, (client, key) => new WahaSender(client, key));

        private static IServiceCollection AddClient<T>(IServiceCollection services, string apiKey, int port,
            Func<HttpClient, string, T> create) where T : class
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
            ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
            if (apiKey.Any(c => c is < '!' or > '~'))
            {
                throw new ArgumentException("Invalid WAHA API key format.", nameof(apiKey));
            }

            if (services.Any(d => d.ServiceType == typeof(T)))
            {
                throw new InvalidOperationException("Only one local WAHA runtime per role can be registered.");
            }

            services.AddHttpClient(typeof(T).FullName!, client =>
                {
                    client.BaseAddress = new Uri($"http://127.0.0.1:{port}/api/");
                    client.Timeout = TimeSpan.FromSeconds(20);
                })
                .ConfigureAutoRedirect(false)
                .RemoveAllLoggers()
                .ConfigurePrimaryHttpMessageHandler((transport, _) =>
                {
                    switch (transport)
                    {
                        case SocketsHttpHandler sockets:
                            sockets.UseCookies = false;
                            sockets.UseProxy = false;
                            break;
                        case HttpClientHandler handler:
                            handler.UseCookies = false;
                            handler.UseProxy = false;
                            break;
                        default:
                            throw new InvalidOperationException("WAHA requires a direct loopback transport.");
                    }
                })
                .ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
                {
                    foreach (ResilienceHandler retry in handlers.OfType<ResilienceHandler>().ToArray())
                    {
                        handlers.Remove(retry);
                    }
                })
                .AddTypedClient(client =>
                {
                    // Apply after shared defaults. A POST waiting for 100 Continue
                    // can be replayed if the peer closes without a response.
                    client.DefaultRequestHeaders.ExpectContinue = false;
                    return create(client, apiKey);
                });
            return services;
        }
    }
}
