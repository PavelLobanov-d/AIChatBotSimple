using AIChatBotSimple;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class UnitConverterToolTests
{
    private readonly UnitConverterTool _converter = new();

    [Theory]
    [InlineData(1, "км", "м", "1 км = 1000 м")]
    [InlineData(100, "C", "F", "100 C = 212 F")]
    [InlineData(32, "F", "C", "32 F = 0 C")]
    [InlineData(1024, "мб", "гб", "1024 мб = 1 гб")]
    [InlineData(36, "км/ч", "м/с", "36 км/ч = 10 м/с")]
    [InlineData(1, "кг", "фунты", "1 кг = 2,204623 фунты")]
    [InlineData(1, "дюймы", "см", "1 дюймы = 2,54 см")]
    public void ConvertUnits_ReturnsExpectedValue(double value, string from, string to, string expected)
    {
        Assert.Equal(expected, _converter.ConvertUnits(value, from, to));
    }

    [Fact]
    public void ConvertUnits_DifferentDimensions_ReturnsError()
    {
        Assert.Equal("Это разные величины: длина и масса.",
            _converter.ConvertUnits(1, "км", "кг"));
    }

    [Fact]
    public void ConvertUnits_UnknownUnit_ReturnsError()
    {
        Assert.Equal("Единица «парсек» не найдена.",
            _converter.ConvertUnits(1, "парсек", "м"));
    }

    [Theory]
    [InlineData("", "м")]
    [InlineData("км", "")]
    public void ConvertUnits_EmptyUnit_ReturnsError(string from, string to)
    {
        Assert.Equal("Укажите исходную и целевую единицы.",
            _converter.ConvertUnits(1, from, to));
    }

    [Fact]
    public void ConvertUnits_UnitWithDegreeSign_IsAccepted()
    {
        Assert.Equal("100 °C = 212 °F", _converter.ConvertUnits(100, "°C", "°F"));
    }
}
