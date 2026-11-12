using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text.Json;
using OpenAI;
using OpenAI.Chat;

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
/// GigaChat через OpenAI-совместимый интерфейс.
/// </summary>
public class AIGigaChatProvider : AIServiceProvider
{
    private static readonly ConcurrentDictionary<(string AuthKey, string Scope), HttpClient> Clients = new();

    /// <summary>GIGACHAT_API_PERS, GIGACHAT_API_B2B или GIGACHAT_API_CORP.</summary>
    public string Scope { get; init; } = "GIGACHAT_API_PERS";

    // Формат функций GigaChat отличается от OpenAI, поэтому инструменты не передаём
    public override bool SupportsTools => false;

    protected override UniversalAiService createChatClient(ModelItem? selectedModel)
    {
        var httpClient = Clients.GetOrAdd(
            (APIKey, Scope),
            static key =>
            {
                var handler = new GigaChatAuthHandler(
                    new GigaChatTokenProvider(key.AuthKey, key.Scope),
                    new SocketsHttpHandler
                    {
                        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                        ConnectTimeout = TimeSpan.FromSeconds(10)
                    });

                return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
            });

        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(Endpoint),
            Transport = new HttpClientPipelineTransport(httpClient)
        };

        // Токен подставляет GigaChatAuthHandler, ключ здесь — непустая заглушка
        var chatClient = new ChatClient(
            model: selectedModel?.ModelID,
            credential: new ApiKeyCredential("gigachat"),
            options: options);

        return new UniversalAiService(chatClient);
    }
}
