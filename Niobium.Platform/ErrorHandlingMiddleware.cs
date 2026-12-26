using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using System.IO.Pipelines;
using System.Net;
using System.Text.Json;

namespace Niobium.Platform
{
    public sealed class ErrorHandlingMiddleware(ILogger<ErrorHandlingMiddleware> logger) : IMiddleware
    {
        private const string responseContentType = "application/json";
        private static readonly JsonSerializerOptions serializationOptions = new(JsonSerializerDefaults.Web);
        // Preserve a trusted outer host's established policy, not entity metadata or
        // arbitrary headers prepared in the failed downstream operation.
        private static readonly string[] outerPolicyHeaders =
        [
            "Strict-Transport-Security", "Content-Security-Policy", "Content-Security-Policy-Report-Only",
            "X-Content-Type-Options", "X-Frame-Options", "Referrer-Policy", "Permissions-Policy",
            "Cross-Origin-Opener-Policy", "Cross-Origin-Embedder-Policy", "Cross-Origin-Resource-Policy",
            "Access-Control-Allow-Origin", "Access-Control-Allow-Credentials", "Access-Control-Allow-Methods",
            "Access-Control-Allow-Headers", "Access-Control-Expose-Headers", "Access-Control-Max-Age", "Vary",
        ];

        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            RepositoryErrorResponse response = new(context);
            if (!context.Response.HasStarted)
            {
                // OnStarting is LIFO: sanitize again after downstream callbacks, while
                // previously registered trusted outer host callbacks may apply their policy.
                context.Response.OnStarting(static state =>
                {
                    var error = (RepositoryErrorResponse)state;
                    error.SanitizeAtStart();
                    return Task.CompletedTask;
                }, response);
            }
            try
            {
                await next(context);
            }
            catch (RepositoryFailureException failure)
            {
                // An unhandled storage/dependency failure is not a caller authorization
                // decision or permission to retry a mutation. Keep provider diagnostics out
                // of ordinary HTTP responses and request logs, including uncertain writes.
                logger.LogWarning("Repository operation failed. Kind: {FailureKind}, write outcome: {WriteOutcome}.",
                    failure.Kind, failure.WriteOutcome);

                if (context.RequestAborted.IsCancellationRequested || context.Response.HasStarted)
                {
                    // Preserve the failure and write evidence without forwarding the native
                    // exception to host-level logging. Do not append or replace a sent response.
                    throw new RepositoryFailureException(failure.Kind, failure.WriteOutcome);
                }

                try
                {
                    if (!response.TryPrepare(failure.Kind, failure.WriteOutcome))
                        throw new RepositoryFailureException(failure.Kind, failure.WriteOutcome);
                    // Use the same fixed JSON options directly. The ASP.NET convenience
                    // writer may suppress cancellation on its default-token path.
                    await JsonSerializer.SerializeAsync(context.Response.BodyWriter, new GenericErrorPayload
                    {
                        Code = StatusCodes.Status503ServiceUnavailable,
                        Message = "The service is temporarily unavailable.",
                    }, serializationOptions, context.RequestAborted);
                }
                catch (Exception outputFailure) when (IsResponseFailure(outputFailure))
                {
                    // A sink can fail after preparation, or cancellation can arrive during
                    // serialization/flush. Never try a second response or lose write evidence.
                    response.CancelPreparation();
                    throw new RepositoryFailureException(failure.Kind, failure.WriteOutcome);
                }
            }
            catch (ApplicationException ex)
            {
                context.Response.StatusCode = ex.ErrorCode is >= 100 and <= 999 ? ex.ErrorCode : (int)HttpStatusCode.InternalServerError;

                object payload = ex.ErrorCode == (int)HttpStatusCode.BadRequest && ex.Reference is ValidationState validation
                    ? new ValidationErrorPayload
                    {
                        Code = ex.ErrorCode,
                        Message = ex.Message,
                        Validation = validation,
                    }
                    : (object)new GenericErrorPayload
                    {
                        Code = ex.ErrorCode,
                        Message = ex.Message,
                        Reference = ex.Reference,
                    };
                await context.Response.WriteAsJsonAsync(payload, serializationOptions, responseContentType, context.RequestAborted);
                logger.LogError(ex, $"Error handling request: {ex.Message} {ex.InternalMessage}", payload);
            }
        }

