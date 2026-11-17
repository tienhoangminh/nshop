using nShop.Inventory.Application;

namespace nShop.Inventory.UnitTests;

public class OperationRequestFingerprintTests
{
    [Fact]
    public void DecimalValue_NormalizesEquivalentScaleRepresentations()
    {
        Assert.Equal(
            OperationRequestFingerprint.DecimalValue(10.123m),
            OperationRequestFingerprint.DecimalValue(10.1230m));
    }

    [Fact]
    public void Create_ChangesWhenAnyCanonicalFieldChanges()
    {
        var first = OperationRequestFingerprint.Create("ReceiveStock", "tenant", "warehouse", "10.1");
        var changed = OperationRequestFingerprint.Create("ReceiveStock", "tenant", "warehouse", "10.2");

        Assert.NotEqual(first, changed);
        Assert.Equal(64, first.Length);
    }
}
