using HtmlAgilityPack;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;

namespace AIChatBotSimple;

internal class WebSearchTool
{
    private readonly HttpClient _httpClient;
    //private readonly string _serviceURL;
    //токен, полученный после регистрации
    private readonly string _apiKey;

    public WebSearchTool(string serviceURL, string apiKey)
    {
        //_serviceURL = serviceURL;
        _apiKey = apiKey;
        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(serviceURL),
            Timeout = TimeSpan.FromMinutes(20) // Устанавливаем таймаут в 20 минут
        };
    }
    // Обязательно добавляем описание для LLM, чтобы она знала, когда вызывать метод
    [Description("Ищет актуальную информацию в интернете по заданному поисковому запросу.")]
    public async Task<string> SearchTheWebAsync(
        [Description("Четкий поисковый запрос (например: 'Курс доллара на сегодня' или 'Новости космоса 2026')")] string query, CancellationToken cancellation = default)
    {
        Console.WriteLine($"\n[SYSTEM LOG] Модель вызвала инструмент поиска для запроса: '{query}'");

        try
        {
            var requestData = new
            {
                api_key = _apiKey,
                query = query,
                search_depth = "basic", // или "advanced"
                max_results = 3
            };

            string jsonPayload = JsonSerializer.Serialize(requestData);

            // 2. Настраиваем HTTP-запрос вручную для полного контроля
            using var request = new HttpRequestMessage(HttpMethod.Post, _httpClient.BaseAddress);
            request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

            // Явно говорим серверу, что ждем обратно ТОЛЬКО JSON
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            // 3. Отправляем запрос
            HttpResponseMessage response = await _httpClient.SendAsync(request, cancellation);

            // Если сервер вернул ошибку (например, 400 или 401), это выбросит исключение с деталями
            response.EnsureSuccessStatusCode();

            // 4. Получаем чистый JSON результат
            string jsonResult = await response.Content.ReadAsStringAsync(cancellation);
            return SearchResultFormatter.Compact(jsonResult);
        }
        catch (HttpRequestException httpEx)
        {
            Console.WriteLine($"[WEB SEARCH HTTP ERROR] Код: {httpEx.StatusCode}, Ошибка: {httpEx.Message}");
            return $"Ошибка сети при поиске: {httpEx.Message}. Проверьте правильность API-ключа.";
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WEB SEARCH ERROR] Ошибка: {ex.Message}");
            return $"Не удалось получить данные из интернета из-за ошибки сети: {ex.Message}";
        }
    }
}
