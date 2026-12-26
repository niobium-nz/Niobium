using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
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
                builder.Services.AddSingleton(sp => new ProfileWorkloadTokenSource(
                    sp.GetRequiredService<IOptions<ProfileOptions>>().Value));
                builder.Services.AddTransient(typeof(IProfileService<>), typeof(ServicePrincipalProfileService<>));
                builder.Services.AddTransient(typeof(IAuthoritativeProfileService<>), typeof(AuthoritativeServicePrincipalProfileService<>));
            }
            else
            {
                builder.Services.AddTransient(typeof(IProfileService<>), typeof(ClientTokenProfileService<>));
                builder.Services.AddTransient(typeof(IAuthoritativeProfileService<>), typeof(AuthoritativeClientTokenProfileService<>));
            }
        }
    }
}