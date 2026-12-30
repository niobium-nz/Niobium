using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Niobium.Channel;
using Niobium.Channel.Identity;
using Niobium.Channel.Identity.Blazor;
using Niobium.Identity;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class AppEmailLoginTests
{
    private const string Origin = "https://identity.example.invalid";
    private const string Application = "https://service.example.invalid";
    private const string Email = "fictional@example.invalid";
    private const string Code = "001234";
    private static readonly Guid App = Guid.NewGuid();

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Component_uses_registered_app_for_delivery_verification_and_exchange(bool remember)
    {
        await using var host = await Host.CreateAsync();
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        Assert.AreEqual("delivery", host.Trace);
        Assert.IsTrue(page.Has("login-otp-input"));
        Assert.IsFalse(host.Saved);
        Assert.IsNull(host.Session.IDToken);

        await page.InputAsync("email", "stale@example.invalid");
        foreach (var invalid in new[] { "12345", "1234567", "１２３４５６" })
        {
            await page.InputAsync("login-otp-input", invalid);
            await page.ClickAsync("login-verify");
            Assert.AreEqual("delivery", host.Trace);
            Assert.IsTrue(page.Has("login-error"));
        }
        if (remember) await page.InputAsync("login-remember", true);
        await page.VerifyAsync();
        Assert.AreEqual("delivery,verify,validate,exchange", host.Trace);
        Assert.IsTrue(await host.Session.GetAuthenticateStatus());
        Assert.AreEqual(remember, host.Saved);
        Assert.AreEqual(Application + "/portal/orders", host.Destination);
        await host.Session.LogoutAsync();
        Assert.IsFalse(host.Saved);
        Assert.IsFalse(await host.Session.GetAuthenticateStatus());
    }

    [TestMethod]
    [DataRow("delivery", "delivery")]
    [DataRow("verify", "delivery,verify")]
    [DataRow("validate", "delivery,verify,validate")]
    [DataRow("exchange", "delivery,verify,validate,exchange")]
    public async Task Refusal_stops_at_the_current_operation_without_legacy_fallback(string refuse, string expected)
    {
        await using var host = await Host.CreateAsync();
        host.Refuse = refuse;
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        if (refuse != "delivery") await page.VerifyAsync();
        Assert.AreEqual(expected, host.Trace);
        Assert.IsFalse(host.Saved);
        Assert.IsNull(host.Session.IDToken);
        Assert.IsNull(host.Destination);
        Assert.IsTrue(page.Has("login-error"));
        if (page.Has("login-otp-input")) Assert.IsFalse(page.HasCode());
    }

    [TestMethod]
    public async Task Opting_in_requires_an_explicit_app_client()
    {
        await using var host = await Host.CreateAsync(register: false);
        await using var page = new Page(host.Services);
        var failure = await Assert.ThrowsAsync<AssertFailedException>(() => page.StartAsync());
        Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
        StringAssert.Contains(failure.InnerException.Message, nameof(IAppLoginClient));
        Assert.AreEqual("", host.Trace);
    }

    [TestMethod]
    [DataRow("https://elsewhere.example.invalid/orders")]
    [DataRow("/other-app/orders")]
    [DataRow("//elsewhere.example.invalid/portal/orders")]
    public async Task Back_clears_the_code_and_a_return_outside_the_app_is_ignored(string destination)
    {
        await using var host = await Host.CreateAsync();
        host.ReturnTo = destination;
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        await page.InputAsync("login-otp-input", Code);
        await page.InputAsync("login-remember", true);
        await page.ClickAsync("go-back");
        Assert.IsFalse(page.Has("login-otp-input"));
        await page.RequestAsync();
        Assert.AreEqual("delivery,delivery", host.Trace);
        Assert.IsFalse(page.HasCode());
        await page.VerifyAsync();
        Assert.AreEqual("delivery,delivery,verify,validate,exchange", host.Trace);
        Assert.IsNull(host.Destination);
        Assert.IsFalse(host.Saved);
    }

    [TestMethod]
    public async Task Busy_component_ignores_reentry_and_disposal_cancels_verification()
    {
        await using var host = await Host.CreateAsync();
        host.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        var pending = page.VerifyAsync();
        await host.Pause.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await page.ClickAsync("login-verify");
        await page.ClickAsync("go-back");
        await page.CloseAsync();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("delivery,verify", host.Trace);
        Assert.IsTrue(host.Canceled);
        Assert.IsNull(host.Session.IDToken);
        Assert.IsNull(host.Destination);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Default_component_retains_scalar_login_even_with_an_app_client(bool register)
    {
        await using var host = await Host.CreateAsync(register);
        await using var page = new Page(host.Services);
        await page.StartAsync(useApp: false);
        await page.RequestAsync();
        Assert.AreEqual("legacy", host.Trace);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Recreated_login_is_enabled_after_disposal_completes(bool useApp)
    {
        await using var host = await Host.CreateAsync();
        host.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        var pending = page.VerifyAsync();
        await host.Pause.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await page.CloseAsync();
        await using var replacement = new Page(host.Services);
        await replacement.StartAsync(useApp);
        host.Release.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(host.Services.GetRequiredService<ILoadingStateService>().IsBusy(BusyGroups.Login));
        Assert.IsFalse(replacement.Disabled("email"));
        Assert.IsFalse(replacement.Disabled("login-next"));
        Assert.IsFalse(replacement.Has("loading"));
        await replacement.RequestAsync();
        Assert.AreEqual(useApp ? "delivery,verify,delivery" : "delivery,verify,legacy", host.Trace);
    }

    [TestMethod]
    [DataRow("before")]
    [DataRow("idToken")]
    [DataRow("accessToken")]
    public async Task Disposal_during_session_adoption_does_not_commit_a_remembered_session(string pauseAt)
    {
        await using var host = await Host.CreateAsync();
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        await page.InputAsync("login-remember", true);
        host.Storage.PauseAt = pauseAt;
        var pending = page.VerifyAsync();
        await host.Storage.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("delivery,verify,validate,exchange", host.Trace);
        await page.CloseAsync();
        var provider = host.Services.GetRequiredService<AuthenticationStateProvider>();
        try
        {
            // Navigation can query authentication while a non-cancelable storage call is pending.
            var destination = await provider.GetAuthenticationStateAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(destination.User.Identity?.IsAuthenticated == true);
            Assert.IsNull(host.Session.IDToken);
            Assert.IsNull(host.Session.AccessToken);
            Assert.AreEqual("delivery,verify,validate,exchange", host.Trace);
        }
        finally
        {
            host.Storage.Release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.IsNull(host.Destination);
        Assert.IsFalse(host.Saved);
        Assert.IsNull(host.Session.IDToken);
        Assert.IsNull(host.Session.AccessToken);
        Assert.IsFalse(await host.Session.GetAuthenticateStatus());
    }

    [TestMethod]
    public async Task Canceled_cleanup_finishes_before_the_next_verified_login_adopts_a_session()
    {
        await using var host = await Host.CreateAsync();
        await using var first = new Page(host.Services);
        await first.StartAsync();
        await first.RequestAsync();
        host.Storage.PauseAt = "idToken";
        await first.InputAsync("login-remember", true);
        var pending = first.VerifyAsync();
        await host.Storage.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await first.CloseAsync();

        await using var next = new Page(host.Services);
        await next.StartAsync();
        await next.RequestAsync();
        var replacing = next.VerifyAsync();
        try
        {
            Assert.IsFalse(replacing.IsCompleted);
            Assert.IsTrue(next.Disabled("login-verify"));
        }
        finally
        {
            host.Storage.Release.TrySetResult();
        }
        await Task.WhenAll(pending, replacing).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("delivery,verify,validate,exchange,delivery,verify,validate,exchange", host.Trace);
        Assert.IsTrue(await host.Session.GetAuthenticateStatus());
        Assert.IsFalse(host.Saved);
        Assert.AreEqual(Application + "/portal/orders", host.Destination);
    }

    [TestMethod]
    public async Task Successful_notification_can_close_the_form_without_revoking_the_session()
    {
        await using var host = await Host.CreateAsync();
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        await page.InputAsync("login-remember", true);
        var state = host.Services.GetRequiredService<AuthenticationStateProvider>();
        Task? closing = null;
        state.AuthenticationStateChanged += update =>
        {
            if (update.IsCompletedSuccessfully && update.Result.User.Identity?.IsAuthenticated == true)
                closing = page.CloseAsync();
        };
        // Let the original render batch finish before the session notification removes the form.
        host.Storage.PauseAt = "before";
        var pending = page.VerifyAsync();
        await host.Storage.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        host.Storage.Release.SetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNotNull(closing);
        await closing;
        Assert.IsTrue(await host.Session.GetAuthenticateStatus());
        Assert.IsTrue(host.Saved);
        Assert.IsNull(host.Destination);
    }

    [TestMethod]
    [DataRow("before")]
    [DataRow("idToken")]
    [DataRow("accessToken")]
    public async Task Explicit_logout_supersedes_a_pending_session_write(string pauseAt)
    {
        await using var host = await Host.CreateAsync();
        await using var page = new Page(host.Services);
        await page.StartAsync();
        await page.RequestAsync();
        await page.InputAsync("login-remember", true);
        host.Storage.PauseAt = pauseAt;
        var pending = page.VerifyAsync();
        await host.Storage.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var logout = host.Session.LogoutAsync();
        host.Storage.Release.TrySetResult();
        await Task.WhenAll(logout, pending).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNull(host.Session.IDToken);
        Assert.IsNull(host.Session.AccessToken);
        Assert.IsFalse(await host.Session.GetAuthenticateStatus());
        Assert.IsFalse(host.Saved);
        Assert.IsNull(host.Destination);
    }

    // Exercise the component's bound events through the built-in renderer.
#pragma warning disable BL0006 // Render-tree inspection is confined to this test renderer.
    private sealed class Page(IServiceProvider services) : Renderer(services, NullLoggerFactory.Instance)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        private int root;
        protected override void HandleException(Exception exception) => throw new AssertFailedException("Component failed.", exception);
        protected override Task UpdateDisplayAsync(in RenderBatch batch) => Task.CompletedTask;

        internal Task StartAsync(bool useApp = true) => Dispatcher.InvokeAsync(async () =>
        {
            root = AssignRootComponentId(InstantiateComponent(typeof(EmailLogin)));
            await RenderRootComponentAsync(root, useApp
                ? ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(EmailLogin.UseAppLogin)] = true })
                : ParameterView.Empty);
        });

        internal Task CloseAsync() => Dispatcher.InvokeAsync(() => RemoveRootComponent(root));
        private RenderTreeFrame[] Attributes(string id)
        {
            var frames = GetCurrentRenderTreeFrames(root);
            for (int i = 0; i < frames.Count; i++)
            {
                if (frames.Array[i].FrameType != RenderTreeFrameType.Element) continue;
                var attributes = frames.Array.Take(frames.Count).Skip(i + 1)
                    .TakeWhile(f => f.FrameType == RenderTreeFrameType.Attribute).ToArray();
                if (attributes.Any(f => f.AttributeName == "id" && Equals(f.AttributeValue, id)))
                    return attributes;
            }
            return [];
        }

        internal bool Disabled(string id) => Attributes(id).Any(a => a.AttributeName == "disabled" && Equals(a.AttributeValue, true));
        internal bool Has(string id) => Attributes(id).Length != 0;
        internal bool HasCode() => Attributes("login-otp-input").Any(a => a.AttributeName == "value" && Equals(a.AttributeValue, Code));

        private Task SendAsync(string id, string name, EventArgs args) => Dispatcher.InvokeAsync(() =>
            DispatchEventAsync(Attributes(id).Single(a => a.AttributeName == name).AttributeEventHandlerId, null, args));
        internal Task InputAsync(string id, object value) =>
            SendAsync(id, id == "login-otp-input" ? "oninput" : "onchange", new ChangeEventArgs { Value = value });
        internal Task ClickAsync(string id) => SendAsync(id, "onclick", new MouseEventArgs());
        internal async Task RequestAsync() { await InputAsync("email", Email); await ClickAsync("login-next"); }
        internal async Task VerifyAsync() { await InputAsync("login-otp-input", Code); await ClickAsync("login-verify"); }
    }
