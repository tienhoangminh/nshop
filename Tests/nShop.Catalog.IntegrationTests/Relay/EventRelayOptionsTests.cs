using EventStore.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using nShop.Catalog.Api.Publishing;

namespace nShop.Catalog.IntegrationTests.Relay;

public class EventRelayOptionsTests
{
    [Theory]
    [InlineData("Start")]
    [InlineData("End")]
    [InlineData(" 34:12 ")]
    public void Try_parse_start_position_accepts_supported_values(string value)
    {
        Assert.True(EventRelayOptions.TryParseStartPosition(value, out var position));
        Assert.NotNull(position);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("latest")]
    [InlineData("12:")]
    [InlineData("12:34")]
    [InlineData("-1:2")]
    [InlineData("1:2:3")]
    public void Try_parse_start_position_rejects_missing_or_invalid_values(string? value)
    {
        Assert.False(EventRelayOptions.TryParseStartPosition(value, out _));
    }

    [Fact]
    public void Try_parse_start_position_maps_start_and_end_to_eventstore_positions()
    {
        Assert.True(EventRelayOptions.TryParseStartPosition("Start", out var start));
        Assert.Equal(Position.Start, start);
        Assert.True(EventRelayOptions.TryParseStartPosition("End", out var end));
        Assert.Equal(Position.End, end);
    }

    [Fact]
    public void Relay_configuration_requires_independent_start_positions()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Catalog:EventRelay:IntegrationStartFrom"] = "Start",
                ["Catalog:EventRelay:ProjectionStartFrom"] = "End"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddCatalogEventRelays(configuration);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<EventRelayOptions>>().Value;

        Assert.Equal("Start", options.IntegrationStartFrom);
        Assert.Equal("End", options.ProjectionStartFrom);
    }

    [Theory]
    [InlineData("IntegrationStartFrom", "invalid")]
    [InlineData("ProjectionStartFrom", "")]
    [InlineData("IntegrationStartFrom", null)]
    public void Relay_configuration_rejects_invalid_start_positions(string option, string? value)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Catalog:EventRelay:IntegrationStartFrom"] = "Start",
            ["Catalog:EventRelay:ProjectionStartFrom"] = "End"
        };
        if (value is null)
        {
            settings.Remove($"Catalog:EventRelay:{option}");
        }
        else
        {
            settings[$"Catalog:EventRelay:{option}"] = value;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        var services = new ServiceCollection();
        services.AddCatalogEventRelays(configuration);

        using var provider = services.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<EventRelayOptions>>().Value);
    }
}
