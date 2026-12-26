using Microsoft.Extensions.DependencyInjection;
using Niobium.Profile;

namespace Niobium.Channel.Profile
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddProfile(this IServiceCollection services, Action<ProfileOptions> options, bool testMode = false)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            Niobium.Profile.DependencyModule.AddProfile(services, options, testMode);
            services.AddTransient(typeof(IProfileService<>), typeof(ChannelProfileService<>));
            services.AddTransient(typeof(IAuthoritativeProfileService<>), OperatingSystem.IsBrowser()
                ? typeof(BrowserAuthoritativeProfileUnavailable<>) : typeof(AuthoritativeChannelProfileService<>));
            return services;
        }
    }
}
