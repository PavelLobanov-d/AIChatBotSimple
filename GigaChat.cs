using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AIChatBotSimple;

/// <summary>
/// Получает и кэширует токен доступа GigaChat. Токен живёт 30 минут.
/// </summary>
public sealed class GigaChatTokenProvider
{
    private const string OAuthUrl = "https://ngw.devices.sberbank.ru:9443/api/v2/oauth";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly string _authKey;
    private readonly string _scope;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _token;
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;

    public GigaChatTokenProvider(string authKey, string scope)
    {
        _authKey = authKey;
        _scope = string.IsNullOrWhiteSpace(scope) ? "GIGACHAT_API_PERS" : scope;
    }

    public async Task<string> GetTokenAsync(CancellationToken ct = default)
    {
        if (HasFreshToken()) return _token!;

        // Один запрос за токен на всех: лимит API — 10 запросов в секунду
        await _gate.WaitAsync(ct);
        try
        {
            if (HasFreshToken()) return _token!;

            using var request = new HttpRequestMessage(HttpMethod.Post, OAuthUrl);
            request.Headers.Add("RqUID", Guid.NewGuid().ToString());
            request.Headers.Add("Accept", "application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _authKey);
            request.Content = new FormUrlEncodedContent(
                new Dictionary<string, string> { ["scope"] = _scope });

            HttpResponseMessage response;
            try
            {
                response = await Http.SendAsync(request, ct);
            }
            catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
            {
                throw new HttpRequestException(
                    "Не удалось проверить сертификат GigaChat. Установите корневой сертификат " +
                    "Минцифры с https://www.gosuslugi.ru/crt в доверенные корневые центры.",
                    ex);
            }

            using (response)
            {
                response.EnsureSuccessStatusCode();

                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync(ct));
                var root = document.RootElement;

                _token = root.GetProperty("access_token").GetString()
                    ?? throw new InvalidOperationException("GigaChat не вернул access_token.");

                long expiresAt = root.GetProperty("expires_at").GetInt64();

                // Старые версии API присылают миллисекунды, новые — секунды
                var moment = expiresAt > 10_000_000_000
                    ? DateTimeOffset.FromUnixTimeMilliseconds(expiresAt)
                    : DateTimeOffset.FromUnixTimeSeconds(expiresAt);

                // Обновляемся за минуту до истечения
                _expiresAt = moment.AddMinutes(-1);

                return _token;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool HasFreshToken() =>
        _token != null && DateTimeOffset.UtcNow < _expiresAt;
}

/// <summary>
/// Подставляет свежий токен GigaChat в каждый запрос.
/// </summary>
public sealed class GigaChatAuthHandler : DelegatingHandler
{
    private readonly GigaChatTokenProvider _tokens;

    public GigaChatAuthHandler(GigaChatTokenProvider tokens, HttpMessageHandler inner)
        : base(inner)
    {
        _tokens = tokens;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string token = await _tokens.GetTokenAsync(cancellationToken);

        // Заголовок мог быть выставлен SDK по заглушке из ApiKeyCredential
        request.Headers.Remove("Authorization");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Загружает файлы в хранилище GigaChat и кеширует идентификаторы по содержимому.
/// </summary>
public sealed class GigaChatFileStore
{
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, string> _ids = new();

    public GigaChatFileStore(HttpClient http)
    {
        _http = http;
    }

    public async Task<string> UploadAsync(DataContent content, CancellationToken ct)
    {
        byte[] bytes = content.Data.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes));

        if (_ids.TryGetValue(hash, out string? known))
            return known;

        string mediaType = string.IsNullOrWhiteSpace(content.MediaType)
            ? "application/octet-stream"
            : content.MediaType;

        string extension = mediaType switch
        {
            "image/png" => ".png",
            "image/tiff" => ".tiff",
            "image/bmp" => ".bmp",
            "application/pdf" => ".pdf",
            _ => ".jpg"
        };

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        form.Add(file, "file", "upload" + extension);
        form.Add(new StringContent("general"), "purpose");

        using var response = await _http.PostAsync("files", form, ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
        {
            Log.Write($"[GIGACHAT FILE ERROR] {(int)response.StatusCode}: {body}");
            throw new UniversalAiService.AIException(
                "GigaChat не принял файл. Подробности в консоли.",
                (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(body);
        string id = document.RootElement.GetProperty("id").GetString()
            ?? throw new UniversalAiService.AIException("GigaChat не вернул id файла.", 0);

        _ids[hash] = id;
        return id;
    }
}

/// <summary>
/// GigaChat через собственный клиент: OpenAI SDK не умеет формат functions GigaChat.
/// </summary>
public class AIGigaChatProvider : AIServiceProvider
{
    private sealed record Connection(HttpClient Http, GigaChatFileStore Files);

    private static readonly ConcurrentDictionary<(string AuthKey, string Scope, string Endpoint), Connection> Connections = new();

    /// <summary>GIGACHAT_API_PERS, GIGACHAT_API_B2B или GIGACHAT_API_CORP.</summary>
    public string Scope { get; init; } = "GIGACHAT_API_PERS";

    public override bool SupportsImageGeneration => true;

    protected override UniversalAiService createChatClient(ModelItem? selectedModel)
    {
        var connection = Connections.GetOrAdd(
            (APIKey, Scope, Endpoint),
            static key =>
            {
                var handler = new GigaChatAuthHandler(
                    new GigaChatTokenProvider(key.AuthKey, key.Scope),
                    new SocketsHttpHandler
                    {
                        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                        ConnectTimeout = TimeSpan.FromSeconds(10)
                    });

                var http = new HttpClient(handler)
                {
                    // Без завершающего слэша Uri съест сегмент /v1
                    BaseAddress = new Uri(key.Endpoint.TrimEnd('/') + "/"),
                    Timeout = TimeSpan.FromMinutes(5)
                };

                return new Connection(http, new GigaChatFileStore(http));
            });

        return new UniversalAiService(
            new GigaChatChatClient(
                connection.Http,
                connection.Files,
                selectedModel?.ModelID ?? "GigaChat-2"));
    }
}

/// <summary>
/// GigaChat в терминах Microsoft.Extensions.AI: сообщения, функции и вызовы инструментов.
/// </summary>
public sealed class GigaChatChatClient : IChatClient
{
    private readonly HttpClient _http;
    private readonly GigaChatFileStore _files;
    private readonly string _model;

    private static readonly Regex ImageTag = new(
        "<img\\s+src=\"([^\"]+)\"[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public GigaChatChatClient(HttpClient http, GigaChatFileStore files, string model)
    {
        _http = http;
        _files = files;
        _model = model;
    }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var payload = new JsonObject
        {
            ["model"] = _model,
            ["messages"] = await BuildMessagesAsync(messages, cancellationToken)
        };

        AddFunctions(payload, options);

        using var content = new StringContent(
            payload.ToJsonString(), Encoding.UTF8, "application/json");

        // Общий дедлайн: TLS-рукопожатие может зависнуть, а HttpClient.Timeout слишком велик
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));

        string body;

        try
        {
            using var response = await _http.PostAsync("chat/completions", content, timeout.Token);
            body = await response.Content.ReadAsStringAsync(timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                Log.Write($"[GIGACHAT ERROR] {(int)response.StatusCode}: {body}");
                throw new UniversalAiService.AIException(
                    $"GigaChat вернул код {(int)response.StatusCode}. Подробности в консоли.",
                    (int)response.StatusCode);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UniversalAiService.AIException(
                "GigaChat не ответил за 120 секунд. Проверьте сеть и повторите запрос.", 408);
        }
        catch (HttpRequestException ex)
        {
            Log.Write($"[GIGACHAT NETWORK ERROR] {ex.Message}");
            throw new UniversalAiService.AIException(
                "Не удалось связаться с GigaChat. Проверьте сеть.", 0);
        }

        return await ParseResponseAsync(body, cancellationToken);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Потоковая генерация GigaChat не реализована.");

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceKey is not null) return null;
        return serviceType == typeof(IChatClient) ? this : null;
    }

    public void Dispose()
    {
    }

    /// <summary>
    /// Переводит историю Microsoft.Extensions.AI в массив messages GigaChat.
    /// </summary>
    private async Task<JsonArray> BuildMessagesAsync(
        IEnumerable<ChatMessage> messages,
        CancellationToken ct)
    {
        var array = new JsonArray();

        foreach (var message in messages)
        {
            if (message.Role == ChatRole.Tool)
            {
                var result = message.Contents.OfType<FunctionResultContent>().FirstOrDefault();
                if (result is null) continue;

                array.Add(new JsonObject
                {
                    ["role"] = "function",
                    ["content"] = ToJsonResult(result.Result)
                });
                continue;
            }

            if (message.Role == ChatRole.Assistant)
            {
                var call = message.Contents.OfType<FunctionCallContent>().FirstOrDefault();

                if (call is not null)
                {
                    var assistant = new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = string.Empty,
                        ["function_call"] = new JsonObject
                        {
                            ["name"] = call.Name,
                            ["arguments"] = JsonSerializer.SerializeToNode(call.Arguments) ?? new JsonObject()
                        }
                    };

                    // CallId хранит functions_state_id из ответа модели
                    if (!string.IsNullOrEmpty(call.CallId))
                        assistant["functions_state_id"] = call.CallId;

                    array.Add(assistant);
                    continue;
                }
            }

            string role = message.Role == ChatRole.System ? "system"
                : message.Role == ChatRole.Assistant ? "assistant"
                : "user";

            var converted = new JsonObject
            {
                ["role"] = role,
                ["content"] = message.Text
            };

            // GigaChat принимает только одно изображение в сообщении
            var attachment = message.Contents.OfType<DataContent>().FirstOrDefault();
            if (role == "user" && attachment is not null)
            {
                string fileId = await _files.UploadAsync(attachment, ct);
                var attachments = new JsonArray();
                attachments.Add(fileId);
                converted["attachments"] = attachments;
            }

            array.Add(converted);
        }

        return array;
    }

    /// <summary>
    /// Передаёт инструменты OpenAI-стиля как functions GigaChat.
    /// </summary>
    private static void AddFunctions(JsonObject payload, ChatOptions? options)
    {
        // Если в запросе есть functions, сервис видит только перечисленные функции.
        // Поэтому встроенный text2image нужно объявлять явно, иначе модель не рисует.
        var functions = new JsonArray
        {
            new JsonObject { ["name"] = "text2image" }
        };

        if (options?.Tools is { Count: > 0 } tools)
        {
            foreach (var tool in tools)
            {
                if (tool is not AIFunction function) continue;

                var schema = function.JsonSchema;
                JsonNode parameters = schema.ValueKind == JsonValueKind.Undefined
                    ? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }
                    : JsonNode.Parse(schema.GetRawText()) ?? new JsonObject();

                // GigaChat принимает только одиночный type, а не ["string", "null"]
                NormalizeSchema(parameters);

                functions.Add(new JsonObject
                {
                    ["name"] = function.Name,
                    ["description"] = function.Description,
                    ["parameters"] = parameters
                });
            }
        }

        payload["functions"] = functions;
        payload["function_call"] = "auto";
    }

    /// <summary>
    /// Убирает из JSON-схемы составные типы вида ["string", "null"].
    /// </summary>
    private static void NormalizeSchema(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["type"] is JsonArray types)
                {
                    string? concrete = types
                        .Select(type => type is JsonValue value && value.TryGetValue<string>(out var text)
                            ? text
                            : null)
                        .FirstOrDefault(text => text is not null && text != "null");

                    obj["type"] = concrete ?? "string";
                }

                foreach (var property in obj)
                    NormalizeSchema(property.Value);

                break;

            case JsonArray array:
                foreach (JsonNode? item in array)
                    NormalizeSchema(item);

                break;
        }
    }

    /// <summary>
    /// GigaChat требует в результате функции JSON-объект, а инструменты возвращают текст.
    /// </summary>
    private static string ToJsonResult(object? result)
    {
        string text = result switch
        {
            null => "null",
            string value => value,
            _ => JsonSerializer.Serialize(result)
        };

        try
        {
            using var document = JsonDocument.Parse(text);

            return document.RootElement.ValueKind == JsonValueKind.Object
                ? text
                : JsonSerializer.Serialize(new { result = document.RootElement.Clone() });
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(new { result = text });
        }
    }

    private async Task<ChatResponse> ParseResponseAsync(string body, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            throw new UniversalAiService.AIException("GigaChat вернул ответ без choices.", 0);
        }

        var message = choices[0].GetProperty("message");

        if (message.TryGetProperty("function_call", out var call) &&
            call.ValueKind == JsonValueKind.Object)
        {
            string name = call.TryGetProperty("name", out var nameNode)
                ? nameNode.GetString() ?? string.Empty
                : string.Empty;

            Dictionary<string, object?>? arguments = null;
            if (call.TryGetProperty("arguments", out var argumentsNode))
                arguments = JsonSerializer.Deserialize<Dictionary<string, object?>>(
                    argumentsNode.GetRawText());

            // У GigaChat нет tool_call_id, вместо него functions_state_id
            string stateId = message.TryGetProperty("functions_state_id", out var stateNode)
                ? stateNode.GetString() ?? string.Empty
                : string.Empty;

            var functionCall = new FunctionCallContent(stateId, name, arguments);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, [functionCall]));
        }

        string text = message.TryGetProperty("content", out var contentNode)
            ? contentNode.GetString() ?? string.Empty
            : string.Empty;

        // GigaChat возвращает сгенерированные картинки тегом <img src="file_id">
        var images = new List<AIContent>();

        foreach (Match match in ImageTag.Matches(text))
        {
            byte[]? bytes = await DownloadFileAsync(match.Groups[1].Value, ct);

            if (bytes is not null)
                images.Add(new DataContent(bytes, "image/jpeg"));

            text = text.Replace(match.Value, string.Empty);
        }

        if (images.Count == 0)
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));

        var contents = new List<AIContent>
        {
            new TextContent(Regex.Replace(text, @"\s{2,}", " ").Trim())
        };
        contents.AddRange(images);

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents));
    }

    private async Task<byte[]?> DownloadFileAsync(string fileId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        try
        {
            using HttpResponseMessage response = await _http.GetAsync(
                $"files/{Uri.EscapeDataString(fileId)}/content", timeout.Token);

            if (!response.IsSuccessStatusCode)
            {
                Log.Write($"[GIGACHAT FILE ERROR] скачивание {fileId}: {(int)response.StatusCode}");
                return null;
            }

            return await response.Content.ReadAsByteArrayAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            Log.Write($"[GIGACHAT FILE ERROR] скачивание {fileId}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }
}
