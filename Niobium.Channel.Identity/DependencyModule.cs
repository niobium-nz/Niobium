using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Identity;
using Niobium.Platform;
using System.Net.Http.Headers;

namespace Niobium.Channel.Identity
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddIdentity(this IServiceCollection services, Action<IdentityServiceOptions> options, bool testMode = false)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.AddChannel();

            services.Configure<IdentityServiceOptions>(o => { options?.Invoke(o); o.Validate(); });

            ConfigureCredentialTransport(services.AddHttpClient<IdentityService>(), testMode);
            ConfigureCredentialTransport(services.AddHttpClient<VerifiedEmailChallengeClient>(), testMode);
            ConfigureCredentialTransport(services.AddHttpClient<PasswordIdentityAssertionClient>(), testMode);
            services.AddTransient<IIdentityAssertionClient<PasswordIdentityCredential>>(
                provider => provider.GetRequiredService<PasswordIdentityAssertionClient>());
            services.AddTransient<IIdentityChallengeClient<string, EmailChallengeResponse, VerifiedEmailCredential>>(
                provider => provider.GetRequiredService<VerifiedEmailChallengeClient>());

            IHttpClientBuilder httpClientBuilder2 = services.AddHttpClient(Constants.PlatformAPIHttpClientName, (sp, httpClient) =>
            {
                IdentityServiceOptions identityOptions = sp.GetRequiredService<IOptions<IdentityServiceOptions>>().Value;
                if (identityOptions.PlatformAPIEndpoint != null && !string.IsNullOrWhiteSpace(identityOptions.PlatformAPIEndpoint))
                {
                    httpClient.BaseAddress = new Uri(identityOptions.PlatformAPIEndpoint);
                }

                httpClient.DefaultRequestHeaders.Accept.Clear();
                httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                IAuthenticator authenticator = sp.GetRequiredService<IAuthenticator>();
                if (authenticator.AccessToken != null)
                {
                    if (authenticator.IDToken != null)
                    {
                        AuthenticationHeaderValue idTokenHeader = new(AuthenticationScheme.BearerLoginScheme, authenticator.IDToken.EncodedToken);
                        httpClient.DefaultRequestHeaders.TryAddWithoutValidation(Niobium.Identity.Constants.IDTokenHeaderKey, idTokenHeader.ToString());
                    }

                    if (authenticator.AccessToken != null)
                    {
                        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthenticationScheme.BearerLoginScheme, authenticator.AccessToken.EncodedToken);
                    }
                }
            });
            if (!testMode)
            {
                httpClientBuilder2.AddStandardResilienceHandler(options => options.Retry.DisableForUnsafeHttpMethods());
            }

            services.AddTransient<EmailLoginViewModel>();
            services.AddTransient<ICommand<LoginCommandParameter, LoginResult>, LoginCommand>();
            services.AddTransient<ICommand<TOTPLoginCommandParameter, LoginResult>, TOTPLoginCommand>();
            services.AddSingleton<IAuthenticator, DefaultAuthenticator>();
            services.AddSingleton<IVerifiedIdentityAuthenticator>(sp =>
                (IVerifiedIdentityAuthenticator)sp.GetRequiredService<IAuthenticator>());
            return services;
        }

        private sealed class AppLoginRegistration { }

        /// <summary>Opt in to app login for a trusted registration and its assertion validator.
        /// The factory receives the credential transport and the resolving service provider.</summary>
        public static IServiceCollection AddAppLoginClient(this IServiceCollection services,
            Func<HttpClient, IServiceProvider, AppLoginClient> createClient)
        {
            ArgumentNullException.ThrowIfNull(createClient);
            if (!services.TryBeginModuleRegistration<AppLoginRegistration>())
                return services;

            services.AddHttpClient(nameof(AppLoginClient))
                .ConfigureAppLoginTransport()
                .AddTypedClient(createClient);
            services.AddTransient<IAppLoginClient>(provider => provider.GetRequiredService<AppLoginClient>());
            return services;
        }

        /// <summary>Apply the same credential policy to a dedicated named or typed client
        /// when the host selects the registered app separately for each request.</summary>
        /// <remarks>Apply once, after selecting the primary handler. This configures transport
        /// only. The host still supplies the trusted origin, application and assertion parser.</remarks>
        public static IHttpClientBuilder ConfigureAppLoginTransport(this IHttpClientBuilder client)
        {
            ArgumentNullException.ThrowIfNull(client);
            // Host defaults can include a general-purpose retry pipeline. Keep only the
            // credential policy and prevent pooled handlers from carrying sign-in state.
            client.ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
            {
                foreach (ResilienceHandler retry in handlers.OfType<ResilienceHandler>().ToArray())
                    handlers.Remove(retry);
            });
            ConfigureCredentialTransport(client, testMode: false);
            if (!OperatingSystem.IsBrowser())
                client.ConfigurePrimaryHttpMessageHandler((handler, _) =>
                {
                    if (handler is SocketsHttpHandler sockets)
                        sockets.UseCookies = false;
                    else if (handler is HttpClientHandler http)
                        http.UseCookies = false;
                    else
                        throw new InvalidOperationException("App login requires a cookie-free transport.");
                });
            return client;
        }

        private static void ConfigureCredentialTransport(IHttpClientBuilder client, bool testMode)
        {
            client.RemoveAllLoggers();
            if (!OperatingSystem.IsBrowser())
                client.ConfigureAutoRedirect(false);
            if (!testMode)
                client.AddStandardResilienceHandler(options => options.Retry.DisableForUnsafeHttpMethods());
        }
    }
}
