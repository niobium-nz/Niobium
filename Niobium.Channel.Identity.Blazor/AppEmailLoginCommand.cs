using Niobium.Identity;

namespace Niobium.Channel.Identity.Blazor;

/// <summary>Adapts the existing email view model to the app-scoped login and separate session exchange.</summary>
internal sealed class AppEmailLoginCommand(
    IAppLoginClient client,
    IVerifiedIdentityAuthenticator authenticator,
    ILoadingStateService loading,
    INavigator navigator,
    CancellationToken lifetime) : ICommand<TOTPLoginCommandParameter, LoginResult>
{
    // A replacement component may render while the old request is still unwinding.
    private readonly string busyName = Guid.NewGuid().ToString("N");
    internal bool IsBusy => loading.IsBusy(BusyGroups.Login, busyName);
    internal bool Remember { get; set; }

    public async Task<LoginResult> ExecuteAsync(TOTPLoginCommandParameter parameter, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        CancellationToken token = linked.Token;
        token.ThrowIfCancellationRequested();
        using var busy = loading.SetBusy(BusyGroups.Login, busyName);
        AppLoginEntry entry = parameter.TOTP is string code
            ? AppLoginEntry.EmailVerification(parameter.Username, code)
            : AppLoginEntry.EmailDelivery(parameter.Username);
        var response = await client.AuthenticateAsync(AppLoginRequest.Create(entry), token);
        token.ThrowIfCancellationRequested();

        if (entry.Credential is null)
            return new LoginResult
            {
                StatusCode = response.StatusCode,
                Challenge = response.Outcome == AppLoginOutcome.DeliveryAccepted ? AuthenticationKind.Email : null
            };

        if (response.Outcome != AppLoginOutcome.InteractiveAssertionVerified ||
            response.AssertionResponse?.Token is not { Length: > 0 } assertion)
            return new LoginResult { StatusCode = response.StatusCode };

        var result = await authenticator.CompleteLoginAsync(assertion, Remember, token);
        token.ThrowIfCancellationRequested();
        if (result.IsSuccess && navigator.TryGetQueryString(Constants.LoginReturnUrlQueryStringName, out var requested))
        {
            // Keep the destination inside this application and preserve in-memory sessions.
            var app = new Uri(navigator.BaseUri);
            if (Uri.TryCreate(app, requested, out var target) && target.UserInfo.Length == 0 &&
                target.Scheme == app.Scheme && target.Host == app.Host && target.Port == app.Port && app.IsBaseOf(target))
                await navigator.NavigateToAsync(target.AbsoluteUri, cancellationToken: token);
        }
        return result;
    }
}
