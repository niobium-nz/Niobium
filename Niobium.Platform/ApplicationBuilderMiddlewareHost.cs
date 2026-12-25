using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Niobium.Platform
{
    internal class ApplicationBuilderMiddlewareHost(IApplicationBuilder builder) : IMiddlewareHost
    {
        public object RegistrationIdentity => builder;

        public void UseMiddleware<TMiddleware>() where TMiddleware : IMiddleware
        {
            builder.UsePlatform();
            builder.UseMiddleware<TMiddleware>();
        }
    }
}
