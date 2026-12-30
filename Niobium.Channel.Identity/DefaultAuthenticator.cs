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
        private readonly SemaphoreSlim sessionWrites = new(1, 1);
        private bool disposed;
        private bool isInitialized;
        private bool rememberSession;
        private static string? savedIDToken;
        private static string? savedAccessToken;
        private readonly Dictionary<string, StorageSignature> signatures = [];

        // A login or logout supersedes earlier work immediately. Serialize the browser
        // writes, then publish the pair only after all writes for that session complete.
        private long sessionVersion;
        private long publishedVersion;
        private long Version => Interlocked.Read(ref sessionVersion);
        private bool IsPublished => Interlocked.Read(ref publishedVersion) == Version;
        private JsonWebToken? identityToken;
        private JsonWebToken? accessToken;

        public JsonWebToken? IDToken => IsPublished ? identityToken : null;
        public JsonWebToken? AccessToken => IsPublished ? accessToken : null;

        private async Task<bool> WriteSessionAsync(long version, Func<Task> write)
        {
            await sessionWrites.WaitAsync();
            try
            {
                if (version != Version)
                    return false;
                await write();
                return version == Version;
            }
            finally
            {
                sessionWrites.Release();
            }
        }

        public async Task<bool> GetAuthenticateStatus(CancellationToken cancellationToken = default)
        {
            await InitializeAsync();
            var version = Version;
            if (!IsPublished)
                return false;

            bool authenticated = await CheckSessionAsync(version, cancellationToken);
            return authenticated && version == Version;
        }

        private bool IsCurrent(JsonWebToken? token, DateTime now) =>
            token != null && now - token.ValidFrom > -options.Value.MaxClockSkewTolerence
                && token.ValidTo - now > -options.Value.MaxClockSkewTolerence;

        private async Task<bool> CheckSessionAsync(long version, CancellationToken cancellationToken)
        {
            if (version != Version)
                return false;

            var bearer = accessToken;
            DateTime now = DateTime.UtcNow;
            if (IsCurrent(bearer, now))
                return true;

            if (bearer != null)
            {
                bool current = await WriteSessionAsync(version, () => ReferenceEquals(bearer, accessToken)
                    ? InitializeAccessTokenAsync(null, false) : Task.CompletedTask);
                if (!current)
                    return false;
                if (IsCurrent(accessToken, DateTime.UtcNow))
                    return true;
            }

            var identity = identityToken;
            if (identity != null && IsCurrent(identity, now))
            {
                await RefreshAccessTokenAsync(identity.EncodedToken, rememberSession, cancellationToken);
                if (version != Version)
                    return false;
                if (IsCurrent(accessToken, DateTime.UtcNow))
                    return true;
            }

            if (bearer != null && version == Version)
                await OnAuthenticationUpdated(false, cancellationToken);
            return false;
        }

        public async Task<IEnumerable<Claim>?> GetClaimsAsync(CancellationToken cancellationToken = default)
        {
            var version = Version;
            bool authenticated = await GetAuthenticateStatus(cancellationToken);
            return authenticated && version == Version ? AccessToken?.Claims : null;
        }

        public virtual async Task<LoginResult> LoginAsync(string scheme, string identity, string? credential, bool remember, CancellationToken cancellationToken = default)
        {
            var version = Version;
            await InitializeAsync();
            try
            {
                AccessTokenResponse result = await identityService.RequestIDTokenAsync(scheme, identity, credential, cancellationToken);
                if (result.StatusCode == HttpStatusCode.Unauthorized ||
                    (result.StatusCode == HttpStatusCode.Forbidden && result.Challenge.HasValue))
                {
                    return new LoginResult
                    {
                        Error = result.Error,
                        StatusCode = result.StatusCode,
                        Challenge = result.StatusCode == HttpStatusCode.Forbidden ? result.Challenge : null,
                        ChallengeSubject = result.StatusCode == HttpStatusCode.Forbidden ? result.ChallengeSubject : null
                    };
                }

                if (result.Token == null)
                {
                    await EndSessionAsync(version, cancellationToken);
                    return new LoginResult { Error = result.Error, StatusCode = result.StatusCode };
                }

                if (Interlocked.CompareExchange(ref sessionVersion, version + 1, version) != version)
                    return new LoginResult();
                version++;
                if (!remember)
                    await ClearSessionAsync(version, cancellationToken);

                bool current = await WriteSessionAsync(version, () =>
                {
                    rememberSession = remember;
                    return InitializeIDTokenAsync(result.Token, remember);
                });
                if (!current)
                    return new LoginResult();

                AccessTokenResponse exchange = await RefreshAccessTokenAsync(result.Token, remember, cancellationToken);
                if (exchange.Token == null)
                    return new LoginResult { Error = exchange.Error, StatusCode = exchange.StatusCode };
                return await PublishSessionAsync(version, cancellationToken);
            }
            catch
            {
                await EndSessionAsync(version, CancellationToken.None);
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
            var version = Interlocked.Increment(ref sessionVersion);
            await InitializeAsync();
            try
            {
                AccessTokenResponse result = await identityService.RefreshAccessTokenAsync(identityAssertion, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                await ClearSessionAsync(version, CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
                if (result.Token == null)
                    return new LoginResult { Error = result.Error, StatusCode = result.StatusCode };

                bool current = await WriteSessionAsync(version, async () =>
                {
                    rememberSession = remember;
                    await InitializeIDTokenAsync(identityAssertion, remember);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (version == Version)
                        await InitializeAccessTokenAsync(result.Token, remember);
                });
                if (!current)
                    return new LoginResult();
                return await PublishSessionAsync(version, cancellationToken);
            }
            catch
            {
                await EndSessionAsync(version, CancellationToken.None);
                throw;
            }
        }

        private async Task<LoginResult> PublishSessionAsync(long version, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool success = await CheckSessionAsync(version, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!success || version != Version)
            {
                await EndSessionAsync(version, CancellationToken.None);
                return new LoginResult();
            }

            // Notification handlers can query the session and may close the successful form.
            Interlocked.Exchange(ref publishedVersion, version);
            await OnAuthenticationUpdated(true, CancellationToken.None);
            return version == Version
                ? new LoginResult { IsSuccess = true, StatusCode = HttpStatusCode.OK }
                : new LoginResult();
        }

        public async Task LogoutAsync(CancellationToken cancellationToken = default)
        {
            var version = Interlocked.Increment(ref sessionVersion);
            await InitializeAsync();
            await ClearSessionAsync(version, cancellationToken);
        }

        // A late error or cancellation belongs only to the session that initiated it.
        private Task EndSessionAsync(long version, CancellationToken cancellationToken) =>
            Interlocked.CompareExchange(ref sessionVersion, version + 1, version) == version
                ? ClearSessionAsync(version + 1, cancellationToken)
                : Task.CompletedTask;

        private async Task ClearSessionAsync(long version, CancellationToken cancellationToken)
        {
            bool current = await WriteSessionAsync(version, () =>
            {
                rememberSession = false;
                accessToken = null;
                signatures.Clear();
                return InitializeIDTokenAsync(null, false);
            });
            if (current)
                await OnAuthenticationUpdated(false, cancellationToken);
        }

        public virtual async Task<string> RetrieveResourceTokenAsync(ResourceType type, string resource, string? partition, string? id, CancellationToken cancellationToken = default)
        {
            var version = Version;
            bool authenticated = await GetAuthenticateStatus(cancellationToken);
            var bearer = AccessToken;
            if (!authenticated || bearer == null || version != Version)
                throw new ApplicationException(InternalError.AuthenticationRequired);

            string key = BuildResourceTokenCacheKey(type, resource, partition, id);
            string? cached = null;
            bool current = await WriteSessionAsync(version, async () =>
            {
                if (!signatures.TryGetValue(key, out StorageSignature? value))
                    return;
                if (value.Expires >= DateTimeOffset.UtcNow)
                    cached = value.Signature;
                else
                {
                    signatures.Remove(key);
                    if (rememberSession)
                        await SaveResourceTokensAsync(signatures);
                }
            });
            if (!current)
                throw new ApplicationException(InternalError.AuthenticationRequired);
            if (cached != null)
                return cached;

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

            ResourceTokenResponse result = await identityService.RequestResourceTokenAsync(bearer.EncodedToken, type, resource, partition, id, cancellationToken);
            if (result.StatusCode == HttpStatusCode.Unauthorized || result.Token == null)
            {
                await EndSessionAsync(version, cancellationToken);
                throw new ApplicationException((int)result.StatusCode, "Resource access authorization failed");
            }

            current = await WriteSessionAsync(version, async () =>
            {
                signatures[key] = result.Token;
                if (rememberSession)
                    await SaveResourceTokensAsync(signatures);
            });
            if (!current)
                throw new ApplicationException(InternalError.AuthenticationRequired);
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
            var version = Version;
            AccessTokenResponse result = await identityService.RefreshAccessTokenAsync(idToken, cancellationToken);
            if (version != Version)
                return result;

            if (result.Token != null)
            {
                await WriteSessionAsync(version, () => InitializeAccessTokenAsync(result.Token, remember));
            }
            else if (result.StatusCode == HttpStatusCode.Unauthorized)
            {
                await EndSessionAsync(version, cancellationToken);
            }
            else
            {
                throw new ApplicationException((int)result.StatusCode, "Failed to refresh access token.");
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
                sessionWrites.Dispose();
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
