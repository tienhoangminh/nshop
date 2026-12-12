using System.Globalization;
using EventStore.Client;

namespace nShop.Catalog.Api.Publishing;

public class EventRelayOptions
{
    public const string SectionName = "Catalog:EventRelay";

    public string IntegrationGroupName { get; set; } = "catalog-integration";
    public string ProjectionGroupName { get; set; } = "catalog-projection";

    public string IntegrationTopic { get; set; } = "catalog";
    public string ProjectionTopic { get; set; } = "catalog-projection";

    /// <summary>
    /// Position to start the integration subscription from when creating its group.
    /// Must be set to "Start", "End", or a commit:prepare position.
    /// </summary>
    public string? IntegrationStartFrom { get; set; }

    /// <summary>
    /// Position to start the projection subscription from when creating its group.
    /// Must be set to "Start", "End", or a commit:prepare position.
    /// </summary>
    public string? ProjectionStartFrom { get; set; }

    public int MaxRetryCount { get; set; } = 10;
    public int MessageTimeoutSeconds { get; set; } = 30;
    public int BufferSize { get; set; } = 10;
    public int CheckPointAfterSeconds { get; set; } = 1;
    public int CheckPointLowerBound { get; set; } = 1;
    public int CheckPointUpperBound { get; set; } = 10;
    public int ReconnectDelaySeconds { get; set; } = 2;

    internal static bool TryParseStartPosition(string? value, out IPosition? position)
    {
        position = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var startFrom = value.Trim();
        if (startFrom.Equals("Start", StringComparison.OrdinalIgnoreCase))
        {
            position = Position.Start;
            return true;
        }

        if (startFrom.Equals("End", StringComparison.OrdinalIgnoreCase))
        {
            position = Position.End;
            return true;
        }

        var parts = startFrom.Split(':');
        if (parts.Length == 2 &&
            ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var commit) &&
            ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prepare) &&
            commit >= prepare)
        {
            position = new Position(commit, prepare);
            return true;
        }

        return false;
    }
}
