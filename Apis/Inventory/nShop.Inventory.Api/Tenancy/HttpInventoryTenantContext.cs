using System.Security.Claims;
using nShop.Inventory.Application.Abstractions;

namespace nShop.Inventory.Api.Tenancy;

public sealed class HttpInventoryTenantContext(IHttpContextAccessor httpContextAccessor)
    : IInventoryTenantContext
{
    public Guid TenantId
    {
        get
        {
            var user = httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                return Guid.Empty;
            }

            return Guid.TryParse(user.FindFirstValue("tenant_id"), out var tenantId)
                ? tenantId
                : Guid.Empty;
        }
    }
}
