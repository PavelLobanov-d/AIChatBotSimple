using AIChatBotSimple;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Models;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Telegram.Bot.Types.ReplyMarkups;

namespace AIChatBotSimple;

public class ModelItem
{
    public string ModelID { get; }
    public string Description { get; }
    public bool SupportsImages { get; }
    public ModelItem(string modelID, string description, bool supportsImages = false)
    {
        ModelID = modelID;
        Description = description;
        SupportsImages = supportsImages;
    }
}


[JsonPolymorphic(TypeDiscriminatorPropertyName = "$providerType")]
[JsonDerivedType(typeof(AIOpenAIProvider), typeDiscriminator: "OpenAIClient")]
[JsonDerivedType(typeof(AIOllamaProvider), typeDiscriminator: "OllamaApiClient")]
public class AIServiceProvider
{
    protected UniversalAiService? _chatClient = null;
    protected ModelItem? _selectedModel = null;
    protected ReplyKeyboardMarkup? _keyboardModelSelect = null;
    public string Name { get; init; }
    public string Description { get; init; }
    public string Endpoint { get; init; }
    protected List<ModelItem> _models;
    public List<ModelItem> Models
    {
        get { return _models; }
        init { _models = value; }
    }
    public string APIKey { get; init; }
    public string DefaultModel { get; init; }
    public string ClassName { get; init; }

    public AIServiceProvider()
    {
        _models = new List<ModelItem>(); // Инициализируем список, чтобы не было NullReferenceException
    }
    public AIServiceProvider(AIServiceProvider serviceProvider)
    {
        Name = serviceProvider.Name;
        Description = serviceProvider.Description;
        Endpoint = serviceProvider.Endpoint;
        APIKey = serviceProvider.APIKey;
        DefaultModel = serviceProvider.DefaultModel;
        ClassName = serviceProvider.ClassName;
        _models = new List<ModelItem>(serviceProvider.Models);
        _keyboardModelSelect = serviceProvider.KeyboardModelSelect != null ? new ReplyKeyboardMarkup(serviceProvider.KeyboardModelSelect.Keyboard) : null;
    }

    public UniversalAiService ChatClient
    {
        get
        {
            if (_chatClient == null)
            {
                _chatClient = createChatClient(SelectedModel);
                createKeyboardModelSelect();
            }
            return _chatClient;
        }
    }

    public ModelItem SelectedModel
    {
        get
        {
            _selectedModel ??= Models.FirstOrDefault(m => m.ModelID == DefaultModel) ?? Models.First();
            return _selectedModel;
        }
        set
        {
            if (Models.Any(m => m.ModelID == value.ModelID))
            {
                if (_selectedModel != null && _selectedModel.ModelID == value.ModelID)
                {
                    // Если модель уже выбрана, не делаем ничего
                    return;
                }
                _selectedModel = value;
                _chatClient = createChatClient(_selectedModel);
            }
            else
            {
                throw new ArgumentException($"Модель {value.ModelID} не найдена в списке доступных моделей.");
            }
        }
    }
    public ReplyKeyboardMarkup? KeyboardModelSelect
    {
        get
        {
            if (_keyboardModelSelect == null)
            {
                createKeyboardModelSelect();
            }
            return _keyboardModelSelect;
        }
        set
        {
            _keyboardModelSelect = value != null ? new ReplyKeyboardMarkup(value.Keyboard) : null;
        }
    }
    protected virtual UniversalAiService createChatClient(ModelItem? selectedModel)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(Endpoint)
        };
        var openAiChatClient = new ChatClient(
            model: selectedModel?.ModelID,
            credential: new ApiKeyCredential(APIKey),
            options: options);
        return new UniversalAiService(openAiChatClient);
    }
    protected virtual void createKeyboardModelSelect()
    {
        if (_keyboardModelSelect == null)
        {
            //var rows = Models.Select(model => new KeyboardButton(model.Description)).ToList();
            List<List<KeyboardButton>> rows = new List<List<KeyboardButton>>();
            int i = 0;
            List<KeyboardButton> row = new List<KeyboardButton>();
            foreach (var model in Models)
            {
                row.Add(new KeyboardButton(model.Description));
                if (++i % 2 == 0)
                {
                    rows.Add(row);
                    row = new List<KeyboardButton>();
                }                
            }
            if(row.Count > 0)
                rows.Add(row);

            //var rows = Models.Select(model => new KeyboardButton(model.Description)).Select(btn => new[] { btn }).ToList();

            _keyboardModelSelect = new ReplyKeyboardMarkup(rows)
            {
                // Важные настройки для удобства пользователя:
                ResizeKeyboard = true,       // Кнопки станут маленькими и аккуратными, а не на пол-экрана
                InputFieldPlaceholder = "Спросите меня о чем-нибудь...", // Подсказка в поле ввода
                OneTimeKeyboard = false // Клавиатура будет оставаться на экране, пока пользователь не закроет её вручную
            };
        }
    }

    public virtual void OnSelect()
    { }
}

