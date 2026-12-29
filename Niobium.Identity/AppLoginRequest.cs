using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Niobium.Identity;

/// <summary>Derived structural request shape, never a proof or an authorization.</summary>
public enum AppLoginRequestShape
{
    Unknown = 0,
    EmailDelivery,
    EmailVerification,
    UsernamePassword,
    UsernameWithAuthenticator,
}

/// <summary>An immutable complete interactive app-login request. The selected app is not part of the request.</summary>
/// <remarks>Use the canonical channel serializer, not direct serialization of this CLR contract. Never log its entries.</remarks>
public sealed class AppLoginRequest
{
    public IReadOnlyList<AppLoginEntry> Logins { get; }

    /// <summary>The validated structural shape; it is never supplied by or serialized for the caller.</summary>
    [JsonIgnore]
    public AppLoginRequestShape Shape { get; }

    private AppLoginRequest(AppLoginEntry[] snapshot, AppLoginRequestShape shape)
    {
        Logins = Array.AsReadOnly(snapshot);
        Shape = shape;
    }

    public static AppLoginRequest Create(params AppLoginEntry[] logins)
    {
        ArgumentNullException.ThrowIfNull(logins);
        AppLoginEntry[] snapshot = (AppLoginEntry[])logins.Clone();
        return new AppLoginRequest(snapshot, ShapeOf(snapshot));
    }

    /// <summary>Build the same immutable request from a caller's already parsed, bounded JSON body.</summary>
    /// <remarks>Only the complete structural contract is checked. The caller owns HTTP and JSON byte/depth limits,
    /// route and mode admission, and all proof, identity, policy, authorization and effect decisions. No raw
    /// input is returned on refusal, and the result does not retain a reference to the JsonDocument.</remarks>
    public static bool TryParse(JsonElement body, [NotNullWhen(true)] out AppLoginRequest? request)
    {
        request = null;
        try
        {
            if (body.ValueKind != JsonValueKind.Object)
                return false;

            JsonElement logins = default;
            foreach (JsonProperty property in body.EnumerateObject())
            {
                if (!property.NameEquals("logins") || logins.ValueKind != JsonValueKind.Undefined ||
                    property.Value.ValueKind != JsonValueKind.Array)
                    return false;
                logins = property.Value;
            }
            if (logins.ValueKind != JsonValueKind.Array || logins.GetArrayLength() is < 1 or > 2)
                return false;

            AppLoginEntry[] entries = new AppLoginEntry[logins.GetArrayLength()];
            int index = 0;
            foreach (JsonElement item in logins.EnumerateArray())
            {
                if (!TryParseEntry(item, out AppLoginEntry? entry))
                    return false;
                entries[index++] = entry;
            }

            // Use the public typed factory's single complete-set rule, including either pair order.
            request = Create(entries);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            // The typed factories reject invalid strings and unsupported pairs; delayed JSON string
            // decoding can throw after syntactic parsing. Neither input nor exception is returned.
            request = null;
            return false;
        }
    }

    private static bool TryParseEntry(JsonElement item, [NotNullWhen(true)] out AppLoginEntry? entry)
    {
        entry = null;
        if (item.ValueKind != JsonValueKind.Object)
            return false;
        JsonElement kind = default;
        JsonElement identity = default;
        JsonElement credential = default;
        foreach (JsonProperty property in item.EnumerateObject())
        {
            if (property.NameEquals("loginKind") && kind.ValueKind == JsonValueKind.Undefined &&
                property.Value.ValueKind == JsonValueKind.String)
                kind = property.Value;
            else if (property.NameEquals("identity") && identity.ValueKind == JsonValueKind.Undefined &&
                property.Value.ValueKind == JsonValueKind.String)
                identity = property.Value;
            else if (property.NameEquals("credential") && credential.ValueKind == JsonValueKind.Undefined &&
                property.Value.ValueKind == JsonValueKind.String)
                credential = property.Value;
            else
                return false;
        }
        if (kind.ValueKind != JsonValueKind.String)
            return false;
        bool hasIdentity = identity.ValueKind == JsonValueKind.String;
        bool hasCredential = credential.ValueKind == JsonValueKind.String;

        if (kind.ValueEquals("email") && hasIdentity)
            entry = hasCredential
                ? AppLoginEntry.EmailVerification(identity.GetString()!, credential.GetString()!)
                : AppLoginEntry.EmailDelivery(identity.GetString()!);
        else if (kind.ValueEquals("username") && hasIdentity && hasCredential)
            entry = AppLoginEntry.Username(identity.GetString()!, credential.GetString()!);
        else if (kind.ValueEquals("authenticator") && !hasIdentity && hasCredential)
            entry = AppLoginEntry.Authenticator(credential.GetString()!);
        return entry is not null;
    }

    private static AppLoginRequestShape ShapeOf(AppLoginEntry[] logins)
    {
        if (logins.Length == 1 && logins[0] is AppLoginEntry primary)
        {
            if (primary.LoginKind == AuthenticationKind.Email)
            {
                return primary.Credential is null ? AppLoginRequestShape.EmailDelivery : AppLoginRequestShape.EmailVerification;
            }
            if (primary.LoginKind == AuthenticationKind.Username)
            {
                return AppLoginRequestShape.UsernamePassword;
            }
        }
        if (logins.Length == 2 && logins[0] is AppLoginEntry first && logins[1] is AppLoginEntry second &&
            ((first.LoginKind == AuthenticationKind.Username && second.LoginKind == AuthenticationKind.Authenticator) ||
             (first.LoginKind == AuthenticationKind.Authenticator && second.LoginKind == AuthenticationKind.Username)))
        {
            return AppLoginRequestShape.UsernameWithAuthenticator;
        }
        throw new ArgumentException("Unsupported complete login request shape.", nameof(logins));
    }

    public override string ToString() => nameof(AppLoginRequest);
}
