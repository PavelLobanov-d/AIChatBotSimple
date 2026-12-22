using AIChatBotSimple;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class CalculatorToolTests
{
    private readonly CalculatorTool _calculator = new();

    [Theory]
    [InlineData("2+2*2", "6")]
    [InlineData("(2+2)*2", "8")]
    [InlineData("-2^2", "-4")]
    [InlineData("(-2)^2", "4")]
    [InlineData("2^-2", "0.25")]
    [InlineData("2^3^2", "512")]
    [InlineData("10%3", "1")]
    [InlineData("2,5*2", "5")]
    [InlineData("-(2+3)*2", "-10")]
    [InlineData("2*-3", "-6")]
    public void Calculate_ReturnsExpectedValue(string expression, string expected)
    {
        Assert.Equal(expected, _calculator.Calculate(expression));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Calculate_EmptyExpression_ReturnsMessage(string expression)
    {
        Assert.Equal("Пустое выражение.", _calculator.Calculate(expression));
    }

    [Fact]
    public void Calculate_DivisionByZero_ReturnsError()
    {
        Assert.Equal("Не удалось вычислить: деление на ноль", _calculator.Calculate("1/0"));
    }

    [Fact]
    public void Calculate_ModuloByZero_ReturnsError()
    {
        Assert.Equal("Не удалось вычислить: деление на ноль", _calculator.Calculate("5%0"));
    }

    [Fact]
    public void Calculate_MissingClosingParenthesis_ReturnsError()
    {
        Assert.Equal("Не удалось вычислить: нет закрывающей скобки", _calculator.Calculate("(1+2"));
    }

    [Theory]
    [InlineData("2+")]
    [InlineData("abc")]
    public void Calculate_InvalidExpression_ReturnsError(string expression)
    {
        Assert.StartsWith("Не удалось вычислить:", _calculator.Calculate(expression));
    }
}
