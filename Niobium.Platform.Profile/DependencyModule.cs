using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobium.Profile;

namespace Niobium.Platform.Profile
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static void AddProfile(this IHostApplicationBuilder builder, bool useServicePrincipalAuthentication = false)
        {
            if (!builder.Services.TryBeginModuleRegistration<LoadedRegistration>())
                return;

            Niobium.Profile.DependencyModule.AddProfile(builder);

            if (useServicePrincipalAuthentication)
            {
                builder.Services.AddTransient(typeof(IProfileService<>), typeof(ServicePrincipalProfileService<>));
            }
            else
            {
                builder.Services.AddTransient(typeof(IProfileService<>), typeof(ClientTokenProfileService<>));
            }
        }
    }
}