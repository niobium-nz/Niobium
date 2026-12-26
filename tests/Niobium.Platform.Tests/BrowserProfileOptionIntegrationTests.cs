using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.Profile;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class BrowserProfileOptionIntegrationTests
{
    [TestMethod]
    public void AuthoritativeBrowserHookUsesTheDocumentedBlazorInteropSetters()
    {
        ProfileOptions options = new()
        {
            ProfileServiceHost = "https://profile.fixture.invalid",
            ProfileServiceEndpoint = "/profile",
            SetBrowserAuthoritativeRequestOption = (request, name, value) => request.SetBrowserRequestOption(name, value),
            SetBrowserAuthoritativeResponseStreaming = (request, enabled) => request.SetBrowserResponseStreamingEnabled(enabled),
        };
        // No external request or browser credentials. This verifies the actual supported
        // WebAssembly extension setters against the exact fixed shared browser policy.
        using AuthoritativeProfileTransport transport = new(options, new HttpClientHandler(), browser: true);
        using HttpRequestMessage request = new(HttpMethod.Get, "/profile/synthetic");
        transport.ConfigureRequest(request);

        Assert.IsTrue(request.Options.Any(item => item.Value is IDictionary<string, object> fetch
            && fetch.TryGetValue("redirect", out object? redirect) && Equals(redirect, "error")
            && fetch.TryGetValue("cache", out object? cache) && Equals(cache, "no-store")
            && fetch.TryGetValue("credentials", out object? credentials) && Equals(credentials, "omit")));
        Assert.IsTrue(request.Options.Any(item => item.Value is bool enabled && enabled));
    }
}