public class AIOpenAIProvider : AIServiceProvider
{
    private static readonly HttpClient sharedHttpClient = new() { Timeout = TimeSpan.FromMinutes(5) };

    public AIOpenAIProvider() : base()
    {
    }

    protected override UniversalAiService createChatClient(ModelItem? selectedModel)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(Endpoint),
            Transport = new HttpClientPipelineTransport(sharedHttpClient)
        };
        var openAiChatClient = new ChatClient(
            model: selectedModel?.ModelID,
            credential: new ApiKeyCredential(APIKey),
            options: options);
        return new UniversalAiService(openAiChatClient);
    }
}

public class AIOllamaProvider : AIServiceProvider
{
    private bool _keyboardModelSelectCreated = false;
    private static readonly ConcurrentDictionary<string, HttpClient> httpClients = new();

    private static HttpClient GetHttpClient(string endpoint) =>
        httpClients.GetOrAdd(endpoint, static e => new HttpClient(
            new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(10)
            })
        {
            BaseAddress = new Uri(e),
            Timeout = TimeSpan.FromMinutes(5)
        });

    public AIOllamaProvider() : base()
    {
    }

    protected override void createKeyboardModelSelect()
    {
        List<KeyboardButton>? rowBack = [];
        if (!_keyboardModelSelectCreated && _chatClient != null)
        {
            OllamaApiClient ollamaApiClient = (OllamaApiClient)_chatClient.GetIChatClient();

            var modelsInstalled = ollamaApiClient.ListLocalModelsAsync().Result;
            //общие модели в конфиге и установленные в ollama
            var listModels = Models.Where<ModelItem>(m1 => modelsInstalled.Any<Model>(m2 => m2.ModelName == m1.ModelID)).ToList();
            //модели, которых нет в конфиге
            List<Model> newModels = modelsInstalled.Where(m1 => !Models.Any<ModelItem>(m2 => m1.ModelName == m2.ModelID)).ToList();
            //добавляем отсутствующие в список
            listModels.AddRange(newModels.Select(m => new ModelItem(m.ModelName, $"🦈 {m.ModelName}")));
            _models = listModels;
            _keyboardModelSelectCreated = true;
            rowBack = _keyboardModelSelect?.Keyboard.LastOrDefault()?.ToList();
            _keyboardModelSelect = null;
        }

        base.createKeyboardModelSelect();
        if (rowBack?.Count > 0)
        {
            KeyboardButton? buttons = rowBack.FirstOrDefault();
            if(buttons != null)
                _keyboardModelSelect?.AddNewRow(buttons);
        }
    }
    protected override UniversalAiService createChatClient(ModelItem? selectedModel)
    {
        OllamaApiClient ollamaApiClient = new OllamaApiClient(GetHttpClient(Endpoint), selectedModel?.ModelID ?? "");
        createKeyboardModelSelect();

        return new UniversalAiService(ollamaApiClient);
    }
    public override void OnSelect()
    {
        if (ChatClient != null)
            createKeyboardModelSelect();
    }
}

public class AIGigaChatProvider : AIServiceProvider
{
    public AIGigaChatProvider() : base()
    {
    }
    protected override UniversalAiService createChatClient(ModelItem? selectedModel)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(Endpoint)
        };
        var gigaChatClient = new ChatClient(
            model: selectedModel?.ModelID,
            credential: new ApiKeyCredential(APIKey),
            options: options);
        return new UniversalAiService(gigaChatClient);
    }
}
