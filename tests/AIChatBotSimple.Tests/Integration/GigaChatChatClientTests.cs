using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIChatBotSimple;
using Microsoft.Extensions.AI;
using Xunit;

namespace AIChatBotSimple.Tests.Integration;

[Trait("Category", "Integration")]
public class GigaChatChatClientTests
{
    [Fact]
    public async Task GetResponseAsync_ReturnsPlainText()
    {
        var (client, _) = Create((_, _) => JsonResponse(ChatBody("Привет")));

        ChatResponse response = await client.GetResponseAsync([User("вопрос")]);

        Assert.Equal("Привет", response.Messages[0].Text);
    }

    [Fact]
    public async Task GetResponseAsync_ParsesFunctionCall()
    {
        const string json = """
        {"choices":[{"message":{"role":"assistant","content":"","function_call":{"name":"GetWeather","arguments":{"city":"Москва"}},"functions_state_id":"state-1"}}]}
        """;

        var (client, _) = Create((_, _) => JsonResponse(json));

        ChatResponse response = await client.GetResponseAsync([User("погода")]);

        FunctionCallContent call = response.Messages[0].Contents.OfType<FunctionCallContent>().Single();
        Assert.Equal("GetWeather", call.Name);
        Assert.Equal("state-1", call.CallId);
        Assert.Equal("Москва", call.Arguments!["city"]!.ToString());
    }

    [Fact]
    public async Task GetResponseAsync_SendsText2ImageAndTools()
    {
        var dateTool = new DateTimeTool(TimeZoneInfo.Utc);
        AIFunction function = AIFunctionFactory.Create(dateTool.GetCurrentDateTime);

        var (client, handler) = Create((_, _) => JsonResponse(ChatBody("ок")));

        await client.GetResponseAsync(
            [User("время")],
            new ChatOptions { Tools = [function] });

        JsonNode payload = JsonNode.Parse(handler.Requests[0].Body!)!;
        JsonArray functions = payload["functions"]!.AsArray();

        Assert.Equal("text2image", functions[0]!["name"]!.GetValue<string>());

        JsonNode tool = functions
            .Select(node => node!)
            .Single(node => node["name"]!.GetValue<string>() == function.Name);

        Assert.Equal("auto", payload["function_call"]!.GetValue<string>());
        Assert.True(tool["parameters"]!["properties"]!.AsObject().ContainsKey("timeZoneId"));

        JsonNode type = tool["parameters"]!["properties"]!["timeZoneId"]!["type"]!;

        // GigaChat не принимает ["string","null"]
        Assert.Equal("string", type.GetValue<string>());
    }

    [Fact]
    public async Task GetResponseAsync_WithoutTools_StillSendsText2Image()
    {
        var (client, handler) = Create((_, _) => JsonResponse(ChatBody("ок")));

        await client.GetResponseAsync([User("нарисуй кота")]);

        JsonNode payload = JsonNode.Parse(handler.Requests[0].Body!)!;

        Assert.Single(payload["functions"]!.AsArray());
        Assert.Equal("text2image", payload["functions"]![0]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task GetResponseAsync_WrapsTextToolResultAsJson()
    {
        var (client, handler) = Create((_, _) => JsonResponse(ChatBody("ок")));

        await client.GetResponseAsync(
        [
            new ChatMessage(ChatRole.Tool,
                [new FunctionResultContent("call-1", "не JSON")])
        ]);

        JsonNode payload = JsonNode.Parse(handler.Requests[0].Body!)!;
        JsonNode message = payload["messages"]![0]!;

        Assert.Equal("function", message["role"]!.GetValue<string>());

        // JsonSerializer по умолчанию экранирует кириллицу, поэтому сравниваем разобранный JSON
        JsonNode content = JsonNode.Parse(message["content"]!.GetValue<string>())!;

        Assert.Equal("не JSON", content["result"]!.GetValue<string>());
    }

    [Fact]
    public async Task GetResponseAsync_KeepsObjectToolResult()
    {
        var (client, handler) = Create((_, _) => JsonResponse(ChatBody("ок")));

        await client.GetResponseAsync(
        [
            new ChatMessage(ChatRole.Tool,
                [new FunctionResultContent("call-1", new { city = "Москва" })])
        ]);

        JsonNode payload = JsonNode.Parse(handler.Requests[0].Body!)!;
        JsonNode content = JsonNode.Parse(
            payload["messages"]![0]!["content"]!.GetValue<string>())!;

        Assert.Equal("Москва", content["city"]!.GetValue<string>());
    }

    [Fact]
    public async Task GetResponseAsync_DownloadsGeneratedImage()
    {
        string body = JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new { message = new { role = "assistant", content = "Вот картинка <img src=\"file-1\">" } }
            }
        });

        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0];

        var (client, _) = Create((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("/files/file-1/content")
                ? BinaryResponse(jpeg)
                : JsonResponse(body));

        ChatResponse response = await client.GetResponseAsync([User("нарисуй кота")]);
        ChatMessage message = response.Messages[0];

        Assert.Equal("Вот картинка", message.Text);
        Assert.Equal(jpeg, message.Contents.OfType<DataContent>().Single().Data.ToArray());
    }

    [Fact]
    public async Task GetResponseAsync_UploadsAttachmentAndReusesFileId()
    {
        byte[] bytes = [1, 2, 3];

        var (client, handler) = Create((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("/files")
                ? JsonResponse("{\"id\":\"file-42\"}")
                : JsonResponse(ChatBody("ок")));

        var history = new List<ChatMessage>
        {
            UserWithImage("первое", bytes),
            new(ChatRole.Assistant, "ок"),
            UserWithImage("второе", bytes)
        };

        await client.GetResponseAsync(history);

        Assert.Single(handler.Requests,
            request => request.Path.EndsWith("/files"));

        var chat = handler.Requests.Single(request =>
            request.Path.EndsWith("/chat/completions"));

        JsonNode payload = JsonNode.Parse(chat.Body!)!;
        JsonArray messages = payload["messages"]!.AsArray();

        Assert.Equal("file-42", messages[0]!["attachments"]![0]!.GetValue<string>());
        Assert.Equal("file-42", messages[2]!["attachments"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task GetResponseAsync_ServerError_ThrowsAiException()
    {
        var (client, _) = Create((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("boom")
        });

        var exception = await Assert.ThrowsAsync<UniversalAiService.AIException>(
            () => client.GetResponseAsync([User("вопрос")]));

        Assert.Equal(500, exception.StatusCode);
    }

    private static (GigaChatChatClient Client, StubHandler Handler) Create(
        Func<HttpRequestMessage, string, HttpResponseMessage> respond)
    {
        var handler = new StubHandler(respond);
        var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://giga.test/v1/")
        };

        return (new GigaChatChatClient(http, new GigaChatFileStore(http), "GigaChat-2"), handler);
    }

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage UserWithImage(string text, byte[] bytes) => new(ChatRole.User,
    [
        new TextContent(text),
        new DataContent(bytes, "image/jpeg")
    ]);

    private static string ChatBody(string content) => JsonSerializer.Serialize(new
    {
        choices = new[]
        {
            new { message = new { role = "assistant", content } }
        }
    });

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage BinaryResponse(byte[] bytes) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes)
    };

    private sealed record Request(string Path, string Method, string? Body);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public List<Request> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);

            Requests.Add(new Request(
                request.RequestUri!.AbsolutePath,
                request.Method.Method,
                body));

            return _respond(request, body);
        }
    }
}
