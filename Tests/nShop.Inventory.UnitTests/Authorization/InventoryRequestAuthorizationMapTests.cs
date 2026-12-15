using MediatR;
using nShop.Inventory.Application.Authorization;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Queries;

namespace nShop.Inventory.UnitTests.Authorization;

public class InventoryRequestAuthorizationMapTests
{
    public static IEnumerable<object[]> ExpectedMappings()
    {
        yield return [typeof(GetStockBalanceQuery), InventoryPermissions.BalanceRead];
        yield return [typeof(GetStockReservationQuery), InventoryPermissions.ReservationRead];
        yield return [typeof(ReserveStockCommand), InventoryPermissions.ReservationReserve];
        yield return [typeof(ReleaseStockReservationCommand), InventoryPermissions.ReservationRelease];
        yield return [typeof(FulfillStockReservationCommand), InventoryPermissions.ReservationFulfill];
        yield return [typeof(ReceiveStockCommand), InventoryPermissions.StockReceive];
        yield return [typeof(AdjustStockCommand), InventoryPermissions.StockAdjust];
        yield return [typeof(ReturnStockCommand), InventoryPermissions.StockReturn];
        yield return [typeof(TransferStockCommand), InventoryPermissions.StockTransfer];
    }

    [Theory]
    [MemberData(nameof(ExpectedMappings))]
    public void Maps_exact_request_type(Type requestType, string permission)
    {
        Assert.True(InventoryRequestAuthorizationMap.TryGetPermission(requestType, out var mapped));
        Assert.Equal(permission, mapped);
    }

    [Fact]
    public void Maps_exactly_nine_request_types()
    {
        Assert.Equal(9, InventoryRequestAuthorizationMap.Mappings.Count);

        var expectedTypes = ExpectedMappings()
            .Select(mapping => (Type)mapping[0])
            .ToHashSet();

        Assert.True(expectedTypes.SetEquals(InventoryRequestAuthorizationMap.Mappings.Keys));
    }

    [Fact]
    public void Unmapped_request_has_no_implicit_permission()
    {
        Assert.False(InventoryRequestAuthorizationMap.TryGetPermission(
            typeof(UnmappedRequest),
            out var permission));
        Assert.Null(permission);
    }

    [Fact]
    public void Unknown_type_has_no_implicit_permission()
    {
        Assert.False(InventoryRequestAuthorizationMap.TryGetPermission(
            typeof(string),
            out var permission));
        Assert.Null(permission);
    }

    [Fact]
    public void Null_request_type_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            InventoryRequestAuthorizationMap.TryGetPermission(null!, out _));
    }

    [Fact]
    public void Mapped_permissions_are_defined_and_never_wildcards()
    {
        Assert.All(InventoryRequestAuthorizationMap.Mappings.Values, permission =>
        {
            Assert.True(InventoryPermissions.IsDefined(permission));
            Assert.DoesNotContain("*", permission);
        });
    }

    private sealed record UnmappedRequest : IRequest;
}
