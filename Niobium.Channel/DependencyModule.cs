using Microsoft.Extensions.DependencyInjection;

namespace Niobium.Channel
{
    public static class DependencyModule
    {
        private static readonly IErrorRetriever Errors = new InternalErrorRetriever();
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddChannel(this IServiceCollection services)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            InternalError.Register(Errors);
            services.AddOptions();
            services.AddTransient(typeof(Lazy<>), typeof(LazyWrapper<>));
            services.AddTransient(typeof(ObjectFactory<>));
            services.AddSingleton<ILoadingStateService, DefaultLoadingStateService>();
            services.AddSingleton<INotificationService, NotificationService>();
            services.AddTransient<IEditModeValueProviderFactory>(sp => new DefaultEditModeValueProviderFactory(sp));
            services.AddSingleton<IBootstrapper, DynamicUICache>();
            return services;
        }

        public static async Task InitializeAsync(this IServiceProvider services)
        {
            IEnumerable<IBootstrapper>? bootstrappers = services.GetService<IEnumerable<IBootstrapper>>();
            if (bootstrappers != null)
            {
                foreach (IBootstrapper bootstrapper in bootstrappers)
                {
                    await bootstrapper.InitializeAsync();
                }
            }
        }
    }
}
