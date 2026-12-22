using AIChatBotSimple;
using Xunit;

namespace AIChatBotSimple.Tests.Integration;

[Trait("Category", "Integration")]
public class WebPageToolTests
{
    private readonly WebPageTool _tool = new();

    [Fact]
    public async Task FetchWebPage_InvalidUrl_ReturnsMessage()
    {
        Assert.Equal("Некорректный адрес.", await _tool.FetchWebPage("не адрес"));
    }

    [Fact]
    public async Task FetchWebPage_NonHttpScheme_IsRejected()
    {
        Assert.Equal("Поддерживаются только адреса http и https.",
            await _tool.FetchWebPage("ftp://example.com/file"));
    }

    [Theory]
    [InlineData("http://localhost:8080/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://127.1.2.3/")]
    [InlineData("http://10.0.0.1/")]
    [InlineData("http://172.20.0.1/")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://169.254.1.1/")]
    public async Task FetchWebPage_InternalAddress_IsRejected(string url)
    {
        string result = await _tool.FetchWebPage(url);

        Assert.Contains("внутреннюю сеть", result);
    }
}
