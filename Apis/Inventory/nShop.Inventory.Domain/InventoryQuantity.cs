using System.Numerics;

namespace nShop.Inventory.Domain;

public static class InventoryQuantity
{
    public const decimal Maximum = 999999999999999.999m;

    private static readonly BigInteger MaximumScaled = BigInteger.Parse("999999999999999999");

    public static bool IsValid(decimal value)
    {
        var bits = decimal.GetBits(value);
        var scale = (bits[3] >> 16) & 0x7F;
        var magnitude = (BigInteger)(uint)bits[0]
                        | ((BigInteger)(uint)bits[1] << 32)
                        | ((BigInteger)(uint)bits[2] << 64);

        if (magnitude * 1000 > MaximumScaled * BigInteger.Pow(10, scale))
        {
            return false;
        }

        return scale <= 3 || magnitude % BigInteger.Pow(10, scale - 3) == BigInteger.Zero;
    }

    public static decimal Validate(decimal value, string parameterName)
    {
        if (!IsValid(value))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                $"Quantity must be exactly representable at scale 3 and not exceed {Maximum} in magnitude.");
        }

        return value;
    }
}
