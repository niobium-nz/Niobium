using Microsoft.Extensions.DependencyInjection;

namespace Niobium.Messaging
{
    public static class DependencyModule
    {
        private sealed class Registration { }

        public static IServiceCollection AddMessaging(this IServiceCollection services, bool testMode = false)
        {
            if (services.Any(s => s.ServiceType == typeof(Registration)))
                return services;

            services.AddSingleton(new Registration());

            services.AddTransient(typeof(IExternalEventAdaptor<,>), typeof(ExternalEventAdaptor<,>));

            if (testMode)
            {
                services.AddTransient(typeof(IMessagingBroker<>), typeof(DevelopmentMessagingBroker<>));
                services.AddTransient(typeof(IManualMessagingReceiver<>), typeof(DevelopmentMessagingBroker<>));
                services.AddTransient(typeof(IMessagePublisher<>), typeof(BrokerMessagePublisher<>));
            }

            return services;
        }

        public static IServiceCollection EnableExternalEvent<TEvent, TEntity>(this IServiceCollection services)
            where TEntity : class
            where TEvent : class, IDomainEvent
        {
            services.AddDomainEventHandler<EventMessagingBroker<IDomain<TEntity>, TEntity, TEvent>, TEntity>();
            return services;
        }
    }
}