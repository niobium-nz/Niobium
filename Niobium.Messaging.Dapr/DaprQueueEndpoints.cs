using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Niobium.Messaging.Dapr
{
    /// <summary>One exact producer application and publisher-side component pair.</summary>
    public sealed record DaprPublisherSource(string AppId, string Component);

    public static class DaprQueueEndpoints
    {
        private const string Callback = "/dapr/receive";
        private const int MaximumPublisherSources = 16;

        /// <summary>Map a single private Dapr queue subscription and its HTTP callback.</summary>
        public static void MapDaprQueue<T>(this IEndpointRouteBuilder app, DaprQueue<T> queue,
            string publisherAppId, string publisherComponent) where T : class
        {
            ArgumentNullException.ThrowIfNull(queue);
            ArgumentException.ThrowIfNullOrWhiteSpace(publisherAppId);
            DaprQueue<T>.ValidateSegment(publisherComponent);
            MapQueue(app, queue, new HashSet<DaprPublisherSource> { new(publisherAppId, publisherComponent) });
        }

        /// <summary>Map one private subscription admitting explicitly configured publisher pairs.</summary>
        public static void MapDaprQueue<T>(this IEndpointRouteBuilder app, DaprQueue<T> queue,
            IReadOnlyList<DaprPublisherSource> publishers) where T : class
        {
            ArgumentNullException.ThrowIfNull(queue);
            ArgumentNullException.ThrowIfNull(publishers);
            int count = publishers.Count;
            if (count is <= 0 or > MaximumPublisherSources)
            {
                throw new ArgumentException("Expected one to sixteen publisher pairs.", nameof(publishers));
            }

            // Copy the complete allowlist at registration. Never match app ID and component independently.
            HashSet<DaprPublisherSource> selected = new();
            for (int index = 0; index < count; index++)
            {
                DaprPublisherSource source = publishers[index];
                ArgumentNullException.ThrowIfNull(source);
                DaprQueue<T>.ValidateSegment(source.AppId);
                DaprQueue<T>.ValidateSegment(source.Component);
                if (!selected.Add(source))
                {
                    throw new ArgumentException("Duplicate publisher pair.", nameof(publishers));
                }
            }

            MapQueue(app, queue, selected);
        }

        private static void MapQueue<T>(IEndpointRouteBuilder app, DaprQueue<T> queue,
            HashSet<DaprPublisherSource> publishers) where T : class
        {
            app.MapGet("/dapr/subscribe", (HttpContext context) => IsLocal(context)
                ? Results.Json(new[] { new { pubsubname = queue.Component, topic = queue.Name, route = Callback } }, DaprJson.Options)
                : Results.StatusCode(StatusCodes.Status403Forbidden));

            Func<HttpContext, Task<IResult>> receive = context =>
                ReceiveAsync(context, queue, publishers);
            app.MapPost(Callback, receive).WithMetadata(new RequestSizeLimitAttribute(256 * 1024));
        }

        private static bool IsLocal(HttpContext context) =>
            context.Connection.RemoteIpAddress is IPAddress ip && IPAddress.IsLoopback(ip);

        private static async Task<IResult> ReceiveAsync<T>(HttpContext context, DaprQueue<T> queue,
            HashSet<DaprPublisherSource> publishers) where T : class
        {
            if (!IsLocal(context))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!context.Request.HasJsonContentType())
            {
                return Retry();
            }

            CancellationToken token = context.RequestAborted;
            try
            {
                CloudEvent? envelope = await JsonSerializer.DeserializeAsync<CloudEvent>(
                    context.Request.Body, DaprJson.Options, token);

                // Dapr reports the producer's component, which can differ from the local binding.
                if (envelope is not { SpecVersion: "1.0", Type: "com.dapr.event.sent", Data.ValueKind: JsonValueKind.Object }
                    || string.IsNullOrWhiteSpace(envelope.Id)
                    || !publishers.Contains(new(envelope.Source, envelope.PubsubName)) || envelope.Topic != queue.Name
                    || envelope.DataBase64.ValueKind != JsonValueKind.Undefined
                    || !IsJsonData(envelope.DataContentType))
                {
                    return Retry();
                }

                T? message = envelope.Data.Deserialize<T>(DaprJson.Options);
                if (message is null)
                {
                    return Retry();
                }

                token.ThrowIfCancellationRequested();
                IMessageHandler<T>? handler = context.RequestServices.GetService<IMessageHandler<T>>();
                if (handler != null)
                {
                    await handler.HandleAsync(message, token);
                }
                else
                {
                    // Compatibility path for previously registered Dapr handlers.
                    IDaprQueueHandler<T> legacy = context.RequestServices.GetRequiredService<IDaprQueueHandler<T>>();
                    await legacy.HandleAsync(message, token);
                }
                token.ThrowIfCancellationRequested();
                return Results.Json(new { status = "SUCCESS" }, DaprJson.Options);
            }
            catch (Exception)
            {
                // Never echo or log untrusted input, handler exception details or provider responses.
                return Retry();
            }
        }

        private static bool IsJsonData(string? contentType)
        {
            if (contentType is null)
            {
                return true;
            }

            bool parsed = System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var media);
            return parsed && string.Equals(media?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase);
        }

        private static IResult Retry() => Results.Json(new { status = "RETRY" }, DaprJson.Options);

        private sealed record CloudEvent(
            [property: JsonPropertyName("specversion")] string SpecVersion,
            string Id, string Source, string Type,
            [property: JsonPropertyName("pubsubname")] string PubsubName,
            string Topic, JsonElement Data)
        {
            [JsonPropertyName("datacontenttype")]
            public string? DataContentType { get; init; }

            [JsonPropertyName("data_base64")]
            public JsonElement DataBase64 { get; init; }
        }
    }
}
