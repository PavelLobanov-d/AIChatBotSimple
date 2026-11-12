using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace AIChatBotSimple;

/// <summary>
/// Текущие дата и время. Модели плохо знают сегодняшнюю дату.
/// </summary>
public sealed class DateTimeTool
{
    private readonly TimeZoneInfo _defaultTimeZone;

    public DateTimeTool(TimeZoneInfo defaultTimeZone)
    {
        _defaultTimeZone = defaultTimeZone;
    }

    [Description("Возвращает текущие дату, время и день недели.")]
    public string GetCurrentDateTime(
        [Description("Часовой пояс, например Europe/Moscow. Оставь пустым для пояса по умолчанию.")]
        string? timeZoneId = null)
    {
        TimeZoneInfo zone = _defaultTimeZone;

        if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        DateTimeOffset now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var ru = CultureInfo.GetCultureInfo("ru-RU");

        return $"{now:yyyy-MM-dd HH:mm}, {now.ToString("dddd", ru)}, " +
               $"{zone.Id}, UTC{now.Offset.TotalHours:+0;-0}";
    }
}

/// <summary>
/// Арифметика без внешних сервисов. Модели ошибаются в процентах и больших числах.
/// </summary>
public sealed class CalculatorTool
{
    [Description("Вычисляет арифметическое выражение. Поддерживает числа, скобки и операции + - * / % ^.")]
    public string Calculate(
        [Description("Выражение, например (200 * 0.13) + 15 или 2^10")] string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return "Пустое выражение.";

        try
        {
            var parser = new ExpressionParser(expression.Replace(',', '.'));
            double value = parser.Parse();

            if (double.IsNaN(value) || double.IsInfinity(value))
                return "Результат не является числом.";

            return value.ToString("0.############", CultureInfo.InvariantCulture);
        }
        catch (FormatException ex)
        {
            return $"Не удалось вычислить: {ex.Message}";
        }
    }

    private sealed class ExpressionParser
    {
        private readonly string _text;
        private int _position;

        public ExpressionParser(string text)
        {
            _text = text;
        }

        public double Parse()
        {
            double value = ParseExpression();
            SkipSpaces();

            if (_position < _text.Length)
                throw new FormatException($"лишний символ '{_text[_position]}'");

            return value;
        }

        private double ParseExpression()
        {
            double value = ParseTerm();

            while (true)
            {
                SkipSpaces();
                if (Match('+')) value += ParseTerm();
                else if (Match('-')) value -= ParseTerm();
                else return value;
            }
        }

        private double ParseTerm()
        {
            double value = ParsePower();

            while (true)
            {
                SkipSpaces();
                if (Match('*'))
                {
                    value *= ParsePower();
                }
                else if (Match('/'))
                {
                    double divisor = ParsePower();
                    if (divisor == 0) throw new FormatException("деление на ноль");
                    value /= divisor;
                }
                else if (Match('%'))
                {
                    double divisor = ParsePower();
                    if (divisor == 0) throw new FormatException("деление на ноль");
                    value %= divisor;
                }
                else
                {
                    return value;
                }
            }
        }

        private double ParsePower()
        {
            double value = ParseUnary();
            SkipSpaces();

            return Match('^') ? Math.Pow(value, ParsePower()) : value;
        }

        private double ParseUnary()
        {
            SkipSpaces();

            if (Match('-')) return -ParseUnary();
            if (Match('+')) return ParseUnary();

            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipSpaces();

            if (Match('('))
            {
                double value = ParseExpression();
                SkipSpaces();

                if (!Match(')'))
                    throw new FormatException("нет закрывающей скобки");

                return value;
            }

            int start = _position;

            while (_position < _text.Length &&
                   (char.IsDigit(_text[_position]) || _text[_position] == '.'))
            {
                _position++;
            }

            if (start == _position)
                throw new FormatException($"ожидалось число в позиции {_position}");

            return double.Parse(_text[start.._position], CultureInfo.InvariantCulture);
        }

        private bool Match(char symbol)
        {
            if (_position < _text.Length && _text[_position] == symbol)
            {
                _position++;
                return true;
            }

            return false;
        }

        private void SkipSpaces()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
                _position++;
        }
    }
}

/// <summary>
/// Читает текст веб-страницы. Нужен, чтобы дочитывать результаты поиска.
/// </summary>
public sealed class WebPageTool
{
    private const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxChars = 8000;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    [Description("Читает основное содержимое веб-страницы по ссылке.")]
    public async Task<string> FetchWebPage(
        [Description("Полный адрес страницы, начиная с http:// или https://")] string url,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? current))
            return "Некорректный адрес.";

        for (int hop = 0; hop < 4; hop++)
        {
            if (current.Scheme != Uri.UriSchemeHttp && current.Scheme != Uri.UriSchemeHttps)
                return "Поддерживаются только адреса http и https.";

            IPAddress[] addresses = await Dns.GetHostAddressesAsync(current.DnsSafeHost, cancellationToken);

            if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
                return "Адрес указывает на внутреннюю сеть. Такой запрос запрещён.";

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("AIChatBotSimple/1.0");

            using HttpResponseMessage response = await Http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is not null)
            {
                current = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(current, response.Headers.Location);

                continue;
            }

            if (!response.IsSuccessStatusCode)
                return $"Страница вернула код {(int)response.StatusCode}.";

            string? mediaType = response.Content.Headers.ContentType?.MediaType;

            if (mediaType is not null &&
                !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            {
                return $"Страница не является текстом: {mediaType}.";
            }

            string html = await ReadLimitedAsync(response.Content, cancellationToken);
            return ExtractText(html, current);
        }

        return "Слишком много перенаправлений.";
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = address.GetAddressBytes();

            return bytes[0] switch
            {
                0 => false,
                10 => false,
                127 => false,
                >= 224 => false,
                169 when bytes[1] == 254 => false,
                172 when bytes[1] >= 16 && bytes[1] <= 31 => false,
                192 when bytes[1] == 168 => false,
                _ => true
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] bytes = address.GetAddressBytes();

            if (address.IsIPv6LinkLocal || address.IsIPv6Multicast)
                return false;

            // fc00::/7 — уникальные локальные адреса
            return (bytes[0] & 0xFE) != 0xFC;
        }

        return false;
    }

    private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];

        while (buffer.Length < MaxBytes)
        {
            int read = await stream.ReadAsync(chunk, ct);

            if (read == 0) break;

            int allowed = (int)Math.Min(read, MaxBytes - buffer.Length);
            buffer.Write(chunk, 0, allowed);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string ExtractText(string html, Uri uri)
    {
        var document = new HtmlDocument();
        document.LoadHtml(html);

        HtmlNodeCollection? junk = document.DocumentNode.SelectNodes(
            "//script|//style|//noscript|//nav|//footer|//header");

        if (junk is not null)
        {
            foreach (HtmlNode node in junk)
                node.Remove();
        }

        HtmlNode body = document.DocumentNode.SelectSingleNode("//body") ?? document.DocumentNode;
        string text = HtmlEntity.DeEntitize(body.InnerText);

        text = Regex.Replace(text, @"[ \t\r]+", " ");
        text = Regex.Replace(text, @"\n\s*\n+", "\n\n").Trim();

        if (text.Length == 0)
            return "На странице не найден текст.";

        if (text.Length > MaxChars)
            text = text[..MaxChars] + "\n…[текст обрезан]";

        return $"Источник: {uri}\n\n{text}";
    }
}
