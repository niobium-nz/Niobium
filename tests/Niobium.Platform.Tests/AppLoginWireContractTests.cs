using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Niobium.Channel.Identity;
using Niobium.Identity;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class AppLoginWireContractTests
{
    private const string Mailbox = "fictional@example.invalid";
    private const string Username = "  fictional-user ";
    private const string Password = "  fictional phrase α😀\t";
    private const string Code = "001234";

    [TestMethod]
    public void EmailDeliveryOmitsOnlyCredential()
    {
        AppLoginWireRequest request = AppLoginWireContract.Encode(AppLoginRequest.Create(AppLoginEntry.EmailDelivery(Mailbox)));
        Assert.AreEqual(AppLoginWireShape.EmailDelivery, request.Shape);
        Assert.AreEqual("{\"logins\":[{\"loginKind\":\"email\",\"identity\":\"fictional@example.invalid\"}]}", Encoding.UTF8.GetString(request.Json.Span));
    }

    [TestMethod]
    public void EmailVerificationPreservesLeadingZeroString()
    {
        AppLoginWireRequest request = AppLoginWireContract.Encode(AppLoginRequest.Create(AppLoginEntry.EmailVerification(Mailbox, Code)));
        Assert.AreEqual(AppLoginWireShape.EmailVerification, request.Shape);
        Assert.AreEqual("{\"logins\":[{\"loginKind\":\"email\",\"identity\":\"fictional@example.invalid\",\"credential\":\"001234\"}]}", Encoding.UTF8.GetString(request.Json.Span));
    }

    [TestMethod]
    public void UsernamePasswordPreservesExactStringsWithoutLegacyPacking()
    {
        AppLoginWireRequest request = AppLoginWireContract.Encode(AppLoginRequest.Create(AppLoginEntry.Username(Username, Password)));
        Assert.AreEqual(AppLoginWireShape.UsernamePassword, request.Shape);
        using JsonDocument doc = JsonDocument.Parse(request.Json);
        JsonElement entry = doc.RootElement.GetProperty("logins")[0];
        Assert.AreEqual("username", entry.GetProperty("loginKind").GetString());
        Assert.AreEqual(Username, entry.GetProperty("identity").GetString());
        Assert.AreEqual(Password, entry.GetProperty("credential").GetString());
        Assert.AreEqual(3, entry.EnumerateObject().Count());
    }

    [TestMethod]
    public void CombinedEntriesPreserveEitherOrderAndAdditionalProofHasNoIdentity()
    {
        AppLoginEntry username = AppLoginEntry.Username(Username, Password);
        AppLoginEntry authenticator = AppLoginEntry.Authenticator(Code);
        foreach (AppLoginEntry[] entries in new[] { new[] { username, authenticator }, new[] { authenticator, username } })
        {
            AppLoginRequest typed = AppLoginRequest.Create(entries);
            Assert.AreEqual(AppLoginRequestShape.UsernameWithAuthenticator, typed.Shape);
            AppLoginWireRequest request = AppLoginWireContract.Encode(typed);
            Assert.AreEqual(AppLoginWireShape.UsernameWithAuthenticator, request.Shape);
            using JsonDocument doc = JsonDocument.Parse(request.Json);
            JsonElement array = doc.RootElement.GetProperty("logins");
            Assert.AreEqual(2, array.GetArrayLength());
            int i = ReferenceEquals(entries[0], authenticator) ? 0 : 1;
            JsonElement additional = array[i];
            Assert.AreEqual("authenticator", additional.GetProperty("loginKind").GetString());
            Assert.AreEqual(Code, additional.GetProperty("credential").GetString());
            Assert.IsFalse(additional.TryGetProperty("identity", out _));
            Assert.AreEqual(2, additional.EnumerateObject().Count());
            Assert.AreEqual(Password, array[1 - i].GetProperty("credential").GetString());
        }
    }

    [TestMethod]
    public void UnsupportedOrDuplicateCompleteSetsRefuseBeforeCreatingWire()
    {
        AppLoginEntry email = AppLoginEntry.EmailDelivery(Mailbox);
        AppLoginEntry verify = AppLoginEntry.EmailVerification(Mailbox, Code);
        AppLoginEntry username = AppLoginEntry.Username(Username, Password);
        AppLoginEntry authenticator = AppLoginEntry.Authenticator(Code);
        foreach (AppLoginEntry[] entries in new[] {
            Array.Empty<AppLoginEntry>(), new[] { authenticator }, new[] { email, verify },
            new[] { username, username }, new[] { email, username }, new[] { email, authenticator },
            new[] { authenticator, authenticator }, new[] { username, authenticator, email }, new[] { (AppLoginEntry)null! } })
        {
            Assert.ThrowsExactly<ArgumentException>(() => AppLoginRequest.Create(entries));
        }
    }

    [TestMethod]
    public void PublicRequestOwnsAnImmutableSnapshotAndDerivedShape()
    {
        AppLoginEntry username = AppLoginEntry.Username(Username, Password);
        AppLoginEntry authenticator = AppLoginEntry.Authenticator(Code);
        AppLoginEntry[] supplied = [username, authenticator];
        AppLoginRequest request = AppLoginRequest.Create(supplied);
        supplied[0] = AppLoginEntry.EmailDelivery(Mailbox);
        Assert.AreEqual(AppLoginRequestShape.UsernameWithAuthenticator, request.Shape);
        Assert.AreSame(username, request.Logins[0]);
        Assert.AreSame(authenticator, request.Logins[1]);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<AppLoginEntry>)request.Logins)[0] = supplied[0]);
        Assert.AreEqual(AppLoginWireShape.UsernameWithAuthenticator, AppLoginWireContract.Encode(request).Shape);
        Assert.AreEqual(AppLoginRequestShape.EmailDelivery, AppLoginRequest.Create(AppLoginEntry.EmailDelivery(Mailbox)).Shape);
        Assert.AreEqual(AppLoginRequestShape.EmailVerification, AppLoginRequest.Create(AppLoginEntry.EmailVerification(Mailbox, Code)).Shape);
        Assert.AreEqual(AppLoginRequestShape.UsernamePassword, AppLoginRequest.Create(username).Shape);
        Assert.AreEqual(nameof(AppLoginRequestShape.Unknown), Enum.GetName(typeof(AppLoginRequestShape), 0));
        Assert.AreEqual(nameof(AppLoginRequest), request.ToString());
        Assert.AreEqual(nameof(AppLoginEntry), username.ToString());
        using JsonDocument defaultClrJson = JsonDocument.Parse(JsonSerializer.Serialize(request));
        Assert.IsFalse(defaultClrJson.RootElement.TryGetProperty(nameof(AppLoginRequest.Shape), out _));
        Assert.ThrowsExactly<ArgumentNullException>(() => AppLoginRequest.Create(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => AppLoginWireContract.Encode(null!));
    }

    [TestMethod]
    public void PublicTypedInterfaceIsAdditiveToTheExistingScalarAndMethodContracts()
    {
        var typed = typeof(IAppLoginClient).GetMethod(nameof(IAppLoginClient.AuthenticateAsync),
            [typeof(AppLoginRequest), typeof(CancellationToken)]);
        Assert.IsNotNull(typed);
        Assert.AreEqual(typeof(Task<AppLoginResponse>), typed.ReturnType);
        Assert.IsTrue(typed.GetParameters()[1].HasDefaultValue);
        Assert.AreEqual(0, typeof(AppLoginEntry).GetConstructors().Length);
        Assert.AreEqual(0, typeof(AppLoginRequest).GetConstructors().Length);
        Assert.AreEqual(0, typeof(AppLoginResponse).GetConstructors().Length);
        Assert.IsTrue(typeof(AppLoginEntry).GetProperties().All(p => p.SetMethod is null));
        Assert.IsTrue(typeof(AppLoginRequest).GetProperties().All(p => p.SetMethod is null));
        Assert.IsTrue(typeof(AppLoginResponse).GetProperties().All(p => p.SetMethod is null));
        Assert.AreEqual(typeof(AccessTokenResponse), typeof(AppLoginResponse).GetProperty(nameof(AppLoginResponse.AssertionResponse))!.PropertyType);
        Assert.AreEqual(nameof(AppLoginOutcome.InvalidProtocolResponse), Enum.GetName(typeof(AppLoginOutcome), 0));
        Assert.IsNull(typeof(AppLoginResponse).GetProperty("IsSuccess"));
        Assert.AreEqual(typeof(Task<LoginResult>), typeof(IAuthenticator).GetMethod(nameof(IAuthenticator.LoginAsync),
            [typeof(string), typeof(string), typeof(string), typeof(bool), typeof(CancellationToken)])!.ReturnType);
        Assert.AreEqual(typeof(Task<LoginResult>), typeof(IVerifiedIdentityAuthenticator).GetMethod(nameof(IVerifiedIdentityAuthenticator.CompleteLoginAsync),
            [typeof(string), typeof(bool), typeof(CancellationToken)])!.ReturnType);
        Assert.AreEqual(typeof(Task<AccessTokenResponse>), typeof(IIdentityAssertionClient<string>).GetMethod(nameof(IIdentityAssertionClient<string>.AuthenticateAsync))!.ReturnType);
        Assert.AreEqual(typeof(Task<EmailChallengeResponse>), typeof(IIdentityChallengeClient<string, EmailChallengeResponse, string>).GetMethod(nameof(IIdentityChallengeClient<string, EmailChallengeResponse, string>.BeginAsync))!.ReturnType);
        Assert.AreEqual(typeof(Task<AccessTokenResponse>), typeof(IIdentityChallengeClient<string, EmailChallengeResponse, string>).GetMethod(nameof(IIdentityChallengeClient<string, EmailChallengeResponse, string>.RedeemAsync))!.ReturnType);
    }

    [TestMethod]
    public void StructuralPublicResponseNeverExposesAnAssertionOrAnUnqualifiedPrompt()
    {
        // Test only the actual Channel assembly's internal pure projection. No new friend access or assertion input.
        var factory = typeof(AppLoginResponse).GetMethod("FromStructuralEvidence", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsNotNull(factory);
        ParameterInfo[] parameters = factory.GetParameters();
        AppLoginResponse Describe(string shape, HttpStatusCode status, string header, string body) =>
            (AppLoginResponse)factory.Invoke(null, [Enum.Parse(parameters[0].ParameterType, shape), status,
                Enum.Parse(parameters[2].ParameterType, header), (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(body)])!;

        var email = Describe("EmailDelivery", HttpStatusCode.Accepted, "None", "{\"method\":\"email\"}");
        Assert.AreEqual(AppLoginOutcome.DeliveryAccepted, email.Outcome);
        Assert.AreEqual(HttpStatusCode.Accepted, email.StatusCode);
        Assert.AreEqual(AuthenticationKind.Email, email.RequestedMethod);
        var additional = Describe("UsernamePassword", HttpStatusCode.Forbidden, "None", "{\"method\":\"authenticator\"}");
        Assert.AreEqual(AppLoginOutcome.AuthenticatorPrompt, additional.Outcome);
        Assert.AreEqual(AuthenticationKind.Authenticator, additional.RequestedMethod);
        var interactive = Describe("UsernamePassword", HttpStatusCode.OK, "SingleCandidate", "");
        Assert.AreEqual(AppLoginOutcome.InteractiveAssertionCandidate, interactive.Outcome);
        var validation = Describe("BearerValidation", HttpStatusCode.NoContent, "None", "");
        Assert.AreEqual(AppLoginOutcome.ExistingBearerValidationCandidate, validation.Outcome);
        var unknown = Describe("Unknown", HttpStatusCode.Accepted, "None", "{\"method\":\"email\"}");
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, unknown.Outcome);
        var denied = Describe("UsernamePassword", HttpStatusCode.Forbidden, "None", "{\"method\":\"unknown\"}");
        Assert.AreEqual(AppLoginOutcome.Denied, denied.Outcome);
        foreach (var result in new[] { email, additional, interactive, validation, unknown, denied })
        {
            Assert.IsNull(result.AssertionResponse);
            Assert.AreEqual(nameof(AppLoginResponse), result.ToString());
        }
        foreach (var result in new[] { interactive, validation, unknown, denied })
            Assert.IsNull(result.RequestedMethod);
    }

    [TestMethod]
    public void InvalidExplicitCredentialsNeverBecomeEmailDelivery()
    {
        foreach (string invalid in new[] { null!, "", " ", "12345", "1234567", "１２３４５６", "١٢٣٤٥٦", "12 345", "00123\n" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.EmailVerification(Mailbox, invalid));
            Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.Authenticator(invalid));
        }
        Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.Username(Username, null!));
        Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.Username(Username, " \t"));
        Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.EmailDelivery(" "));
    }

    [TestMethod]
    public void MalformedUtf16RefusesRatherThanReplacingIdentityOrPassword()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.Username("\uD800", Password));
        Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.Username(Username, "\uDC00"));
        Assert.ThrowsExactly<ArgumentException>(() => AppLoginEntry.EmailDelivery("x\uD800y"));
    }

    [TestMethod]
    public void DeliveryAndPromptRequireTheirExactRequestAndJsonShape()
    {
        Assert.AreEqual(AppLoginOutcome.DeliveryAccepted, Response(AppLoginWireShape.EmailDelivery, HttpStatusCode.Accepted, "{\"method\":\"email\"}"));
        Assert.AreEqual(AppLoginOutcome.AuthenticatorPrompt, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.Forbidden, " { \"method\" : \"authenticator\" } "));
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.EmailVerification, HttpStatusCode.Accepted, "{\"method\":\"email\"}"));
        Assert.AreEqual(AppLoginOutcome.Denied, Response(AppLoginWireShape.UsernameWithAuthenticator, HttpStatusCode.Forbidden, "{\"method\":\"authenticator\"}"));
        Assert.AreEqual(AppLoginOutcome.Denied, Response(AppLoginWireShape.EmailVerification, HttpStatusCode.Forbidden, "{\"method\":\"authenticator\"}"));
    }

    [TestMethod]
    public void BareMalformedUnknownDuplicateAndOversizePromptNeverPrompts()
    {
        foreach (string malformed in new[] { "", "null", "[]", "{}", "{\"Method\":\"authenticator\"}", "{\"method\":\"Authenticator\"}",
            "{\"method\":\"email\"}", "{\"method\":null}", "{\"method\":1}", "{\"method\":\"authenticator\",\"method\":\"authenticator\"}",
            "{\"method\":\"authenticator\",\"other\":0}", "{\"method\":\"\\uD800\"}", "{\"method\":\"authenticator\"} " + new string(' ', 1024) })
        {
            Assert.AreEqual(AppLoginOutcome.Denied, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.Forbidden, malformed));
        }
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.EmailDelivery, HttpStatusCode.Accepted, "{\"method\":\"email\",\"other\":0}"));
    }

    [TestMethod]
    public void MalformedUtf8PromptNeverPrompts()
    {
        byte[] invalidValue = [.. Encoding.UTF8.GetBytes("{\"method\":\""), 0xff, .. Encoding.UTF8.GetBytes("\"}")];
        byte[] invalidName = [.. Encoding.UTF8.GetBytes("{\""), 0xff, .. Encoding.UTF8.GetBytes("\":\"authenticator\"}")];
        foreach (byte[] body in new[] { invalidValue, invalidName })
        {
            Assert.AreEqual(AppLoginOutcome.Denied,
                AppLoginWireResponse.Classify(AppLoginWireShape.UsernamePassword, HttpStatusCode.Forbidden,
                    AppLoginAssertionHeaderEvidence.None, body));
        }
    }

    [TestMethod]
    public void SuccessStatusesAreOnlySeparateStructuralCandidates()
    {
        foreach (AppLoginWireShape shape in new[] { AppLoginWireShape.EmailVerification, AppLoginWireShape.UsernamePassword, AppLoginWireShape.UsernameWithAuthenticator })
        {
            Assert.AreEqual(AppLoginOutcome.InteractiveAssertionCandidate, Response(shape, HttpStatusCode.OK, "", AppLoginAssertionHeaderEvidence.SingleCandidate));
            Assert.AreEqual(AppLoginOutcome.InteractiveAssertionCandidate, Response(shape, HttpStatusCode.OK, "{\"method\":\"authenticator\"}", AppLoginAssertionHeaderEvidence.SingleCandidate));
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(shape, HttpStatusCode.OK, ""));
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(shape, HttpStatusCode.OK, "", AppLoginAssertionHeaderEvidence.InvalidOrMultiple));
        }
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.EmailDelivery, HttpStatusCode.OK, "", AppLoginAssertionHeaderEvidence.SingleCandidate));
        Assert.AreEqual(AppLoginOutcome.ExistingBearerValidationCandidate, Response(AppLoginWireShape.BearerValidation, HttpStatusCode.NoContent, ""));
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.BearerValidation, HttpStatusCode.NoContent, " "));
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.BearerValidation, HttpStatusCode.OK, "", AppLoginAssertionHeaderEvidence.SingleCandidate));
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.NoContent, ""));
    }

    [TestMethod]
    public void AssertionHeaderCannotMakePromptOrFailureSuccessful()
    {
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Accepted, HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable, HttpStatusCode.NoContent })
        {
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.UsernamePassword, status, "{\"method\":\"authenticator\"}", AppLoginAssertionHeaderEvidence.SingleCandidate));
        }
    }

    [TestMethod]
    public void FailuresRemainDistinctAndNeverUseArbitraryBodyAsPrompt()
    {
        const string FictionalBody = "{\"method\":\"authenticator\"}";
        Assert.AreEqual(AppLoginOutcome.MalformedRequest, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.BadRequest, FictionalBody));
        Assert.AreEqual(AppLoginOutcome.RejectedCredentials, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.Unauthorized, FictionalBody));
        Assert.AreEqual(AppLoginOutcome.Throttled, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.TooManyRequests, FictionalBody));
        Assert.AreEqual(AppLoginOutcome.DependencyUnavailable, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.ServiceUnavailable, FictionalBody));
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.UsernamePassword, HttpStatusCode.Found, FictionalBody));
        Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response((AppLoginWireShape)999, HttpStatusCode.OK, ""));
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Accepted, HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
        {
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(default, status, "{\"method\":\"email\"}"));
            Assert.AreEqual(AppLoginOutcome.InvalidProtocolResponse, Response(AppLoginWireShape.Unknown, status, FictionalBody, AppLoginAssertionHeaderEvidence.SingleCandidate));
        }
    }

    [TestMethod]
    public void SharedParsedRequestOwnsExactSnapshotAndRoundTripsCanonicalWire()
    {
        AppLoginEntry username = AppLoginEntry.Username(Username, Password);
        AppLoginEntry factor = AppLoginEntry.Authenticator(Code);
        AppLoginRequest[] fixtures =
        [
            AppLoginRequest.Create(AppLoginEntry.EmailDelivery(Mailbox)),
            AppLoginRequest.Create(AppLoginEntry.EmailVerification(Mailbox, Code)),
            AppLoginRequest.Create(username),
            AppLoginRequest.Create(username, factor),
            AppLoginRequest.Create(factor, username),
        ];
        foreach (AppLoginRequest fixture in fixtures)
        {
            AppLoginWireRequest encoded = AppLoginWireContract.Encode(fixture);
            AppLoginRequest? parsed;
            using (JsonDocument document = JsonDocument.Parse(encoded.Json))
                Assert.IsTrue(AppLoginRequest.TryParse(document.RootElement, out parsed));
            // The typed object survives disposal of the caller-owned parsed document.
            Assert.IsNotNull(parsed);
            Assert.AreEqual(fixture.Shape, parsed.Shape);
            Assert.AreEqual(fixture.Logins.Count, parsed.Logins.Count);
            for (int i = 0; i < fixture.Logins.Count; i++)
            {
                Assert.AreEqual(fixture.Logins[i].LoginKind, parsed.Logins[i].LoginKind);
                Assert.AreEqual(fixture.Logins[i].Identity, parsed.Logins[i].Identity);
                Assert.AreEqual(fixture.Logins[i].Credential, parsed.Logins[i].Credential);
                Assert.AreEqual(nameof(AppLoginEntry), parsed.Logins[i].ToString());
            }
            Assert.AreEqual(nameof(AppLoginRequest), parsed.ToString());
            CollectionAssert.AreEqual(encoded.Json.ToArray(), AppLoginWireContract.Encode(parsed).Json.ToArray());
        }
        using JsonDocument escaped = JsonDocument.Parse("""{"l\u006fgins":[{"credential":"001234","identity":"fictional@example.invalid","loginKind":"e\u006dail"}]}""");
        Assert.IsTrue(AppLoginRequest.TryParse(escaped.RootElement, out AppLoginRequest? reversedFields));
        Assert.AreEqual(AppLoginRequestShape.EmailVerification, reversedFields!.Shape);
        Assert.AreEqual("001234", reversedFields.Logins.Single().Credential);
    }

    [TestMethod]
    public void SharedParsedRequestRefusesCompleteMalformedOrUnsupportedSetsWithoutCandidate()
    {
        foreach (string malformed in new[]
        {
            "null", "[]", "{}", """{"logins":null}""", """{"logins":[]}""",
            """{"Logins":[]}""", """{"logins":[],"l\u006fgins":[]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional"}],"appId":"fictional"}""",
            """{"logins":[{"loginKind":"Email","identity":"fictional"}]}""",
            """{"logins":[{"loginKind":"email","Identity":"fictional"}]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional","credential":null}]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional","credential":" " }]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional","credential":123456}]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional","credential":"１２３４５６"}]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional","credent\u0069al":"001234","credential":"001234"}]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional","operationId":"fixture"}]}""",
            """{"logins":[{"loginKind":"email","identity":"fictional"},{"loginKind":"authenticator","credential":"001234"}]}""",
            """{"logins":[{"loginKind":"authenticator","credential":"001234"}]}""",
            """{"logins":[{"loginKind":"username","identity":"fictional","credential":"invented"},{"loginKind":"authenticator","credential":"001234","identity":null}]}""",
            """{"logins":[{"loginKind":"username","identity":"fictional","credential":"invented"},{"loginKind":"username","identity":"other","credential":"invented"}]}""",
            """{"logins":[{"loginKind":"email","identity":"\uD800"}]}""",
            """{"logins":[{"loginKind":"username","identity":"fixture","credential":"\uDC00"}]}""",
            """{"logins":[{"loginKind":"email","identity":"fixture","\uD800":""}]}""",
            """{"\uD800":[]}""",
        })
        {
            using JsonDocument parsed = JsonDocument.Parse(malformed);
            Assert.IsFalse(AppLoginRequest.TryParse(parsed.RootElement, out AppLoginRequest? request));
            Assert.IsNull(request);
        }
        Assert.IsFalse(AppLoginRequest.TryParse(default, out AppLoginRequest? absent));
        Assert.IsNull(absent);
        JsonElement disposed;
        using (JsonDocument document = JsonDocument.Parse("""{"logins":[]}"""))
            disposed = document.RootElement;
        Assert.IsFalse(AppLoginRequest.TryParse(disposed, out AppLoginRequest? unavailable));
        Assert.IsNull(unavailable);
    }

    private static AppLoginOutcome Response(AppLoginWireShape request, HttpStatusCode status, string body,
        AppLoginAssertionHeaderEvidence header = AppLoginAssertionHeaderEvidence.None) =>
        AppLoginWireResponse.Classify(request, status, header, Encoding.UTF8.GetBytes(body));
}
