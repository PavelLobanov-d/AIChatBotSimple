using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using System;
using System.ClientModel;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace AIChatBotSimple;

public class UniversalAiService
{
    private readonly IChatClient _chatClient;

    // Конструктор 1: Принимает уже готовый IChatClient (например, Ollama или готовый адаптер)
    public UniversalAiService(IChatClient chatClient)
    {
        _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
    }

    // Конструктор 2: Принимает OpenAIClient и сам оборачивает его в IChatClient
    public UniversalAiService(ChatClient openAiChatClient)
    {
        if (openAiChatClient == null) throw new ArgumentNullException(nameof(openAiChatClient));

        // Он превращает конкретный ChatClient в универсальный интерфейс IChatClient
        _chatClient = openAiChatClient.AsIChatClient();
    }

    // Универсальный метод для отправки текстовых запросов с поддержкой Tools
    public async Task<ChatResponse?> SendMessageAsync(List<Microsoft.Extensions.AI.ChatMessage> history, ChatOptions? options = null, CancellationToken ct = default)
    {
        try
        {
            // Отправляем запрос через абстракцию Microsoft напрямую
            ChatResponse response = await _chatClient.GetResponseAsync(history, options, cancellationToken: ct);

            // Защита от ArgumentOutOfRangeException: проверяем
            if (response.Messages == null || response.Messages.Count == 0)
            {
                Console.WriteLine("[AI Service Warning]: AI вернул пустой массив сообщений.");
                return null;
            }

            return response;
        }
        catch (System.ClientModel.ClientResultException ex)
        {
            // Централизованная обработка ошибок самого OpenRouter (429, 401, 402)
            string errorMessage = $"Ошибка при обращении к ИИ: ";
            switch (ex.Status)
            {
                case 429:
                    errorMessage += "слишком много запросов (429 Too Many Requests). Попробуйте позже.";
                    break;
                case 401:
                    errorMessage += "недостаточно прав (401 Unauthorized). Проверьте свои учетные данные.";
                    break;
                case 400:
                    errorMessage += "неправильный запрос (400 Bad Request). Проверьте введенные данные.";
                    break;
                case 402:
                    errorMessage += "требуется оплата (402 Payment Required).";
                    break;
                case 403:
                    errorMessage += "доступ запрещен (403 Forbidden). Проверьте свои учетные данные.";
                    break;
                case 404:
                    errorMessage += "ресурс не найден (404 Not Found). Проверьте введенные данные.";
                    break;
                case 500:
                    errorMessage += "внутренняя ошибка сервера (500 Internal Server Error). Попробуйте позже.";
                    break;
                case 503:
                    errorMessage += "сервис недоступен (503 Service Unavailable). Попробуйте позже.";
                    break;
                case 504:
                    errorMessage += "истекло время ожидания (504 Gateway Timeout). Попробуйте позже.";
                    break;
                case 502:
                    errorMessage += "ошибка шлюза (502 Bad Gateway). Попробуйте позже.";
                    break;
                default:
                    errorMessage += $"код {ex.Status}: {ex.Message}";
                    break;
            }
            Console.WriteLine(ex.Message);
            throw new AIException($"[AI Service warning]: {errorMessage}", ex.Status);
        }
        catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "index")
        {
            Console.WriteLine("[AI Service Critical]: OpenRouter прислал пустой/невалидный JSON (нет choices). Модель перегружена или недоступна.");

            // Вместо падения возвращаем null, чтобы вызывающий код обработал это корректно
            return null;
        }
        catch (OperationCanceledException)
        {
            // Отмена по токену: это не системная ошибка
            throw;
        }
        catch (AIException)
        {
            // Ошибку уже сформировал клиент провайдера
            throw;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AI Service System Error] {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public IChatClient GetIChatClient()
    {
        return _chatClient;
    }

    public class AIException : Exception
    {
        public int StatusCode { get; }
        public AIException(string message, int statusCode) : base(message)
        {
            StatusCode = statusCode;
        }
    }
}
