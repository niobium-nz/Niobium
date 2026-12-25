using Microsoft.Extensions.DependencyInjection;

namespace Niobium.File.Blob
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static IServiceCollection AddFile(this IServiceCollection services, Action<StorageBlobOptions>? options = null)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.Configure<StorageBlobOptions>(o => options?.Invoke(o));
            services.AddSingleton<AzureBlobClientFactory.ConfiguredClients>();
            services.AddTransient<AzureBlobClientFactory>();
            services.AddTransient<IFileService, CloudBlobRepository>();
            return services;
        }
    }
}