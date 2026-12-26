using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;

namespace Niobium.Platform
{
    public sealed class ErrorHandlingMiddleware(ILogger<ErrorHandlingMiddleware> logger) : IMiddleware
    {
        private const string responseContentType = "application/json";
        private static readonly JsonSerializerOptions serializationOptions = new(JsonSerializerDefaults.Web);

        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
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

                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.ContentLength = null;
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.Pragma = "no-cache";
                context.Response.Headers.Remove("Retry-After");
                context.Response.Headers.Remove("WWW-Authenticate");
                try
                {
                    await context.Response.WriteAsJsonAsync(new GenericErrorPayload
                    {
                        Code = StatusCodes.Status503ServiceUnavailable,
                        Message = "The service is temporarily unavailable.",
                    }, serializationOptions, responseContentType, context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    // Cancellation can arrive while writing the fixed error response.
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
    }
}
