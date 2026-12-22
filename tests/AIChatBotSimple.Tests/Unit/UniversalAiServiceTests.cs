using AIChatBotSimple;
using Microsoft.Extensions.AI;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class UniversalAiServiceTests
{
    [Fact]
    public async Task SendMessageAsync_ReturnsResponse()
    {
        var expected = new ChatResponse(new ChatMessage(ChatRole.Assistant, "ответ"));
        var service = new UniversalAiService(new FakeChatClient((_, _, _) => Task.FromResult(expected)));

        ChatResponse? response = await service.SendMessageAsync(
            [new ChatMessage(ChatRole.User, "вопрос")]);

        Assert.Same(expected, response);
    }

    [Fact]
    public async Task SendMessageAsync_EmptyMessages_ReturnsNull()
    {
        var service = new UniversalAiService(new FakeChatClient((_, _, _) =>
            Task.FromResult(new ChatResponse(Array.Empty<ChatMessage>()))));

        Assert.Null(await service.SendMessageAsync([new ChatMessage(ChatRole.User, "вопрос")]));
    }

    [Fact]
    public async Task SendMessageAsync_IndexOutOfRange_ReturnsNull()
    {
        var service = new UniversalAiService(new FakeChatClient((_, _, _) =>
            throw new ArgumentOutOfRangeException("index")));

        Assert.Null(await service.SendMessageAsync([new ChatMessage(ChatRole.User, "вопрос")]));
    }

    [Fact]
    public async Task SendMessageAsync_Cancellation_IsRethrown()
    {
        var service = new UniversalAiService(new FakeChatClient((_, _, _) =>
            throw new OperationCanceledException()));

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.SendMessageAsync([new ChatMessage(ChatRole.User, "вопрос")]));
    }

    [Fact]
    public async Task SendMessageAsync_AiException_IsRethrown()
    {
        var expected = new UniversalAiService.AIException("ошибка", 400);
        var service = new UniversalAiService(new FakeChatClient((_, _, _) => throw expected));

        var actual = await Assert.ThrowsAsync<UniversalAiService.AIException>(
            () => service.SendMessageAsync([new ChatMessage(ChatRole.User, "вопрос")]));

        Assert.Same(expected, actual);
        Assert.Equal(400, actual.StatusCode);
    }

    [Fact]
    public async Task SendMessageAsync_UnknownException_IsRethrown()
    {
        var service = new UniversalAiService(new FakeChatClient((_, _, _) =>
            throw new InvalidOperationException("сбой")));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SendMessageAsync([new ChatMessage(ChatRole.User, "вопрос")]));
    }

    [Fact]
    public void GetIChatClient_ReturnsUnderlyingClient()
    {
        var client = new FakeChatClient((_, _, _) => Task.FromResult(
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "ответ"))));

        var service = new UniversalAiService(client);

        Assert.Same(client, service.GetIChatClient());
    }

    private sealed class FakeChatClient : IChatClient
    {
        private readonly Func<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> _handler;

        public FakeChatClient(
            Func<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> handler)
        {
            _handler = handler;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            _handler(messages, options, cancellationToken);

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
