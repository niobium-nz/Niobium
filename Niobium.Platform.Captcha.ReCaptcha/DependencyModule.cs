using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Niobium.Platform.Captcha.ReCaptcha
{
    public static class DependencyModule
    {
        private sealed class LoadedRegistration { }

        public static void AddCaptcha(this IHostApplicationBuilder builder)
        {
            if (builder.Services.IsModuleRegistered<LoadedRegistration>())
                return;

            builder.Services.AddCaptcha(builder.Configuration.GetSection(nameof(CaptchaOptions)).Bind);

            if (builder.Configuration.IsPreProductionEnvironment())
            {
                builder.Services.AddTransient<IVisitorRiskAssessor, DevelopmentRiskAccessor>();
            }
        }

        public static IServiceCollection AddCaptcha(this IServiceCollection services, Action<CaptchaOptions>? options)
        {
            if (!services.TryBeginModuleRegistration<LoadedRegistration>())
                return services;

            services.AddPlatform();

            services.Configure<CaptchaOptions>(o => options?.Invoke(o));
            services.AddTransient<DevelopmentRiskAccessor>();
            services.AddTransient<GoogleReCaptchaRiskAssessor>();

            services.AddHttpClient<IVisitorRiskAssessor, GoogleReCaptchaRiskAssessor>(new Func<HttpClient, IServiceProvider, GoogleReCaptchaRiskAssessor>(
                (httpClient, sp) =>
                {
                    CaptchaOptions captchaOptions = sp.GetRequiredService<IOptions<CaptchaOptions>>().Value;
                    return captchaOptions.IsDisabled
                        ? sp.GetRequiredService<DevelopmentRiskAccessor>()
                        : sp.GetRequiredService<GoogleReCaptchaRiskAssessor>();
                }))
            .AddStandardResilienceHandler();

            return services;
        }
    }
}