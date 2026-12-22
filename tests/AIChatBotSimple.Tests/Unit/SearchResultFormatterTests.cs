using System.Text.Json.Nodes;
using AIChatBotSimple;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class SearchResultFormatterTests
{
    [Fact]
    public void Compact_KeepsOnlyTopResults()
    {
        var results = new JsonArray();

        for (int i = 1; i <= 5; i++)
        {
            results.Add(new JsonObject
            {
                ["title"] = $"Заголовок {i}",
                ["url"] = $"https://example.test/{i}",
                ["content"] = $"Текст {i}"
            });
        }

        string compact = SearchResultFormatter.Compact(
            new JsonObject { ["results"] = results }.ToJsonString());

        JsonArray parsed = JsonNode.Parse(compact)!.AsArray();

        Assert.Equal(3, parsed.Count);
        Assert.Equal("Заголовок 1", parsed[0]!["title"]!.GetValue<string>());
    }

    [Fact]
    public void Compact_TruncatesLongContent()
    {
        string content = new string('x', 700);

        string compact = SearchResultFormatter.Compact(
            new JsonObject
            {
                ["results"] = new JsonArray
                {
                    new JsonObject { ["title"] = "T", ["url"] = "U", ["content"] = content }
                }
            }.ToJsonString());

        string stored = JsonNode.Parse(compact)![0]!["content"]!.GetValue<string>();

        Assert.Equal(601, stored.Length);
        Assert.EndsWith("…", stored);
    }

    [Fact]
    public void Compact_EmptyResults_ReturnsEmptyString()
    {
        Assert.Equal("", SearchResultFormatter.Compact("{\"results\":[]}"));
    }

    [Fact]
    public void Compact_InvalidJson_ReturnsInput()
    {
        const string input = "не json";

        Assert.Equal(input, SearchResultFormatter.Compact(input));
    }

    [Fact]
    public void Compact_MissingFields_ReturnsEmptyStrings()
    {
        string compact = SearchResultFormatter.Compact("{\"results\":[{}]}");

        JsonNode item = JsonNode.Parse(compact)![0]!;

        Assert.Equal("", item["title"]!.GetValue<string>());
        Assert.Equal("", item["url"]!.GetValue<string>());
        Assert.Equal("", item["content"]!.GetValue<string>());
    }
}
