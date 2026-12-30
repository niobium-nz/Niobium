using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Channel.Blazor;
using Niobium.Identity;

namespace Niobium.Channel.Identity.Blazor
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddIdentityBlazor(this IServiceCollection services, Action<IdentityServiceOptions>? options = null, bool testMode = false)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            if (options != null)
            {
                services.AddIdentity(options, testMode: testMode);
            }

            services.PostConfigure<IdentityServiceOptions>(o =>
                o.ConfigureBrowserTokenExchangeRequest = request =>
                {
                    request.SetBrowserRequestOption("redirect", "error");
                    request.SetBrowserRequestOption("cache", "no-store");
                    request.SetBrowserRequestCredentials(BrowserRequestCredentials.Omit);
                });

            services.AddChannelBlazor();

            services.AddAuthorizationCore();
            services.AddSingleton<IAuthenticator, LocalStorageAuthenticator>();
            // The browser's single LocalStorageAuthenticator and cascading authentication
            // provider must observe the same state event instance across client navigation.
            services.AddSingleton<AuthenticationStateAdaptor>();
            services.AddSingleton<IDomainEventHandler<IAuthenticator>>(sp => sp.GetRequiredService<AuthenticationStateAdaptor>());
            services.AddSingleton<AuthenticationStateProvider>(sp => sp.GetRequiredService<AuthenticationStateAdaptor>());
            return services;
        }
    }
}
