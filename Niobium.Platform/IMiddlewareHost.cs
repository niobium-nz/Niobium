using Microsoft.AspNetCore.Http;

namespace Niobium.Platform
{
    public interface IMiddlewareHost
    {
        /// <summary>Stable identity of the pipeline being configured. Wrapper adapters must
        /// return their underlying builder rather than a fresh wrapper on each call.</summary>
        object RegistrationIdentity => this;

        void UseMiddleware<TMiddleware>() where TMiddleware : IMiddleware;
    }
}
