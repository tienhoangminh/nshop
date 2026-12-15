using System.Reflection;
using nShop.Inventory.Application.Authorization;
using nShop.Security.Abstractions;

namespace nShop.Inventory.UnitTests.Authorization;

public class InventoryAuthorizerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid OtherTenantId = Guid.NewGuid();
    private static readonly ActorIdentity UserActor = new(ActorKind.User, "user-1");
    private static readonly ActorIdentity OtherUserActor = new(ActorKind.User, "user-2");
    private static readonly ActorIdentity ServiceActor = new(ActorKind.Service, "service-1");
    private static readonly ActorIdentity SystemActor = new(ActorKind.System, "system-1");

    [Fact]
    public async Task Exact_actor_tenant_and_permission_grant_is_allowed()
    {
        var grant = Grant(InventoryPermissions.BalanceRead);
        var resolver = Resolving(grant);

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Allowed, decision.Outcome);
        Assert.True(decision.IsAllowed);
        Assert.Equal(InventoryPermissions.BalanceRead, decision.Permission);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Service_actor_with_an_exact_grant_is_allowed()
    {
        var resolver = Resolving(Grant(InventoryPermissions.StockReceive, ServiceActor));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(ServiceActor), InventoryPermissions.StockReceive);

        Assert.Equal(AuthorizationOutcome.Allowed, decision.Outcome);
    }

    [Fact]
    public async Task Valid_empty_resolution_is_denied()
    {
        var resolver = Resolving();

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public async Task Grant_for_another_actor_subject_is_denied()
    {
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead, OtherUserActor));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
    }

    [Fact]
    public async Task Grant_for_another_actor_kind_with_the_same_subject_is_denied()
    {
        var serviceGrant = Grant(InventoryPermissions.BalanceRead, ServiceActor);
        var resolver = Resolving(serviceGrant);

        var userWithSameSubject = new ActorIdentity(ActorKind.User, ServiceActor.Subject);
        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(userWithSameSubject), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
    }

    [Fact]
    public async Task Grant_for_another_tenant_is_denied()
    {
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead, tenantId: OtherTenantId));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
    }

    [Fact]
    public async Task Grant_for_another_permission_is_denied()
    {
        var resolver = Resolving(Grant(InventoryPermissions.ReservationRead));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
    }

    [Fact]
    public async Task Unrelated_grants_are_not_unioned_into_access()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            Task.FromResult(PermissionResolution.Resolved(
            [
                Grant(InventoryPermissions.ReservationRead),
                Grant(InventoryPermissions.StockAdjust, OtherUserActor),
                Grant(InventoryPermissions.StockReceive, tenantId: OtherTenantId)
            ])));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
    }

    [Fact]
    public async Task Exact_grant_is_allowed_alongside_unrelated_grants()
    {
        var resolver = Resolving(
            Grant(InventoryPermissions.ReservationRead),
            Grant(InventoryPermissions.BalanceRead),
            Grant(InventoryPermissions.StockAdjust, OtherUserActor));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Allowed, decision.Outcome);
    }

    [Fact]
    public async Task Resolver_receives_only_the_actor_and_tenant_lookup_context()
    {
        ActorIdentity? capturedActor = null;
        Guid capturedTenant = Guid.Empty;

        var resolver = new StubPermissionResolver((actor, tenant, _) =>
        {
            capturedActor = actor;
            capturedTenant = tenant;
            return Task.FromResult(PermissionResolution.Resolved([]));
        });

        await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(UserActor, capturedActor);
        Assert.Equal(TenantId, capturedTenant);
    }

    [Fact]
    public async Task System_context_is_invalid_and_does_not_call_the_resolver()
    {
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(new SystemExecutionContext(SystemActor), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.InvalidContext, decision.Outcome);
        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public async Task Transient_failure_is_retried_until_resolved()
    {
        var calls = 0;
        var resolver = new StubPermissionResolver((_, _, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? PermissionResolution.TransientFailure()
                : PermissionResolution.Resolved([Grant(InventoryPermissions.BalanceRead)]));
        });

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Allowed, decision.Outcome);
        Assert.Equal(2, resolver.CallCount);
    }

    [Fact]
    public async Task Transient_failure_exhausts_the_configured_attempts()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            Task.FromResult(PermissionResolution.TransientFailure()));
        var options = new InventoryAuthorizationOptions { MaxAttempts = 3 };

        var decision = await CreateAuthorizer(resolver, options)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(3, resolver.CallCount);
    }

    [Fact]
    public async Task Permanent_failure_is_unavailable_without_retry()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            Task.FromResult(PermissionResolution.PermanentFailure()));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Invalid_resolution_is_unavailable_without_retry()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            Task.FromResult(PermissionResolution.Invalid()));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Resolver_exception_is_unavailable_without_retry()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            throw new InvalidOperationException("authority failed"));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Null_resolution_is_unavailable_without_retry()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            Task.FromResult<PermissionResolution>(null!));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Malformed_resolved_grants_fail_closed_as_unavailable()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            Task.FromResult(CreateMalformedResolvedResolution()));

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Timeout_is_unavailable_without_retry()
    {
        var never = new TaskCompletionSource<PermissionResolution>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new StubPermissionResolver((_, _, _) => never.Task);
        var options = new InventoryAuthorizationOptions
        {
            Timeout = TimeSpan.FromMilliseconds(50),
            MaxAttempts = 3
        };

        var decision = await CreateAuthorizer(resolver, options)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var resolver = new StubPermissionResolver(async (_, _, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return PermissionResolution.Resolved([]);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateAuthorizer(resolver).AuthorizeAsync(
                TenantContext(),
                InventoryPermissions.BalanceRead,
                cancellation.Token));
    }

    [Fact]
    public async Task Pre_canceled_token_prevents_resolver_invocation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateAuthorizer(resolver).AuthorizeAsync(
                TenantContext(),
                InventoryPermissions.BalanceRead,
                cancellation.Token));

        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public async Task Cancellation_between_transient_attempts_propagates()
    {
        using var cancellation = new CancellationTokenSource();

        var resolver = new StubPermissionResolver((_, _, _) =>
        {
            cancellation.Cancel();
            return Task.FromResult(PermissionResolution.TransientFailure());
        });
        var options = new InventoryAuthorizationOptions { MaxAttempts = 3 };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateAuthorizer(resolver, options).AuthorizeAsync(
                TenantContext(),
                InventoryPermissions.BalanceRead,
                cancellation.Token));

        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Max_attempts_of_one_does_not_retry_transient_failure()
    {
        var resolver = new StubPermissionResolver((_, _, _) =>
            Task.FromResult(PermissionResolution.TransientFailure()));
        var options = new InventoryAuthorizationOptions { MaxAttempts = 1 };

        var decision = await CreateAuthorizer(resolver, options)
            .AuthorizeAsync(TenantContext(), InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Undefined_permission_is_denied()
    {
        var resolver = Resolving();

        var decision = await CreateAuthorizer(resolver)
            .AuthorizeAsync(TenantContext(), "inventory.stock.unknown");

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
    }

    [Fact]
    public async Task Null_context_is_rejected()
    {
        var resolver = Resolving();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            CreateAuthorizer(resolver).AuthorizeAsync(
                null!,
                InventoryPermissions.BalanceRead));
    }

    [Fact]
    public async Task Null_permission_is_rejected()
    {
        var resolver = Resolving();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            CreateAuthorizer(resolver).AuthorizeAsync(TenantContext(), null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Empty_or_whitespace_permission_is_rejected(string permission)
    {
        var resolver = Resolving();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            CreateAuthorizer(resolver).AuthorizeAsync(TenantContext(), permission));
    }

    [Fact]
    public void Null_resolver_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new InventoryAuthorizer(null!, new InventoryAuthorizationOptions()));
    }

    [Fact]
    public void Null_options_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new InventoryAuthorizer(new StubPermissionResolver((_, _, _) =>
                Task.FromResult(PermissionResolution.Resolved([]))), null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Non_positive_timeout_is_rejected(int milliseconds)
    {
        var options = new InventoryAuthorizationOptions
        {
            Timeout = TimeSpan.FromMilliseconds(milliseconds)
        };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreateAuthorizer(Resolving(), options));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Non_positive_max_attempts_is_rejected(int maxAttempts)
    {
        var options = new InventoryAuthorizationOptions { MaxAttempts = maxAttempts };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreateAuthorizer(Resolving(), options));
    }

    private static TenantExecutionContext TenantContext(ActorIdentity? actor = null) =>
        new(TenantId, actor ?? UserActor);

    private static InventoryGrant Grant(
        string permission,
        ActorIdentity? actor = null,
        Guid? tenantId = null) =>
        new(actor ?? UserActor, tenantId ?? TenantId, permission);

    private static StubPermissionResolver Resolving(params InventoryGrant[] grants) =>
        new((_, _, _) => Task.FromResult(PermissionResolution.Resolved(grants)));

    private static PermissionResolution CreateMalformedResolvedResolution()
    {
        var constructor = typeof(PermissionResolution).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            [typeof(PermissionResolutionStatus), typeof(IReadOnlyList<InventoryGrant>)],
            null);

        Assert.NotNull(constructor);

        return (PermissionResolution)constructor.Invoke(
            new object?[]
            {
                PermissionResolutionStatus.Resolved,
                new InventoryGrant[] { null! }
            });
    }

    private static InventoryAuthorizer CreateAuthorizer(
        StubPermissionResolver resolver,
        InventoryAuthorizationOptions? options = null) =>
        new(resolver, options ?? new InventoryAuthorizationOptions());

    private sealed class StubPermissionResolver : IPermissionResolver
    {
        private readonly Func<ActorIdentity, Guid, CancellationToken, Task<PermissionResolution>>
            _resolve;

        public StubPermissionResolver(
            Func<ActorIdentity, Guid, CancellationToken, Task<PermissionResolution>> resolve,
            AuthorizationAuthorityKind authorityKind = AuthorizationAuthorityKind.Test)
        {
            _resolve = resolve;
            AuthorityKind = authorityKind;
        }

        public AuthorizationAuthorityKind AuthorityKind { get; }
        public int CallCount { get; private set; }

        public Task<PermissionResolution> ResolveAsync(
            ActorIdentity actor,
            Guid tenantId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return _resolve(actor, tenantId, cancellationToken);
        }
    }
}
