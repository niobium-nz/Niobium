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
            services.AddTransient<AuthenticationStateAdaptor>();
            services.AddTransient<IDomainEventHandler<IAuthenticator>>(sp => sp.GetRequiredService<AuthenticationStateAdaptor>());
            services.AddTransient<AuthenticationStateProvider>(sp => sp.GetRequiredService<AuthenticationStateAdaptor>());
            return services;
        }
    }
}