#pragma warning restore BL0006

    private sealed class Host(string assertion, string access) : INavigator, IAsyncDisposable
    {
        private readonly List<string> calls = [];
        private readonly Storage storage = new();
        internal Storage Storage => storage;
        internal ServiceProvider Services { get; private set; } = null!;
        internal string Trace => string.Join(",", calls);
        internal bool Saved => storage.HasTokens;
        internal IAuthenticator Session => Services.GetRequiredService<IAuthenticator>();
        internal string? Refuse { get; set; }
        internal TaskCompletionSource? Pause { get; set; }
        internal TaskCompletionSource? Release { get; set; }
        internal bool Canceled { get; private set; }
        internal string? Destination { get; private set; }
        internal string ReturnTo { get; set; } = "/portal/orders";
        public string BaseUri => Application + "/portal/";
        public string CurrentUri => BaseUri + "login?returnUrl=" + Uri.EscapeDataString(ReturnTo);

        public Task NavigateToAsync(string url, bool forceLoad = false, CancellationToken? cancellationToken = default)
        {
            Destination = forceLoad ? "unexpected reload" : url;
            return Task.CompletedTask;
        }

        internal static async Task<Host> CreateAsync(bool register = true)
        {
            using var issuer = QualifiedAppLoginTests.Issuer();
            var tokens = issuer.GetRequiredService<Niobium.Platform.Identity.ITokenBuilder>();
            string user = Guid.NewGuid().ToKey();
            Host host = new(await tokens.BuildAsync(App, user, audience: App.ToString("D")),
                await tokens.BuildAsync(App, user, audience: Application));

            ServiceCollection services = new();
            services.AddLogging();
            services.AddIdentityBlazor(options =>
            {
                options.App = App;
                options.IDTokenIssuer = options.IDTokenHost = Origin;
                options.IDTokenAudience = App.ToString("D");
                options.AccessTokenHost = options.ResourceTokenHost = Application;
                options.AccessTokenAudience = options.TokenExchangeResource = Application;
            });
            services.AddSingleton<INavigator>(host);
            services.AddSingleton<IJSRuntime>(host.storage);
            if (register)
                services.AddAppLoginClient((http, provider) => AppLoginClient.CreateWithBearerValidation(
                    http, provider.GetRequiredService<IOptions<IdentityServiceOptions>>().Value));
            services.ConfigureHttpClientDefaults(builder => builder.AddHttpMessageHandler(() => new Endpoint(host)));
            host.Services = services.BuildServiceProvider();
            return host;
        }

        public ValueTask DisposeAsync() => Services.DisposeAsync();

        private sealed class Endpoint(Host host) : DelegatingHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
                host.RespondAsync(request, token);
        }

        private async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken token)
        {
            var target = request.RequestUri!.AbsoluteUri;
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(token);
            var authorization = request.Headers.Authorization;
            string operation = "unexpected";
            if (request.Method == HttpMethod.Get && target == Origin + "/auth" && authorization?.Scheme == "Basic")
                operation = "legacy";
            if (request.Method == HttpMethod.Post && target == $"{Origin}/applications/{App:D}/auth")
            {
                if (authorization is null && request.Content?.Headers.ContentType?.MediaType == "application/json")
                {
                    if (body == $$$"""{"logins":[{"loginKind":"email","identity":"{{{Email}}}"}]}""")
                        operation = "delivery";
                    if (body == $$$"""{"logins":[{"loginKind":"email","identity":"{{{Email}}}","credential":"{{{Code}}}"}]}""")
                        operation = "verify";
                }
                if (body is null && authorization?.ToString() == "Bearer " + assertion) operation = "validate";
            }
            if (target == Application + "/token" && request.Method == HttpMethod.Post && authorization is null &&
                body?.Split('&').Contains("subject_token=" + assertion) == true)
                operation = "exchange";
            calls.Add(operation);
            if (operation == "verify" && Pause is not null)
            {
                Pause.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally
                {
                    Canceled = token.IsCancellationRequested;
                    if (Release is not null) await Release.Task;
                }
            }

            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            response.Headers.CacheControl = new() { NoStore = true };
            if (operation == Refuse) return response;
            switch (operation)
            {
                case "delivery":
                    response.StatusCode = HttpStatusCode.Accepted;
                    response.Content = new StringContent("""{"method":"email"}""", Encoding.UTF8, "application/json");
                    break;
                case "verify":
                    response.StatusCode = HttpStatusCode.OK;
                    response.Headers.TryAddWithoutValidation("Authorization", "Bearer " + assertion);
                    break;
                case "validate":
                    response.StatusCode = HttpStatusCode.NoContent;
                    break;
                case "exchange":
                    response.StatusCode = HttpStatusCode.OK;
                    response.Content = JsonContent.Create(new TokenExchangeResponse
                    {
                        AccessToken = access, IssuedTokenType = TokenExchangeProtocol.AccessTokenType,
                        TokenType = "Bearer", ExpiresIn = 300
                    });
                    break;
            }
            return response;
        }
    }

    private sealed class Storage : IJSRuntime, IJSObjectReference
    {
        private readonly Dictionary<string, string> data = [];
        internal string? PauseAt { get; set; }
        internal TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int reads;

        private async ValueTask<T> DelayAsync<T>(T value)
        {
            PauseAt = null;
            Paused.SetResult();
            await Release.Task;
            return value;
        }

        internal bool HasTokens => data.Any(x => (x.Key is "idToken" or "accessToken") && x.Value.Length != 0);
        public ValueTask<T> InvokeAsync<T>(string name, object?[]? args) => InvokeAsync<T>(name, default, args);
        public ValueTask<T> InvokeAsync<T>(string name, CancellationToken token, object?[]? args)
        {
            if (name == "import") return new((T)(object)this);
            string key = (string)args![0]!;
            if (name == "getCache")
            {
                var value = (T)(object)data.GetValueOrDefault(key, "");
                // The first read initializes the session. The second clears prior grants after exchange.
                if (key == "idToken" && PauseAt == "before" && ++reads == 2)
                    return DelayAsync(value);
                return new(value);
            }
            if (name == "setCache")
            {
                data[key] = (string)args[1]!;
                if (PauseAt == key && data[key].Length != 0)
                    return DelayAsync(default(T)!);
            }
            return ValueTask.FromResult(default(T)!);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
