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
