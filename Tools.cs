using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
            double value = ParseUnary();

            while (true)
            {
                SkipSpaces();
                if (Match('*'))
                {
                    value *= ParseUnary();
                }
                else if (Match('/'))
                {
                    double divisor = ParseUnary();
                    if (divisor == 0) throw new FormatException("деление на ноль");
                    value /= divisor;
                }
                else if (Match('%'))
                {
                    double divisor = ParseUnary();
                    if (divisor == 0) throw new FormatException("деление на ноль");
                    value %= divisor;
                }
                else
                {
                    return value;
                }
            }
        }

        private double ParseUnary()
        {
            SkipSpaces();

            if (Match('-')) return -ParseUnary();
            if (Match('+')) return ParseUnary();

            return ParsePower();
        }

        private double ParsePower()
        {
            double value = ParsePrimary();
            SkipSpaces();

            return Match('^') ? Math.Pow(value, ParseUnary()) : value;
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

/// <summary>
/// Официальные курсы валют ЦБ РФ.
/// </summary>
public sealed class CurrencyTool
{
    private const string CbrUrl = "https://www.cbr.ru/scripts/XML_daily.asp";

    private static readonly HttpClient Http = CreateClient();

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly ConcurrentDictionary<string, (DateTimeOffset Fetched, CbrRates Rates)> Cache = new();

    [Description("Возвращает официальный курс валют ЦБ РФ на сегодня или на указанную дату.")]
    public async Task<string> GetCurrencyRate(
        [Description("Код валюты, например USD, EUR, CNY")] string currency,
        [Description("Код второй валюты. По умолчанию RUB")] string? secondCurrency = null,
        [Description("Дата в формате dd.MM.yyyy. Пусто — сегодня")] string? date = null,
        CancellationToken cancellationToken = default)
    {
        string from = (currency ?? string.Empty).Trim().ToUpperInvariant();
        string to = string.IsNullOrWhiteSpace(secondCurrency)
            ? "RUB"
            : secondCurrency.Trim().ToUpperInvariant();

        if (from.Length == 0)
            return "Укажите код валюты, например USD.";

        string requestDate = string.Empty;

        if (!string.IsNullOrWhiteSpace(date))
        {
            if (!DateTime.TryParseExact(date.Trim(), "dd.MM.yyyy",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
            {
                return "Дата должна быть в формате dd.MM.yyyy.";
            }

            requestDate = parsed.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        CbrRates? rates = await GetRatesAsync(requestDate, cancellationToken);

        if (rates is null)
            return "Не удалось получить курсы ЦБ РФ. Попробуйте позже.";

        if (rates.Values.Count <= 1)
            return "ЦБ РФ не публикует курсы на эту дату.";

        if (!rates.Values.TryGetValue(from, out decimal fromRub))
            return $"Код {from} не найден. Примеры: USD, EUR, CNY, GBP, JPY.";

        if (!rates.Values.TryGetValue(to, out decimal toRub))
            return $"Код {to} не найден. Примеры: USD, EUR, CNY, GBP, JPY.";

        decimal result = fromRub / toRub;

        return $"ЦБ РФ, {rates.Date}: 1 {from} = {result.ToString("0.####", Ru)} {to}";
    }

    private static async Task<CbrRates?> GetRatesAsync(string requestDate, CancellationToken ct)
    {
        string key = requestDate.Length == 0 ? "today" : requestDate;

        if (Cache.TryGetValue(key, out var cached) &&
            DateTimeOffset.UtcNow - cached.Fetched < TimeSpan.FromHours(1))
        {
            return cached.Rates;
        }

        string url = requestDate.Length == 0
            ? CbrUrl
            : $"{CbrUrl}?date_req={requestDate}";

        try
        {
            // ЦБ отдаёт windows-1251, а этой кодировки нет в .NET без CodePages.
            // Нужные поля (CharCode, Nominal, Value, Date) — ASCII, поэтому читаем байты как Latin1.
            byte[] bytes = await Http.GetByteArrayAsync(url, ct);
            string xml = Encoding.Latin1.GetString(bytes);
            CbrRates rates = Parse(xml);

            Cache[key] = (DateTimeOffset.UtcNow, rates);
            return rates;
        }
        catch (Exception ex)
        {
            Log.Write($"[CURRENCY ERROR] {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static CbrRates Parse(string xml)
    {
        XDocument document = XDocument.Parse(xml);

        var values = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
        {
            ["RUB"] = 1m
        };

        string date = document.Root?.Attribute("Date")?.Value ?? string.Empty;

        foreach (XElement valute in document.Root?.Elements("Valute") ?? Enumerable.Empty<XElement>())
        {
            string code = valute.Element("CharCode")?.Value.Trim() ?? string.Empty;

            if (code.Length == 0)
                continue;

            string nominalText = valute.Element("Nominal")?.Value.Trim() ?? string.Empty;
            string valueText = valute.Element("Value")?.Value.Trim() ?? string.Empty;

            if (!decimal.TryParse(nominalText, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out decimal nominal) ||
                !decimal.TryParse(valueText.Replace(',', '.'), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out decimal value) ||
                nominal <= 0)
            {
                continue;
            }

            values[code] = value / nominal;
        }

        return new CbrRates(date, values);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("AIChatBotSimple/1.0");
        return client;
    }

    private sealed record CbrRates(string Date, Dictionary<string, decimal> Values);
}

/// <summary>
/// Текущая погода и прогноз через Open-Meteo.
/// </summary>
public sealed class WeatherTool
{
    private static readonly HttpClient Http = CreateClient();

    private static readonly ConcurrentDictionary<string, (DateTimeOffset Fetched, GeoPlace Place)> GeoCache = new();
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Fetched, string Text)> ForecastCache = new();

    [Description("Возвращает текущую погоду и прогноз для города.")]
    public async Task<string> GetWeather(
        [Description("Название города, например Москва")] string city,
        [Description("Сколько дней прогноза: от 1 до 7. По умолчанию 3")] int days = 3,
        CancellationToken cancellationToken = default)
    {
        city = (city ?? string.Empty).Trim();

        if (city.Length == 0)
            return "Укажите название города.";

        days = Math.Clamp(days, 1, 7);

        try
        {
            GeoPlace? place = await ResolveCityAsync(city, cancellationToken);

            if (place is null)
                return $"Город «{city}» не найден.";

            string cacheKey = FormattableString.Invariant($"{place.Latitude:0.###},{place.Longitude:0.###},{days}");

            if (ForecastCache.TryGetValue(cacheKey, out var cached) &&
                DateTimeOffset.UtcNow - cached.Fetched < TimeSpan.FromMinutes(30))
            {
                return cached.Text;
            }

            string url =
                "https://api.open-meteo.com/v1/forecast" +
                $"?latitude={place.Latitude.ToString("0.####", CultureInfo.InvariantCulture)}" +
                $"&longitude={place.Longitude.ToString("0.####", CultureInfo.InvariantCulture)}" +
                "&current=temperature_2m,apparent_temperature,relative_humidity_2m,wind_speed_10m,weather_code" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                "&wind_speed_unit=ms&timezone=auto" +
                $"&forecast_days={days}";

            string json = await Http.GetStringAsync(url, cancellationToken);
            string text = Format(place, json, days);

            ForecastCache[cacheKey] = (DateTimeOffset.UtcNow, text);
            return text;
        }
        catch (Exception ex)
        {
            Log.Write($"[WEATHER ERROR] {ex.GetType().Name}: {ex.Message}");
            return "Не удалось получить прогноз погоды. Попробуйте позже.";
        }
    }

    private static async Task<GeoPlace?> ResolveCityAsync(string city, CancellationToken ct)
    {
        string key = city.ToLowerInvariant();

        if (GeoCache.TryGetValue(key, out var cached) &&
            DateTimeOffset.UtcNow - cached.Fetched < TimeSpan.FromHours(24))
        {
            return cached.Place;
        }

        string url = "https://geocoding-api.open-meteo.com/v1/search" +
            $"?name={Uri.EscapeDataString(city)}&count=1&language=ru&format=json";

        string json = await Http.GetStringAsync(url, ct);

        using var document = JsonDocument.Parse(json);

        if (!document.RootElement.TryGetProperty("results", out JsonElement results) ||
            results.ValueKind != JsonValueKind.Array ||
            results.GetArrayLength() == 0)
        {
            return null;
        }

        JsonElement first = results[0];

        var place = new GeoPlace(
            first.GetProperty("name").GetString() ?? city,
            first.TryGetProperty("country", out JsonElement country) ? country.GetString() : null,
            first.TryGetProperty("admin1", out JsonElement admin) ? admin.GetString() : null,
            first.GetProperty("latitude").GetDouble(),
            first.GetProperty("longitude").GetDouble());

        GeoCache[key] = (DateTimeOffset.UtcNow, place);
        return place;
    }

    private static string Format(GeoPlace place, string json, int days)
    {
        using var document = JsonDocument.Parse(json);

        JsonElement root = document.RootElement;
        JsonElement current = root.GetProperty("current");
        JsonElement daily = root.GetProperty("daily");

        var text = new StringBuilder();
        text.Append("Погода: ").AppendLine(place.DisplayName);
        text.AppendLine(
            $"Сейчас: {Number(current, "temperature_2m"):0.#} °C, " +
            $"ощущается как {Number(current, "apparent_temperature"):0.#} °C, " +
            $"{Describe(Code(current, "weather_code"))}, " +
            $"влажность {Number(current, "relative_humidity_2m"):0}%, " +
            $"ветер {Number(current, "wind_speed_10m"):0.#} м/с");

        text.AppendLine("Прогноз:");

        JsonElement dates = daily.GetProperty("time");
        JsonElement codes = daily.GetProperty("weather_code");
        JsonElement maximums = daily.GetProperty("temperature_2m_max");
        JsonElement minimums = daily.GetProperty("temperature_2m_min");
        JsonElement precipitation = daily.GetProperty("precipitation_probability_max");

        for (int i = 0; i < dates.GetArrayLength() && i < days; i++)
        {
            string date = dates[i].GetString() ?? string.Empty;

            if (DateTime.TryParseExact(date, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
            {
                date = parsed.ToString("dd.MM");
            }

            string chance = precipitation[i].ValueKind == JsonValueKind.Number
                ? $", осадки {precipitation[i].GetDouble():0}%"
                : string.Empty;

            text.AppendLine(
                $"{date}: {minimums[i].GetDouble():0.#}…{maximums[i].GetDouble():0.#} °C, " +
                $"{Describe(codes[i].GetInt32())}{chance}");
        }

        return text.ToString().TrimEnd();
    }

    private static double Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : 0;

    private static int Code(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : -1;

    private static string Describe(int code) => code switch
    {
        0 => "ясно",
        1 => "преимущественно ясно",
        2 => "переменная облачность",
        3 => "пасмурно",
        45 or 48 => "туман",
        51 or 53 or 55 => "морось",
        56 or 57 => "ледяная морось",
        61 => "небольшой дождь",
        63 => "дождь",
        65 => "сильный дождь",
        66 or 67 => "ледяной дождь",
        71 => "небольшой снег",
        73 => "снег",
        75 => "сильный снег",
        77 => "снежная крупа",
        80 or 81 or 82 => "ливень",
        85 or 86 => "снегопад",
        95 => "гроза",
        96 or 99 => "гроза с градом",
        _ => "без описания"
    };

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("AIChatBotSimple/1.0");
        return client;
    }

    private sealed record GeoPlace(
        string Name,
        string? Country,
        string? Admin,
        double Latitude,
        double Longitude)
    {
        public string DisplayName => string.Join(", ",
            new[] { Name, Admin, Country }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Distinct());
    }
}

/// <summary>
/// Перевод единиц измерения.
/// </summary>
public sealed class UnitConverterTool
{
    private const string Length = "длина";
    private const string Mass = "масса";
    private const string Temperature = "температура";
    private const string Area = "площадь";
    private const string Volume = "объём";
    private const string Speed = "скорость";
    private const string Data = "данные";
    private const string Time = "время";

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly Dictionary<string, Unit> Units = BuildUnits();

    [Description("Переводит число из одной единицы измерения в другую: длина, масса, температура, площадь, объём, скорость, данные, время.")]
    public string ConvertUnits(
        [Description("Числовое значение, например 12.5")] double value,
        [Description("Исходная единица: км, м, кг, C, F, литр, мб, км/ч")] string from,
        [Description("Целевая единица: мили, футы, фунты, F, C, галлоны, гб, м/с")] string to)
    {
        string fromKey = Normalize(from);
        string toKey = Normalize(to);

        if (fromKey.Length == 0 || toKey.Length == 0)
            return "Укажите исходную и целевую единицы.";

        if (!Units.TryGetValue(fromKey, out Unit? source))
            return $"Единица «{from}» не найдена.";

        if (!Units.TryGetValue(toKey, out Unit? target))
            return $"Единица «{to}» не найдена.";

        if (source.Dimension != target.Dimension)
            return $"Это разные величины: {source.Dimension} и {target.Dimension}.";

        double baseValue = value * source.Factor + source.Offset;
        double result = (baseValue - target.Offset) / target.Factor;

        return $"{Format(value)} {from.Trim()} = {Format(result)} {to.Trim()}";
    }

    private static string Format(double value) => value.ToString("0.######", Ru);

    private static string Normalize(string unit) =>
        (unit ?? string.Empty).Trim().ToLowerInvariant()
            .Replace("°", string.Empty)
            .Replace("²", "2")
            .Replace("³", "3")
            .Replace(".", string.Empty);

    private static Dictionary<string, Unit> BuildUnits()
    {
        var units = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);

        // База — метр
        Add(units, Length, 1000, 0, "км", "km", "километр", "километры", "kilometer");
        Add(units, Length, 1, 0, "м", "m", "метр", "метры", "meter");
        Add(units, Length, 0.01, 0, "см", "cm", "сантиметр", "сантиметры");
        Add(units, Length, 0.001, 0, "мм", "mm", "миллиметр", "миллиметры");
        Add(units, Length, 1609.344, 0, "миля", "мили", "миль", "mile", "miles", "mi");
        Add(units, Length, 0.9144, 0, "ярд", "ярды", "yard", "yards", "yd");
        Add(units, Length, 0.3048, 0, "фут", "футы", "foot", "feet", "ft");
        Add(units, Length, 0.0254, 0, "дюйм", "дюймы", "inch", "inches", "in");

        // База — килограмм
        Add(units, Mass, 1000, 0, "т", "тонна", "тонны", "ton", "tonne");
        Add(units, Mass, 1, 0, "кг", "kg", "килограмм", "килограммы");
        Add(units, Mass, 0.001, 0, "г", "g", "грамм", "граммы", "gram");
        Add(units, Mass, 0.000001, 0, "мг", "mg", "миллиграмм", "миллиграммы");
        Add(units, Mass, 0.45359237, 0, "фунт", "фунты", "lb", "lbs", "pound");
        Add(units, Mass, 0.028349523125, 0, "унция", "унции", "oz", "ounce");

        // База — градус Цельсия
        Add(units, Temperature, 1, 0, "c", "ц", "цельсий", "цельсия");
        Add(units, Temperature, 5d / 9d, -160d / 9d, "f", "ф", "фаренгейт", "фаренгейта");
        Add(units, Temperature, 1, -273.15, "k", "к", "кельвин", "кельвина", "kelvin");

        // База — квадратный метр
        Add(units, Area, 1000000, 0, "км2", "km2", "квадратный километр");
        Add(units, Area, 1, 0, "м2", "m2", "квадратный метр");
        Add(units, Area, 10000, 0, "га", "гектар", "гектары", "hectare");
        Add(units, Area, 4046.8564224, 0, "акр", "акры", "acre");
        Add(units, Area, 0.09290304, 0, "фут2", "ft2", "квадратный фут");

        // База — литр
        Add(units, Volume, 1000, 0, "м3", "m3", "кубический метр");
        Add(units, Volume, 1, 0, "л", "l", "литр", "литры", "liter", "litre");
        Add(units, Volume, 0.001, 0, "мл", "ml", "миллилитр", "миллилитры");
        Add(units, Volume, 3.785411784, 0, "галлон", "галлоны", "gallon", "gal");
        Add(units, Volume, 0.473176473, 0, "пинта", "пинты", "pint");

        // База — метр в секунду
        Add(units, Speed, 1, 0, "м/с", "m/s", "метр в секунду", "метры в секунду");
        Add(units, Speed, 1d / 3.6d, 0, "км/ч", "km/h", "kph", "километр в час", "километры в час");
        Add(units, Speed, 0.44704, 0, "миль/ч", "mph", "миля в час", "мили в час");
        Add(units, Speed, 0.514444, 0, "узел", "узлы", "knot", "knots", "kt");

        // База — байт, двоичные приставки
        Add(units, Data, 1, 0, "байт", "байты", "b", "byte", "bytes");
        Add(units, Data, 1024, 0, "кб", "kb", "килобайт", "килобайты");
        Add(units, Data, 1048576, 0, "мб", "mb", "мегабайт", "мегабайты");
        Add(units, Data, 1073741824, 0, "гб", "gb", "гигабайт", "гигабайты");
        Add(units, Data, 1099511627776, 0, "тб", "tb", "терабайт", "терабайты");

        // База — секунда
        Add(units, Time, 1, 0, "с", "сек", "секунда", "секунды", "s", "sec", "second");
        Add(units, Time, 60, 0, "мин", "минута", "минуты", "min", "minute");
        Add(units, Time, 3600, 0, "ч", "час", "часы", "h", "hour", "hours");
        Add(units, Time, 86400, 0, "день", "сутки", "d", "day", "days");
        Add(units, Time, 604800, 0, "неделя", "недели", "week", "weeks");

        return units;
    }

    private static void Add(
        Dictionary<string, Unit> units,
        string dimension,
        double factor,
        double offset,
        params string[] names)
    {
        foreach (string name in names)
            units[name] = new Unit(dimension, factor, offset);
    }

    private sealed record Unit(string Dimension, double Factor, double Offset);
}
