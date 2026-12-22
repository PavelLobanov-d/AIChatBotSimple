using AIChatBotSimple;
using Microsoft.Extensions.AI;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class SessionStoreTests
{
    private static SessionStore CreateStore(
        TimeSpan? idleTimeout = null,
        Func<long, string, Task>? onEvict = null) =>
        new(() => new AIOpenAIProvider(), idleTimeout ?? TimeSpan.FromMinutes(10), onEvict);

    [Fact]
    public async Task RunAsync_CreatesSessionAndInvokesWork()
    {
        int factoryCalls = 0;
        var store = new SessionStore(
            () =>
            {
                factoryCalls++;
                return new AIOpenAIProvider();
            },
            TimeSpan.FromMinutes(10));

        bool invoked = false;

        await store.RunAsync(1, session =>
        {
            invoked = true;
            Assert.Equal(1, session.ChatId);
            Assert.Single(session.History);
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(invoked);
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public async Task RunAsync_ReusesSessionForSameChat()
    {
        int factoryCalls = 0;
        var store = new SessionStore(
            () =>
            {
                factoryCalls++;
                return new AIOpenAIProvider();
            },
            TimeSpan.FromMinutes(10));

        await store.RunAsync(7, session =>
        {
            session.History.Add(new ChatMessage(ChatRole.User, "первое"));
            return Task.CompletedTask;
        }, CancellationToken.None);

        int historyCount = 0;

        await store.RunAsync(7, session =>
        {
            historyCount = session.History.Count;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.Equal(1, factoryCalls);
        Assert.Equal(2, historyCount);
    }

    [Fact]
    public async Task RunAsync_SerializesWorkForSameChat()
    {
        var store = CreateStore();
        int current = 0;
        int maximum = 0;
        var gate = new object();

        async Task Work(ChatSession session)
        {
            lock (gate)
            {
                current++;
                maximum = Math.Max(maximum, current);
            }

            await Task.Delay(30);

            lock (gate)
                current--;
        }

        await Task.WhenAll(
            store.RunAsync(1, Work, CancellationToken.None),
            store.RunAsync(1, Work, CancellationToken.None));

        Assert.Equal(1, maximum);
    }

    [Fact]
    public async Task RunAsync_RunsDifferentChatsInParallel()
    {
        var store = CreateStore();
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;

        async Task Work(ChatSession session)
        {
            if (Interlocked.Increment(ref started) == 2)
                bothStarted.TrySetResult();

            await bothStarted.Task;
        }

        Task first = store.RunAsync(1, Work, CancellationToken.None);
        Task second = store.RunAsync(2, Work, CancellationToken.None);

        Assert.Same(bothStarted.Task, await Task.WhenAny(bothStarted.Task, Task.Delay(2000)));

        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task Sweep_ClosesIdleSessionAndNotifies()
    {
        var notification = new TaskCompletionSource<(long ChatId, string Text)>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var store = CreateStore(
            TimeSpan.FromMilliseconds(50),
            (chatId, text) =>
            {
                notification.TrySetResult((chatId, text));
                return Task.CompletedTask;
            });

        await store.RunAsync(42, _ => Task.CompletedTask, CancellationToken.None);
        await Task.Delay(150);

        store.Sweep();

        var result = await WaitAsync(notification.Task);

        Assert.Equal(42, result.ChatId);
        Assert.Contains("неактивности более", result.Text);
        Assert.Contains("История очищена", result.Text);
    }

    [Fact]
    public async Task Sweep_DoesNotCloseFreshSession()
    {
        bool notified = false;
        var store = CreateStore(
            TimeSpan.FromMilliseconds(50),
            (_, _) =>
            {
                notified = true;
                return Task.CompletedTask;
            });

        await store.RunAsync(1, _ => Task.CompletedTask, CancellationToken.None);

        store.Sweep();
        await Task.Delay(100);

        Assert.False(notified);
    }

    [Fact]
    public async Task Sweep_DoesNotCloseBusySession()
    {
        bool notified = false;
        var store = CreateStore(
            TimeSpan.Zero,
            (_, _) =>
            {
                notified = true;
                return Task.CompletedTask;
            });

        await store.RunAsync(1, session =>
        {
            store.Sweep();
            session.History.Add(new ChatMessage(ChatRole.User, "работа"));
            return Task.CompletedTask;
        }, CancellationToken.None);

        await Task.Delay(100);

        Assert.False(notified);

        int count = 0;
        await store.RunAsync(1, session =>
        {
            count = session.History.Count;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task TrimTo_EvictsOldestSessionsAndNotifies()
    {
        var notifications = new List<string>();
        var store = CreateStore(
            onEvict: (_, text) =>
            {
                lock (notifications)
                    notifications.Add(text);

                return Task.CompletedTask;
            });

        await store.RunAsync(1, _ => Task.CompletedTask, CancellationToken.None);
        await store.RunAsync(2, _ => Task.CompletedTask, CancellationToken.None);
        await store.RunAsync(3, _ => Task.CompletedTask, CancellationToken.None);

        store.TrimTo(1);
        await Task.Delay(150);

        Assert.Equal(2, notifications.Count);
        Assert.All(notifications, text => Assert.Contains("лимит активных сессий", text));
    }

    [Fact]
    public async Task TrimTo_WhenUnderLimit_DoesNothing()
    {
        bool notified = false;
        var store = CreateStore(
            onEvict: (_, _) =>
            {
                notified = true;
                return Task.CompletedTask;
            });

        await store.RunAsync(1, _ => Task.CompletedTask, CancellationToken.None);

        store.TrimTo(10);
        await Task.Delay(50);

        Assert.False(notified);
    }

    [Fact]
    public async Task NotificationFailure_DoesNotThrow()
    {
        var store = CreateStore(
            TimeSpan.Zero,
            (_, _) => throw new InvalidOperationException("сеть"));

        await store.RunAsync(1, _ => Task.CompletedTask, CancellationToken.None);
        await Task.Delay(50);

        Exception? thrown = Record.Exception(store.Sweep);

        Assert.Null(thrown);
        await Task.Delay(50);
    }

    [Fact]
    public async Task RunAsync_AfterEviction_CreatesNewSession()
    {
        var store = CreateStore(TimeSpan.Zero);

        await store.RunAsync(1, session =>
        {
            session.History.Add(new ChatMessage(ChatRole.User, "старое"));
            return Task.CompletedTask;
        }, CancellationToken.None);

        store.Sweep();

        int count = 0;
        await store.RunAsync(1, session =>
        {
            count = session.History.Count;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.Equal(1, count);
    }

    private static async Task<T> WaitAsync<T>(Task<T> task)
    {
        Task completed = await Task.WhenAny(task, Task.Delay(2000));

        Assert.Same(task, completed);

        return await task;
    }
}
