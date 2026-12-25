using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobium.Platform.Analytics;

namespace Niobium.Platform
{
    public static class DependencyModule
    {
        private static readonly IErrorRetriever Errors = new Platform.InternalErrorRetriever();
        private sealed class AddedRegistration { }
        private sealed class UsedRegistration { }
        private sealed class LoadedRegistration { }
        private sealed class MiddlewareRegisteredRegistration { }

        public static IHostApplicationBuilder AddPlatform(this IHostApplicationBuilder builder)
        {
            if (!builder.Services.TryBeginModuleRegistration<AddedRegistration>())
                return builder;
            builder.AddServiceDefaults();

            builder.Services.AddProblemDetails();
            builder.Services.AddOpenApi();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddControllers();
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            });

            builder.Services.AddPlatform();
            return builder;
        }

        public static IApplicationBuilder UsePlatform(this IApplicationBuilder builder)
        {
            if (!PipelineRegistration.TryBegin<UsedRegistration>(builder))
                return builder;

            builder.UseForwardedHeaders();
            builder.UseRouting();

            if (builder is WebApplication app)
            {
                app.MapControllers();

                if (app.Environment.IsDevelopment())
                {
                    app.MapOpenApi();
                }
            }

            builder.ToMiddlewareHost().UsePlatform();
            return builder;
        }

        public static IServiceCollection AddPlatform(this IServiceCollection services)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            Niobium.InternalError.Register(Errors);
            services.AddOptions();
            services.AddTransient(typeof(Lazy<>), typeof(LazyWrapper<>));
            services.AddTransient(typeof(ObjectFactory<>));

            services.AddTransient<AppInsights>();

            services.AddTransient<ICacheStore, DatabaseCacheStore>();
            services.AddTransient<IConfigurationProvider, ConfigurationProvider>();

            services.AddTransient<ErrorHandlingMiddleware>();

            services.AddPlatformHttpClientDefaults();

            return services;
        }

        public static IMiddlewareHost UsePlatform(this IMiddlewareHost builder)
        {
            if (!PipelineRegistration.TryBegin<MiddlewareRegisteredRegistration>(builder.RegistrationIdentity))
                return builder;

            builder.UseMiddleware<ErrorHandlingMiddleware>();
            return builder;
        }
    }
}