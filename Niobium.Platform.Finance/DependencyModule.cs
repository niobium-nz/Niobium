using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Niobium.Platform.Finance
{
    public static class DependencyModule
    {
        private sealed class MiddlewareRegisteredRegistration { }
        private sealed class AddedRegistration { }
        private sealed class UsedRegistration { }

        public static IServiceCollection AddFinance(this IServiceCollection services, Action<PaymentServiceOptions> options)
        {
            if (!services.TryBeginModuleRegistration<AddedRegistration>())
                return services;

            services.Configure<PaymentServiceOptions>(o => options(o));

            services.AddPlatform();
            services.AddTransient<IPaymentService, PaymentService>();
            services.AddTransient<PaymentRequestMiddleware>();
            services.AddTransient<PaymentWebhookMiddleware>();
            return services;
        }

        public static IApplicationBuilder UsePlatformPayment(this IApplicationBuilder builder)
        {
            if (!PipelineRegistration.TryBegin<UsedRegistration>(builder))
                return builder;

            builder.UsePlatform();
            builder.ToMiddlewareHost().UsePlatformPayment();
            return builder;
        }

        public static IMiddlewareHost UsePlatformPayment(this IMiddlewareHost builder)
        {
            if (!PipelineRegistration.TryBegin<MiddlewareRegisteredRegistration>(builder.RegistrationIdentity))
                return builder;

            builder.UsePlatform();
            builder.UseMiddleware<PaymentRequestMiddleware>();
            builder.UseMiddleware<PaymentWebhookMiddleware>();
            return builder;
        }
    }
}