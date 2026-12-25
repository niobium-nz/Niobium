using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;
using Niobium.SNS;

namespace Niobium.WhatsApp.Waha
{
    public static class DependencyModule
    {
        public static IServiceCollection AddWahaSocialReader(this IServiceCollection services, string apiKey, int port = 3000)
        {
            services.AddWahaReader(apiKey, port);
            services.AddTransient<ISocialInboundReader>(sp => new WahaSocialReader(sp.GetRequiredService<IWahaReader>()));
            services.AddTransient<ISocialCapability>(sp => sp.GetRequiredService<ISocialInboundReader>());
            return services;
        }

        public static IServiceCollection AddWahaSocialSender(this IServiceCollection services, string apiKey, int port = 3000)
        {
            services.AddWahaReceiptSender(apiKey, port);
            services.AddTransient<ISocialSender>(sp => new WahaSocialSender(sp.GetRequiredService<IWahaReceiptSender>()));
            services.AddTransient<ISocialCapability>(sp => sp.GetRequiredService<ISocialSender>());
            return services;
        }

        public static IServiceCollection AddWahaReader(this IServiceCollection services, string apiKey, int port = 3000) =>
            AddClient<IWahaReader>(services, apiKey, port, (client, key) => new WahaReader(client, key));

        public static IServiceCollection AddWahaSender(this IServiceCollection services, string apiKey, int port = 3000) =>
            AddClient<IWahaSender>(services, apiKey, port, (client, key) => new WahaSender(client, key));

        // Register the same owning runtime as IWahaSender, without creating a
        // second named HTTP client or exposing reader credentials.
        public static IServiceCollection AddWahaReceiptSender(this IServiceCollection services, string apiKey, int port = 3000)
        {
            if (services.Any(d => d.ServiceType == typeof(IWahaReceiptSender)))
            {
                throw new InvalidOperationException("Only one local WAHA sender runtime can be registered.");
            }
            services.AddWahaSender(apiKey, port);
            return services.AddTransient<IWahaReceiptSender>(provider => (IWahaReceiptSender)provider.GetRequiredService<IWahaSender>());
        }

        // Only selected role-local opt-in registration. No history operation
        // is added to the existing reader/sender or group-admin interfaces.
        public static IServiceCollection AddWahaRetainedReaderHistory(this IServiceCollection services,string apiKey,int port=3000) =>
            AddClient<IWahaRetainedReaderHistory>(services,apiKey,port,(client,key)=>new WahaRetainedReaderHistory(client,key));

        public static IServiceCollection AddWahaRetainedTargetHistory(this IServiceCollection services,string apiKey,int port=3000) =>
            AddClient<IWahaRetainedTargetHistory>(services,apiKey,port,(client,key)=>new WahaRetainedTargetHistory(client,key));

        public static IServiceCollection AddWahaGroupAdmin(this IServiceCollection services, string apiKey, int port = 3000) =>
            AddClient<IWahaGroupAdmin>(services, apiKey, port, (client, key) => new WahaGroupAdmin(client, key));

        /// <summary>Dedicated existing-link invitation runtime only; no generic sender or lifecycle interface.</summary>
        public static IServiceCollection AddWahaExistingLinkInvitation(this IServiceCollection services,string apiKey,string slot,int port=3000)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(slot, @"\Aim-[a-f0-9]{32}\z"))
                throw new ArgumentException("Expected an exact named owning session.");
            return AddClient<IWahaExistingLinkInvitation>(services,apiKey,port,(client,key)=>new WahaExistingLinkInvitation(client,key,slot));
        }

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

            bool historyReader = typeof(T) == typeof(IWahaRetainedReaderHistory);
            bool historyTarget = typeof(T) == typeof(IWahaRetainedTargetHistory);
            if ((historyReader && services.Any(d=>d.ServiceType==typeof(IWahaRetainedTargetHistory)||d.ServiceType==typeof(IWahaSender)))
                || (historyTarget && services.Any(d=>d.ServiceType==typeof(IWahaRetainedReaderHistory)||d.ServiceType==typeof(IWahaReader)))
                || (typeof(T)==typeof(IWahaReader) && services.Any(d=>d.ServiceType==typeof(IWahaRetainedTargetHistory)))
                || (typeof(T)==typeof(IWahaSender) && services.Any(d=>d.ServiceType==typeof(IWahaRetainedReaderHistory))))
                throw new InvalidOperationException("History reader and sender must own distinct roles.");
            if (services.Any(d=>d.ServiceType==typeof(IWahaExistingLinkInvitation))
                || typeof(T)==typeof(IWahaExistingLinkInvitation)&&services.Any(d=>d.ServiceType==typeof(IWahaReader)
                    ||d.ServiceType==typeof(IWahaSender)||d.ServiceType==typeof(IWahaReceiptSender)||d.ServiceType==typeof(IWahaGroupAdmin)
                    ||d.ServiceType==typeof(IWahaRetainedReaderHistory)||d.ServiceType==typeof(IWahaRetainedTargetHistory)))
                throw new InvalidOperationException("Existing-link invitation requires a dedicated owning runtime.");

            if (services.Any(d => d.ServiceType == typeof(IWahaGroupAdmin))
                || (typeof(T) == typeof(IWahaGroupAdmin) && services.Any(d =>
                    d.ServiceType == typeof(IWahaReader) || d.ServiceType == typeof(IWahaSender) || d.ServiceType == typeof(IWahaReceiptSender) || d.ServiceType == typeof(IWahaRetainedReaderHistory) || d.ServiceType == typeof(IWahaRetainedTargetHistory))))
            {
                throw new InvalidOperationException("Group administration must own a separate WAHA runtime.");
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
