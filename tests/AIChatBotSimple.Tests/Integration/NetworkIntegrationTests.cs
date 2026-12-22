using AIChatBotSimple;
using Xunit;

namespace AIChatBotSimple.Tests.Integration;

/// <summary>
/// Тесты, которым нужен интернет. По умолчанию пропускаются.
/// Запуск: $env:AICHATBOT_NETWORK_TESTS = "1"; dotnet test --filter Category=Network
/// </summary>
[Trait("Category", "Network")]
public class NetworkIntegrationTests
{
    private static bool Enabled =>
        Environment.GetEnvironmentVariable("AICHATBOT_NETWORK_TESTS") == "1";

    [Fact]
    public async Task WebPage_ReadsPublicPage()
    {
        if (!Enabled) return;

        string result = await new WebPageTool().FetchWebPage("https://example.com/");

        Assert.Contains("documentation examples", result);
    }

    [Fact]
    public async Task Currency_ReturnsUsdRate()
    {
        if (!Enabled) return;

        string result = await new CurrencyTool().GetCurrencyRate("USD");

        Assert.Contains("ЦБ РФ", result);
        Assert.Contains("USD", result);
    }

    [Fact]
    public async Task Weather_ReturnsForecast()
    {
        if (!Enabled) return;

        string result = await new WeatherTool().GetWeather("Москва", 1);

        Assert.Contains("Погода:", result);
        Assert.Contains("Москва", result);
    }
}
