using System.Globalization;

namespace AIChatBotSimple;

/// <summary>
/// Вывод в консоль: время по Москве и идентификатор чата, если он известен.
/// </summary>
public static class Log
{
    private const string MoscowTimeZoneId = "Europe/Moscow";

    private static readonly TimeZoneInfo MoscowTimeZone = ResolveMoscowTimeZone();

    private static readonly AsyncLocal<long?> CurrentChatId = new();

    /// <summary>
    /// Привязывает все сообщения текущего потока выполнения к чату.
    /// </summary>
    public static IDisposable BeginChat(long chatId)
    {
        long? previous = CurrentChatId.Value;
        CurrentChatId.Value = chatId;

        return new ChatScope(previous);
    }

    public static void Write(string message)
    {
        DateTimeOffset now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, MoscowTimeZone);
        string stamp = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        long? chatId = CurrentChatId.Value;
        string prefix = chatId is null ? string.Empty : $" [{chatId}]";

        Console.WriteLine($"[{stamp}]{prefix} {message}");
    }

    private static TimeZoneInfo ResolveMoscowTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(MoscowTimeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            // Без tzdata Москва — фиксированный UTC+3, перехода на летнее время нет
            return TimeZoneInfo.CreateCustomTimeZone("MSK", TimeSpan.FromHours(3), "MSK", "MSK");
        }
    }

    private sealed class ChatScope : IDisposable
    {
        private readonly long? _previous;

        public ChatScope(long? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            CurrentChatId.Value = _previous;
        }
    }
}
