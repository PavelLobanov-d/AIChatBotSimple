using AIChatBotSimple;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using static AIChatBotSimple.UniversalAiService;
using static System.Net.Mime.MediaTypeNames;


var config = new ConfigurationBuilder()
    .SetBasePath(AppDomain.CurrentDomain.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
    .AddEnvironmentVariables()
    .Build();

string? token = config["BotSettings:TelegramToken"];

if (string.IsNullOrWhiteSpace(token))
{
    Log.Write("[CONFIG] Не задан токен Telegram. Укажите BotSettings:TelegramToken " +
        "в appsettings.json или переменную окружения BotSettings__TelegramToken.");
    return;
}


string defaultProvider = config["AIProviders:DefaultProvider"]!;

string tavilyServiceUrl = config["BotSettings:Tavily_URL"]!;
string tavilyApiKey = config["BotSettings:Tavily_API_KEY"]!;

const string buttonClearText = "🧹 Очистить историю чата";
const string buttonClearCode = "clear_memory";
const string buttonInfoText = "ℹ️ Справка";
const string buttonInfoCode = "help_info";
const string buttonSelectProviderText = "🚀 Выбрать провайдера";
const string buttonSelectModelsText = "🧠 Выбрать модель";
const string buttonBackText = "⬅️ Назад";

const int limitPerMessage = 4000;
const int maxPartsMessage = 3;
const int maxToolSteps = 5;

int maxTurns = int.TryParse(config["BotSettings:MaxTurns"], out int historyLength) ? historyLength : 10; // Максимальное количество комплектов сообщений в истории чата

int keepImageTurns = Math.Max(1, int.TryParse(config["BotSettings:KeepImageTurns"], out int imageTurns) ? imageTurns : 1); // Сколько последних оборотов сохраняют вложения

int maxImageMegabytes = Math.Max(1, int.TryParse(config["BotSettings:MaxImageMegabytes"], out int mim) ? mim : 10);
int maxDocumentMegabytes = Math.Max(1, int.TryParse(config["BotSettings:MaxDocumentMegabytes"], out int mdm) ? mdm : 20);
const int maxDocumentChars = 20000;

bool notifySessionClose =
    !bool.TryParse(config["BotSettings:NotifySessionClose"], out bool notifyClose) || notifyClose;
int idleMinutes = int.TryParse(config["BotSettings:SessionIdleMinutes"], out int im) ? im : 30;
int maxSessions = int.TryParse(config["BotSettings:MaxSessions"], out int ms) ? ms : 1000;

var providerSections = config.GetSection("AIProviders:AIServiceProviders").GetChildren();
var providersList = new List<AIServiceProvider>();


foreach (var section in providerSections)
{
    // 2. Читаем ClassName, чтобы понять, какой тип создавать
    string? className = section["ClassName"];

    // 3. Создаем конкретного наследника и просим .NET заполнить ВСЕ его свойства (включая Models)
    AIServiceProvider? provider = className switch
    {
        "OllamaApiClient" => section.Get<AIOllamaProvider>(),
        "OpenAIClient" => section.Get<AIOpenAIProvider>(),
        "GigaChatClient" => section.Get<AIGigaChatProvider>(),
        _ => section.Get<AIOpenAIProvider>() // Дефолтный вариант
    };
    if (provider != null)
    {
        // Ollama получает модели из установленных, поэтому пустой список в конфиге допустим
        if (provider.Models.Count == 0 && provider is not AIOllamaProvider)
        {
            Log.Write($"[CONFIG] Провайдер {provider.Name} пропущен: не задана ни одна модель в Models.");
            continue;
        }

        if (provider.Models.Count > 0)
        {
            var model = provider.Models.FirstOrDefault(m => m.ModelID == provider.DefaultModel);
            provider.SelectedModel = model ?? provider.Models[0];
        }
        provider.KeyboardModelSelect?.AddNewRow(new KeyboardButton(buttonBackText));
        providersList.Add(provider);
    }
}

if (providersList.Count == 0)
{
    Log.Write("[CONFIG] Не найден ни один провайдер в AIProviders:AIServiceProviders.");
    return;
}

ReplyKeyboardMarkup mainKeyboard = new ReplyKeyboardMarkup(new[]
{
    // Два ряда кнопок (массив из объектов KeyboardButton)
    new[]
    {
        new KeyboardButton(buttonClearText),
        new KeyboardButton(buttonInfoText),
    },
    new[]
    {
        new KeyboardButton(buttonSelectProviderText),
        new KeyboardButton(buttonSelectModelsText)
    }
})
{
    // Важные настройки для удобства пользователя:
    ResizeKeyboard = true,       // Кнопки станут маленькими и аккуратными, а не на пол-экрана
    InputFieldPlaceholder = "Спросите меня о чем-нибудь...", // Подсказка в поле ввода
    OneTimeKeyboard = false // Клавиатура будет оставаться на экране, пока пользователь не закроет её вручную
};

List<List<KeyboardButton>> rows = new List<List<KeyboardButton>>();
int i = 0;
List<KeyboardButton> row = new List<KeyboardButton>();
foreach (var provider in providersList)
{
    row.Add(new KeyboardButton(provider.Description));
    if (++i % 2 == 0)
    {
        rows.Add(row);
        row = new List<KeyboardButton>();
    }
}
if (row.Count > 0)
    rows.Add(row);
rows.Add(new List<KeyboardButton> { new KeyboardButton(buttonBackText) });

ReplyKeyboardMarkup providerKeyboard = new ReplyKeyboardMarkup(rows)
{
    // Важные настройки для удобства пользователя:
    ResizeKeyboard = true,       // Кнопки станут маленькими и аккуратными, а не на пол-экрана
    InputFieldPlaceholder = "Спросите меня о чем-нибудь...", // Подсказка в поле ввода
    OneTimeKeyboard = false // Клавиатура будет оставаться на экране, пока пользователь не закроет её вручную
};

// Регистрируем инструменты, доступные модели
string timeZoneId = config["BotSettings:TimeZone"] ?? "Europe/Moscow";
TimeZoneInfo timeZone;

try
{
    timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
}
catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
{
    Log.Write($"[CONFIG] Часовой пояс '{timeZoneId}' не найден, использую UTC.");
    timeZone = TimeZoneInfo.Utc;
}

var searchToolInstance = new WebSearchTool(tavilyServiceUrl, tavilyApiKey);
var pageToolInstance = new WebPageTool();
var dateTimeToolInstance = new DateTimeTool(timeZone);
var calculatorToolInstance = new CalculatorTool();
var currencyToolInstance = new CurrencyTool();
var weatherToolInstance = new WeatherTool();
var converterToolInstance = new UnitConverterTool();

List<AITool> tools = new()
{
    AIFunctionFactory.Create(searchToolInstance.SearchTheWebAsync),
    AIFunctionFactory.Create(pageToolInstance.FetchWebPage),
    AIFunctionFactory.Create(dateTimeToolInstance.GetCurrentDateTime),
    AIFunctionFactory.Create(calculatorToolInstance.Calculate),
    AIFunctionFactory.Create(currencyToolInstance.GetCurrencyRate),
    AIFunctionFactory.Create(weatherToolInstance.GetWeather),
    AIFunctionFactory.Create(converterToolInstance.ConvertUnits)
};

Dictionary<string, AIFunction> functionsByName = tools
    .OfType<AIFunction>()
    .ToDictionary(function => function.Name);

// 2. Инициализация Telegram-бота (вставьте СВОЙ токен от BotFather)
var botClient = new TelegramBotClient(token);

using var cts = new CancellationTokenSource();

Log.Write($"Бот {botClient.GetMe().Result.FirstName} успешно запущен!");

var defaultProviderInstance =
    providersList.FirstOrDefault(p => p.Name == defaultProvider) ?? providersList[0];

//var sessions = new SessionStore(() => new AIServiceProvider(defaultProviderInstance));
Func<long, string, Task>? sessionClosedNotifier = null;

if (notifySessionClose)
{
    sessionClosedNotifier = async (chatId, text) =>
    {
        await botClient.SendMessage(chatId, text);
    };
}

var sessions = new SessionStore(
    () => CloneProvider(defaultProviderInstance),
    TimeSpan.FromMinutes(idleMinutes),
    sessionClosedNotifier);

//Фоновый обход
var sweeper = Task.Run(async () =>
{
    var sweepPeriod = TimeSpan.FromMinutes(Math.Max(1, idleMinutes / 2.0));
    using var timer = new PeriodicTimer(sweepPeriod);
    try
    {
        while (await timer.WaitForNextTickAsync(cts.Token))
        {
            sessions.Sweep();
            sessions.TrimTo(maxSessions);
        }
    }
    catch (OperationCanceledException) { }
});

// Telegram.Bot обрабатывает обновления по одному и ждёт наш handler.
// Возвращаем управление сразу, иначе второй чат ждёт ответа первому.
int maxParallelUpdates = Math.Max(1, int.TryParse(config["BotSettings:MaxParallelUpdates"], out int mpu) ? mpu : 8);
using var updateGate = new SemaphoreSlim(maxParallelUpdates);

// StartReceiving запускает бесконечный цикл прослушивания сообщений
botClient.StartReceiving(
    updateHandler: (bot, update, ct) =>
    {
        _ = RunInBackgroundAsync(bot, update, ct);
        return Task.CompletedTask;
    },
    errorHandler: HandleErrorAsync,
    receiverOptions: new() { AllowedUpdates = Array.Empty<UpdateType>() },
    cancellationToken: cts.Token
);

async Task RunInBackgroundAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
{
    await updateGate.WaitAsync(ct);
    try
    {
        using IDisposable? scope = TryResolveChat(update, out long chatId, out _)
            ? Log.BeginChat(chatId)
            : null;

        await HandleUpdateAsync(bot, update, ct);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    catch (Exception ex)
    {
        Log.Write($"[UPDATE ERROR] {ex.GetType().Name}: {ex.Message}");
    }
    finally
    {
        updateGate.Release();
    }
}

// Enter больше не останавливает бота: случайное нажатие рвало запросы
var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    shutdown.TrySetResult();
};

// В контейнере docker stop присылает SIGTERM, а не SIGINT
using PosixSignalRegistration? sigterm = OperatingSystem.IsWindows()
    ? null
    : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
    {
        context.Cancel = true;
        shutdown.TrySetResult();
    });

