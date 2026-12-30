using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Niobium.Channel.Identity;
using Niobium.Identity;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class AppLoginTypedClientTests
{
    private static readonly Guid App = new("12345678-1234-4234-8234-123456789abc");
    private const string Origin = "https://identity.example.invalid";
    private const string Email = "invented@example.invalid";
    private const string User = "invented-user";
    private const string Password = "invented-password";
    private const string Factor = "001234";
    private const string EmailPrompt = "{\"method\":\"email\"}";
    private const string AuthenticatorPrompt = "{\"method\":\"authenticator\"}";

    private static AppLoginRequest Delivery() => AppLoginRequest.Create(AppLoginEntry.EmailDelivery(Email));
    private static AppLoginRequest Verify() => AppLoginRequest.Create(AppLoginEntry.EmailVerification(Email, Factor));
    private static AppLoginRequest Username() => AppLoginRequest.Create(AppLoginEntry.Username(User, Password));
    private static AppLoginRequest Pair(bool reverse) => AppLoginRequest.Create(reverse
        ? [AppLoginEntry.Authenticator(Factor), AppLoginEntry.Username(User, Password)]
        : [AppLoginEntry.Username(User, Password), AppLoginEntry.Authenticator(Factor)]);

    private static Type HeldType => typeof(IAppLoginClient).Assembly.GetType("Niobium.Channel.Identity.AppLoginClient", throwOnError: true)!;
    private static IAppLoginClient Client(HttpClient http, IdentityAssertionOptions? options = null) =>
        (IAppLoginClient)Activator.CreateInstance(HeldType, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [http, options ?? new IdentityAssertionOptions(App, Origin, "/legacy-only")], culture: null)!;

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return respond(request, cancellationToken); // Deliberately non-forwarding, no real network.
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string? body = null, params string[] headers)
    {
        HttpResponseMessage response = new(status);
        if (body is not null)
            response.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (headers.Length != 0)
            response.Headers.TryAddWithoutValidation("Authorization", headers);
        return response;
    }

    private static async Task<AppLoginResponse> ObserveAsync(AppLoginRequest request, Func<HttpResponseMessage> response)
    {
        using Handler handler = new((_, _) => Task.FromResult(response()));
        using HttpClient http = new(handler);
        AppLoginResponse result = await Client(http).AuthenticateAsync(request);
        Assert.AreEqual(1, handler.Calls);
        Assert.IsNull(result.AssertionResponse);
        Assert.AreEqual(nameof(AppLoginResponse), result.ToString());
        return result;
    }

    [TestMethod]
    public async Task ConfiguredAppAndAllFourShapesUseOneCanonicalJsonPostAndNoAssertionValue()
    {
        Assert.IsTrue(HeldType.IsPublic);
        Assert.IsNull(HeldType.GetConstructor([typeof(HttpClient), typeof(IdentityAssertionOptions)]));
        Assert.AreEqual(3, HeldType.GetConstructors().Single().GetParameters().Length);
        Assert.IsTrue(typeof(IAppLoginClient).IsAssignableFrom(HeldType));
        AppLoginRequest[] shapes = [Delivery(), Verify(), Username(), Pair(false), Pair(true)];
        string emailDelivery = $"{{\"loginKind\":\"email\",\"identity\":\"{Email}\"}}";
        string emailVerify = $"{{\"loginKind\":\"email\",\"identity\":\"{Email}\",\"credential\":\"{Factor}\"}}";
        string username = $"{{\"loginKind\":\"username\",\"identity\":\"{User}\",\"credential\":\"{Password}\"}}";
        string authenticator = $"{{\"loginKind\":\"authenticator\",\"credential\":\"{Factor}\"}}";
        string[] entries = [emailDelivery, emailVerify, username, username + "," + authenticator, authenticator + "," + username];
        for (int i = 0; i < shapes.Length; i++)
        {
            int selected = i;
            using Handler handler = new(async (message, token) =>
            {
                Assert.AreEqual(HttpMethod.Post, message.Method);
                Assert.AreEqual($"{Origin}/applications/{App:D}/auth", message.RequestUri!.AbsoluteUri);
                Assert.AreEqual("application/json", message.Content!.Headers.ContentType?.MediaType);
                Assert.IsNull(message.Headers.Authorization);
                Assert.IsFalse(message.Headers.Contains(Niobium.Identity.Constants.IDTokenHeaderKey));
                Assert.IsTrue(message.Headers.CacheControl?.NoStore == true);
                Assert.IsTrue(token.CanBeCanceled);
                Assert.AreEqual("{\"logins\":[" + entries[selected] + "]}", await message.Content.ReadAsStringAsync(token));
                return selected == 0 ? Reply(HttpStatusCode.Accepted, EmailPrompt)
                    : selected == 2 ? Reply(HttpStatusCode.Forbidden, AuthenticatorPrompt)
                    : Reply(HttpStatusCode.OK, null, "Bearer invented.structure.only");
            });
            using HttpClient http = new(handler);
            AppLoginResponse result = await Client(http).AuthenticateAsync(shapes[i]);
            Assert.AreEqual(1, handler.Calls);
            Assert.AreEqual(i == 0 ? AppLoginOutcome.DeliveryAccepted : i == 2 ? AppLoginOutcome.AuthenticatorPrompt
                : AppLoginOutcome.InteractiveAssertionCandidate, result.Outcome);
            Assert.AreEqual<AuthenticationKind?>(i == 0 ? AuthenticationKind.Email : i == 2 ? AuthenticationKind.Authenticator : null,
                result.RequestedMethod);
            Assert.IsNull(result.AssertionResponse);
        }
    }

    [TestMethod]
    public async Task KnownHttpOutcomesRemainDistinctAndUnexpectedInteractiveNoContentIsInvalid()
    {
        (HttpStatusCode Status, AppLoginOutcome Outcome)[] cases =
        [
            (HttpStatusCode.BadRequest, AppLoginOutcome.MalformedRequest),
            (HttpStatusCode.Unauthorized, AppLoginOutcome.RejectedCredentials),
            (HttpStatusCode.Forbidden, AppLoginOutcome.Denied),
            (HttpStatusCode.TooManyRequests, AppLoginOutcome.Throttled),
            (HttpStatusCode.ServiceUnavailable, AppLoginOutcome.DependencyUnavailable),
            (HttpStatusCode.NoContent, AppLoginOutcome.InvalidProtocolResponse),
            (HttpStatusCode.Redirect, AppLoginOutcome.InvalidProtocolResponse),
            (HttpStatusCode.OK, AppLoginOutcome.InvalidProtocolResponse),
        ];
        foreach ((HttpStatusCode status, AppLoginOutcome outcome) in cases)
        {
            AppLoginResponse result = await ObserveAsync(Username(), () => Reply(status));
            Assert.AreEqual(status, result.StatusCode);
            Assert.AreEqual(outcome, result.Outcome);
            Assert.IsNull(result.RequestedMethod);
        }
    }

    [TestMethod]
    public async Task PromptRequiresMatchingShapeJsonMediaTypeAndExactBody()
    {
        foreach (string body in new[] { "", "{}", "{\"method\":null}", "{\"method\":\"EMAIL\"}",
            "{\"method\":\"email\",\"method\":\"email\"}", "{\"method\":\"email\",\"extra\":true}", "[\"email\"]", AuthenticatorPrompt })
        {
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse,
                (await ObserveAsync(Delivery(), () => Reply(HttpStatusCode.Accepted, body))).Outcome);
        }
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () => new HttpResponseMessage(HttpStatusCode.Accepted)
        { Content = new StringContent(EmailPrompt, Encoding.UTF8, "text/plain") })).Outcome);
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
        {
            var content = new StringContent(EmailPrompt, Encoding.UTF8, "application/json");
            content.Headers.ContentEncoding.Add("gzip"); // Still declared encoded; not a qualified decoded JSON body.
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
        })).Outcome);
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () => Reply(HttpStatusCode.Accepted, EmailPrompt + new string(' ', 1024)))).Outcome);
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Username(), () => Reply(HttpStatusCode.Accepted, EmailPrompt))).Outcome);
        Assert.AreEqual(AppLoginOutcome.Denied, (await ObserveAsync(Pair(false), () => Reply(HttpStatusCode.Forbidden, AuthenticatorPrompt))).Outcome);
        Assert.AreEqual(AppLoginOutcome.Denied, (await ObserveAsync(Username(), () => Reply(HttpStatusCode.Forbidden, EmailPrompt))).Outcome);
    }

    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            stream.WriteAsync(bytes, cancellationToken).AsTask();
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task UnknownLengthPromptUsesExistingBoundedBufferAndRefusesOversize()
    {
        using var content = new UnknownLengthContent(Encoding.UTF8.GetBytes(EmailPrompt + new string(' ', 8192)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        AppLoginResponse result = await ObserveAsync(Delivery(), () => new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content });
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
        Assert.IsNull(result.RequestedMethod);
    }

    [TestMethod]
    public async Task ContradictoryPromptLengthDoesNotBecomePositiveEvidence()
    {
        foreach (long declared in new long[] { 0, 1, 80 })
        {
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
            {
                var content = new StringContent(EmailPrompt, Encoding.UTF8, "application/json");
                content.Headers.ContentLength = declared;
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
            })).Outcome);
        }
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
        {
            var content = new NeverReadContent();
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            content.Headers.ContentLength = 1025;
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
        })).Outcome);
    }

    private sealed class NeverReadContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new AssertFailedException("Unqualified response body must remain unread.");
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task OnlyOneNonCompositeBearerShapeCanBeAnInteractiveCandidateNeverAssertion()
    {
        (string[] Headers, bool Candidate)[] cases =
        [
            (["Bearer invented.structure.only"], true),
            (["bearer invented-structure_+~= "], true),
            ([], false), (["Basic invented"], false), (["Bearer"], false),
            (["Bearer invented,another"], false), (["Bearer invented=middle"], false),
            (["Bearer invented first"], false), (["Bearer invented", "Bearer other"], false),
            (["Bearer " + new string('x', 8193)], false), (["Bearer inventé"], false),
        ];
        foreach ((string[] headers, bool candidate) in cases)
        {
            AppLoginResponse result = await ObserveAsync(Verify(), () =>
            {
                HttpResponseMessage response = Reply(HttpStatusCode.OK, null, headers);
                response.Content = new NeverReadContent();
                return response;
            });
            Assert.AreEqual(candidate ? AppLoginOutcome.InteractiveAssertionCandidate : AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
            Assert.IsNull(result.AssertionResponse);
        }
    }

    [TestMethod]
    public async Task UnexpectedHeaderConflictsAndIrrelevantBodiesAreNeverPromptsOrSuccess()
    {
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Accepted, HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized,
            HttpStatusCode.NoContent, HttpStatusCode.ServiceUnavailable })
        {
            AppLoginResponse result = await ObserveAsync(status == HttpStatusCode.Accepted ? Delivery() : Username(), () =>
            {
                var response = Reply(status, null, "Bearer invented.structure.only");
                response.Content = new NeverReadContent();
                return response;
            });
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
        }
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () => Reply(HttpStatusCode.OK, null, "Bearer invented.candidate"))).Outcome);
        Assert.AreEqual(AppLoginOutcome.RejectedCredentials, (await ObserveAsync(Username(), () => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        { Content = new NeverReadContent() })).Outcome);
        Assert.AreEqual(AppLoginOutcome.Denied, (await ObserveAsync(Verify(), () => new HttpResponseMessage(HttpStatusCode.Forbidden)
        { Content = new NeverReadContent() })).Outcome);
    }

    [TestMethod]
    public async Task InvalidConfiguredContextMixedAuthorizationAndPreCancellationRefuseBeforeSend()
    {
        using Handler handler = new((_, _) => throw new AssertFailedException("Refused input must not send."));
        using HttpClient http = new(handler);
        foreach (IdentityAssertionOptions options in new[] { new IdentityAssertionOptions(Guid.Empty, Origin, "/ignored"),
            new IdentityAssertionOptions(App, null!, "/ignored"), new IdentityAssertionOptions(App, " ", "/ignored"),
            new IdentityAssertionOptions(App, "https://identity.example.invalid?untrusted=1", "/ignored"),
            new IdentityAssertionOptions(App, "http://identity.example.invalid", "/ignored"),
            new IdentityAssertionOptions(App, "https://identity.example.invalid#untrusted", "/ignored") })
        {
            TargetInvocationException failure = Assert.ThrowsExactly<TargetInvocationException>(() => Client(http, options));
            Assert.IsTrue(failure.InnerException is ArgumentException or InvalidOperationException);
        }
        IAppLoginClient client = Client(http);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invented-existing");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.AuthenticateAsync(Delivery()));
        http.DefaultRequestHeaders.Authorization = null;
        http.DefaultRequestHeaders.TryAddWithoutValidation(Niobium.Identity.Constants.IDTokenHeaderKey, "invented-existing");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.AuthenticateAsync(Username()));
        http.DefaultRequestHeaders.Remove(Niobium.Identity.Constants.IDTokenHeaderKey);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => client.AuthenticateAsync(Delivery(), canceled.Token));
        Assert.AreEqual(0, handler.Calls);
    }

    private sealed class BlockingContent(TaskCompletionSource entered) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new AssertFailedException("The deprecated noncancelable copy path must not be used.");
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task CallerCancellationAndExistingShorterDeadlineDuringPromptReadAreNotOutcomes()
    {
        foreach (bool caller in new[] { true, false })
        {
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using BlockingContent body = new(entered);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using Handler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted) { Content = body }));
            using HttpClient http = new(handler) { Timeout = caller ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(250) };
            using CancellationTokenSource cts = new();
            Task<AppLoginResponse> pending = Client(http).AuthenticateAsync(Delivery(), cts.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (caller) cts.Cancel();
            try
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Fail("Cancellation/deadline cannot return a structural prompt.");
            }
            catch (OperationCanceledException error)
            {
                Assert.IsTrue(error.CancellationToken.IsCancellationRequested);
                Assert.AreEqual(caller, error.CancellationToken == cts.Token);
                Assert.AreEqual(caller ? "The interactive request was canceled." : "The interactive request deadline was reached.", error.Message);
            }
            Assert.AreEqual(1, handler.Calls);
        }
    }

    private sealed class FailedContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new IOException("invented private diagnostic, not an outcome"));
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("invented private diagnostic, not an outcome"));
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task FailedPromptBodyIsUnconfirmedNotARejectionAndDoesNotLeakDiagnostic()
    {
        using FailedContent body = new();
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using Handler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = body }));
        using HttpClient http = new(handler);
        InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Client(http).AuthenticateAsync(Username()));
        Assert.AreEqual("The interactive request transport was unconfirmed.", failure.Message);
        Assert.IsNull(failure.InnerException);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task ExplicitHostAuthorityEvenMatchingTheOriginIsNotAnInteractiveSelector()
    {
        using Handler handler = new((_, _) => throw new AssertFailedException("Explicit Host must not send."));
        using HttpClient http = new(handler);
        IAppLoginClient client = Client(http);
        foreach (string host in new[] { "identity.example.invalid", "other.example.invalid" })
        {
            http.DefaultRequestHeaders.Host = host;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => client.AuthenticateAsync(Delivery()));
        }
        Assert.AreEqual(0, handler.Calls);
    }

    [TestMethod]
    public async Task PositivePromptRequiresSingleExactJsonMediaLengthAndSupportedUtf8Metadata()
    {
        foreach (string charset in new[] { "utf-16", "ascii", "unknown" })
        {
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
            {
                var content = new StringContent(EmailPrompt, Encoding.UTF8, "application/json");
                content.Headers.ContentType!.CharSet = charset;
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
            })).Outcome);
        }
        Assert.AreEqual(AppLoginOutcome.DeliveryAccepted, (await ObserveAsync(Delivery(), () =>
        {
            var content = new StringContent(EmailPrompt, Encoding.UTF8, "application/json");
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=\"UTF-8\"");
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
        })).Outcome);
        foreach ((string field, string[] values) in new (string, string[])[]
        {
            ("Content-Type", ["application/json", "application/json"]),
            ("Content-Type", ["application/json; charset=utf-8; charset=utf-8"]),
            ("Content-Length", [Encoding.UTF8.GetByteCount(EmailPrompt).ToString(), Encoding.UTF8.GetByteCount(EmailPrompt).ToString()]),
            ("Content-Length", ["not-a-length"]),
        })
        {
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
            {
                var content = new StringContent(EmailPrompt, Encoding.UTF8, "application/json");
                content.Headers.Remove(field);
                Assert.IsTrue(content.Headers.TryAddWithoutValidation(field, values));
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
            })).Outcome);
        }
    }

    private sealed class ChangingPromptMetadata : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new AssertFailedException("Expected bounded cancelable response body copy.");
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(EmailPrompt), cancellationToken);
            Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task PromptRechecksKnownMediaAndLengthEvidenceAfterCompletedBuffer()
    {
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
        {
            var content = new ChangingPromptMetadata();
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
        })).Outcome);
        Assert.AreEqual(AppLoginOutcome.DeliveryAccepted, (await ObserveAsync(Delivery(), () =>
        {
            var content = new UnknownLengthContent(Encoding.UTF8.GetBytes(EmailPrompt));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = content };
        })).Outcome);
    }

    private sealed class PromptWithContradictoryTrailer(HttpResponseMessage owner) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new AssertFailedException("Expected a cancelable response body copy.");
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(EmailPrompt), cancellationToken);
            Assert.IsTrue(owner.TrailingHeaders.TryAddWithoutValidation(Niobium.Identity.Constants.IDTokenHeaderKey, "invented-conflict"));
        }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task ScalarHeaderOrObservedPromptTrailerCannotCoexistWithTypedOutcome()
    {
        foreach (bool contentHeader in new[] { false, true })
        {
            AppLoginResponse result = await ObserveAsync(Verify(), () =>
            {
                HttpResponseMessage response = Reply(HttpStatusCode.OK, null, "Bearer invented.structure");
                response.Content = new NeverReadContent();
                HttpHeaders headers = contentHeader ? response.Content.Headers : response.Headers;
                Assert.IsTrue(headers.TryAddWithoutValidation(Niobium.Identity.Constants.IDTokenHeaderKey, "invented-conflict"));
                return response;
            });
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, result.Outcome);
        }
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Accepted);
            response.Content = new PromptWithContradictoryTrailer(response);
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return response;
        })).Outcome);
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, (await ObserveAsync(Delivery(), () =>
        {
            var response = Reply(HttpStatusCode.Accepted, EmailPrompt);
            Assert.IsTrue(response.Headers.TryAddWithoutValidation(Niobium.Identity.Constants.IDTokenHeaderKey, "invented-conflict"));
            return response;
        })).Outcome);
    }

    [TestMethod]
    public async Task UnrelatedCancellationAndKnownSendFailuresAreSanitizedTransportUncertainty()
    {
        using CancellationTokenSource unrelated = new();
        unrelated.Cancel();
        foreach (Exception raw in new Exception[] { new OperationCanceledException("invented diagnostic", unrelated.Token),
            new HttpRequestException("invented diagnostic"), new IOException("invented diagnostic"),
            new InvalidOperationException("invented diagnostic"), new InvalidDataException("invented diagnostic"),
            new FormatException("invented diagnostic"), new NotSupportedException("invented diagnostic"),
            new Exception("invented diagnostic") })
        {
            using Handler handler = new((_, _) => Task.FromException<HttpResponseMessage>(raw));
            using HttpClient http = new(handler);
            InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Client(http).AuthenticateAsync(Delivery()));
            Assert.AreEqual("The interactive request transport was unconfirmed.", failure.Message);
            Assert.IsNull(failure.InnerException);
            Assert.AreEqual(1, handler.Calls);
        }
    }

    private sealed class CancelThenOrdinaryFailureContent(CancellationTokenSource? caller) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new AssertFailedException("Expected cancelable bounded copy.");
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (caller is not null)
                caller.Cancel();
            else
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
                catch (OperationCanceledException) { }
            }
            throw new FormatException("invented raw simultaneous failure");
        }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task PositiveCallerCancellationWinsOverConcurrentNonCancellationSendFailure()
    {
        using CancellationTokenSource caller = new();
        using Handler handler = new((_, _) =>
        {
            caller.Cancel();
            return Task.FromException<HttpResponseMessage>(new HttpRequestException("invented concurrent raw failure"));
        });
        using HttpClient http = new(handler);
        OperationCanceledException failure = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => Client(http).AuthenticateAsync(Delivery(), caller.Token));
        Assert.AreEqual(caller.Token, failure.CancellationToken);
        Assert.AreEqual("The interactive request was canceled.", failure.Message);
        Assert.IsNull(failure.InnerException);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task PositiveCallerAndOwnedDeadlineWinOverConcurrentOrdinaryBodyFailure()
    {
        foreach (bool useCaller in new[] { true, false })
        {
            using CancellationTokenSource caller = new();
            using CancelThenOrdinaryFailureContent body = new(useCaller ? caller : null);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using Handler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted) { Content = body }));
            using HttpClient http = new(handler) { Timeout = useCaller ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(250) };
            OperationCanceledException failure = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
                () => Client(http).AuthenticateAsync(Delivery(), caller.Token).WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.AreEqual(useCaller, failure.CancellationToken == caller.Token);
            Assert.IsTrue(failure.CancellationToken.IsCancellationRequested);
            Assert.AreEqual(useCaller ? "The interactive request was canceled." : "The interactive request deadline was reached.", failure.Message);
            Assert.IsNull(failure.InnerException);
            Assert.AreEqual(1, handler.Calls);
        }
    }

    private sealed class UnexpectedFailureContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new FormatException("invented raw unfamiliar content failure"));
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.FromException(new FormatException("invented raw unfamiliar content failure"));
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [TestMethod]
    public async Task UnexpectedOrdinaryBodyFailureIsFixedUncertaintyNotRawDiagnostic()
    {
        using UnexpectedFailureContent body = new();
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using Handler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted) { Content = body }));
        using HttpClient http = new(handler);
        InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Client(http).AuthenticateAsync(Delivery()));
        Assert.AreEqual("The interactive request transport was unconfirmed.", failure.Message);
        Assert.IsNull(failure.InnerException);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task ExistingScalarClientsRetainConfiguredWireAndExistingHeaderBehavior()
    {
        foreach (bool email in new[] { false, true })
        foreach (string[] headers in new[] { new[] { "Bearer synthetic-assertion" }, new[] { "Bearer synthetic-assertion", "Bearer duplicate" },
            new[] { "Basic invented" }, new[] { "Bearer " + new string('a', 8193) }, Array.Empty<string>() })
        {
            using Handler handler = new((message, _) =>
            {
                Assert.AreEqual(HttpMethod.Post, message.Method);
                Assert.AreEqual(Origin + "/legacy-only", message.RequestUri!.AbsoluteUri);
                Assert.AreEqual("Basic", message.Headers.Authorization?.Scheme);
                Assert.IsTrue(message.Headers.CacheControl?.NoStore == true);
                return Task.FromResult(Reply(HttpStatusCode.OK, null, headers));
            });
            using HttpClient http = new(handler);
            var options = new IdentityAssertionOptions(App, Origin, "/legacy-only");
            AccessTokenResponse result = email
                ? await new VerifiedEmailChallengeClient(http, options).RedeemAsync(new(Email, new Guid("22222222-2222-4222-8222-222222222222"), "00010203"))
                : await new PasswordIdentityAssertionClient(http, options).AuthenticateAsync(new(User, Password));
            Assert.AreEqual(headers.SequenceEqual(["Bearer synthetic-assertion"]) ? "synthetic-assertion" : null, result.Token);
            Assert.AreEqual(1, handler.Calls);
        }
    }
}
