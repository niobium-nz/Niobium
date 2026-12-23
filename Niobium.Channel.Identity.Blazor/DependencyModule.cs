using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Channel.Blazor;
using Niobium.Identity;

namespace Niobium.Channel.Identity.Blazor
{
    public static class DependencyModule
    {
        private static volatile bool loaded;

        public static IServiceCollection AddIdentityBlazor(this IServiceCollection services, Action<IdentityServiceOptions>? options = null, bool testMode = false)
        {
            if (loaded)
            {
                return services;
            }

            loaded = true;

            if (options != null)
            {
                services.AddIdentity(options, testMode: testMode);
            }

            services.PostConfigure<IdentityServiceOptions>(o =>
                o.ConfigureBrowserTokenExchangeRequest = request =>
                {
                    request.SetBrowserRequestOption("redirect", "error");
                    request.SetBrowserRequestOption("cache", "no-store");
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
