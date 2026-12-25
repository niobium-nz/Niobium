using Microsoft.Extensions.DependencyInjection;
using Niobium.Identity;

namespace Niobium.Messaging.ServiceBus
{
    public static class DependencyModule
    {
        private sealed class Registration { }

        public static IServiceCollection AddMessaging(this IServiceCollection services, bool testMode = false, Action<ServiceBusOptions>? options = null)
        {
            if (services.Any(s => s.ServiceType == typeof(Registration)))
                return services;

            services.AddSingleton(new Registration());

            Messaging.DependencyModule.AddMessaging(services, testMode: testMode);
            services.Configure<ServiceBusOptions>(o => options?.Invoke(o));
            services.AddSingleton<AuthenticationBasedQueueFactory.ConfiguredClients>();
            services.AddTransient<AuthenticationBasedQueueFactory>();

            if (!testMode)
            {
                services.AddTransient(typeof(IMessagingBroker<>), typeof(ServiceBusQueueBroker<>));
                services.AddTransient(typeof(IManualMessagingReceiver<>), typeof(ServiceBusQueueBroker<>));
                services.AddTransient(typeof(IMessagePublisher<>), typeof(BrokerMessagePublisher<>));
            }

            return services;
        }

        public static IServiceCollection AddMessagingBroker<T>(this IServiceCollection services, bool testMode = false, Action<ServiceBusOptions>? options = null)
            where T : class, IDomainEvent
        {
            if (!testMode)
            {
                ServiceBusQueueBroker<T> CreateBroker(IServiceProvider sp)
                {
                    AuthenticationBasedQueueFactory factory = sp.GetRequiredService<AuthenticationBasedQueueFactory>();
                    ServiceBusOptions config = new();
                    options?.Invoke(config);
                    factory.Configuration = config;
                    Lazy<IAuthenticator> authenticator = new(() => sp.GetRequiredService<IAuthenticator>());
                    ServiceBusQueueBroker<T> broker = new(factory, authenticator);
                    return broker;
                }

                services.AddTransient<IMessagingBroker<T>>(sp => CreateBroker(sp));
                services.AddTransient<IManualMessagingReceiver<T>>(sp => CreateBroker(sp));
                services.AddTransient<IMessagePublisher<T>, BrokerMessagePublisher<T>>();
            }
            
            return services;
        }
    }
}