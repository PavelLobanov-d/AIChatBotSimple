using System.Globalization;

namespace AIChatBotSimple;

/// <summary>
/// Вывод в консоль с меткой времени по Москве.
/// </summary>
public static class Log
{
    private const string MoscowTimeZoneId = "Europe/Moscow";

    private static readonly TimeZoneInfo MoscowTimeZone = ResolveMoscowTimeZone();

    public static void Write(string message)
    {
        DateTimeOffset now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, MoscowTimeZone);
        string stamp = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        Console.WriteLine($"[{stamp}] {message}");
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
}
