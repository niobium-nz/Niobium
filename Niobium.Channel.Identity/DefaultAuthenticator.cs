using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Niobium.Identity;
using System.Net;
using System.Security.Claims;
using System.Text;

namespace Niobium.Channel.Identity
{
    public class DefaultAuthenticator(
        IOptions<IdentityServiceOptions> options,
        IdentityService identityService,
        Lazy<IEnumerable<IDomainEventHandler<IAuthenticator>>> eventHandlers)
        : IVerifiedIdentityAuthenticator, IAsyncDisposable
    {
        private static readonly Dictionary<string, StorageSignature> emptyResourceToken = [];
        private readonly SemaphoreSlim initializationLock = new(1, 1);
        private readonly SemaphoreSlim verifiedLoginLock = new(1, 1);
        private bool disposed;
        private bool isInitialized;
        private bool rememberSession;
        private static string? savedIDToken;
        private static string? savedAccessToken;
        private readonly Dictionary<string, StorageSignature> signatures = [];

        // The authentication state provider can run while browser storage is awaiting JS.
        // Only the completing login may inspect the candidate until it is committed.
        private volatile bool adoptingSession;
        private JsonWebToken? identityToken;
        private JsonWebToken? accessToken;
        public JsonWebToken? IDToken => adoptingSession ? null : identityToken;
        public JsonWebToken? AccessToken => adoptingSession ? null : accessToken;

        public async Task<bool> GetAuthenticateStatus(CancellationToken cancellationToken = default)
        {
            await InitializeAsync();
            if (adoptingSession)
                return false;

            bool authenticated = await CheckSessionAsync(cancellationToken);
            return authenticated && !adoptingSession;
        }

        private bool IsCurrent(JsonWebToken? token, DateTime now) =>
            token != null && now - token.ValidFrom > -options.Value.MaxClockSkewTolerence
                && token.ValidTo - now > -options.Value.MaxClockSkewTolerence;

        private async Task<bool> CheckSessionAsync(CancellationToken cancellationToken)
        {
            var identity = identityToken;
            var bearer = accessToken;
            DateTime now = DateTime.UtcNow;
            if (IsCurrent(bearer, now))
                return true;

            bool tokenRevoked = bearer != null;
            if (tokenRevoked)
            {
                await InitializeAccessTokenAsync(null, false);
                if (!ReferenceEquals(identity, identityToken))
                    return false;
            }

            if (identity != null && IsCurrent(identity, now))
            {
                await RefreshAccessTokenAsync(identity.EncodedToken, rememberSession, cancellationToken);
                if (!ReferenceEquals(identity, identityToken))
                    return false;
                if (IsCurrent(accessToken, DateTime.UtcNow))
                    return true;
            }

            if (tokenRevoked)
            {
                await OnAuthenticationUpdated(false, cancellationToken);
            }
            return false;
        }

        public async Task<IEnumerable<Claim>?> GetClaimsAsync(CancellationToken cancellationToken = default)
        {
            await InitializeAsync();
            bool authenticated = await GetAuthenticateStatus(cancellationToken);
            return authenticated ? AccessToken?.Claims : null;
        }

        public virtual async Task<LoginResult> LoginAsync(string scheme, string identity, string? credential, bool remember, CancellationToken cancellationToken = default)
        {
            await InitializeAsync();

            try
            {
                AccessTokenResponse result = await identityService.RequestIDTokenAsync(scheme, identity, credential, cancellationToken);
                if (result.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return new LoginResult { IsSuccess = false, Error = result.Error, StatusCode = result.StatusCode };
                }

                if (result.StatusCode == HttpStatusCode.Forbidden && result.Challenge.HasValue)
                {
                    return new LoginResult
                    {
                        IsSuccess = false,
                        Error = result.Error,
                        StatusCode = result.StatusCode,
                        Challenge = result.Challenge.Value,
                        ChallengeSubject = result.ChallengeSubject
                    };
                }

                if (result.Token == null)
                {
                    await InitializeIDTokenAsync(null, false);
                    await OnAuthenticationUpdated(false, cancellationToken);
                    return new LoginResult { IsSuccess = false, Error = result.Error, StatusCode = result.StatusCode };
                }
                else
                {
                    // A fresh nonremembered login must discard previous persisted grants,
                    // even if Identity returns the exact same assertion as before.
                    if (!remember)
                        await LogoutAsync(cancellationToken);
                    rememberSession = remember;
                    await InitializeIDTokenAsync(result.Token, remember);
                    AccessTokenResponse exchange = await RefreshAccessTokenAsync(result.Token, remember, cancellationToken);
                    bool success = await GetAuthenticateStatus(cancellationToken);
                    await OnAuthenticationUpdated(success, cancellationToken);
                    return new LoginResult
                    {
                        IsSuccess = success, Error = exchange.Token == null ? exchange.Error : null,
                        StatusCode = success ? HttpStatusCode.OK : exchange.Token == null ? exchange.StatusCode : null
                    };
                }
            }
            catch (Exception)
            {
                await LogoutAsync(cancellationToken);
                throw;
            }
        }

        /// <summary>
        /// Exchanges an assertion before saving any login state. A registration-required
        /// response leaves the caller free to register and exchange its same assertion.
        /// It never saves a pending registration assertion or another user's prior grant.
        /// </summary>
        public async Task<LoginResult> CompleteLoginAsync(string identityAssertion, bool remember, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(identityAssertion);
            cancellationToken.ThrowIfCancellationRequested();
            await InitializeAsync();

            // Finish any canceled storage writes and their cleanup before a replacement login
            // can adopt a new session on the same authenticator.
            await verifiedLoginLock.WaitAsync(cancellationToken);
            try
            {
                AccessTokenResponse result = await identityService.RefreshAccessTokenAsync(identityAssertion, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                // Always clear prior resource-token state before adopting a different login.
                adoptingSession = true;
                await LogoutAsync(CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
                if (result.Token == null)
                    return new LoginResult { IsSuccess = false, Error = result.Error, StatusCode = result.StatusCode };

                rememberSession = remember;
                await InitializeIDTokenAsync(identityAssertion, remember);
                cancellationToken.ThrowIfCancellationRequested();
                await InitializeAccessTokenAsync(result.Token, remember);
                cancellationToken.ThrowIfCancellationRequested();
                bool success = await CheckSessionAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!success)
                {
                    await LogoutAsync(CancellationToken.None);
                    return new LoginResult();
                }

                // Publishing success may itself dispose the form. The session is committed here.
                adoptingSession = false;
                await OnAuthenticationUpdated(true, CancellationToken.None);
                return new LoginResult { IsSuccess = true, StatusCode = HttpStatusCode.OK };
            }
            catch (Exception)
            {
                await LogoutAsync(CancellationToken.None);
                throw;
            }
            finally
            {
                adoptingSession = false;
                verifiedLoginLock.Release();
            }
        }

        public async Task LogoutAsync(CancellationToken cancellationToken = default)
        {
            await InitializeAsync();
            // Invalidate in-memory grants before the first asynchronous storage operation.
            rememberSession = false;
            accessToken = null;
            signatures.Clear();
            await InitializeIDTokenAsync(null, false);
            await OnAuthenticationUpdated(false, cancellationToken);
        }

        public virtual async Task<string> RetrieveResourceTokenAsync(ResourceType type, string resource, string? partition, string? id, CancellationToken cancellationToken = default)
        {
            await InitializeAsync();
            bool authenticated = await GetAuthenticateStatus(cancellationToken);
            if (!authenticated)
            {
                throw new ApplicationException(InternalError.AuthenticationRequired);
            }

            string key = BuildResourceTokenCacheKey(type, resource, partition, id);
            if (signatures.TryGetValue(key, out StorageSignature? value))
            {
                if (value.Expires < DateTimeOffset.UtcNow)
                {
                    signatures.Remove(key);
                    if (rememberSession)
                        await SaveResourceTokensAsync(signatures);
                }
                else
                {
                    return value.Signature;
                }
            }

            StringBuilder uri = new($"{options.Value.ResourceTokenHost}{options.Value.ResourceTokenEndpoint}?type={(int)type}&resource={resource.Trim()}");
            if (!string.IsNullOrWhiteSpace(partition))
            {
                uri.Append("&partition=");
                uri.Append(partition);
            }

            if (!string.IsNullOrWhiteSpace(id))
            {
                uri.Append("&id=");
                uri.Append(id);
            }

            ResourceTokenResponse result = await identityService.RequestResourceTokenAsync(AccessToken!.EncodedToken, type, resource, partition, id, cancellationToken);
            if (result.StatusCode == HttpStatusCode.Unauthorized || result.Token == null)
            {
                await InitializeIDTokenAsync(null, false);
                await OnAuthenticationUpdated(false, cancellationToken);
                throw new ApplicationException((int)result.StatusCode, "Resource access authorization failed");
            }

            signatures.Add(key, result.Token);
            if (rememberSession)
                await SaveResourceTokensAsync(signatures);
            return result.Token.Signature;
        }

        protected virtual Task<string?> GetSavedIDTokenAsync()
        {
            return string.IsNullOrWhiteSpace(savedIDToken)
                ? Task.FromResult<string?>(null)
                : Task.FromResult<string?>(savedIDToken);
        }

        protected virtual Task SaveIDTokenAsync(string? token)
        {
            savedIDToken = token;
            return Task.CompletedTask;
        }

        protected virtual Task<string?> GetSavedAccessTokenAsync()
        {
            return string.IsNullOrWhiteSpace(savedAccessToken)
                ? Task.FromResult<string?>(null)
                : Task.FromResult<string?>(savedAccessToken);
        }

        protected virtual Task SaveAccessTokenAsync(string? token)
        {
            savedAccessToken = token;
            return Task.CompletedTask;
        }

        protected virtual Task<IDictionary<string, StorageSignature>> GetSavedResourceTokensAsync()
        {
            return Task.FromResult<IDictionary<string, StorageSignature>>(emptyResourceToken);
        }

        protected virtual Task SaveResourceTokensAsync(IDictionary<string, StorageSignature> resourceTokens)
        {
            return Task.CompletedTask;
        }

        protected virtual async Task InitializeAsync()
        {
            if (!isInitialized)
            {
                await initializationLock.WaitAsync();

                try
                {
                    if (!isInitialized)
                    {
                        string? idt = await GetSavedIDTokenAsync();
                        rememberSession = !string.IsNullOrWhiteSpace(idt);
                        if (rememberSession)
                        {
                            await InitializeIDTokenAsync(idt, true);

                            string? act = await GetSavedAccessTokenAsync();
                            if (!string.IsNullOrWhiteSpace(act))
                                await InitializeAccessTokenAsync(act, true);

                            IDictionary<string, StorageSignature> ss = await GetSavedResourceTokensAsync();
                            if (ss.Count > 0)
                                await InitializeResourceTokensAsync(ss, true);
                        }
                        else
                        {
                            // Older clients could accidentally persist a renewed bearer or SAS
                            // even with Remember disabled. Without the saved Identity assertion,
                            // this isn't a remembered session; never restore those orphaned grants.
                            await InitializeAccessTokenAsync(null, false);
                            await InitializeResourceTokensAsync(emptyResourceToken, false);
                        }

                        isInitialized = true;
                    }
                }
                finally
                {
                    initializationLock.Release();
                }
            }
        }

        protected async Task InitializeIDTokenAsync(string? token, bool remember)
        {
            identityToken = string.IsNullOrWhiteSpace(token) ? null : new JsonWebToken(token);
            string? savedToken = await GetSavedIDTokenAsync();
            bool isChanged = savedToken != token;

            if (isChanged)
            {
                await SaveIDTokenAsync(null);
                if (remember)
                {
                    await SaveIDTokenAsync(token);
                }

                await InitializeAccessTokenAsync(null, false);
            }
            else if (token == null)
            {
                // Nonremembered login has no saved token to compare. Explicit clearing
                // must nevertheless discard any current bearer and resource grants.
                await InitializeAccessTokenAsync(null, false);
            }
        }

        protected async Task InitializeAccessTokenAsync(string? token, bool remember)
        {
            accessToken = string.IsNullOrWhiteSpace(token) ? null : new JsonWebToken(token);

            string? savedToken = await GetSavedAccessTokenAsync();
            bool isChanged = savedToken != token;
            if (isChanged)
            {
                if (remember)
                {
                    await SaveAccessTokenAsync(token);
                }
                else
                {
                    await SaveAccessTokenAsync(null);
                }

                await InitializeResourceTokensAsync(emptyResourceToken, false);
            }
            else if (token == null)
            {
                await InitializeResourceTokensAsync(emptyResourceToken, false);
            }
        }

        protected async Task InitializeResourceTokensAsync(IDictionary<string, StorageSignature> tokens, bool remember)
        {
            signatures.Clear();
            foreach (string key in tokens.Keys)
            {
                signatures.Add(key, tokens[key]);
            }

            await SaveResourceTokensAsync(emptyResourceToken);
            if (remember)
            {
                await SaveResourceTokensAsync(signatures);
            }
        }

        protected virtual async Task<AccessTokenResponse> RefreshAccessTokenAsync(string idToken, bool remember, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(idToken, nameof(idToken));
            // Logout and replacement may finish while a renewal is in flight. Neither a
            // late token nor an old rejection may change the replacement session.
            var identity = identityToken;
            AccessTokenResponse result = await identityService.RefreshAccessTokenAsync(idToken, cancellationToken);
            if (!ReferenceEquals(identity, identityToken))
                return result;

            if (result.Token != null)
            {
                await InitializeAccessTokenAsync(result.Token, remember);
            }
            else
            {
                if (result.StatusCode == HttpStatusCode.Unauthorized)
                {
                    await LogoutAsync(cancellationToken);
                }
                else
                {
                    throw new ApplicationException((int)result.StatusCode, "Failed to refresh access token.");
                }
            }
            return result;
        }

        protected virtual async Task OnAuthenticationUpdated(bool isAuthenticated, CancellationToken cancellationToken)
        {
            AuthenticationUpdatedEvent e = new() { IsAuthenticated = isAuthenticated };
            await eventHandlers.Value.InvokeAsync(e, cancellationToken);
        }

        private static string BuildResourceTokenCacheKey(ResourceType type, string resource, string? partitionKey, string? rowKey)
        {
            return $"{(int)type}|{resource}|{partitionKey ?? string.Empty}|{rowKey ?? string.Empty}";
        }

        protected virtual ValueTask DisposeAsync(bool disposing)
        {
            if (disposing)
            {
                initializationLock.Dispose();
                verifiedLoginLock.Dispose();
            }
            return ValueTask.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            if (!disposed)
            {
                await DisposeAsync(true);
                disposed = true;
            }
            GC.SuppressFinalize(this);
        }
    }
}
