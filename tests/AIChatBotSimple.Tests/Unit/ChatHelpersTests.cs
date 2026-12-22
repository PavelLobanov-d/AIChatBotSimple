using AIChatBotSimple;
using Microsoft.Extensions.AI;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class ChatHelpersTests
{
    [Theory]
    [InlineData("Нарисуй кота", true)]
    [InlineData("нарисуйте мне дом", true)]
    [InlineData("Сгенерируй картинку с закатом", true)]
    [InlineData("Draw a cat", true)]
    [InlineData("create an image of a cat", true)]
    [InlineData("Что такое кот?", false)]
    [InlineData("", false)]
    public void LooksLikeImageRequest_DetectsRequest(string text, bool expected)
    {
        Assert.Equal(expected, ChatHelpers.LooksLikeImageRequest(text));
    }

    [Fact]
    public void TrimHistory_KeepsSystemAndLastTurns()
    {
        var history = History(
            "u1", "a1",
            "u2", "a2",
            "u3", "a3");

        ChatHelpers.TrimHistory(history, 2);

        Assert.Equal(5, history.Count);
        Assert.Equal(ChatRole.System, history[0].Role);
        Assert.Equal("u2", history[1].Text);
        Assert.Equal("a3", history[^1].Text);
    }

    [Fact]
    public void TrimHistory_WhenTurnsFit_DoesNothing()
    {
        var history = History("u1", "a1");

        ChatHelpers.TrimHistory(history, 5);

        Assert.Equal(3, history.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TrimHistory_NonPositiveLimit_DoesNothing(int limit)
    {
        var history = History("u1", "a1", "u2", "a2");

        ChatHelpers.TrimHistory(history, limit);

        Assert.Equal(5, history.Count);
    }

    [Fact]
    public void RollbackTurn_RemovesMessagesAfterIndex()
    {
        var history = History("u1", "a1");
        int before = history.Count;

        history.Add(new ChatMessage(ChatRole.User, "u2"));
        history.Add(new ChatMessage(ChatRole.Assistant, "a2"));

        ChatHelpers.RollbackTurn(history, before);

        Assert.Equal(before, history.Count);
        Assert.Equal("a1", history[^1].Text);
    }

    [Fact]
    public void RollbackTurn_WhenNothingToRemove_DoesNothing()
    {
        var history = History("u1", "a1");

        ChatHelpers.RollbackTurn(history, history.Count);

        Assert.Equal(3, history.Count);
    }

    [Fact]
    public void StripOldAttachments_ReplacesOldImages()
    {
        var history = new List<ChatMessage>
        {
            new(ChatRole.System, "system"),
            UserWithImage("первое фото"),
            new(ChatRole.Assistant, "ответ 1"),
            UserWithImage("второе фото")
        };

        ChatHelpers.StripOldAttachments(history, keepLastTurns: 1);

        Assert.DoesNotContain(history[1].Contents, content => content is DataContent);
        Assert.Contains(history[1].Contents,
            content => content is TextContent text && text.Text == "[вложение удалено из контекста]");
        Assert.Contains(history[3].Contents, content => content is DataContent);
    }

    [Fact]
    public void StripOldAttachments_WhenAllTurnsKept_DoesNothing()
    {
        var history = new List<ChatMessage>
        {
            new(ChatRole.System, "system"),
            UserWithImage("фото")
        };

        ChatHelpers.StripOldAttachments(history, keepLastTurns: 1);

        Assert.Contains(history[1].Contents, content => content is DataContent);
    }

    [Fact]
    public void SplitForTelegram_SplitsByWords()
    {
        var parts = ChatHelpers.SplitForTelegram("aaa bbb ccc", 8).ToList();

        Assert.Equal(new[] { "aaa bbb", "ccc" }, parts);
    }

    [Fact]
    public void SplitForTelegram_LongWordSplitsByLimit()
    {
        var parts = ChatHelpers.SplitForTelegram("abcdefghij", 4).ToList();

        Assert.Equal(new[] { "abcd", "efgh", "ij" }, parts);
    }

    [Fact]
    public void SplitForTelegram_DoesNotBreakSurrogatePair()
    {
        string text = "aaa😀bbbbb";

        var parts = ChatHelpers.SplitForTelegram(text, 4).ToList();

        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, part => Assert.DoesNotContain('\uFFFD', part));
    }

    [Fact]
    public void SplitForTelegram_PrefersParagraphBreak()
    {
        string text = "первый абзац\n\nвторой абзац";

        var parts = ChatHelpers.SplitForTelegram(text, 15).ToList();

        Assert.Equal("первый абзац", parts[0]);
    }

    [Fact]
    public void SplitForTelegram_EmptyText_ReturnsNothing()
    {
        Assert.Empty(ChatHelpers.SplitForTelegram("", 100));
    }

    [Fact]
    public void SplitForTelegram_NonPositiveLimit_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ChatHelpers.SplitForTelegram("текст", 0).ToList());
    }

    [Fact]
    public void CloneProvider_CreatesIndependentCopy()
    {
        var source = new AIOpenAIProvider
        {
            Name = "test",
            Description = "🧪 test",
            Endpoint = "https://example.test",
            APIKey = "key",
            DefaultModel = "model-1",
            ClassName = "OpenAIClient",
            Models = [new ModelItem("model-1", "Модель 1", supportsImages: true)]
        };

        var clone = ChatHelpers.CloneProvider(source);

        Assert.IsType<AIOpenAIProvider>(clone);
        Assert.NotSame(source, clone);
        Assert.Equal(source.Name, clone.Name);
        Assert.Equal(source.APIKey, clone.APIKey);
        Assert.NotSame(source.Models, clone.Models);
        Assert.Single(clone.Models);
        Assert.True(clone.Models[0].SupportsImages);
    }

    [Fact]
    public void CloneProvider_PreservesGigaChatScope()
    {
        var source = new AIGigaChatProvider
        {
            Name = "gigachat",
            Description = "🌵 gigachat",
            Endpoint = "https://giga.chat/v1",
            APIKey = "key",
            DefaultModel = "GigaChat-2",
            ClassName = "GigaChatClient",
            Scope = "GIGACHAT_API_CORP",
            Models = [new ModelItem("GigaChat-2", "GigaChat 2")]
        };

        var clone = Assert.IsType<AIGigaChatProvider>(ChatHelpers.CloneProvider(source));

        Assert.Equal("GIGACHAT_API_CORP", clone.Scope);
        Assert.NotSame(source.Models, clone.Models);
    }

    [Fact]
    public void CloneProvider_OllamaStaysOllama()
    {
        var source = new AIOllamaProvider
        {
            Name = "ollama",
            Description = "🦙 ollama",
            Endpoint = "http://localhost:11434",
            APIKey = "",
            DefaultModel = "",
            ClassName = "OllamaApiClient",
            Models = []
        };

        Assert.IsType<AIOllamaProvider>(ChatHelpers.CloneProvider(source));
    }

    private static List<ChatMessage> History(params string[] texts)
    {
        var history = new List<ChatMessage> { new(ChatRole.System, "system") };

        for (int i = 0; i < texts.Length; i += 2)
        {
            history.Add(new ChatMessage(ChatRole.User, texts[i]));
            history.Add(new ChatMessage(ChatRole.Assistant, texts[i + 1]));
        }

        return history;
    }

    private static ChatMessage UserWithImage(string text) => new(ChatRole.User,
    [
        new TextContent(text),
        new DataContent(new byte[] { 1, 2, 3 }, "image/jpeg")
    ]);
}
