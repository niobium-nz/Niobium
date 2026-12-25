using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Niobium.Database.StorageTable
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static TBuilder AddDatabase<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
        {
            builder.Services.AddDatabase(builder.Configuration.GetSection(nameof(StorageTableOptions)).Bind);
            return builder;
        }

        public static IServiceCollection AddDatabase(this IServiceCollection services, Action<StorageTableOptions>? options = null)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.Configure<StorageTableOptions>(o => options?.Invoke(o));
            services.AddSingleton<AzureTableClientFactory.ConfiguredClients>();
            services.AddTransient<IAzureTableClientFactory, AzureTableClientFactory>();
            services.AddTransient(typeof(CloudTableRepository<>));
            services.AddTransient(typeof(IRepository<>), typeof(CloudTableRepository<>));

            return services;
        }

        public static IServiceCollection AddMemoryCachedRepository<T>(this IServiceCollection services)
             where T : class, new()
        {
            services.AddSingleton<IRepository<T>>(sp =>
            {
                CloudTableRepository<T> innerRepository = sp.GetRequiredService<CloudTableRepository<T>>();
                return new MemoryCachedRepository<T>(innerRepository);
            });
            return services;
        }

        public static IServiceCollection AddRepository<T>(this IServiceCollection services, string tableName)
             where T : class, new()
        {
            services.AddTransient<IRepository<T>>(sp =>
            {
                CloudTableRepository<T> repo = sp.GetRequiredService<CloudTableRepository<T>>();
                repo.TableName = tableName.Trim();
                return repo;
            });
            return services;
        }
    }
}