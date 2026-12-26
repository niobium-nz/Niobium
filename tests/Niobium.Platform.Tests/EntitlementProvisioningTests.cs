using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.Identity;
using Niobium.Platform.Identity;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class EntitlementProvisioningTests
{
    private const string RoleName = "FIXTURE.OPERATIONS.READ";
    private const string OtherRole = "FIXTURE.NORMAL";
    private const string AdminRole = "FIXTURE.OPERATIONS.ADMIN";
    private static readonly Guid app = Guid.Parse("a9ec33e5-296a-4d35-a372-7b43ab9b9300");
    private static readonly Guid admin = Guid.Parse("a322a822-88de-44ee-9f41-76315fc6aa19");
    private static readonly Guid subject = Guid.Parse("a5271685-a465-4e3f-a93b-788873e3c387");
    private static readonly EntitlementProvisioningTarget target = new(app, subject, RoleName);

    [TestMethod]
    public void ProvisioningOperationOwnsCompatibleCanonicalStorageKeys()
    {
        Guid id = Guid.Parse("E86DB12A-A718-463F-A90C-0984CD28F6B0");
        RoleProvisioningOperation row = new() { Application = app, OperationId = id };
        string partition = RoleProvisioningOperation.BuildPartitionKey(app);
        string key = RoleProvisioningOperation.BuildRowKey(id);
        Assert.AreEqual("a9ec33e5-296a-4d35-a372-7b43ab9b9300", partition);
        Assert.AreEqual("e86db12a-a718-463f-a90c-0984cd28f6b0", key);
        Assert.AreEqual(partition, EntityMappingHelper.GetField<string>(row, EntityKeyKind.PartitionKey));
        Assert.AreEqual(key, EntityMappingHelper.GetField<string>(row, EntityKeyKind.RowKey));
    }

    [TestMethod]
    public async Task GrantRevokeAndExactReplayPreserveOtherRolesAndAudit()
    {
        Fixture fixture = new();
        fixture.Roles.Seed(new Role { Tenant = app, User = subject, Roles = OtherRole });
        EntitlementProvisioningResult snapshot = await fixture.Service.ReadAsync(target);
        Assert.AreEqual(EntitlementProvisioningOutcome.Read, snapshot.Outcome);
        Assert.AreEqual(false, snapshot.Assigned);

        EntitlementProvisioningChange grant = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, snapshot.Version);
        EntitlementProvisioningResult applied = await fixture.Service.ApplyAsync(grant);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, applied.Outcome);
        Assert.AreEqual(true, applied.Assigned);
        Assert.AreEqual(1, fixture.Roles.Writes);
        EntitlementProvisioningResult replay = await fixture.Service.ApplyAsync(grant);
        Assert.AreEqual(applied, replay);
        Assert.AreEqual(1, fixture.Roles.Writes);
        Role row = fixture.Roles.Single();
        CollectionAssert.AreEquivalent(new[] { OtherRole, RoleName }, row.GetRoles().ToArray());
        RoleProvisioningOperation audit = fixture.Operations.Single();
        Assert.AreEqual(admin, audit.Actor);
        Assert.AreEqual(subject, audit.Subject);
        Assert.AreEqual(grant.OperationId, audit.OperationId);
        Assert.IsNotNull(audit.CompletedAt);

        EntitlementProvisioningChange revoke = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Revoke, applied.Version);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, (await fixture.Service.ApplyAsync(revoke)).Outcome);
        CollectionAssert.AreEqual(new[] { OtherRole }, fixture.Roles.Single().GetRoles().ToArray());
        Assert.AreEqual(2, fixture.Roles.Writes);
        Assert.AreEqual(2, fixture.Operations.Count);
        // A replay describes the old receipt and cannot grant again after revocation.
        Assert.AreEqual(applied, await fixture.Service.ApplyAsync(grant));
        Assert.IsFalse(fixture.Roles.Single().GetRoles().Contains(RoleName));
        Assert.AreEqual(2, fixture.Roles.Writes);
    }

    [TestMethod]
    public async Task UnknownRoleCrossApplicationSelfAndUnverifiedActorFailBeforeRepositoryWrites()
    {
        Fixture fixture = new();
        EntitlementProvisioningChange New(EntitlementProvisioningTarget item)
            => new(Guid.NewGuid(), item, EntitlementProvisioningAction.Grant, null);
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await fixture.Service.ApplyAsync(New(target with { Role = "UNMANAGED" }))).Outcome);
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await fixture.Service.ApplyAsync(New(target with { Application = Guid.NewGuid() }))).Outcome);
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await fixture.Service.ApplyAsync(New(target with { Subject = admin }))).Outcome);
        fixture.Source.Actor = null;
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await fixture.Service.ApplyAsync(New(target))).Outcome);
        fixture.Source.Actor = new(app, admin);
        fixture.Policy.Decision = EntitlementProvisioningDecision.Denied;
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await fixture.Service.ApplyAsync(New(target))).Outcome);
        Assert.AreEqual(0, fixture.Roles.Writes);
        Assert.AreEqual(0, fixture.Operations.Writes);
        Assert.AreEqual(0, fixture.Roles.Count);
    }

    [TestMethod]
    public async Task SameOperationChangedIntentAndStaleVersionCannotGrantAgain()
    {
        Fixture fixture = new();
        EntitlementProvisioningChange grant = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, null);
        EntitlementProvisioningResult applied = await fixture.Service.ApplyAsync(grant);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, applied.Outcome);
        EntitlementProvisioningChange altered = grant with { Action = EntitlementProvisioningAction.Revoke };
        Assert.AreEqual(EntitlementProvisioningOutcome.Conflict, (await fixture.Service.ApplyAsync(altered)).Outcome);
        Assert.AreEqual(EntitlementProvisioningOutcome.Conflict, (await fixture.Service.ApplyAsync(new(Guid.NewGuid(), target,
            EntitlementProvisioningAction.Revoke, ExpectedVersion: null))).Outcome);
        Assert.AreEqual(1, fixture.Roles.Writes);
        Assert.IsTrue(fixture.Roles.Single().GetRoles().Contains(RoleName));
    }

    [TestMethod]
    public async Task LostRoleResponseIsReconciledByExactMarkerWithoutSecondMutation()
    {
        Fixture fixture = new();
        fixture.Roles.LoseNextWriteResponse = true;
        EntitlementProvisioningChange change = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, null);
        EntitlementProvisioningResult applied = await fixture.Service.ApplyAsync(change);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, applied.Outcome);
        Assert.AreEqual(1, fixture.Roles.Writes);
        Assert.AreEqual(change.OperationId, fixture.Roles.Single().LastProvisioningOperation);
        Assert.AreEqual(applied, await fixture.Service.ApplyAsync(change));
        Assert.AreEqual(1, fixture.Roles.Writes);
    }

    [TestMethod]
    public async Task PendingReceiptCannotBeOverwrittenByNewOperationUntilReconciled()
    {
        Fixture fixture = new();
        fixture.Operations.FailNextUpdateBeforeWrite = true;
        EntitlementProvisioningChange change = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, null);
        Assert.AreEqual(EntitlementProvisioningOutcome.Uncertain, (await fixture.Service.ApplyAsync(change)).Outcome);
        Role row = fixture.Roles.Single();
        Assert.AreEqual(1, fixture.Roles.Writes);
        EntitlementProvisioningChange revoke = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Revoke, row.ETag);
        Assert.AreEqual(EntitlementProvisioningOutcome.Uncertain, (await fixture.Service.ApplyAsync(revoke)).Outcome);
        Assert.AreEqual(1, fixture.Roles.Writes);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, (await fixture.Service.ApplyAsync(change)).Outcome);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, (await fixture.Service.ApplyAsync(revoke)).Outcome);
        Assert.AreEqual(2, fixture.Roles.Writes);
        Assert.IsFalse(fixture.Roles.Single().GetRoles().Contains(RoleName));
    }

    [TestMethod]
    public async Task AnotherCurrentAdministratorCanRepairExactPendingReceiptWithoutChangingRole()
    {
        Fixture fixture = new();
        fixture.Operations.FailNextUpdateBeforeWrite = true;
        EntitlementProvisioningChange grant = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, null);
        Assert.AreEqual(EntitlementProvisioningOutcome.Uncertain, (await fixture.Service.ApplyAsync(grant)).Outcome);
        Role committed = fixture.Roles.Single();
        Assert.AreEqual(1, fixture.Roles.Writes);
        fixture.Source.Actor = null; // The original operator can no longer sign in.
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await fixture.Service.ReconcileAsync(target, grant.OperationId)).Outcome);

        Guid replacement = Guid.NewGuid();
        fixture.Source.Actor = new(app, replacement);
        Assert.AreEqual(EntitlementProvisioningOutcome.Conflict, (await fixture.Service.ApplyAsync(grant)).Outcome);
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied,
            (await fixture.Service.ReconcileAsync(target with { Subject = Guid.NewGuid() }, grant.OperationId)).Outcome);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, (await fixture.Service.ReconcileAsync(target, grant.OperationId)).Outcome);
        Assert.AreEqual(EntitlementProvisioningAction.Reconcile, fixture.Policy.LastAction);
        Assert.AreEqual(1, fixture.Roles.Writes);
        Assert.AreEqual(committed.ETag, fixture.Roles.Single().ETag);
        RoleProvisioningOperation receipt = fixture.Operations.Single();
        Assert.AreEqual(admin, receipt.Actor);
        Assert.AreEqual(replacement, receipt.ReconciledBy);
        Assert.IsNotNull(receipt.ReconciledAt);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, (await fixture.Service.ReconcileAsync(target, grant.OperationId)).Outcome);
        Assert.AreEqual(1, fixture.Roles.Writes);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, (await fixture.Service.ApplyAsync(new(Guid.NewGuid(), target,
            EntitlementProvisioningAction.Revoke, committed.ETag))).Outcome);
        Assert.IsFalse(fixture.Roles.Single().GetRoles().Contains(RoleName));
        Assert.AreEqual(2, fixture.Roles.Writes);
    }

    [TestMethod]
    public async Task ConditionalCompetingOperationsNeverOverwriteSameVersion()
    {
        Fixture fixture = new();
        fixture.Roles.Seed(new Role { Tenant = app, User = subject, Roles = OtherRole });
        string version = fixture.Roles.Single().ETag!;
        EntitlementProvisioningChange first = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, version);
        EntitlementProvisioningChange second = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, version);
        EntitlementProvisioningResult[] results = await Task.WhenAll(fixture.Service.ApplyAsync(first), fixture.Service.ApplyAsync(second));
        Assert.AreEqual(1, results.Count(r => r.Outcome == EntitlementProvisioningOutcome.Applied));
        Assert.AreEqual(1, fixture.Roles.Writes);
        Assert.AreEqual(1, fixture.Roles.Single().GetRoles().Count(r => r == RoleName));
    }

    [TestMethod]
    public async Task PolicyIsRecheckedImmediatelyBeforeMutation()
    {
        Fixture fixture = new();
        fixture.Policy.DenyAfterFirst = true;
        EntitlementProvisioningResult result = await fixture.Service.ApplyAsync(new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, null));
        Assert.AreEqual(EntitlementProvisioningOutcome.Uncertain, result.Outcome);
        Assert.AreEqual(0, fixture.Roles.Writes);
        Assert.AreEqual(1, fixture.Operations.Count);
        Assert.IsNull(fixture.Operations.Single().CompletedAt);
    }

    [TestMethod]
    public async Task FreshSharedExchangeReflectsGrantAndRevokeWithoutMergingExistingTokenLifetimes()
    {
        using RSA rsa = RSA.Create(2048);
        IdentityServiceOptions config = new()
        {
            IDTokenPublicKey = rsa.ExportSubjectPublicKeyInfoPem(),
            IDTokenIssuer = "https://identity.fixture.invalid",
            IDTokenAudience = app.ToString("D"),
            TokenExchangeClientIds = ["fixture-client"],
            AccessTokenIssuer = "https://service.fixture.invalid",
            AccessTokenSecret = new string('s', 64),
            AccessTokenAudience = "https://service.fixture.invalid",
        };
        var options = Options.Create(config);
        Fixture fixture = new(options);
        PrincipalParser parser = new(options);
        AccessTokenMiddleware middleware = new(new Lazy<IRepository<Role>>(() => fixture.Roles),
            new Lazy<IEnumerable<IEntitlementDescriptor>>(() => [new FixtureDescriptor()]),
            new BearerTokenBuilder(options), parser, options, new Lazy<IEnumerable<ITokenExchangeEligibility>>(() => []));
        string assertion = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = config.IDTokenIssuer, Audience = app.ToString("D"), Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { [ClaimTypes.Sid] = subject.ToString("D"), [ClaimTypes.GroupSid] = app.ToString("D") },
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "0" }, SecurityAlgorithms.RsaSha256),
        });
        async Task<string> Exchange()
        {
            using FormUrlEncodedContent form = new(TokenExchangeProtocol.CreateParameters("fixture-client", assertion, config.AccessTokenAudience));
            using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
            DefaultHttpContext context = new() { RequestServices = services };
            context.Request.Path = "/token";
            context.Request.Method = "POST";
            context.Request.ContentType = "application/x-www-form-urlencoded";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(await form.ReadAsStringAsync()));
            context.Response.Body = new MemoryStream();
            await middleware.InvokeAsync(context, _ => throw new InvalidOperationException("Synthetic exchange fell through."));
            Assert.AreEqual(200, context.Response.StatusCode);
            context.Response.Body.Position = 0;
            return (await JsonSerializer.DeserializeAsync<TokenExchangeResponse>(context.Response.Body))!.AccessToken;
        }

        ClaimsPrincipal before = await parser.ParseAsync(await Exchange());
        Assert.IsFalse(before.IsInRole(RoleName));
        Assert.IsNull(before.FindFirst("NB-0://fixture/ops"));
        EntitlementProvisioningResult grant = await fixture.Service.ApplyAsync(new(Guid.NewGuid(), target, EntitlementProvisioningAction.Grant, null));
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, grant.Outcome);
        string previouslyIssued = await Exchange();
        ClaimsPrincipal granted = await parser.ParseAsync(previouslyIssued);
        Assert.IsTrue(granted.IsInRole(RoleName));
        Assert.AreEqual("READ", granted.FindFirst("NB-0://fixture/ops")?.Value);
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, (await fixture.Service.ApplyAsync(
            new(Guid.NewGuid(), target, EntitlementProvisioningAction.Revoke, grant.Version))).Outcome);
        ClaimsPrincipal fresh = await parser.ParseAsync(await Exchange());
        Assert.IsFalse(fresh.IsInRole(RoleName));
        Assert.IsNull(fresh.FindFirst("NB-0://fixture/ops"));
        Assert.IsTrue((await parser.ParseAsync(previouslyIssued)).IsInRole(RoleName));

        // Default-role inclusion is independent of stored membership and cannot be
        // managed by this capability, even if configuration changes after registration.
        config.DefaultRole = RoleName.ToLowerInvariant();
        EntitlementProvisioningResult cannotRevoke = await fixture.Service.ApplyAsync(new(Guid.NewGuid(), target,
            EntitlementProvisioningAction.Revoke, fixture.Roles.Single().ETag));
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, cannotRevoke.Outcome);
        Assert.IsTrue((await parser.ParseAsync(await Exchange())).IsInRole(config.DefaultRole));
        Assert.AreEqual(2, fixture.Roles.Writes);
    }

    [TestMethod]
    public async Task LostIntentAndNoChangeReceiptAreReconciledWithoutDuplicateMutation()
    {
        Fixture fixture = new();
        fixture.Operations.LoseNextWriteResponse = true;
        EntitlementProvisioningChange revokeAbsent = new(Guid.NewGuid(), target, EntitlementProvisioningAction.Revoke, null);
        EntitlementProvisioningResult noChange = await fixture.Service.ApplyAsync(revokeAbsent);
        Assert.AreEqual(EntitlementProvisioningOutcome.AlreadyInState, noChange.Outcome);
        Assert.AreEqual(noChange, await fixture.Service.ApplyAsync(revokeAbsent));
        Assert.AreEqual(0, fixture.Roles.Writes);
        Assert.AreEqual(1, fixture.Operations.Count);
    }

    [TestMethod]
    public async Task HostActorUsesValidatedApplicationAccessTokenNotSuppliedPrincipal()
    {
        IdentityServiceOptions options = new()
        {
            AccessTokenSecret = new string('s', 64),
            AccessTokenIssuer = "fixture-issuer",
            AccessTokenAudience = "fixture-client",
            TokenExchangeResource = "https://fixture.invalid/api",
        };
        var wrapped = Options.Create(options);
        BearerTokenBuilder signer = new(wrapped);
        DefaultHttpContext context = new();
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Sid, admin.ToString()),
            new Claim(ClaimTypes.GroupSid, app.ToString())], "fixture-claimed"));
        HttpContextAccessor accessor = new() { HttpContext = context };
        HttpEntitlementProvisioningActorSource source = new(accessor, new PrincipalParser(wrapped), wrapped);
        Assert.IsNull(await source.GetAsync(default));

        string token = await signer.BuildAsync(app, admin.ToString("D"),
            [new(Niobium.Identity.Constants.ApplicationExchangeResourceClaim, options.TokenExchangeResource!)], options.AccessTokenAudience);
        context.Request.Headers.Authorization = "Bearer " + token;
        Assert.AreEqual(new EntitlementProvisioningActor(app, admin), await source.GetAsync(default));

        string wrongResource = await signer.BuildAsync(app, admin.ToString("D"),
            [new(Niobium.Identity.Constants.ApplicationExchangeResourceClaim, "https://other.fixture.invalid/api")], options.AccessTokenAudience);
        context.Request.Headers.Authorization = "Bearer " + wrongResource;
        Assert.IsNull(await source.GetAsync(default));
        context.Request.Headers.Authorization = "Bearer synthetic-invalid";
        Assert.IsNull(await source.GetAsync(default));
    }

    [TestMethod]
    public void ProvisioningIsExplicitAndRequiresAnOwningPolicyAndManagedRoles()
    {
        ServiceCollection services = new();
        Assert.IsFalse(services.Any(s => s.ServiceType == typeof(IEntitlementProvisioningService)));
        Assert.ThrowsExactly<ArgumentException>(() => services.AddEntitlementProvisioning(["bad,role"]));
        services.AddEntitlementProvisioning([RoleName]);
        Assert.IsTrue(services.Any(s => s.ServiceType == typeof(IEntitlementProvisioningService)));
        Assert.IsFalse(services.Any(s => s.ServiceType == typeof(IEntitlementProvisioningPolicy)));
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetRequiredService<IEntitlementProvisioningService>());
    }

    [TestMethod]
    public async Task ExplicitRegistrationResolvesFreshRichDomainsAndDoesNotGrantWithoutActor()
    {
        Fixture fixture = new();
        ServiceCollection services = new();
        var options = Options.Create(new IdentityServiceOptions());
        services.AddSingleton<IOptions<IdentityServiceOptions>>(options);
        services.AddTransient<PrincipalParser>();
        services.AddSingleton<IEntitlementProvisioningPolicy>(fixture.Policy);
        services.AddSingleton<IRepository<Role>>(fixture.Roles);
        services.AddSingleton<IRepository<RoleProvisioningOperation>>(fixture.Operations);
        services.AddSingleton(new Lazy<IRepository<Role>>(() => fixture.Roles));
        services.AddSingleton(new Lazy<IRepository<RoleProvisioningOperation>>(() => fixture.Operations));
        services.AddEntitlementProvisioning([RoleName], [AdminRole]);
        using ServiceProvider provider = services.BuildServiceProvider();
        ICurrentActorStoredRoleMembership currentActor = provider.GetRequiredService<ICurrentActorStoredRoleMembership>();
        Assert.AreEqual(CurrentActorStoredRoleOutcome.Denied, await currentActor.CheckAsync(new(app, admin), AdminRole));
        IEntitlementProvisioningService service = provider.GetRequiredService<IEntitlementProvisioningService>();
        var membership = provider.GetRequiredService<IDomainRepository<RoleMembershipDomain, Role>>();
        Assert.AreNotSame(await membership.GetAsync(app.ToString("D"), subject.ToString("D"), forceLoad: true),
            await membership.GetAsync(app.ToString("D"), subject.ToString("D"), forceLoad: true));
        Assert.IsNotNull(provider.GetRequiredService<IDomainRepository<RoleProvisioningIntentDomain, RoleProvisioningOperation>>());
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await service.ApplyAsync(new(Guid.NewGuid(), target,
            EntitlementProvisioningAction.Grant, null))).Outcome);
        Assert.AreEqual(0, fixture.Roles.Writes);
        Assert.AreEqual(0, fixture.Operations.Writes);
    }

    [TestMethod]
    public async Task OwningPolicyCanVerifyOnlyExactCurrentActorsExplicitStoredAdminRole()
    {
        Fixture fixture = new();
        EntitlementProvisioningActor expected = new(app, admin);
        fixture.Roles.Seed(new Role { Tenant = app, User = admin, Roles = AdminRole });
        Assert.AreEqual(CurrentActorStoredRoleOutcome.Member, await fixture.Membership.CheckAsync(expected, AdminRole));
        Assert.AreEqual(CurrentActorStoredRoleOutcome.Denied, await fixture.Membership.CheckAsync(new(app, subject), AdminRole));
        Assert.AreEqual(CurrentActorStoredRoleOutcome.Denied, await fixture.Membership.CheckAsync(expected, RoleName));

        fixture.Policy.Membership = fixture.Membership;
        EntitlementProvisioningResult accepted = await fixture.Service.ApplyAsync(new(Guid.NewGuid(), target,
            EntitlementProvisioningAction.Grant, null));
        Assert.AreEqual(EntitlementProvisioningOutcome.Applied, accepted.Outcome);

        // Synthetic revocation of the administrator's distinct role outside the managed
        // target set. The same authenticated actor no longer passes the fresh policy read.
        Role row = (await fixture.Roles.RetrieveAsync(app.ToString("D"), admin.ToString("D")))!;
        row.RemoveRole(AdminRole);
        _ = await fixture.Roles.UpdateAsync([row], preconditionCheck: true);
        Assert.AreEqual(CurrentActorStoredRoleOutcome.NotMember, await fixture.Membership.CheckAsync(expected, AdminRole));
        int writes = fixture.Roles.Writes;
        Assert.AreEqual(EntitlementProvisioningOutcome.Denied, (await fixture.Service.ApplyAsync(new(Guid.NewGuid(), target,
            EntitlementProvisioningAction.Revoke, accepted.Version))).Outcome);
        Assert.AreEqual(writes, fixture.Roles.Writes);
    }

    [TestMethod]
    public void AuthorityRolesMustBeSeparateFromManagedAndDefaultRoles()
    {
        ServiceCollection services = new();
        Assert.ThrowsExactly<ArgumentException>(() => services.AddEntitlementProvisioning([RoleName], [RoleName]));
        services.AddSingleton<IOptions<IdentityServiceOptions>>(Options.Create(new IdentityServiceOptions { DefaultRole = AdminRole }));
        services.AddEntitlementProvisioning([RoleName], [AdminRole]);
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetRequiredService<EntitlementProvisioningRoleSet>());
    }

    [TestMethod]
    public void InitialDefaultRoleOverlapIsRejectedByActualConfiguredServiceCollection()
    {
        ServiceCollection services = new();
        services.AddSingleton<IOptions<IdentityServiceOptions>>(Options.Create(new IdentityServiceOptions { DefaultRole = RoleName.ToLowerInvariant() }));
        services.AddEntitlementProvisioning([RoleName]);
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.ThrowsExactly<InvalidOperationException>(() => provider.GetRequiredService<EntitlementProvisioningRoleSet>());
    }

    private sealed class Fixture
    {
        public ActorSource Source { get; } = new();
        public PolicyFixture Policy { get; } = new();
        public FixtureRepository<Role> Roles { get; } = new(CloneRole,
            row => (row.Tenant.ToString("D"), row.User.ToString("D")), row => row.ETag, (row, etag) => row.ETag = etag);
        public FixtureRepository<RoleProvisioningOperation> Operations { get; } = new(CloneOperation,
            row => (RoleProvisioningOperation.BuildPartitionKey(row.Application), RoleProvisioningOperation.BuildRowKey(row.OperationId)), row => row.ETag, (row, etag) => row.ETag = etag);
        public EntitlementProvisioningService Service { get; }
        public CurrentActorStoredRoleMembership Membership { get; }
        public Fixture(IOptions<IdentityServiceOptions>? identity = null)
        {
            Lazy<IRepository<Role>> roleRepo = new(() => Roles);
            Lazy<IRepository<RoleProvisioningOperation>> operationRepo = new(() => Operations);
            GenericDomainRepository<RoleMembershipDomain, Role> roles = new(() => new RoleMembershipDomain(roleRepo, []), roleRepo);
            GenericDomainRepository<RoleProvisioningIntentDomain, RoleProvisioningOperation> operations =
                new(() => new RoleProvisioningIntentDomain(operationRepo, [], TimeProvider.System), operationRepo);
            EntitlementProvisioningRoleSet configured = new([RoleName],
                identity ?? Options.Create(new IdentityServiceOptions()), [AdminRole]);
            Membership = new(Source, configured, roles);
            Service = new(Source, Policy, configured, roles, operations);
        }
    }

    private sealed class FixtureDescriptor : IEntitlementDescriptor
    {
        public bool IsHighOverhead => false;
        public bool CanDescribe(Guid tenant, Guid user, string role) => tenant == app && user == subject && role == RoleName;
        public Task<IEnumerable<EntitlementDescription>> DescribeAsync(Guid tenant, Guid user, string role)
            => Task.FromResult<IEnumerable<EntitlementDescription>>([new() { Type = ResourceType.Custom, Resource = "fixture/ops", Permission = "READ" }]);
    }

    private sealed class ActorSource : IEntitlementProvisioningActorSource
    {
        public EntitlementProvisioningActor? Actor { get; set; } = new(app, admin);
        public Task<EntitlementProvisioningActor?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Actor);
    }

    private sealed class PolicyFixture : IEntitlementProvisioningPolicy
    {
        private int calls;
        public bool DenyAfterFirst { get; set; }
        public EntitlementProvisioningDecision Decision { get; set; } = EntitlementProvisioningDecision.Allowed;
        public ICurrentActorStoredRoleMembership? Membership { get; set; }
        public EntitlementProvisioningAction LastAction { get; private set; }
        public async Task<EntitlementProvisioningDecision> AuthorizeAsync(EntitlementProvisioningActor actor,
            EntitlementProvisioningTarget target, EntitlementProvisioningAction action, CancellationToken cancellationToken)
        {
            LastAction = action;
            if (Membership != null)
            {
                CurrentActorStoredRoleOutcome membership = await Membership.CheckAsync(actor, AdminRole, cancellationToken);
                if (membership != CurrentActorStoredRoleOutcome.Member)
                    return membership == CurrentActorStoredRoleOutcome.Unavailable ? EntitlementProvisioningDecision.Unavailable : EntitlementProvisioningDecision.Denied;
            }
            return DenyAfterFirst && Interlocked.Increment(ref calls) > 1 ? EntitlementProvisioningDecision.Denied : Decision;
        }
    }

    private static Role CloneRole(Role row) => new()
    {
        Tenant = row.Tenant, User = row.User, Roles = row.Roles, ETag = row.ETag,
        Created = row.Created, Timestamp = row.Timestamp, LastProvisioningOperation = row.LastProvisioningOperation,
    };

    private static RoleProvisioningOperation CloneOperation(RoleProvisioningOperation row) => new()
    {
        Application = row.Application, OperationId = row.OperationId, ETag = row.ETag,
        Created = row.Created, Timestamp = row.Timestamp, Actor = row.Actor, Subject = row.Subject,
        Role = row.Role, ActionCode = row.ActionCode, ExpectedVersion = row.ExpectedVersion,
        ReceiptCode = row.ReceiptCode, ResultVersion = row.ResultVersion, CompletedAt = row.CompletedAt,
        ReconciledBy = row.ReconciledBy, ReconciledAt = row.ReconciledAt,
    };

    private sealed class FixtureRepository<T>(Func<T, T> clone, Func<T, (string, string)> key,
        Func<T, string?> version, Action<T, string> setVersion) : IRepository<T> where T : class
    {
        private readonly Dictionary<(string, string), T> data = [];
        private int revision;
        public int Writes { get; private set; }
        public int Count { get { lock (data) return data.Count; } }
        public bool LoseNextWriteResponse { get; set; }
        public bool FailNextUpdateBeforeWrite { get; set; }

        public void Seed(T item)
        {
            lock (data)
            {
                T copy = clone(item);
                setVersion(copy, "fixture-" + ++revision);
                data.Add(key(copy), copy);
            }
        }

        public T Single() { lock (data) return clone(data.Values.Single()); }

        public async Task<T?> RetrieveAsync(string partitionKey, string rowKey, IList<string>? fields = null,
            CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            lock (data) return data.TryGetValue((partitionKey, rowKey), out T? value) ? clone(value) : null;
        }

        public Task<IEnumerable<T>> CreateAsync(IEnumerable<T> entities, bool replaceIfExist = false,
            DateTimeOffset? expiry = null, CancellationToken cancellationToken = default)
            => Write(entities, create: true, precondition: !replaceIfExist, cancellationToken);

        public Task<IEnumerable<T>> UpdateAsync(IEnumerable<T> entities, bool preconditionCheck = true,
            bool mergeIfExists = false, CancellationToken cancellationToken = default)
            => Write(entities, create: false, precondition: preconditionCheck, cancellationToken);

        private async Task<IEnumerable<T>> Write(IEnumerable<T> entities, bool create, bool precondition, CancellationToken cancellationToken)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            lock (data)
            {
                if (!create && FailNextUpdateBeforeWrite)
                {
                    FailNextUpdateBeforeWrite = false;
                    throw new InvalidOperationException("synthetic no receipt write");
                }
                List<T> stored = [];
                foreach (T entity in entities)
                {
                    bool found = data.TryGetValue(key(entity), out T? existing);
                    if (create && found && precondition || !create && (!found || precondition && version(existing!) != version(entity)))
                        throw new InvalidOperationException("synthetic conditional rejection");
                    T copy = clone(entity);
                    setVersion(copy, "fixture-" + ++revision);
                    data[key(entity)] = copy;
                    Writes++;
                    stored.Add(clone(copy));
                }
                if (LoseNextWriteResponse)
                {
                    LoseNextWriteResponse = false;
                    throw new InvalidOperationException("synthetic lost committed receipt");
                }
                return stored;
            }
        }

        public Task<bool> ExistsAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task DeleteAsync(IEnumerable<T> entities, bool preconditionCheck = true, bool successIfNotExist = true, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<EntityBag<T>> GetAsync(int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<EntityBag<T>> GetAsync(string partitionKey, int limit, string? continuationToken = null, IList<string>? fields = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public IAsyncEnumerable<T> GetAsync(IList<string>? fields = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public IAsyncEnumerable<T> GetAsync(string partitionKey, IList<string>? fields = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
