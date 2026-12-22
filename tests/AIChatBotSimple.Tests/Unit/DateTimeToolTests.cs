using AIChatBotSimple;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class DateTimeToolTests
{
    private static readonly TimeZoneInfo TestZone =
        TimeZoneInfo.CreateCustomTimeZone("Test/Zone", TimeSpan.FromHours(5), "Test", "Test");

    private readonly DateTimeTool _tool = new(TestZone);

    [Fact]
    public void GetCurrentDateTime_WithoutZone_UsesDefaultZone()
    {
        string result = _tool.GetCurrentDateTime(null);

        Assert.Contains("Test/Zone", result);
        Assert.Contains("UTC+5", result);
    }

    [Fact]
    public void GetCurrentDateTime_WithZone_UsesRequestedZone()
    {
        string result = _tool.GetCurrentDateTime("UTC");

        Assert.Contains("UTC", result);
        Assert.Contains("UTC+0", result);
    }

    [Fact]
    public void GetCurrentDateTime_UnknownZone_FallsBackToDefault()
    {
        string result = _tool.GetCurrentDateTime("Нет/Такого");

        Assert.Contains("Test/Zone", result);
    }

    [Fact]
    public void GetCurrentDateTime_ReturnsDateAndTime()
    {
        string result = _tool.GetCurrentDateTime(null);

        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}, .+, Test/Zone, UTC\+5$", result);
    }
}
