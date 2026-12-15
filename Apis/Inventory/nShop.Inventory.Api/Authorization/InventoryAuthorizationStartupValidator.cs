using Microsoft.Extensions.Hosting;
using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.Api.Authorization;

public sealed class InventoryAuthorizationStartupValidator : IHostedService
{
    private readonly IHostEnvironment _hostEnvironment;
    private readonly IReadOnlyList<IPermissionResolver> _resolvers;
    private readonly InventoryAuthorizationOptions _options;

    public InventoryAuthorizationStartupValidator(
        IHostEnvironment hostEnvironment,
        IEnumerable<IPermissionResolver> resolvers,
        InventoryAuthorizationOptions options)
    {
        _hostEnvironment = hostEnvironment;
        _resolvers = resolvers.ToArray();
        _options = options;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var environment = AuthorizationEnvironmentMapper.Map(_hostEnvironment);

        if (_resolvers.Count != 1)
        {
            throw new InvalidOperationException(
                $"Inventory authorization requires exactly one IPermissionResolver for environment '{environment}'.");
        }

        var resolver = _resolvers[0];
        if (!AuthorizationAuthorityPolicy.IsAccepted(environment, resolver.AuthorityKind))
        {
            throw new InvalidOperationException(
                $"Inventory authorization authority '{resolver.AuthorityKind}' is not accepted in environment '{environment}'.");
        }

        if (_options.Timeout <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                "Inventory authorization timeout must be greater than zero.");
        }

        if (_options.MaxAttempts < 1)
        {
            throw new InvalidOperationException(
                "Inventory authorization max attempts must be at least one.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
