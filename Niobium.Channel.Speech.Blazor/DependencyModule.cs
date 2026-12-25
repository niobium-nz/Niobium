using Microsoft.Extensions.DependencyInjection;
using Niobium.Channel.Identity;

namespace Niobium.Channel.Speech.Blazor
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddSpeechBlazor(this IServiceCollection services, Action<IdentityServiceOptions>? identityOptions = null)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            if (identityOptions != null)
            {
                services.AddSpeech(identityOptions);
            }

            services.AddSingleton<ISpeechRecognizer, JSSpeechRecognizer>();
            return services;
        }
    }
}
