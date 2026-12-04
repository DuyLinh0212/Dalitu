using System.Text.Json;
using HuTube.Infrastructure.Operations;

namespace HuTube.UnitTests;

public sealed class RenderMemoryMetricsTests
{
    [Fact]
    public void SelectsTheNewestValidMemorySample()
    {
        using var json = JsonDocument.Parse("""
            [
              {"unit":"bytes","values":[
                {"timestamp":"2026-12-04T12:41:00Z","value":148058110},
                {"timestamp":"2026-12-04T12:40:00Z","value":126853120},
                {"timestamp":"2026-12-04T12:42:00Z","value":null},
                {"timestamp":"bad timestamp","value":100}
              ]},
              {"unit":"GB","values":[{"timestamp":"2026-12-04T12:39:00Z","value":0.512}]}
            ]
            """);

        var sample = AdminOperationsService.ReadLatestRenderMemorySample(json.RootElement);

        Assert.Equal((148058110L, new DateTimeOffset(2026, 12, 4, 12, 41, 0, TimeSpan.Zero)), sample);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"message\":\"unavailable\"}")]
    [InlineData("[{\"unit\":\"requests\",\"values\":[{\"timestamp\":\"2026-12-04T12:41:00Z\",\"value\":42}]}]")]
    public void LeavesUnavailableOrUnrecognisedMetricsUnmeasured(string payload)
    {
        using var json = JsonDocument.Parse(payload);

        Assert.Null(AdminOperationsService.ReadLatestRenderMemorySample(json.RootElement));
    }
}