        private static bool IsResponseFailure(Exception ex) =>
            ex is IOException or InvalidOperationException or NotSupportedException or OperationCanceledException;

        private sealed class RepositoryErrorResponse
        {
            private readonly HttpContext context;
            private readonly Stream entryBody;
            private readonly IHttpResponseBodyFeature? entryBodyFeature;
            private readonly KeyValuePair<string, StringValues>[] initialPolicy;

            public RepositoryErrorResponse(HttpContext context)
            {
                this.context = context;
                entryBody = context.Response.Body;
                entryBodyFeature = context.Features.Get<IHttpResponseBodyFeature>();
                initialPolicy = outerPolicyHeaders
                    .Where(context.Response.Headers.ContainsKey)
                    .Select(name => new KeyValuePair<string, StringValues>(name, new StringValues(context.Response.Headers[name].ToArray())))
                    .ToArray();
            }

            private bool Prepared { get; set; }
            private RepositoryFailureKind failureKind;
            private RepositoryWriteOutcome writeOutcome;

            public bool TryPrepare(RepositoryFailureKind kind, RepositoryWriteOutcome outcome)
            {
                failureKind = kind;
                writeOutcome = outcome;
                HttpResponse response = context.Response;
                Stream currentBody = response.Body;
                // Standard non-seekable server responses have no committed body while
                // HasStarted is false. A buffer installed by downstream code must instead
                // allow a reset: appending to an opaque, non-seekable replacement is unsafe.
                try
                {
                    if (!ReferenceEquals(currentBody, entryBody) && !currentBody.CanSeek)
                        return false;
                    // A BodyWriter can have unsent data despite HasStarted being false.
                    // Clearing a Stream alone cannot remove pending PipeWriter bytes.
                    if (!IsEmpty(response.BodyWriter))
                        return false;
                    if (entryBodyFeature is not null && !ReferenceEquals(entryBodyFeature, context.Features.Get<IHttpResponseBodyFeature>())
                        && !IsEmpty(entryBodyFeature.Writer))
                        return false;
                    if (!ReferenceEquals(currentBody, entryBody) && entryBody.CanSeek)
                    {
                        entryBody.SetLength(0);
                        entryBody.Position = 0;
                    }
                    response.Clear();
                    if (currentBody.CanSeek)
                        currentBody.Position = 0;
                    SetFixedHeaders();
                    Prepared = true;
                    return true;
                }
                catch (Exception ex) when (IsResponseFailure(ex))
                {
                    // A response that cannot actually be cleared must not receive appended JSON.
                    Prepared = false;
                    return false;
                }
            }

            private static bool IsEmpty(PipeWriter writer) => writer.CanGetUnflushedBytes && writer.UnflushedBytes == 0;

            public void CancelPreparation() => Prepared = false;

            public void SanitizeAtStart()
            {
                if (!Prepared)
                    return;
                try { SetFixedHeaders(); }
                catch (Exception ex) when (IsResponseFailure(ex))
                {
                    // Late callback state could not safely be normalized. Preserve the
                    // typed outcome and prevent host logs from receiving native details.
                    Prepared = false;
                    throw new RepositoryFailureException(failureKind, writeOutcome);
                }
            }

            private void SetFixedHeaders()
            {
                HttpResponse response = context.Response;
                // Trailers are a separate feature, not the ordinary header collection.
                // No trailers are part of this error contract. An unsupported/empty
                // feature is fine, but a populated read-only feature must fail closed.
                if (context.Features.Get<IHttpResponseTrailersFeature>()?.Trailers is { Count: > 0 } trailers)
                    trailers.Clear();
                response.Headers.Clear();
                foreach ((string name, StringValues value) in initialPolicy)
                    response.Headers[name] = value;
                response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                if (context.Features.Get<IHttpResponseFeature>() is { } feature)
                    feature.ReasonPhrase = null;
                response.ContentLength = null;
                response.ContentType = responseContentType;
                response.Headers.CacheControl = "no-store";
                response.Headers.Pragma = "no-cache";
            }
        }
    }
}
