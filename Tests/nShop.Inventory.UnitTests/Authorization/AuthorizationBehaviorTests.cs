using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Authorization;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Application.Queries;
using nShop.Inventory.Domain;
using nShop.Security.Abstractions;

namespace nShop.Inventory.UnitTests.Authorization;

public class AuthorizationBehaviorTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly ActorIdentity UserActor = new(ActorKind.User, "user-1");
    private static readonly ActorIdentity ServiceActor = new(ActorKind.Service, "service-1");
    private static readonly ActorIdentity SystemActor = new(ActorKind.System, "system-1");
    private static readonly GetStockBalanceQuery BalanceQuery =
        new(Guid.NewGuid(), Guid.NewGuid());

    [Fact]
    public async Task Allowed_request_invokes_next_once_and_maps_the_expected_permission()
    {
        var sequence = new List<string>();
        var authorizer = new StubAuthorizer((_, permission, _) =>
        {
            sequence.Add("authorize");
            return Task.FromResult(AuthorizationDecision.Allowed(permission));
        });
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            authorizer,
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        var result = await behavior.Handle(
            BalanceQuery,
            () =>
            {
                sequence.Add("next");
                nextCalls++;
                return Task.FromResult(NextResult());
            },
            CancellationToken.None);

        Assert.Equal(["authorize", "next"], sequence);
        Assert.Equal(1, nextCalls);
        Assert.Equal(InventoryError.StockNotFound, result.Error);
        Assert.Equal(InventoryPermissions.BalanceRead, authorizer.LastPermission);
        var tenantContext = Assert.IsType<TenantExecutionContext>(authorizer.LastContext);
        Assert.Equal(TenantId, tenantContext.TenantId);
        Assert.Equal(UserActor, tenantContext.Actor);
    }

    [Fact]
    public async Task Exact_grant_allows_request_and_invokes_next_once()
    {
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead));
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            CreateAuthorizer(resolver),
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        var result = await behavior.Handle(
            BalanceQuery,
            () =>
            {
                nextCalls++;
                return Task.FromResult(NextResult());
            },
            CancellationToken.None);

        Assert.Equal(1, nextCalls);
        Assert.Equal(1, resolver.CallCount);
        Assert.Equal(InventoryError.StockNotFound, result.Error);
    }

    [Fact]
    public async Task Empty_valid_grant_set_denies_without_invoking_next()
    {
        var resolver = new StubResolver((_, _, _) =>
            Task.FromResult(PermissionResolution.Resolved([])));
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            CreateAuthorizer(resolver),
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.PermissionDenied, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Grant_for_another_permission_denies_without_invoking_next()
    {
        var resolver = Resolving(Grant(InventoryPermissions.ReservationRead));
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            CreateAuthorizer(resolver),
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.PermissionDenied, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(1, resolver.CallCount);
    }

    [Fact]
    public async Task Missing_actor_fails_as_invalid_execution_context_without_invoking_authorizer()
    {
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead));
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            CreateAuthorizer(resolver),
            new StubActorContext(null),
            TenantId);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.InvalidExecutionContext, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(0, resolver.CallCount);
    }

    [Theory]
    [InlineData(ActorKind.User)]
    [InlineData(ActorKind.Service)]
    public async Task Empty_tenant_for_user_or_service_fails_as_invalid_tenant_context(
        ActorKind actorKind)
    {
        var actor = new ActorIdentity(actorKind, "actor-1");
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead, actor));
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            CreateAuthorizer(resolver),
            new StubActorContext(actor),
            Guid.Empty);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.InvalidTenantContext, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public async Task System_actor_is_denied_without_invoking_the_permission_resolver()
    {
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead, SystemActor));
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            CreateAuthorizer(resolver),
            new StubActorContext(SystemActor),
            TenantId);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.PermissionDenied, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public async Task Unmapped_request_fails_closed_without_invoking_next_or_the_resolver()
    {
        var resolver = Resolving(Grant(InventoryPermissions.BalanceRead));
        var behavior = new AuthorizationBehavior<UnmappedRequest, string>(
            CreateAuthorizer(resolver),
            new StubActorContext(UserActor),
            new StubTenantContext(TenantId));
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            behavior.Handle(
                new UnmappedRequest(),
                () =>
                {
                    nextCalls++;
                    return Task.FromResult("next");
                },
                CancellationToken.None));

        Assert.Contains("No inventory permission is mapped", exception.Message);
        Assert.Equal(0, nextCalls);
        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public async Task Denied_decision_never_invokes_next()
    {
        var authorizer = StubAuthorizer.Denying();
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            authorizer,
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.PermissionDenied, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(1, authorizer.CallCount);
    }

    [Fact]
    public async Task Invalid_context_decision_never_invokes_next()
    {
        var authorizer = StubAuthorizer.InvalidContext();
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            authorizer,
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.InvalidExecutionContext, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(1, authorizer.CallCount);
    }

    [Fact]
    public async Task Unavailable_decision_never_invokes_next()
    {
        var authorizer = StubAuthorizer.Unavailable();
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            authorizer,
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        var exception = await Assert.ThrowsAsync<InventoryAuthorizationException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(InventoryError.AuthorizationUnavailable, exception.Error);
        Assert.Equal(0, nextCalls);
        Assert.Equal(1, authorizer.CallCount);
    }

    [Fact]
    public async Task Pre_canceled_token_propagates_without_invoking_authorizer_or_next()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var authorizer = StubAuthorizer.Allowing();
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            authorizer,
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                cancellation.Token));

        Assert.Equal(0, nextCalls);
        Assert.Equal(0, authorizer.CallCount);
    }

    [Fact]
    public async Task Authorizer_cancellation_propagates_without_invoking_next()
    {
        var authorizer = StubAuthorizer.Canceling();
        var behavior = CreateBehavior<GetStockBalanceQuery>(
            authorizer,
            new StubActorContext(UserActor),
            TenantId);
        var nextCalls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            behavior.Handle(
                BalanceQuery,
                () =>
                {
                    nextCalls++;
                    return Task.FromResult(NextResult());
                },
                CancellationToken.None));

        Assert.Equal(0, nextCalls);
        Assert.Equal(1, authorizer.CallCount);
    }

    private static AuthorizationBehavior<TRequest, InventoryResult<StockBalance>> CreateBehavior<TRequest>(
        IInventoryAuthorizer authorizer,
        IInventoryActorContext actorContext,
        Guid tenantId)
        where TRequest : notnull =>
        new(authorizer, actorContext, new StubTenantContext(tenantId));

    private static InventoryResult<StockBalance> NextResult() =>
        InventoryResult<StockBalance>.Failure(InventoryError.StockNotFound);

    private static InventoryGrant Grant(
        string permission,
        ActorIdentity? actor = null) =>
        new(actor ?? UserActor, TenantId, permission);

    private static StubResolver Resolving(params InventoryGrant[] grants) =>
        new((_, _, _) => Task.FromResult(PermissionResolution.Resolved(grants)));

    private static InventoryAuthorizer CreateAuthorizer(StubResolver resolver) =>
        new(resolver, new InventoryAuthorizationOptions());

    private sealed class StubActorContext(ActorIdentity? actor) : IInventoryActorContext
    {
        public ActorIdentity? Actor { get; } = actor;
    }

    private sealed class StubTenantContext(Guid tenantId) : IInventoryTenantContext
    {
        public Guid TenantId { get; } = tenantId;
    }

    private sealed class StubAuthorizer(
        Func<RequestExecutionContext, string, CancellationToken, Task<AuthorizationDecision>>
            authorize)
        : IInventoryAuthorizer
    {
        public int CallCount { get; private set; }
        public RequestExecutionContext? LastContext { get; private set; }
        public string? LastPermission { get; private set; }

        public Task<AuthorizationDecision> AuthorizeAsync(
            RequestExecutionContext context,
            string permission,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastContext = context;
            LastPermission = permission;
            return authorize(context, permission, cancellationToken);
        }

        public static StubAuthorizer Allowing() =>
            new((_, permission, _) =>
                Task.FromResult(AuthorizationDecision.Allowed(permission)));

        public static StubAuthorizer Denying() =>
            new((_, permission, _) =>
                Task.FromResult(AuthorizationDecision.Denied(permission)));

        public static StubAuthorizer InvalidContext() =>
            new((_, permission, _) =>
                Task.FromResult(AuthorizationDecision.InvalidContext(permission)));

        public static StubAuthorizer Unavailable() =>
            new((_, permission, _) =>
                Task.FromResult(AuthorizationDecision.Unavailable(permission)));

        public static StubAuthorizer Canceling() =>
            new((_, _, _) =>
                Task.FromException<AuthorizationDecision>(new OperationCanceledException()));
    }

    private sealed class StubResolver(
        Func<ActorIdentity, Guid, CancellationToken, Task<PermissionResolution>> resolve)
        : IPermissionResolver
    {
        public AuthorizationAuthorityKind AuthorityKind => AuthorizationAuthorityKind.Test;
        public int CallCount { get; private set; }

        public Task<PermissionResolution> ResolveAsync(
            ActorIdentity actor,
            Guid tenantId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return resolve(actor, tenantId, cancellationToken);
        }
    }

    private sealed record UnmappedRequest : IRequest<string>;
}
