using Microsoft.Extensions.AI;

namespace AIChatBotSimple;

/// <summary>
/// Функции работы с историей чата, разбивкой ответа и копированием провайдера.
/// </summary>
public static class ChatHelpers
{
    /// <summary>
    /// Похоже ли сообщение на просьбу нарисовать картинку.
    /// </summary>
    public static bool LooksLikeImageRequest(string text)
    {
        string value = text.ToLowerInvariant();

        string[] markers =
        {
            "нарисуй", "нарисуйте", "нарисуешь", "нарисовать", "перерисуй", "перерисуйте",
            "сгенерируй картинку", "сгенерируй изображение", "сгенерируй рисунок",
            "сделай картинку", "сделай изображение", "сделай рисунок",
            "изобрази ",
            "draw ", "generate an image", "generate image", "create an image", "create image", "paint "
        };

        return markers.Any(marker => value.Contains(marker));
    }

    /// <summary>
    /// Создаёт независимую копию провайдера для сессии.
    /// </summary>
    public static AIServiceProvider CloneProvider(AIServiceProvider src) => src switch
    {
        AIOllamaProvider => new AIOllamaProvider
        {
            Name = src.Name,
            Description = src.Description,
            Endpoint = src.Endpoint,
            APIKey = src.APIKey,
            DefaultModel = src.DefaultModel,
            ClassName = src.ClassName,
            Models = src.Models.ToList(),
            KeyboardModelSelect = src.KeyboardModelSelect
        },
        AIGigaChatProvider gigaChat => new AIGigaChatProvider
        {
            Name = gigaChat.Name,
            Description = gigaChat.Description,
            Endpoint = gigaChat.Endpoint,
            APIKey = gigaChat.APIKey,
            DefaultModel = gigaChat.DefaultModel,
            ClassName = gigaChat.ClassName,
            Scope = gigaChat.Scope,
            Models = gigaChat.Models.ToList(),
            KeyboardModelSelect = gigaChat.KeyboardModelSelect
        },
        _ => new AIOpenAIProvider
        {
            Name = src.Name,
            Description = src.Description,
            Endpoint = src.Endpoint,
            APIKey = src.APIKey,
            DefaultModel = src.DefaultModel,
            ClassName = src.ClassName,
            Models = src.Models.ToList(),
            KeyboardModelSelect = src.KeyboardModelSelect
        }
    };

    /// <summary>
    /// Оставляет системный промпт и последние maxTurns оборотов.
    /// Оборот начинается с сообщения User.
    /// </summary>
    public static void TrimHistory(List<ChatMessage> history, int maxTurns)
    {
        if (maxTurns <= 0 || history.Count <= 1) return;

        // Индексы начал оборотов
        var turnStarts = new List<int>();
        for (int i = 1; i < history.Count; i++)
        {
            if (history[i].Role == ChatRole.User)
                turnStarts.Add(i);
        }

        if (turnStarts.Count <= maxTurns) return;

        // Граница нового начала: первый оборот, который остаётся
        int cut = turnStarts[turnStarts.Count - maxTurns];

        history.RemoveRange(1, cut - 1);
    }

    /// <summary>
    /// Удаляет сообщения оборота, начиная с индекса count, после ошибки запроса.
    /// </summary>
    public static void RollbackTurn(List<ChatMessage> history, int count)
    {
        if (history.Count > count)
            history.RemoveRange(count, history.Count - count);
    }

    /// <summary>
    /// Очищает вложения в истории чата, оставляя только последние keepLastTurns оборотов.
    /// </summary>
    public static void StripOldAttachments(List<ChatMessage> history, int keepLastTurns = 1)
    {
        var turnStarts = new List<int>();
        for (int i = 1; i < history.Count; i++)
            if (history[i].Role == ChatRole.User) turnStarts.Add(i);

        if (turnStarts.Count <= keepLastTurns) return;

        int cut = turnStarts[^keepLastTurns]; // с этого индекса вложения сохраняем

        for (int i = 1; i < cut; i++)
        {
            var message = history[i];
            if (!message.Contents.Any(c => c is DataContent)) continue;

            var contents = message.Contents
                .Select(c => c is DataContent
                    ? (AIContent)new TextContent("[вложение удалено из контекста]")
                    : c)
                .ToList();

            history[i] = new ChatMessage(message.Role, contents);
        }
    }

    /// <summary>
    /// Делит длинный ответ на части не длиннее limit символов по границам слов.
    /// </summary>
    public static IEnumerable<string> SplitForTelegram(string text, int limit)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Лимит должен быть больше нуля.");

        int start = 0;

        while (start < text.Length)
        {
            int end = Math.Min(start + limit, text.Length);

            if (end < text.Length)
            {
                // Не разрывать суррогатную пару: эмодзи станет «квадратиком»
                if (char.IsLowSurrogate(text[end]))
                    end--;

                end = FindBreak(text, start, end);
            }

            yield return text[start..end].TrimEnd();
            start = end;

            while (start < text.Length && char.IsWhiteSpace(text[start]))
                start++;
        }
    }

    private static int FindBreak(string text, int start, int end)
    {
        int floor = Math.Max(start, end - 1000);

        foreach (string separator in new[] { "\n\n", "\n", ". ", "! ", "? ", " " })
        {
            int index = text.LastIndexOf(separator, end - 1, end - floor, StringComparison.Ordinal);
            if (index > start)
                return Math.Min(end, index + separator.Length);
        }

        return end;
    }
}
