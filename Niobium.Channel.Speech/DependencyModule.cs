using Microsoft.Extensions.DependencyInjection;
using Niobium.Channel.Identity;

namespace Niobium.Channel.Speech
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddSpeech(this IServiceCollection services, Action<IdentityServiceOptions> identityOptions)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.AddIdentity(identityOptions);
            services.AddSingleton<SpeechService>();
            services.AddTransient<ISpeechService>(sp => sp.GetRequiredService<SpeechService>());
            services.AddTransient<IDomainEventHandler<ISpeechRecognizer>>(sp => sp.GetRequiredService<SpeechService>());
            return services;
        }
    }
}