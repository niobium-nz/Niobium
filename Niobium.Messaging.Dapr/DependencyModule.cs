using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;

namespace Niobium.Messaging.Dapr
{
    public static class DependencyModule
    {
        public static IServiceCollection AddDaprQueuePublisher<T>(
            this IServiceCollection services, DaprQueue<T> queue, int httpPort = 3500) where T : class
        {
            ArgumentNullException.ThrowIfNull(queue);
            ArgumentOutOfRangeException.ThrowIfLessThan(httpPort, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(httpPort, 65535);
            if (queue.Component == "bulk")
            {
                throw new ArgumentException("The bulk publish path is reserved.", nameof(queue));
            }

            Uri endpoint = new($"http://127.0.0.1:{httpPort}/v1.0/publish/{queue.Component}/{queue.Name}");
            string name = $"Niobium.Messaging.Dapr.{typeof(T).FullName}";
            services.AddHttpClient(name)
                .ConfigureAutoRedirect(false)
                .ConfigurePrimaryHttpMessageHandler((handler, _) =>
                {
                    switch (handler)
                    {
                        case SocketsHttpHandler sockets:
                            sockets.UseProxy = false;
                            sockets.UseCookies = false;
                            break;
                        case HttpClientHandler client:
                            client.UseProxy = false;
                            client.UseCookies = false;
                            break;
                        default:
                            throw new InvalidOperationException("The Dapr client requires a direct loopback transport.");
                    }
                })
                .ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
                {
                    // A failed HTTP acknowledgement may follow a successful publication.
                    foreach (ResilienceHandler retry in handlers.OfType<ResilienceHandler>().ToArray())
                    {
                        handlers.Remove(retry);
                    }
                });

            services.AddSingleton<Publisher<T>>(provider =>
                new Publisher<T>(provider.GetRequiredService<IHttpClientFactory>(), name, endpoint));
            services.AddSingleton<IMessagePublisher<T>>(provider => provider.GetRequiredService<Publisher<T>>());
            // Existing consumers can continue resolving the original interface during rollout.
            services.AddSingleton<IDaprQueuePublisher<T>>(provider => provider.GetRequiredService<Publisher<T>>());
            return services;
        }

        private sealed class Publisher<T>(IHttpClientFactory factory, string name, Uri endpoint)
            : IMessagePublisher<T>, IDaprQueuePublisher<T> where T : class
        {
            public async Task PublishAsync(T message, CancellationToken cancellationToken)
            {
                ArgumentNullException.ThrowIfNull(message);
                cancellationToken.ThrowIfCancellationRequested();
                JsonElement data = JsonSerializer.SerializeToElement(message, DaprJson.Options);
                if (data.ValueKind != JsonValueKind.Object)
                {
                    throw new ArgumentException("Dapr queue contracts must serialize as JSON objects.", nameof(message));
                }

                using HttpClient client = factory.CreateClient(name);
                using HttpRequestMessage request = new(HttpMethod.Post, endpoint) { Content = JsonContent.Create(data) };
                using HttpResponseMessage response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode != HttpStatusCode.NoContent)
                {
                    throw new HttpRequestException("Dapr did not confirm publication.", null, response.StatusCode);
                }
            }
        }
    }
}
