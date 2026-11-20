namespace nShop.Catalog.Api.Publishing;

public class EventRelayOptions
{
    public const string SectionName = "Catalog:EventRelay";

    public string IntegrationGroupName { get; set; } = "catalog-integration";
    public string ProjectionGroupName { get; set; } = "catalog-projection";

    public string IntegrationTopic { get; set; } = "catalog";
    public string ProjectionTopic { get; set; } = "catalog-projection";

    /// <summary>
    /// Position to start subscription from when creating the subscription group.
    /// Values: "Start", "End", or a commit:prepare position string like "1234:1234".
    /// </summary>
    public string StartFrom { get; set; } = "Start";

    public int MaxRetryCount { get; set; } = 10;
    public int MessageTimeoutSeconds { get; set; } = 30;
    public int BufferSize { get; set; } = 10;
    public int CheckPointAfterSeconds { get; set; } = 1;
    public int CheckPointLowerBound { get; set; } = 1;
    public int CheckPointUpperBound { get; set; } = 10;
    public int ReconnectDelaySeconds { get; set; } = 2;
}
