using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.Platform.Profile;
using Niobium.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using System.Security.Claims;
using Niobium.Profile;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class AuthoritativeProfileTests
{
    private static readonly Guid tenant = Guid.Parse("ca837d29-ff7b-42b8-86a2-ad13994675a4");
    private static readonly Guid subject = Guid.Parse("ce98a0f7-a29d-4ece-91ed-0d4030127481");

    [TestMethod]
    public async Task AuthoritativeReadKeepsSuccessfulRepresentationFreshnessAndExactIdentity()
    {
        FixtureHandler handler = new();
        FixtureService service = Create(handler);
        handler.Response = () => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new FixtureProfile { PartitionKey = tenant, RowKey = subject, Name = "synthetic" }));
        ProfileReadResult<FixtureProfile> found = await service.ReadAuthoritativeAsync(tenant, subject);
        Assert.AreEqual(ProfileOutcome.Found, found.Outcome);
        Assert.AreEqual("synthetic", found.Profile!.Name);
        handler.Response = () => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new FixtureProfile { PartitionKey = tenant, RowKey = Guid.NewGuid() }));
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => Json(HttpStatusCode.OK, $$$"""{"partitionKey":"{{{tenant}}}","PartitionKey":"{{{tenant}}}","rowKey":"{{{subject}}}"}""");
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        foreach (bool aged in new[] { false, true })
        {
            handler.Response = () =>
            {
                var response = Json(HttpStatusCode.OK, JsonSerializer.Serialize(new FixtureProfile { PartitionKey = tenant, RowKey = subject }));
                if (aged) response.Headers.Age = TimeSpan.FromSeconds(5);
                else response.Headers.CacheControl = null;
                return response;
            };
            Assert.AreEqual(ProfileOutcome.Unavailable, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        }
        Assert.AreEqual(5, handler.Requests);
        Assert.IsTrue(handler.SawNoStore);
        Assert.AreEqual("/profile/" + tenant.ToString("D") + "/" + subject.ToString("D"), handler.LastUri!.AbsolutePath);
    }

    [TestMethod]
    public async Task ReceivedHttp404And409AreClassifiedWithoutReadingErrorBodyOrProbing()
    {
        FixtureHandler handler = new();
        FixtureService authoritative = Create(handler);
        LegacyRequestFixture legacy = new(handler, OptionsFor("profile.fixture.invalid", "fixture"));
        foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.Conflict })
        {
            foreach (int variant in Enumerable.Range(0, 5))
            {
                handler.Response = () =>
                {
                    HttpResponseMessage response = new(status);
                    switch (variant)
                    {
                        case 1: response.Headers.Add("Niobium-Profile", status == HttpStatusCode.NotFound ? "missing" : "ambiguous");
                            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true }; break;
                        case 2: response.Content = new StringContent("<html>not a Profile</html>", Encoding.UTF8, "text/html"); break;
                        case 3: response.Headers.Add("Niobium-Profile", new[] { "ambiguous", "missing" });
                            response.Headers.Age = TimeSpan.FromSeconds(5); break;
                        case 4: response.Content = new UnreadableErrorContent(); break;
                    }
                    return response;
                };
                int requests = handler.Requests;
                Assert.AreEqual(status == HttpStatusCode.NotFound ? ProfileOutcome.Missing : ProfileOutcome.Conflict,
                    (await authoritative.ReadAuthoritativeAsync(tenant, subject)).Outcome);
                Assert.AreEqual(requests + 1, handler.Requests);
                Assert.IsTrue(handler.SawNoStore);
                Assert.AreEqual(HttpMethod.Get, handler.LastMethod);
                if (status == HttpStatusCode.NotFound)
                    Assert.IsNull(await legacy.RetrieveAsync(tenant, subject, forceRefresh: true));
                else
                    await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => legacy.RetrieveAsync(tenant, subject, forceRefresh: true));
                Assert.AreEqual(requests + 2, handler.Requests);
                Assert.AreEqual(HttpMethod.Get, handler.LastMethod);
                Assert.IsNull(handler.LastBody);
            }
        }
    }

    [TestMethod]
    public async Task ResponseFailuresOrNoResponseNeverBecomeHttp404Absence()
    {
        FixtureHandler handler = new();
        FixtureService authoritative = Create(handler);
        LegacyRequestFixture legacy = new(handler, OptionsFor("profile.fixture.invalid", "fixture"));
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.ServiceUnavailable })
        {
            handler.Response = () => new(status) { Content = new UnreadableErrorContent() };
            Assert.AreEqual(status == HttpStatusCode.ServiceUnavailable ? ProfileOutcome.Unavailable : ProfileOutcome.AccessDenied,
                (await authoritative.ReadAuthoritativeAsync(tenant, subject)).Outcome);
            await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => legacy.RetrieveAsync(tenant, subject));
        }
        // An exception mentioning a status is not an actually received HTTP response.
        handler.Response = () => throw new HttpRequestException("synthetic no response", null, HttpStatusCode.NotFound);
        Assert.AreEqual(ProfileOutcome.Unavailable, (await authoritative.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => legacy.RetrieveAsync(tenant, subject));
        using CancellationTokenSource caller = new();
        handler.Response = () => { caller.Cancel(); throw new OperationCanceledException(caller.Token); };
        await Assert.ThrowsAsync<OperationCanceledException>(() => legacy.RetrieveAsync(tenant, subject, cancellationToken: caller.Token));
    }

    [TestMethod]
    public async Task OrdinarySuccessfulReadRetainsConfiguredContentLimitAndWholeReadTimeout()
    {
        FixtureHandler handler = new();
        var options = OptionsFor("profile.fixture.invalid", "fixture");
        LegacyRequestFixture limited = new(handler, options, responseLimit: 32);
        handler.Response = () => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new FixtureProfile { PartitionKey = tenant, RowKey = subject, Name = "fixture" }));
        await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => limited.RetrieveAsync(tenant, subject));
        var legacy = new LegacyRequestFixture(handler, options, timeout: TimeSpan.FromMilliseconds(200));
        handler.Response = () => new(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody()) };
        await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => legacy.RetrieveAsync(tenant, subject));
        Assert.AreEqual(2, handler.Requests);
    }

    [TestMethod]
    public async Task OrdinarySuccessfulReadRefusesPrebufferedOrUnknownLengthBodyBeyondLimit()
    {
        FixtureHandler handler = new();
        var options = OptionsFor("profile.fixture.invalid", "fixture");
        byte[] json = Encoding.UTF8.GetBytes("{\"Name\":\"" + new string('x', 40) + "\"}");
        var limited = new LegacyRequestFixture(handler, options, responseLimit: json.Length - 1);
        var prebuffered = new ByteArrayContent(json);
        prebuffered.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        await prebuffered.LoadIntoBufferAsync();
        handler.Response = () => new(HttpStatusCode.OK) { Content = prebuffered };
        await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => limited.RetrieveAsync(tenant, subject));
        handler.Response = () => new(HttpStatusCode.OK) { Content = new StreamContent(new ChunkedBody(json)) };
        await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => limited.RetrieveAsync(tenant, subject));
        var exact = new LegacyRequestFixture(handler, options, responseLimit: json.Length);
        Assert.AreEqual(new string('x', 40), (await exact.RetrieveAsync(tenant, subject))!.Name);
    }

    [TestMethod]
    public async Task OrdinarySuccessfulReadKeepsDeclaredAndPostTranscodeByteLimits()
    {
        FixtureHandler handler = new();
        var options = OptionsFor("profile.fixture.invalid", "fixture");
        string name = new('é', 20);
        string json = "{\"Name\":\"" + name + "\"}";
        byte[] latin1 = Encoding.Latin1.GetBytes(json);
        int decodedLength = Encoding.UTF8.GetByteCount(json);
        Assert.IsTrue(latin1.Length < decodedLength);
        handler.Response = () =>
        {
            HttpContent content = new StreamContent(new ChunkedBody(latin1));
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=\"iso-8859-1\"");
            return new(HttpStatusCode.OK) { Content = content };
        };
        var limited = new LegacyRequestFixture(handler, options, responseLimit: latin1.Length);
        await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => limited.RetrieveAsync(tenant, subject));
        var exact = new LegacyRequestFixture(handler, options, responseLimit: decodedLength);
        Assert.AreEqual(name, (await exact.RetrieveAsync(tenant, subject))!.Name);
        // The declared raw content check remains even where transcoding would reduce bytes.
        handler.Response = () => new(HttpStatusCode.OK) { Content = new StringContent("{\"Name\":\"fixture\"}", Encoding.Unicode, "application/json") };
        await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => new LegacyRequestFixture(handler, options,
            responseLimit: Encoding.UTF8.GetByteCount("{\"Name\":\"fixture\"}")).RetrieveAsync(tenant, subject));
    }

    [TestMethod]
    public async Task OversizedMalformedAndUnexpectedContentAreNotAuthoritativeAbsence()
    {
        FixtureHandler handler = new();
        FixtureService service = Create(handler);
        handler.Response = () => Json(HttpStatusCode.OK, new string('x', 1024 * 1024 + 1));
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => Json(HttpStatusCode.OK, "{");
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () =>
        {
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StringContent("fixture") };
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            return response;
        };
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.AreEqual(ProfileOutcome.Unavailable, (await service.ReadAuthoritativeAsync(tenant, subject)).Outcome);
    }

    [TestMethod]
    public async Task ConditionalCreateUsesOneAttemptAndReturnsOnlyConfirmedReceipt()
    {
        FixtureHandler handler = new();
        FixtureService service = Create(handler);
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.Created);
        Assert.AreEqual(ProfileOutcome.Created, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        Assert.AreEqual(ProfileOutcome.Conflict, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        handler.Response = () => new HttpResponseMessage(HttpStatusCode.OK);
        Assert.AreEqual(ProfileOutcome.Uncertain, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        handler.Response = () => throw new HttpRequestException("synthetic lost response");
        Assert.AreEqual(ProfileOutcome.Uncertain, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        Assert.IsTrue(handler.SawConditional);
        Assert.IsTrue(handler.SawNoStore);
        Assert.AreEqual(4, handler.Requests);
    }

    [TestMethod]
    public async Task ConditionalCreateRejectsPayloadIdentitySubstitutionBeforeSending()
    {
        FixtureHandler handler = new() { Response = () => new HttpResponseMessage(HttpStatusCode.Created) };
        FixtureService service = Create(handler);
        Assert.AreEqual(ProfileOutcome.Rejected, await service.CreateIfAbsentAsync(tenant, subject,
            new { partitionKey = Guid.NewGuid(), rowKey = subject }));
        Assert.AreEqual(0, handler.Requests);
    }

    [TestMethod]
    public async Task RegistrationSpellingIsExplicitAndPreservesExistingDefaultAndAttributes()
    {
        FixtureHandler handler = new() { Response = () => new HttpResponseMessage(HttpStatusCode.Created) };
        IAuthoritativeProfileService<FixtureProfile> service = Create(handler);
        RegistrationFixture value = new() { LegalName = "synthetic", ExternalName = "fixture" };
        // The legacy call (including an explicit default cancellation argument) remains unambiguous.
        Assert.AreEqual(ProfileOutcome.Created, await service.CreateIfAbsentAsync(tenant, subject, value, default));
        using (JsonDocument web = JsonDocument.Parse(handler.LastBody!))
        {
            Assert.IsTrue(web.RootElement.TryGetProperty("legalName", out _));
            Assert.IsFalse(web.RootElement.TryGetProperty("LegalName", out _));
            Assert.AreEqual("fixture", web.RootElement.GetProperty("ExplicitAlias").GetString());
        }
        Assert.AreEqual(ProfileOutcome.Created, await service.CreateIfAbsentAsync(tenant, subject, value,
            ProfileRegistrationFieldNames.DeclaredMemberNames, CancellationToken.None));
        Assert.AreEqual(JsonSerializer.Serialize(value, JsonSerializerOptions.Default), handler.LastBody);
        using (JsonDocument declared = JsonDocument.Parse(handler.LastBody!))
        {
            Assert.IsTrue(declared.RootElement.TryGetProperty("LegalName", out _));
            Assert.IsFalse(declared.RootElement.TryGetProperty("legalName", out _));
            Assert.AreEqual("fixture", declared.RootElement.GetProperty("ExplicitAlias").GetString());
        }
        Assert.AreEqual(2, handler.Requests);
        Assert.IsTrue(handler.SawConditional);
        Assert.IsTrue(handler.SawNoStore);
    }

    [TestMethod]
    public async Task UnsupportedNamingAndDuplicateRegistrationFieldsAreRejectedBeforeCredentialOrSubmission()
    {
        FixtureHandler handler = new() { Response = () => new HttpResponseMessage(HttpStatusCode.Created) };
        FixtureService service = new(handler, OptionsFor("profile.fixture.invalid", "fixture"));
        Assert.AreEqual(ProfileOutcome.Rejected, await service.CreateIfAbsentAsync(tenant, subject, new { Name = "fixture" },
            (ProfileRegistrationFieldNames)99, CancellationToken.None));
        foreach (ProfileRegistrationFieldNames format in Enum.GetValues<ProfileRegistrationFieldNames>())
        {
            Dictionary<string, object> duplicates = new(StringComparer.Ordinal) { ["Name"] = "a", ["name"] = "b" };
            Assert.AreEqual(ProfileOutcome.Rejected, await service.CreateIfAbsentAsync(tenant, subject, duplicates, format, CancellationToken.None));
            using JsonDocument exactDuplicates = JsonDocument.Parse("""{"Name":"a","Name":"a"}""");
            Assert.AreEqual(ProfileOutcome.Rejected, await service.CreateIfAbsentAsync(tenant, subject, exactDuplicates, format, CancellationToken.None));
            using JsonDocument unknownDuplicates = JsonDocument.Parse("""{"Name":"a","x":"b","X":null}""");
            Assert.AreEqual(ProfileOutcome.Rejected, await service.CreateIfAbsentAsync(tenant, subject, unknownDuplicates, format, CancellationToken.None));
        }
        Assert.AreEqual(0, handler.Requests);
        Assert.AreEqual(0, service.CredentialCalls);
        IAuthoritativeProfileService<FixtureProfile> legacy = new LegacyAuthoritativeContract();
        Assert.AreEqual(ProfileOutcome.Created, await legacy.CreateIfAbsentAsync(tenant, subject, new { Name = "fixture" },
            ProfileRegistrationFieldNames.CamelCase, CancellationToken.None));
        Assert.AreEqual(ProfileOutcome.Rejected, await legacy.CreateIfAbsentAsync(tenant, subject, new { Name = "fixture" },
            ProfileRegistrationFieldNames.DeclaredMemberNames, CancellationToken.None));
        Assert.AreEqual(1, ((LegacyAuthoritativeContract)legacy).Calls);
    }

    [TestMethod]
    public async Task BothProfileReadsRejectAmbiguousKnownUnknownOrExactDuplicateFields()
    {
        FixtureHandler handler = new();
        FixtureService authoritative = Create(handler);
        LegacyRequestFixture legacy = new(handler, OptionsFor("profile.fixture.invalid", "fixture"));
        foreach (string fields in new[] { "\"Name\":\"a\",\"name\":\"b\"", "\"Name\":\"same\",\"Name\":\"same\"", "\"Ignored\":1,\"ignored\":null" })
        {
            handler.Response = () => Json(HttpStatusCode.OK, $$$"""{"PartitionKey":"{{{tenant}}}","RowKey":"{{{subject}}}",{{{fields}}}}""");
            Assert.AreEqual(ProfileOutcome.InvalidResponse, (await authoritative.ReadAuthoritativeAsync(tenant, subject)).Outcome);
            Niobium.ApplicationException failure = await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => legacy.RetrieveAsync(tenant, subject));
            Assert.AreEqual(InternalError.InternalServerError, failure.ErrorCode);
            Assert.IsNull(failure.InnerException);
        }
        foreach (string name in new[] { "Name", "name" })
        {
            handler.Response = () => Json(HttpStatusCode.OK, $$$"""{"PartitionKey":"{{{tenant}}}","RowKey":"{{{subject}}}","{{{name}}}":"fixture"}""");
            Assert.AreEqual("fixture", (await authoritative.ReadAuthoritativeAsync(tenant, subject)).Profile!.Name);
            Assert.AreEqual("fixture", (await legacy.RetrieveAsync(tenant, subject))!.Name);
        }
        handler.Response = () => Json(HttpStatusCode.OK, "null");
        Assert.IsNull(await legacy.RetrieveAsync(tenant, subject));
        Assert.AreEqual(ProfileOutcome.InvalidResponse, (await authoritative.ReadAuthoritativeAsync(tenant, subject)).Outcome);
    }

    [TestMethod]
    public async Task OrdinaryMergeKeepsCamelContractButDoesNotReportExplicitUnsuccessfulStatusAsSuccess()
    {
        FixtureHandler handler = new() { Response = () => new(HttpStatusCode.OK) };
        LegacyRequestFixture legacy = new(handler, OptionsFor("profile.fixture.invalid", "fixture"));
        FixtureProfile value = new() { PartitionKey = tenant, RowKey = subject, Name = "fixture" };
        await legacy.MergeAsync(tenant, subject, value);
        using (JsonDocument json = JsonDocument.Parse(handler.LastBody!))
            Assert.AreEqual("fixture", json.RootElement.GetProperty("name").GetString());
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Conflict, HttpStatusCode.PreconditionFailed, HttpStatusCode.ServiceUnavailable })
        {
            handler.Response = () => Json(status, """{"private":"synthetic-provider-detail"}""");
            Niobium.ApplicationException failure = await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => legacy.MergeAsync(tenant, subject, value));
            Assert.AreEqual((int)status, failure.ErrorCode);
            Assert.IsNull(failure.InnerException);
            Assert.IsFalse(failure.Message.Contains("synthetic-provider-detail", StringComparison.Ordinal));
        }
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Redirect, HttpStatusCode.NotModified, (HttpStatusCode)700 })
        {
            handler.Response = () => Json(status, """{"private":"synthetic-provider-detail"}""");
            Niobium.ApplicationException failure = await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() => legacy.MergeAsync(tenant, subject, value));
            Assert.AreEqual(InternalError.BadGateway, failure.ErrorCode);
            Assert.IsNull(failure.InnerException);
        }
        Assert.AreEqual(7, handler.Requests);
    }

    [TestMethod]
    public async Task OrdinaryMergeRejectsAmbiguousSerializedFieldsWithoutSending()
    {
        FixtureHandler handler = new() { Response = () => new(HttpStatusCode.OK) };
        AmbiguousMergeFixture legacy = new(handler, OptionsFor("profile.fixture.invalid", "fixture"));
        Niobium.ApplicationException failure = await Assert.ThrowsExactlyAsync<Niobium.ApplicationException>(() =>
            legacy.MergeAsync(tenant, subject, new AmbiguousProfile { PartitionKey = tenant, RowKey = subject }));
        Assert.AreEqual(InternalError.BadRequest, failure.ErrorCode);
        Assert.IsNull(failure.InnerException);
        Assert.AreEqual(0, handler.Requests);
    }

    [TestMethod]
    public async Task ConcurrentConditionalRequestsReturnOnlyOneCreationReceipt()
    {
        ConcurrentCreateHandler handler = new();
        ProfileOptions options = OptionsFor("profile.fixture.invalid", "fixture-resource");
        FixtureService service = new(handler, options);
        Task<ProfileOutcome>[] operations = [.. Enumerable.Range(0, 12).Select(i =>
            service.CreateIfAbsentAsync(tenant, subject, new { Name = $"synthetic-{i}" }))];
        ProfileOutcome[] results = await Task.WhenAll(operations);
        Assert.AreEqual(1, results.Count(r => r == ProfileOutcome.Created));
        Assert.AreEqual(11, results.Count(r => r == ProfileOutcome.Conflict));
        Assert.AreEqual(12, handler.Requests);
    }

    [TestMethod]
    public void AuthoritativeTransportIgnoresGenericFactoryAndHasNoAmbientHandlersOrCredentials()
    {
        ServiceCollection services = new();
        services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        Niobium.Profile.DependencyModule.AddProfile(services, options =>
        {
            options.ProfileServiceHost = "https://profile.fixture.invalid";
        }, testMode: true);
        services.AddSingleton<IHttpClientFactory>(new TrapFactory());
        using ServiceProvider provider = services.BuildServiceProvider();
        AuthoritativeProfileTransport transport = provider.GetRequiredService<AuthoritativeProfileTransport>();
        Assert.IsInstanceOfType<SocketsHttpHandler>(transport.Handler);
        SocketsHttpHandler sockets = (SocketsHttpHandler)transport.Handler;
        Assert.IsFalse(sockets.AllowAutoRedirect);
        Assert.IsFalse(sockets.UseCookies);
        Assert.IsFalse(sockets.PreAuthenticate);
        Assert.IsNull(sockets.Credentials);
        Assert.IsNull(sockets.DefaultProxyCredentials);
        using HttpClient client = transport.CreateClient();
        Assert.AreEqual("profile.fixture.invalid", client.BaseAddress!.Host);
        Assert.AreEqual(TimeSpan.FromSeconds(30), client.Timeout);
    }

    [TestMethod]
    public async Task BrowserPathRequiresBothSettersAndFixesFetchSecurityValues()
    {
        FixtureHandler handler = new() { Response = () => new HttpResponseMessage(HttpStatusCode.Created) };
        ProfileOptions options = OptionsFor("profile.fixture.invalid", "fixture-resource");
        FixtureService missing = new(handler, options, browser: true);
        Assert.AreEqual(ProfileOutcome.Unavailable, await missing.CreateIfAbsentAsync(tenant, subject, new { Name = "fixture" }));
        Assert.AreEqual(0, handler.Requests);

        Dictionary<string, object> values = new(StringComparer.Ordinal);
        bool streaming = false;
        options.SetBrowserAuthoritativeRequestOption = (_, name, value) => values.Add(name, value);
        options.SetBrowserAuthoritativeResponseStreaming = (_, enabled) => streaming = enabled;
        FixtureService browser = new(handler, options, browser: true);
        Assert.AreEqual(ProfileOutcome.Created, await browser.CreateIfAbsentAsync(tenant, subject, new { Name = "fixture" }));
        Assert.AreEqual("error", values["redirect"]);
        Assert.AreEqual("no-store", values["cache"]);
        Assert.AreEqual("omit", values["credentials"]);
        Assert.IsTrue(streaming);
        Assert.AreEqual(1, handler.Requests);

        options.SetBrowserAuthoritativeRequestOption = (request, _, _) => request.RequestUri = new Uri("https://unexpected.fixture.invalid");
        FixtureService unsafeSetter = new(handler, options, browser: true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => unsafeSetter.ReadAuthoritativeAsync(tenant, subject));
        Assert.AreEqual(1, handler.Requests);
    }

    [TestMethod]
    public async Task WholeDeadlineIncludesCredentialHeadersAndStalledSuccessBody()
    {
        ProfileOptions options = OptionsFor("profile.fixture.invalid", "fixture-resource");
        options.AuthoritativeTimeout = TimeSpan.FromMilliseconds(200);

        FixtureHandler handler = new();
        FixtureService credential = new(handler, options, stallCredential: true);
        Assert.AreEqual(ProfileOutcome.Unavailable, (await credential.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        Assert.AreEqual(ProfileOutcome.Unavailable, await credential.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
        Assert.AreEqual(0, handler.Requests);

        FixtureService stalled = new(new StalledHeaderHandler(), options);
        Assert.AreEqual(ProfileOutcome.Unavailable, (await stalled.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        Assert.AreEqual(ProfileOutcome.Uncertain, await stalled.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));

        handler.Response = () =>
        {
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody()) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            return response;
        };
        Assert.AreEqual(ProfileOutcome.Unavailable, (await new FixtureService(handler, options).ReadAuthoritativeAsync(tenant, subject)).Outcome);
    }

    [TestMethod]
    public async Task CallerCancellationOfReadRemainsCancellationAndLegacyConstructorCannotUseFactory()
    {
        ProfileOptions options = OptionsFor("profile.fixture.invalid", "fixture-resource");
        FixtureService service = new(new StalledHeaderHandler(), options);
        using CancellationTokenSource caller = new(TimeSpan.FromMilliseconds(100));
        try
        {
            _ = await service.ReadAuthoritativeAsync(tenant, subject, caller.Token);
            Assert.Fail("Caller cancellation must not become a service outcome.");
        }
        catch (OperationCanceledException)
        {
            Assert.IsTrue(caller.IsCancellationRequested);
        }
        LegacyFixture legacy = new(options);
        Assert.AreEqual(ProfileOutcome.Unavailable, (await legacy.ReadAuthoritativeAsync(tenant, subject)).Outcome);
        Assert.AreEqual(ProfileOutcome.Unavailable, await legacy.CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }));
    }

    [TestMethod]
    public async Task CancelledSubmissionIsUncertainAndNoSecondRequestIsIssued()
    {
        using CancellationTokenSource cancellation = new();
        FixtureHandler handler = new()
        {
            Response = () => { cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token); },
        };
        Assert.AreEqual(ProfileOutcome.Uncertain, await Create(handler).CreateIfAbsentAsync(tenant, subject, new { Name = "synthetic" }, cancellation.Token));
        Assert.AreEqual(1, handler.Requests);
    }

    [TestMethod]
    public void ExplicitWorkloadIdentitySelectsManagedAndFederatedIdentityWithoutDeveloperFallback()
    {
        ProfileOptions configured = OptionsFor("profile.fixture.invalid", "fixture-resource");
        configured.TestMode = true;
        configured.WorkloadIdentityClientId = "b708f1a0-329d-4cc4-9879-c5ead7f7e740";
        DefaultAzureCredentialOptions selected = ProfileWorkloadTokenSource.CredentialOptions(configured);
        Assert.AreEqual(configured.WorkloadIdentityClientId, selected.ManagedIdentityClientId);
        Assert.AreEqual(configured.WorkloadIdentityClientId, selected.WorkloadIdentityClientId);
        Assert.IsTrue(selected.ExcludeEnvironmentCredential);
        Assert.IsTrue(selected.ExcludeVisualStudioCredential && selected.ExcludeVisualStudioCodeCredential);
        Assert.IsTrue(selected.ExcludeAzureCliCredential && selected.ExcludeAzurePowerShellCredential && selected.ExcludeAzureDeveloperCliCredential);
        Assert.IsTrue(selected.ExcludeInteractiveBrowserCredential && selected.ExcludeBrokerCredential);
        Assert.IsFalse(selected.ExcludeManagedIdentityCredential);
        Assert.IsFalse(selected.ExcludeWorkloadIdentityCredential);
    }

    [TestMethod]
    public async Task SeparateWorkloadAuthoritySourcesNeverReuseTokens()
    {
        ProfileOptions a = OptionsFor("a.fixture.invalid", "a-resource");
        ProfileOptions b = OptionsFor("b.fixture.invalid", "b-resource");
        TokenFixture first = new("synthetic-a");
        TokenFixture second = new("synthetic-b");
        ProfileWorkloadTokenSource one = new(a, first);
        ProfileWorkloadTokenSource two = new(b, second);
        Assert.AreEqual("synthetic-a", await one.GetAsync(new Uri(a.ProfileServiceHost), a.ProfileAppID, default));
        Assert.AreEqual("synthetic-b", await two.GetAsync(new Uri(b.ProfileServiceHost), b.ProfileAppID, default));
        CollectionAssert.AreEqual(new[] { "api://a-resource/.default" }, first.Scopes);
        CollectionAssert.AreEqual(new[] { "api://b-resource/.default" }, second.Scopes);
        await Assert.ThrowsExactlyAsync<ApplicationException>(() => one.GetAsync(new Uri(b.ProfileServiceHost), b.ProfileAppID, default));
        await Assert.ThrowsExactlyAsync<ApplicationException>(() => one.GetAsync(new Uri(a.ProfileServiceHost), b.ProfileAppID, default));
        Assert.AreEqual(1, first.Requests);
        Assert.AreEqual(1, second.Requests);
    }

    [TestMethod]
    public async Task ActualHostRegistrationsDoNotShareWorkloadAuthorityAndPreserveLegacyService()
    {
        HostApplicationBuilder Make(string host)
        {
            HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Development" });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ProfileOptions:ProfileServiceHost"] = "https://" + host,
                ["ProfileOptions:ProfileAppID"] = host,
            });
            Niobium.Platform.Profile.DependencyModule.AddProfile(builder, useServicePrincipalAuthentication: true);
            return builder;
        }
        using IHost one = Make("first.fixture.invalid").Build();
        using IHost two = Make("second.fixture.invalid").Build();
        Assert.AreNotSame(one.Services.GetRequiredService<ProfileWorkloadTokenSource>(), two.Services.GetRequiredService<ProfileWorkloadTokenSource>());
        Assert.IsInstanceOfType<ServicePrincipalProfileService<FixtureProfile>>(one.Services.GetRequiredService<IProfileService<FixtureProfile>>());
        Assert.IsInstanceOfType<ServicePrincipalProfileService<FixtureProfile>>(two.Services.GetRequiredService<IAuthoritativeProfileService<FixtureProfile>>());
        using HttpClient first = one.Services.GetRequiredService<AuthoritativeProfileTransport>().CreateClient();
        using HttpClient second = two.Services.GetRequiredService<AuthoritativeProfileTransport>().CreateClient();
        Assert.AreEqual("first.fixture.invalid", first.BaseAddress!.Host);
        Assert.AreEqual("second.fixture.invalid", second.BaseAddress!.Host);
        await Task.CompletedTask;
    }

    [TestMethod]
    public void LegacyChannelAndPlatformResolutionDoNotConstructAuthoritativeTransport()
    {
        ServiceCollection channel = new();
        channel.AddSingleton<IAuthenticator>(new UnauthenticatedFixture());
        Niobium.Channel.Profile.DependencyModule.AddProfile(channel, profile =>
        {
            profile.ProfileServiceHost = "https://channel.fixture.invalid";
        }, testMode: true);
        channel.AddSingleton<AuthoritativeProfileTransport>(_ => throw new InvalidOperationException("Authoritative transport not available."));
        using ServiceProvider channelHost = channel.BuildServiceProvider();
        Assert.IsInstanceOfType<Niobium.Channel.Profile.ChannelProfileService<FixtureProfile>>(
            channelHost.GetRequiredService<IProfileService<FixtureProfile>>());

        HostApplicationBuilder host = Host.CreateApplicationBuilder();
        host.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ProfileOptions:ProfileServiceHost"] = "https://platform.fixture.invalid",
            ["ProfileOptions:ProfileAppID"] = "fixture",
        });
        Niobium.Platform.Profile.DependencyModule.AddProfile(host, useServicePrincipalAuthentication: true);
        host.Services.AddSingleton<AuthoritativeProfileTransport>(_ => throw new InvalidOperationException("Authoritative transport not available."));
        using IHost platformHost = host.Build();
        Assert.IsInstanceOfType<ServicePrincipalProfileService<FixtureProfile>>(
            platformHost.Services.GetRequiredService<IProfileService<FixtureProfile>>());
    }

    [TestMethod]
    public async Task InvalidEndpointCannotSelectAnAuthorityOrSendCredentials()
    {
        FixtureHandler handler = new();
        ProfileOptions options = OptionsFor("a.fixture.invalid", "a-resource");
        options.ProfileServiceEndpoint = "//other.fixture.invalid";
        FixtureService service = new(handler, options);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.ReadAuthoritativeAsync(tenant, subject));
        Assert.AreEqual(0, handler.Requests);
    }

    private static FixtureService Create(FixtureHandler handler)
    {
        ProfileOptions options = OptionsFor("profile.fixture.invalid", "fixture-resource");
        return new FixtureService(handler, options);
    }

    private static ProfileOptions OptionsFor(string host, string resource) => new()
    {
        ProfileServiceHost = "https://" + host,
        ProfileAppID = resource,
        ProfileServiceEndpoint = "/profile",
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string value)
    {
        HttpResponseMessage response = new(status) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
        response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return response;
    }

    private sealed class FixtureService(HttpMessageHandler handler, ProfileOptions options, bool stallCredential = false, bool browser = false)
        : GenericProfileService<FixtureProfile>(new TrapFactory(), Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<GenericProfileService<FixtureProfile>>.Instance, new AuthoritativeProfileTransport(options, handler, browser))
    {
        public int CredentialCalls { get; private set; }
        protected override async Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
        {
            CredentialCalls++;
            if (stallCredential)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token");
            return httpClient;
        }
    }

    private sealed class RegistrationFixture
    {
        public required string LegalName { get; init; }
        [JsonPropertyName("ExplicitAlias")]
        public required string ExternalName { get; init; }
    }

    private sealed class LegacyAuthoritativeContract : IAuthoritativeProfileService<FixtureProfile>
    {
        public int Calls { get; private set; }
        public Task<ProfileReadResult<FixtureProfile>> ReadAuthoritativeAsync(Guid tenant, Guid user, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<ProfileOutcome> CreateIfAbsentAsync<TRegistration>(Guid tenant, Guid user, TRegistration registration,
            CancellationToken cancellationToken = default) where TRegistration : class
        {
            Calls++;
            return Task.FromResult(ProfileOutcome.Created);
        }
    }

    private sealed class LegacyRequestFixture(FixtureHandler handler, ProfileOptions options, TimeSpan? timeout = null, long? responseLimit = null)
        : GenericProfileService<FixtureProfile>(new FixtureFactory(handler, timeout, responseLimit), Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<GenericProfileService<FixtureProfile>>.Instance)
    {
        protected override Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
        {
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token");
            return Task.FromResult<HttpClient?>(httpClient);
        }
    }

    private sealed class AmbiguousMergeFixture(FixtureHandler handler, ProfileOptions options)
        : GenericProfileService<AmbiguousProfile>(new FixtureFactory(handler), Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<GenericProfileService<AmbiguousProfile>>.Instance)
    {
        protected override Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
        {
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token");
            return Task.FromResult<HttpClient?>(httpClient);
        }
    }

    [JsonConverter(typeof(AmbiguousProfileConverter))]
    private sealed class AmbiguousProfile : IProfile
    {
        public Guid PartitionKey { get; set; }
        public Guid RowKey { get; set; }
        public DateTimeOffset? Timestamp { get; set; }
        public string? ETag { get; set; }
    }

    private sealed class AmbiguousProfileConverter : JsonConverter<AmbiguousProfile>
    {
        public override AmbiguousProfile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, AmbiguousProfile value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("Name", "fixture");
            writer.WriteString("name", "fixture");
            writer.WriteEndObject();
        }
    }

    private sealed class FixtureFactory(FixtureHandler handler, TimeSpan? timeout = null, long? responseLimit = null) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            HttpClient client = new(handler, disposeHandler: false) { BaseAddress = new Uri("https://profile.fixture.invalid") };
            if (timeout.HasValue) client.Timeout = timeout.Value;
            if (responseLimit.HasValue) client.MaxResponseContentBufferSize = responseLimit.Value;
            return client;
        }
    }

    private sealed class LegacyFixture(ProfileOptions options)
        : GenericProfileService<FixtureProfile>(new TrapFactory(), Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<GenericProfileService<FixtureProfile>>.Instance)
    {
        protected override Task<HttpClient?> ConfigureHttpClientAsync(HttpClient httpClient, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Legacy transport must not be selected for authoritative operations.");
    }

    private sealed class TrapFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Unverified generic HTTP factory must not be used.");
    }

    private sealed class StalledHeaderHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Synthetic request unexpectedly finished.");
        }
    }

    private sealed class StalledBody : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ChunkedBody(byte[] bytes) : Stream
    {
        private int offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int start, int count) => Read(buffer.AsSpan(start, count));
        public override int Read(Span<byte> buffer)
        {
            int count = Math.Min(Math.Min(buffer.Length, 7), bytes.Length - offset);
            bytes.AsSpan(offset, count).CopyTo(buffer);
            offset += count;
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class UnreadableErrorContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => throw new InvalidOperationException("The received error body must not be read.");
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Response { get; set; } = () => new(HttpStatusCode.ServiceUnavailable);
        public int Requests { get; private set; }
        public bool SawConditional { get; private set; }
        public bool SawNoStore { get; private set; }
        public Uri? LastUri { get; private set; }
        public HttpMethod? LastMethod { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastUri = request.RequestUri;
            LastMethod = request.Method;
            SawNoStore = request.Headers.CacheControl?.NoStore == true && request.Headers.CacheControl?.NoCache == true;
            SawConditional = request.Headers.IfNoneMatch.Any(item => item == EntityTagHeaderValue.Any);
            Assert.AreEqual("synthetic-token", request.Headers.Authorization?.Parameter);
            LastBody = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return Response();
        }
    }

    private sealed class ConcurrentCreateHandler : HttpMessageHandler
    {
        private int requests;
        public int Requests => requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.IsTrue(request.Headers.IfNoneMatch.Any(item => item == EntityTagHeaderValue.Any));
            int sequence = Interlocked.Increment(ref requests);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return new(sequence == 1 ? HttpStatusCode.Created : HttpStatusCode.PreconditionFailed);
        }
    }

    private sealed class UnauthenticatedFixture : IAuthenticator
    {
        public JsonWebToken? IDToken => null;
        public JsonWebToken? AccessToken => null;
        public Task<bool> GetAuthenticateStatus(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IEnumerable<Claim>?> GetClaimsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<LoginResult> LoginAsync(string scheme, string identity, string? credential, bool remember, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task LogoutAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> RetrieveResourceTokenAsync(ResourceType type, string resource, string? partition = null, string? id = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TokenFixture(string token) : TokenCredential
    {
        public string[] Scopes { get; private set; } = [];
        public int Requests { get; private set; }
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            Scopes = requestContext.Scopes;
            return new AccessToken(token, DateTimeOffset.UtcNow.AddHours(1));
        }
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    public sealed class FixtureProfile : IProfile
    {
        public Guid PartitionKey { get; set; }
        public Guid RowKey { get; set; }
        public DateTimeOffset? Timestamp { get; set; }
        public string? ETag { get; set; }
        public string? Name { get; set; }
    }
}
