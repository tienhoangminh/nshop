using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using nShop.Inventory.Api.Tenancy;

namespace nShop.Inventory.IntegrationTests;

public sealed class HttpInventoryTenantContextTests
{
    [Fact]
    public void Missing_tenant_claim_is_invalid()
    {
        Assert.Equal(Guid.Empty, CreateContext().TenantId);
    }

    [Fact]
    public void Single_valid_tenant_claim_is_accepted()
    {
        var tenantId = Guid.NewGuid();

        Assert.Equal(tenantId, CreateContext(tenantId.ToString()).TenantId);
    }

    [Fact]
    public void Empty_tenant_claim_is_invalid()
    {
        Assert.Equal(Guid.Empty, CreateContext(string.Empty).TenantId);
    }

    [Fact]
    public void Whitespace_tenant_claim_is_invalid()
    {
        Assert.Equal(Guid.Empty, CreateContext("   ").TenantId);
    }

    [Fact]
    public void Zero_guid_tenant_claim_is_invalid()
    {
        Assert.Equal(Guid.Empty, CreateContext(Guid.Empty.ToString()).TenantId);
    }

    [Fact]
    public void Malformed_tenant_claim_is_invalid()
    {
        Assert.Equal(Guid.Empty, CreateContext("not-a-guid").TenantId);
    }

    [Fact]
    public void Duplicate_identical_tenant_claims_are_invalid()
    {
        var tenantId = Guid.NewGuid().ToString();

        Assert.Equal(Guid.Empty, CreateContext(tenantId, tenantId).TenantId);
    }

    [Fact]
    public void Duplicate_conflicting_tenant_claims_are_invalid()
    {
        Assert.Equal(
            Guid.Empty,
            CreateContext(Guid.NewGuid().ToString(), Guid.NewGuid().ToString()).TenantId);
    }

    [Fact]
    public void Whitespace_padded_tenant_claim_is_invalid()
    {
        Assert.Equal(
            Guid.Empty,
            CreateContext($" {Guid.NewGuid()} ").TenantId);
    }

    private static HttpInventoryTenantContext CreateContext(params string[] tenantClaims)
    {
        var claims = tenantClaims
            .Select(value => new Claim("tenant_id", value))
            .ToArray();
        var identity = new ClaimsIdentity(claims, authenticationType: "Test");
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(identity)
        };

        return new HttpInventoryTenantContext(
            new HttpContextAccessor { HttpContext = httpContext });
    }
}
