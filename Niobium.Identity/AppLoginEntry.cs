namespace Niobium.Identity;

/// <summary>One structurally valid entry in an app-scoped interactive request.</summary>
/// <remarks>Only the explicit delivery factory omits a credential. Never log these input values.</remarks>
public sealed class AppLoginEntry
{
    public AuthenticationKind LoginKind { get; }
    public string? Identity { get; }
    public string? Credential { get; }

    private AppLoginEntry(AuthenticationKind kind, string? identity, string? credential)
    {
        LoginKind = kind;
        Identity = identity;
        Credential = credential;
    }

    public static AppLoginEntry EmailDelivery(string identity) =>
        new(AuthenticationKind.Email, RequireText(identity, nameof(identity)), null);

    public static AppLoginEntry EmailVerification(string identity, string credential) =>
        new(AuthenticationKind.Email, RequireText(identity, nameof(identity)), RequireCode(credential));

    public static AppLoginEntry Username(string identity, string credential) =>
        new(AuthenticationKind.Username, RequireText(identity, nameof(identity)), RequireText(credential, nameof(credential)));

    public static AppLoginEntry Authenticator(string credential) =>
        new(AuthenticationKind.Authenticator, null, RequireCode(credential));

    private static string RequireCode(string credential)
    {
        if (credential is null || credential.Length != 6 || credential.Any(c => c is < '0' or > '9'))
        {
            throw new ArgumentException("A six-digit ASCII string is required.", nameof(credential));
        }
        return credential;
    }

    private static string RequireText(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || !WellFormedUtf16(value))
        {
            throw new ArgumentException("A nonblank valid string is required.", parameterName);
        }
        return value;
    }

    // A JSON encoder must not silently replace a malformed surrogate in an identity or credential.
    private static bool WellFormedUtf16(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char current = value[i];
            if (char.IsHighSurrogate(current))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i]))
                {
                    return false;
                }
            }
            else if (char.IsLowSurrogate(current))
            {
                return false;
            }
        }
        return true;
    }

    public override string ToString() => nameof(AppLoginEntry);
}
