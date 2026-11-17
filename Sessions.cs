using Microsoft.Extensions.AI;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Telegram.Bot.Types;


namespace AIChatBotSimple;

public sealed class ChatSession
{
    // Пропускает одно обновление чата за раз
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public List<ChatMessage> History { get; } = new();
    public AIServiceProvider Provider { get; set; } = null!;
    public long ChatId { get; set; } = 0;

    public DateTimeOffset LastActivity { get; private set; }
    public void Touch() => LastActivity = DateTimeOffset.UtcNow;

    private bool _fresh = true;
    public bool TakeFresh()
    {
        bool isFresh = _fresh;
        _fresh = false;
        return isFresh;
    }
    public ChatSession()
    {
        // Инициализация истории с системным сообщением
        History.Add(new ChatMessage(ChatRole.System, "Ты дружелюбный ИИ-помощник в Telegram-боте. Отвечай строго по-русски. " +
            "Тебе доступны инструменты: поиск в интернете, чтение веб-страницы, текущие дата и время, калькулятор, курсы валют, погода, конвертер единиц. " +
            "Вызывай инструмент, когда нужны свежие факты, точная дата или расчёт. " +
            "Результат инструмента читай и используй как источник, а не пересказывай его целиком. " +
            "Если в сообщении есть текст документа, опирайся на него и называй файл в ответе. " +
            "Не пересказывай документ целиком, цитируй только нужные фрагменты. " +
            "Если пользователь просит нарисовать картинку, а модель умеет генерировать изображения, вызови генерацию. " +
            "Инструмент вызывай не более 5 раз на один запрос. " +
            "Если использовал поиск или страницу, укажи источник."));
        Touch();
    }
}

public sealed class SessionStore
{
    private readonly ConcurrentDictionary<long, ChatSession> _sessions = new();
    private readonly Func<AIServiceProvider> _providerFactory;
    private readonly TimeSpan _idleTimeout;

    public SessionStore(Func<AIServiceProvider> providerFactory, TimeSpan idleTimeout)
    {
        _providerFactory = providerFactory;
        _idleTimeout = idleTimeout;
    }

    // Ключ не создаётся дважды: GetOrAdd атомарен
    private ChatSession getSession(long chatId) => _sessions.GetOrAdd(
        chatId,
        _ => new ChatSession() { Provider = _providerFactory(), ChatId = chatId });

    public async Task RunAsync(long chatId, Func<ChatSession, Task> work, CancellationToken ct)
    {
        while (true)
        {
            var session = getSession(chatId);

            await session.Gate.WaitAsync(ct);
            try
            {
                // Пока ждали семафор, сессию могли вытеснить — берём актуальную
                if (!_sessions.TryGetValue(chatId, out var current) || !ReferenceEquals(current, session))
                    continue;

                session.Touch();
                await work(session);
                return;
            }
            finally
            {
                session.Gate.Release();
            }
        }
    }

    // Удаляет сессии, простаивающие дольше порога
    public void Sweep()
    {
        var now = DateTimeOffset.UtcNow;

        foreach (var (chatId, session) in _sessions)
        {
            if (now - session.LastActivity < _idleTimeout) continue;
            TryEvict(chatId, session);
        }
    }

    // Ограничивает число сессий, вытесняя самые старые
    public void TrimTo(int maxSessions)
    {
        int excess = _sessions.Count - maxSessions;
        if (excess <= 0) return;

        foreach (var pair in _sessions.OrderBy(p => p.Value.LastActivity).Take(excess))
            TryEvict(pair.Key, pair.Value);
    }

    private void TryEvict(long chatId, ChatSession session)
    {
        // Занятую сессию не трогаем: пользователь ждёт ответа
        if (!session.Gate.Wait(0)) return;
        try
        {
            if (_sessions.TryGetValue(chatId, out var current) && ReferenceEquals(current, session))
            {
                _sessions.TryRemove(chatId, out _);
                Log.Write($"[SESSIONS] сессия {chatId} закрыта по времени ожидания");
            }
        }
        finally
        {
            session.Gate.Release();
        }
    }
}
