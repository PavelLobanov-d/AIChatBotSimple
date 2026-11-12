using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIChatBotSimple;

public static class SearchResultFormatter
{
    public static string Compact(
        string json,
        int maxResults = 3,
        int maxContentChars = 600)
    {
        try
        {
            var results = JsonNode.Parse(json)?["results"]?.AsArray();
            if (results is null || results.Count == 0)
                return "";

            var compact = new JsonArray();

            foreach (var item in results.Take(maxResults))
            {
                compact.Add(new JsonObject
                {
                    ["title"] = Text(item?["title"]),
                    ["url"] = Text(item?["url"]),
                    ["content"] = Truncate(Text(item?["content"]), maxContentChars)
                });
            }

            return compact.ToJsonString();
        }
        catch (JsonException)
        {
            // Не смогли разобрать — отдаём как есть, модель справится
            return json;
        }
    }

    private static string Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : "";

    private static string Truncate(string text, int limit) =>
        text.Length <= limit ? text : text[..limit] + "…";
}