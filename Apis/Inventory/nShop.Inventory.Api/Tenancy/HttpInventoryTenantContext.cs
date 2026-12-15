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

            var tenantClaims = user.FindAll("tenant_id").ToArray();
            if (tenantClaims.Length != 1)
            {
                return Guid.Empty;
            }

            var tenantClaim = tenantClaims[0].Value;
            if (string.IsNullOrWhiteSpace(tenantClaim) ||
                tenantClaim.Length != 36 ||
                !Guid.TryParseExact(tenantClaim, "D", out var tenantId) ||
                tenantId == Guid.Empty)
            {
                return Guid.Empty;
            }

            return tenantId;
        }
    }
}
