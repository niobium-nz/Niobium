using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;

namespace Niobium.Platform.Notification.Email.SendGrid
{
    public static class DependencyModule
    {
        public static IServiceCollection AddSendGridEmailTransport(this IServiceCollection services,
            Action<SendGridEmailOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            if (services.Any(s => s.ServiceType == typeof(SendGridEmailTransport)))
                throw new InvalidOperationException("The SendGrid transport is already registered for this host.");

            services.Configure<SendGridEmailOptions>(options =>
            {
                configure(options);
                SendGridEmailOptions.ValidateKey(options.ApiKey);
            });
            services.AddHttpClient<SendGridEmailTransport>()
                .ConfigureAutoRedirect(false)
                .RemoveAllLoggers()
                .ConfigureAdditionalHttpMessageHandlers((handlers, _) =>
                {
                    // A submission may have reached the provider before the response is lost.
                    foreach (ResilienceHandler retry in handlers.OfType<ResilienceHandler>().ToArray())
                        handlers.Remove(retry);
                });
            return services;
        }
    }
}