Log.Write("Бот работает. Остановка — Ctrl+C или SIGTERM.");

await shutdown.Task;
cts.Cancel();

// Функция обработки входящих сообщений
async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
{
    if (!TryResolveChat(update, out long chatId, out Telegram.Bot.Types.Message? message)) return;

    try
    {
        await sessions.RunAsync(chatId, s => ProcessUpdateAsync(bot, update, message, s, ct), ct);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
}

async Task ProcessUpdateAsync(ITelegramBotClient bot, Update update, Message? message, ChatSession session, CancellationToken ct)
{
    //если пользователь пишет впервые, создаем для него новый клиент
    if(session.TakeFresh())
    {
        session.Provider.OnSelect();
        // Отправляем сообщение вместе с клавиатурой
        await bot.SendMessage(
            chatId: session.ChatId,
            text: "Привет! Я твой ИИ-помощник. Меню управления доступно ниже👇",
            replyMarkup: mainKeyboard,
            cancellationToken: ct
        );
    }

    // Работаем с текстовыми сообщениями и Photo
    if (message != null)
    {
        string? messagetext = message.Text;

        if (messagetext != null)
        {
            Log.Write($"Получено сообщение: {messagetext}");
            // ПЕРЕХВАТЫВАЕМ КОМАНДЫ ИЗ КНОПОК
            switch (messagetext)
            {
                case buttonClearText:
                    await ClearChatHistoryAsync(bot, session, ct);
                    return;
                case buttonInfoText:
                case "/help":
                case "/?":
                    await HelpInfoAsync(bot, session, ct);
                    return;
                case "/start":
                    await bot.SendMessage(
                        chatId: session.ChatId,
                        text: "Привет! Я твой ИИ-помощник. Меню управления доступно ниже👇",
                        replyMarkup: mainKeyboard,
                        cancellationToken: ct
                    );
                    return;
                case buttonSelectModelsText:
                    await bot.SendMessage(
                        chatId: session.ChatId,
                        text: "модели👇",
                        replyMarkup: session.Provider?.KeyboardModelSelect,
                        cancellationToken: ct
                    );
                    return;

                case buttonSelectProviderText:
                    await bot.SendMessage(
                        chatId: session.ChatId,
                        text: "провайдеры👇",
                        replyMarkup: providerKeyboard,
                        cancellationToken: ct
                    );
                    return;

                case buttonBackText:
                    await bot.SendMessage(
                        chatId: session.ChatId,
                        text: "меню👇",
                        replyMarkup: mainKeyboard,
                        cancellationToken: ct
                    );
                    return;

                default:
                    foreach (var provider in providersList)
                    {
                        if (message.Text == provider.Description)
                        {
                            string messageText = "";
                            try
                            {
                                session.Provider = CloneProvider(provider);
                                session.Provider.OnSelect();
                                messageText = $"Вы выбрали провайдера: {provider.Description}";
                            }
                            catch (Exception ex)
                            {
                                messageText = $"Ошибка при выборе провайдера: {ex.Message}";
                            }
                            finally
                            {
                                await bot.SendMessage(
                                    chatId: session.ChatId,
                                    text: messageText,
                                    replyMarkup: mainKeyboard,
                                    cancellationToken: ct);
                            }
                            return;
                        }
                    }
                    foreach (var model in session.Provider.Models)
                    {
                        if (message.Text == model.Description)
                        {
                            session.Provider.SelectedModel = model;
                            await bot.SendMessage(
                                chatId: session.ChatId,
                                text: $"Вы выбрали модель: {model.Description} ({model.ModelID})",
                                replyMarkup: mainKeyboard,
                                cancellationToken: ct
                            );
                            return;
                        }
                    }
                    break; // Если текст не совпал ни с одной командой, продолжаем обработку как обычного сообщения
            }
        }

        // --- НАЧАЛО БЛОКА РАБОТЫ С ИЗОБРАЖЕНИЕМ, ДОКУМЕНТОМ И ТЕКСТОМ ---

        AIContent? imageContent = null;
        string? documentText = null;

        bool isPhoto = message.Photo is { Length: > 0 };
        bool isImageDocument = message.Document != null && DocumentTextExtractor.IsImage(message.Document.MimeType);
        bool isImage = isPhoto || isImageDocument;

        string userPrompt = message.Text ?? message.Caption
            ?? (isImage ? "Опиши, что на изображении." : "Прочитай документ и ответь по его содержанию.");

        if (!session.Provider.SupportsImageGeneration && LooksLikeImageRequest(userPrompt))
        {
            await bot.SendMessage(
                chatId: session.ChatId,
                text: "В настоящий момент рисование реализовано только на GigaChat. " +
                      "Нажмите «🚀 Выбрать провайдера» и выберите «🌵 Сбер gigachat».",
                replyMarkup: mainKeyboard,
                cancellationToken: ct);
            return;
        }

        if (isImage && !session.Provider.SelectedModel.SupportsImages)
        {
            await bot.SendMessage(
                chatId: session.ChatId,
                text: "Выбранная модель не принимает изображения. Выберите модель с 📷.",
                replyMarkup: session.Provider.KeyboardModelSelect,
                cancellationToken: ct);
            return;
        }

        if (isPhoto)
        {
            try
            {
                var photoSize = message.Photo![^1];

                if (photoSize.FileSize is > 0 && photoSize.FileSize > maxImageMegabytes * 1024L * 1024L)
                {
                    await bot.SendMessage(
                        chatId: session.ChatId,
                        text: $"Изображение больше {maxImageMegabytes} МБ. Пришлите файл меньшего размера.",
                        cancellationToken: ct);
                    return;
                }

                var fileInfo = await bot.GetFile(photoSize.FileId, cancellationToken: ct);

                if (fileInfo.FilePath != null)
                {
                    Log.Write($"Отправлен файл изображения: {fileInfo.FilePath}");

                    using var ms = new MemoryStream();
                    await bot.DownloadFile(fileInfo.FilePath, ms, cancellationToken: ct);
                    byte[] imageBytes = ms.ToArray();

                    if (imageBytes.Length > maxImageMegabytes * 1024L * 1024L)
                    {
                        await bot.SendMessage(
                            chatId: session.ChatId,
                            text: $"Изображение больше {maxImageMegabytes} МБ. Пришлите файл меньшего размера.",
                            cancellationToken: ct);
                        return;
                    }

                    imageContent = new DataContent(imageBytes, "image/jpeg");
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Ошибка при загрузке фото: {ex.Message}");
                await bot.SendMessage(session.ChatId, "Не удалось загрузить изображение. Попробуйте еще раз.", cancellationToken: ct);
                return;
            }
        }

        if (message.Document != null)
        {
            Telegram.Bot.Types.Document document = message.Document;
            string fileName = string.IsNullOrWhiteSpace(document.FileName) ? "файл" : document.FileName;

            if (document.FileSize is > 0 && document.FileSize > maxDocumentMegabytes * 1024L * 1024L)
            {
                await bot.SendMessage(
                    chatId: session.ChatId,
                    text: $"Файл больше {maxDocumentMegabytes} МБ. Пришлите файл меньшего размера.",
                    cancellationToken: ct);
                return;
            }

            if (DocumentTextExtractor.IsSupported(fileName, document.MimeType))
            {
                try
                {
                    var fileInfo = await bot.GetFile(document.FileId, cancellationToken: ct);

                    if (fileInfo.FilePath != null)
                    {
                        using var ms = new MemoryStream();
                        await bot.DownloadFile(fileInfo.FilePath, ms, cancellationToken: ct);
                        byte[] bytes = ms.ToArray();

                        documentText = DocumentTextExtractor.Extract(
                            fileName, document.MimeType, bytes, maxDocumentChars);

                        if (documentText is null)
                        {
                            await bot.SendMessage(
                                chatId: session.ChatId,
                                text: "Не удалось извлечь текст из файла. Попробуйте другой формат.",
                                cancellationToken: ct);
                            return;
                        }

                        Log.Write($"Извлечён текст из {fileName}: {documentText.Length} символов");
                    }
                }
                catch (Exception ex)
                {
                    Log.Write($"Ошибка при загрузке файла: {ex.Message}");
                    await bot.SendMessage(session.ChatId, "Не удалось загрузить файл. Попробуйте еще раз.", cancellationToken: ct);
                    return;
                }
            }
            else if (DocumentTextExtractor.IsImage(document.MimeType))
            {
                try
                {
                    var fileInfo = await bot.GetFile(document.FileId, cancellationToken: ct);

                    if (fileInfo.FilePath != null)
                    {
                        using var ms = new MemoryStream();
                        await bot.DownloadFile(fileInfo.FilePath, ms, cancellationToken: ct);
                        byte[] bytes = ms.ToArray();

                        if (bytes.Length > maxImageMegabytes * 1024L * 1024L)
                        {
                            await bot.SendMessage(
                                chatId: session.ChatId,
                                text: $"Изображение больше {maxImageMegabytes} МБ. Пришлите файл меньшего размера.",
                                cancellationToken: ct);
                            return;
                        }

                        imageContent = new DataContent(bytes, document.MimeType);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write($"Ошибка при загрузке файла: {ex.Message}");
                    await bot.SendMessage(session.ChatId, "Не удалось загрузить файл. Попробуйте еще раз.", cancellationToken: ct);
                    return;
                }
            }
            else
            {
                await bot.SendMessage(
                    chatId: session.ChatId,
                    text: "Формат файла не поддерживается. Пришлите PDF, DOCX, XLSX, TXT, CSV, JSON или изображение.",
                    cancellationToken: ct);
                return;
            }
        }

        // Ограничиваем историю (например, храним последние maxHistoryLength сообщений), чтобы память не переполнялась
        TrimHistory(session.History, maxTurns);
        int historyBeforeTurn = session.History.Count;

        long aiStarted = Environment.TickCount64;

        try
        {
            // Отправляем статус "ИИ печатает...", чтобы пользователь видел активность
            await bot.SendChatAction(session.ChatId, ChatAction.Typing, cancellationToken: ct);

            // Формируем новое сообщение от пользователя
            var chatMessageContents = new List<AIContent> { new TextContent(userPrompt) };

            // Текст документа передаём модели как обычный текст
            if (documentText != null)
            {
                chatMessageContents.Add(new TextContent(
                    $"Документ «{message.Document?.FileName}»:\n{documentText}"));
            }

            // Если картинка была успешно скачана — прикрепляем её к сообщению
            if (imageContent != null)
            {
                chatMessageContents.Add(imageContent);
            }
            var userChatMessage = new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, chatMessageContents);
            session.History.Add(userChatMessage);
            StripOldAttachments(session.History, keepImageTurns);
            // Запросы к модели идут циклом: она может вызвать несколько инструментов
            ChatOptions options = BuildChatOptions(session.Provider);
            string aiAnswer = string.Empty;
            List<DataContent> generatedImages = new();

            bool answered = false;
            for (int step = 0; step < maxToolSteps; step++)
            {
                ChatResponse? response = await SendWithRetryAsync(session, options, ct);

                if (response == null)
                {
                    answered = true;
                    break;
                }

                List<FunctionCallContent> calls = response.Messages
                    .SelectMany(responseMessage => responseMessage.Contents)
                    .OfType<FunctionCallContent>()
                    .ToList();

                if (calls.Count == 0)
                {
                    ChatMessage? answer = response.Messages.FirstOrDefault();
                    aiAnswer = answer?.Text ?? string.Empty;
                    generatedImages = answer?.Contents.OfType<DataContent>().ToList() ?? new List<DataContent>();
                    answered = true;
                    break;
                }

                Log.Write($"[TOOLS] шаг {step + 1}: " +
                    string.Join(", ", calls.Select(call => call.Name)));

                session.History.Add(new ChatMessage(
                    ChatRole.Assistant, calls.Cast<AIContent>().ToList()));

                foreach (FunctionCallContent call in calls)
                {
                    string result = await InvokeToolAsync(call, ct);

                    session.History.Add(new ChatMessage(
                        ChatRole.Tool, [new FunctionResultContent(call.CallId, result)]));
                }
            }
            if (!answered)
            {
                Log.Write("[TOOLS] лимит шагов исчерпан, финальный запрос без инструментов");

                ChatResponse? finalResponse = await SendWithRetryAsync(session, new ChatOptions(), ct);
                ChatMessage? finalAnswer = finalResponse?.Messages.FirstOrDefault();
                aiAnswer = finalAnswer?.Text ?? string.Empty;
                generatedImages = finalAnswer?.Contents.OfType<DataContent>().ToList() ?? new List<DataContent>();
            }

            // Добавляем ответ ИИ в историю (только текст, картинку дублировать не нужно)
            if (aiAnswer.Length > 0)
            {
                if (aiAnswer.Length <= limitPerMessage)
                {
                    await bot.SendMessage(session.ChatId, aiAnswer, cancellationToken: ct);
                }
                else if (aiAnswer.Length <= limitPerMessage * maxPartsMessage)
                {
                    var parts = SplitForTelegram(aiAnswer, limitPerMessage).ToList();
                    for (int p = 0; p < parts.Count; p++)
                    {
                        await bot.SendMessage(session.ChatId, parts[p], cancellationToken: ct);
                        if (p < parts.Count - 1) await Task.Delay(400, ct);
                    }
                }
                else
                {
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(aiAnswer));
                    await bot.SendDocument(
                        session.ChatId,
                        InputFile.FromStream(stream, "answer.md"),
                        cancellationToken: ct);
                }
                session.History.Add(new Microsoft.Extensions.AI.ChatMessage(
                    Microsoft.Extensions.AI.ChatRole.Assistant, aiAnswer));
            }
            else if (generatedImages.Count == 0)
            {
                Log.Write("Ответ не получен");

                await bot.SendMessage(
                    chatId: session.ChatId,
                    text: "Модель не дала ответ.",
                    cancellationToken: ct
                );
            }

            // GigaChat вернул сгенерированные изображения
            foreach (DataContent generated in generatedImages)
            {
                using var imageStream = new MemoryStream(generated.Data.ToArray());

                await bot.SendPhoto(
                    chatId: session.ChatId,
                    photo: InputFile.FromStream(imageStream, "image.jpg"),
                    cancellationToken: ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Остановка бота: токен уже отменён, писать пользователю бессмысленно
            RollbackTurn(session.History, historyBeforeTurn);
            Log.Write($"[CANCEL] запрос прерван через " +
                $"{(Environment.TickCount64 - aiStarted) / 1000.0:0.0} с");
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            RollbackTurn(session.History, historyBeforeTurn);
            Log.Write($"[TIMEOUT] " +
                $"{(Environment.TickCount64 - aiStarted) / 1000.0:0.0} с, {ex.Message}");

            await bot.SendMessage(
                chatId: session.ChatId,
                text: "Модель не ответила за отведённое время. Попробуйте ещё раз.",
                cancellationToken: ct);
        }
        catch (AIException ex)
        {
            RollbackTurn(session.History, historyBeforeTurn);
            Log.Write(ex.Message);
            await bot.SendMessage(
                chatId: session.ChatId,
                text: ex.Message,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            RollbackTurn(session.History, historyBeforeTurn);
            Log.Write($"Ошибка при обработке ({ex.GetType().Name}): {ex.Message}");
            await bot.SendMessage(
                chatId: session.ChatId,
                text: "Произошла ошибка при обращении к ИИ.",
                cancellationToken: ct);
        }
    }
    else if (update.CallbackQuery is { } callbackQuery)
    {
        string command = callbackQuery.Data!; // Получаем тот самый "clear_memory" или "help_info"
        Log.Write($"Получена команда: {command}");

        try
        {
            // Обязательно уведомляем Telegram, что мы приняли нажатие (иначе кнопка будет "виснуть")
            await bot.AnswerCallbackQuery(callbackQuery.Id, cancellationToken: ct);

            if (command == buttonClearCode)
            {
                await ClearChatHistoryAsync(bot, session, ct);
            }
            else if (command == buttonInfoCode)
            {
                await HelpInfoAsync(bot, session, ct);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Ошибка при обработке: {ex.Message}");
            await bot.SendMessage(
                chatId: session.ChatId,
                text: "Произошла ошибка при обращении к ИИ.",
                cancellationToken: ct);
        }
    }
}


// Функция обработки ошибок самого Telegram-бота (например, пропал интернет)
Task HandleErrorAsync(ITelegramBotClient bot, Exception exception, CancellationToken ct)
{
    Log.Write($"Ошибка Telegram API: {exception.Message}");
    return Task.CompletedTask;
}

async Task ClearChatHistoryAsync(
    ITelegramBotClient bot, 
    ChatSession session, 
    CancellationToken ct)
{
    if (session.History.Count > 1)
        session.History.RemoveRange(1, session.History.Count - 1);

    Log.Write("История чата сброшена.");
    await bot.SendMessage(session.ChatId, "🧹 Ваша история чата сброшена.", cancellationToken: ct);
    return;
}

async Task HelpInfoAsync(ITelegramBotClient bot, ChatSession session, CancellationToken ct)
{
    await bot.SendMessage(session.ChatId, 
        $"ℹ️ Я — чат-бот на C# (.NET 9), работающий на базе модели {session.Provider.SelectedModel.Description} через {session.Provider.Description}!", 
        cancellationToken: ct);

    return;
}

bool TryResolveChat(Update update, out long chatId, out Telegram.Bot.Types.Message? message)
{
    message = null;
    chatId = 0;

    if (update.Message is { } mess &&
        (mess.Text != null || mess.Photo != null || mess.Document != null))
    {
        message = mess;
        chatId = mess.Chat.Id;
        return true;
    }

    if (update.CallbackQuery is { } cb && cb.Message is { } cbMessage)
    {
        chatId = cbMessage.Chat.Id;
        return true;
    }

    return false;
}

AIServiceProvider CloneProvider(AIServiceProvider src) => src switch
{
    AIOllamaProvider => new AIOllamaProvider
    {
        Name = src.Name,
        Description = src.Description,
        Endpoint = src.Endpoint,
        APIKey = src.APIKey,
        DefaultModel = src.DefaultModel,
        ClassName = src.ClassName,
        Models = src.Models.ToList(),
        KeyboardModelSelect = src.KeyboardModelSelect
    },
    AIGigaChatProvider gigaChat => new AIGigaChatProvider
    {
        Name = gigaChat.Name,
        Description = gigaChat.Description,
        Endpoint = gigaChat.Endpoint,
        APIKey = gigaChat.APIKey,
        DefaultModel = gigaChat.DefaultModel,
        ClassName = gigaChat.ClassName,
        Scope = gigaChat.Scope,
        Models = gigaChat.Models.ToList(),
        KeyboardModelSelect = gigaChat.KeyboardModelSelect
    },
    _ => new AIOpenAIProvider
    {
        Name = src.Name,
        Description = src.Description,
        Endpoint = src.Endpoint,
        APIKey = src.APIKey,
        DefaultModel = src.DefaultModel,
        ClassName = src.ClassName,
        Models = src.Models.ToList(),
        KeyboardModelSelect = src.KeyboardModelSelect
    }
};

// Похоже ли сообщение на просьбу нарисовать картинку
static bool LooksLikeImageRequest(string text)
{
    string value = text.ToLowerInvariant();

    string[] markers =
    {
        "нарисуй", "нарисуйте", "нарисуешь", "нарисовать", "перерисуй", "перерисуйте",
        "сгенерируй картинку", "сгенерируй изображение", "сгенерируй рисунок",
        "сделай картинку", "сделай изображение", "сделай рисунок",
        "изобрази ",
        "draw ", "generate an image", "generate image", "create an image", "create image", "paint "
    };

    return markers.Any(marker => value.Contains(marker));
}

// Инструмент поиска передаём только тем провайдерам, которые принимают формат OpenAI
ChatOptions BuildChatOptions(AIServiceProvider provider) => new()
{
    Tools = provider.SupportsTools ? tools : null
};

// Одна повторная попытка, если провайдер вернул пустой ответ
async Task<ChatResponse?> SendWithRetryAsync(
    ChatSession session, ChatOptions options, CancellationToken ct)
{
    ChatResponse? response = await session.Provider.ChatClient
        .SendMessageAsync(session.History, options, ct);

    if (response != null) return response;

    await Task.Delay(TimeSpan.FromSeconds(2), ct);

    return await session.Provider.ChatClient
        .SendMessageAsync(session.History, options, ct);
}

// Вызывает инструмент по имени из ответа модели
async Task<string> InvokeToolAsync(FunctionCallContent call, CancellationToken ct)
{
    if (!functionsByName.TryGetValue(call.Name, out AIFunction? function))
        return $"Инструмент {call.Name} недоступен.";

    try
    {
        var arguments = new AIFunctionArguments(
            call.Arguments ?? new Dictionary<string, object?>());

        object? result = await function.InvokeAsync(arguments, ct);
        return result?.ToString() ?? string.Empty;
    }
    catch (Exception ex)
    {
        Log.Write($"[TOOL ERROR] {call.Name}: {ex.Message}");
        return $"Инструмент {call.Name} вернул ошибку: {ex.Message}";
    }
}

// Оставляет системный промпт и последние maxTurns оборотов.
// Оборот начинается с сообщения User.
static void TrimHistory(List<ChatMessage> history, int maxTurns)
{
    if (maxTurns <= 0 || history.Count <= 1) return;

    // Индексы начал оборотов
    var turnStarts = new List<int>();
    for (int i = 1; i < history.Count; i++)
    {
        if (history[i].Role == ChatRole.User)
            turnStarts.Add(i);
    }

    if (turnStarts.Count <= maxTurns) return;

    // Граница нового начала: первый оборот, который остаётся
    int cut = turnStarts[turnStarts.Count - maxTurns];

    history.RemoveRange(1, cut - 1);
}

// Удаляет сообщения оборота, начиная с индекса count, после ошибки запроса.
static void RollbackTurn(List<ChatMessage> history, int count)
{
    if (history.Count > count)
        history.RemoveRange(count, history.Count - count);
}

//Очищает вложения в истории чата, оставляя только последние keepLastTurns оборотов.
static void StripOldAttachments(List<ChatMessage> history, int keepLastTurns = 1)
{
    var turnStarts = new List<int>();
    for (int i = 1; i < history.Count; i++)
        if (history[i].Role == ChatRole.User) turnStarts.Add(i);

    if (turnStarts.Count <= keepLastTurns) return;

    int cut = turnStarts[^keepLastTurns]; // с этого индекса вложения сохраняем

    for (int i = 1; i < cut; i++)
    {
        var message = history[i];
        if (!message.Contents.Any(c => c is DataContent)) continue;

        var contents = message.Contents
            .Select(c => c is DataContent
                ? (AIContent)new TextContent("[вложение удалено из контекста]")
                : c)
            .ToList();

        history[i] = new ChatMessage(message.Role, contents);
    }
}

static IEnumerable<string> SplitForTelegram(string text, int limit)
{
    int start = 0;

    while (start < text.Length)
    {
        int end = Math.Min(start + limit, text.Length);

        if (end < text.Length)
        {
            // Не разрывать суррогатную пару: эмодзи станет «квадратиком»
            if (char.IsLowSurrogate(text[end]))
                end--;

            end = FindBreak(text, start, end);
        }

        yield return text[start..end].TrimEnd();
        start = end;

        while (start < text.Length && char.IsWhiteSpace(text[start]))
            start++;
    }
}

static int FindBreak(string text, int start, int end)
{
    int floor = Math.Max(start, end - 1000);

    foreach (string separator in new[] { "\n\n", "\n", ". ", "! ", "? ", " " })
    {
        int index = text.LastIndexOf(separator, end - 1, end - floor, StringComparison.Ordinal);
        if (index > start)
            return Math.Min(end, index + separator.Length);
    }

    return end;
}
