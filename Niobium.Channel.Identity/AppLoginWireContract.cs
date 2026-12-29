using System.Buffers;
using System.Net;
using System.Text.Json;
using Niobium.Identity;

namespace Niobium.Channel.Identity;

/// <summary>Held app-scoped wire shapes. These are structural, not authentication decisions.</summary>
internal enum AppLoginWireShape
{
    Unknown = 0,
    EmailDelivery,
    EmailVerification,
    UsernamePassword,
    UsernameWithAuthenticator,
    BearerValidation,
}

internal sealed class AppLoginWireRequest
{
    internal AppLoginWireShape Shape { get; }
    internal ReadOnlyMemory<byte> Json { get; }

    internal AppLoginWireRequest(AppLoginWireShape shape, byte[] json)
    {
        Shape = shape;
        Json = json;
    }
}

/// <summary>Pure typed serialization of the owner-approved proposed request shapes.</summary>
/// <remarks>No route, transport, credentials, assertion handling, or registered caller is changed by this helper.</remarks>
internal static class AppLoginWireContract
{
    internal static AppLoginWireRequest Encode(AppLoginRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        AppLoginWireShape shape = request.Shape switch
        {
            AppLoginRequestShape.EmailDelivery => AppLoginWireShape.EmailDelivery,
            AppLoginRequestShape.EmailVerification => AppLoginWireShape.EmailVerification,
            AppLoginRequestShape.UsernamePassword => AppLoginWireShape.UsernamePassword,
            AppLoginRequestShape.UsernameWithAuthenticator => AppLoginWireShape.UsernameWithAuthenticator,
            _ => throw new ArgumentException("Unknown interactive request shape.", nameof(request)),
        };
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("logins");
            writer.WriteStartArray();
            foreach (AppLoginEntry entry in request.Logins)
            {
                writer.WriteStartObject();
                writer.WriteString("loginKind", entry.LoginKind switch
                {
                    AuthenticationKind.Email => "email",
                    AuthenticationKind.Username => "username",
                    AuthenticationKind.Authenticator => "authenticator",
                    _ => throw new InvalidOperationException("Unknown wire kind."),
                });
                if (entry.Identity is not null)
                {
                    writer.WriteString("identity", entry.Identity);
                }
                if (entry.Credential is not null)
                {
                    writer.WriteString("credential", entry.Credential);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return new AppLoginWireRequest(shape, buffer.WrittenSpan.ToArray());
    }
}

/// <summary>Only structural header evidence supplied by a future transport; never an assertion or a validated identity.</summary>
internal enum AppLoginAssertionHeaderEvidence
{
    None,
    SingleCandidate,
    InvalidOrMultiple,
}

/// <summary>Classify a supplied response shape without authenticating, exchanging or storing any assertion.</summary>
internal static class AppLoginWireResponse
{
    // Same small response bound as the existing verified-email receipt.
    internal const int PromptLimitBytes = 1024;

    internal static AppLoginOutcome Classify(AppLoginWireShape request, HttpStatusCode status,
        AppLoginAssertionHeaderEvidence header, ReadOnlyMemory<byte> body)
    {
        if (request == AppLoginWireShape.Unknown || !Enum.IsDefined(request) || !Enum.IsDefined(header) ||
            (status != HttpStatusCode.OK && header != AppLoginAssertionHeaderEvidence.None))
        {
            return AppLoginOutcome.InvalidProtocolResponse;
        }
        return status switch
        {
            HttpStatusCode.Accepted => request == AppLoginWireShape.EmailDelivery && ExactPrompt(body, "email")
                ? AppLoginOutcome.DeliveryAccepted : AppLoginOutcome.InvalidProtocolResponse,
            HttpStatusCode.Forbidden => request == AppLoginWireShape.UsernamePassword && ExactPrompt(body, "authenticator")
                ? AppLoginOutcome.AuthenticatorPrompt : AppLoginOutcome.Denied,
            // Only structural header evidence is classified here; the 200 body is not interpreted or validated.
            HttpStatusCode.OK => (request is AppLoginWireShape.EmailVerification or AppLoginWireShape.UsernamePassword
                or AppLoginWireShape.UsernameWithAuthenticator) && header == AppLoginAssertionHeaderEvidence.SingleCandidate
                ? AppLoginOutcome.InteractiveAssertionCandidate : AppLoginOutcome.InvalidProtocolResponse,
            HttpStatusCode.NoContent => request == AppLoginWireShape.BearerValidation && body.IsEmpty
                ? AppLoginOutcome.ExistingBearerValidationCandidate : AppLoginOutcome.InvalidProtocolResponse,
            HttpStatusCode.BadRequest => AppLoginOutcome.MalformedRequest,
            HttpStatusCode.Unauthorized => AppLoginOutcome.RejectedCredentials,
            HttpStatusCode.TooManyRequests => AppLoginOutcome.Throttled,
            HttpStatusCode.ServiceUnavailable => AppLoginOutcome.DependencyUnavailable,
            _ => AppLoginOutcome.InvalidProtocolResponse,
        };
    }

    private static bool ExactPrompt(ReadOnlyMemory<byte> body, string method)
    {
        if (body.IsEmpty || body.Length > PromptLimitBytes)
        {
            return false;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 3 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            JsonElement.ObjectEnumerator properties = document.RootElement.EnumerateObject();
            if (!properties.MoveNext())
            {
                return false;
            }
            JsonProperty property = properties.Current;
            return property.NameEquals("method") && property.Value.ValueKind == JsonValueKind.String &&
                string.Equals(property.Value.GetString(), method, StringComparison.Ordinal) && !properties.MoveNext();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return false;
        }
    }
}
