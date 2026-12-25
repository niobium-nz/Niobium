using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Niobium.Platform.Finance.Stripe
{
    public static class DependencyModule
    {
        private static readonly IErrorRetriever Errors = new InternalErrorRetriever();
        private sealed class LoadedRegistration { }

        public static void AddFinance(this IHostApplicationBuilder builder)
        {
            builder.Services.AddFinance(builder.Configuration.GetSection(nameof(PaymentServiceOptions)).Bind);
        }

        public static IServiceCollection AddFinance(this IServiceCollection services, Action<PaymentServiceOptions> options)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            Niobium.Platform.Finance.DependencyModule.AddFinance(services, options);

            Niobium.InternalError.Register(Errors);

            services.AddSingleton<ServiceManager>();
            services.AddTransient<StripeIntegration>();
            services.AddTransient<IPaymentProcessor, StripePaymentProcessor>();

            return services;
        }
    }
}
