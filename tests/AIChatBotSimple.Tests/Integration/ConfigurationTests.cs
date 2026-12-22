using AIChatBotSimple;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AIChatBotSimple.Tests.Integration;

/// <summary>
/// Проверяет, что шаблон конфигурации читается кодом без ошибок.
/// </summary>
[Trait("Category", "Integration")]
public class ConfigurationTests
{
    private static readonly List<AIServiceProvider> Providers = LoadProviders();

    [Fact]
    public void ExampleConfig_HasProviders()
    {
        Assert.Equal(
            new[] { "deepseek", "openrouter", "gigachat" },
            Providers.Select(provider => provider.Name));
    }

    [Fact]
    public void ExampleConfig_ProvidersHaveModels()
    {
        Assert.All(Providers, provider => Assert.NotEmpty(provider.Models));
    }

    [Fact]
    public void ExampleConfig_DefaultModelExists()
    {
        Assert.All(Providers, provider =>
            Assert.Contains(provider.Models,
                model => model.ModelID == provider.DefaultModel));
    }

    [Fact]
    public void ExampleConfig_DefaultProviderExists()
    {
        string? defaultProvider = LoadConfiguration()["AIProviders:DefaultProvider"];

        Assert.Contains(Providers, provider => provider.Name == defaultProvider);
    }

    [Fact]
    public void ExampleConfig_ModelDescriptionsAreFilled()
    {
        Assert.All(Providers, provider =>
            Assert.All(provider.Models, model =>
            {
                Assert.False(string.IsNullOrWhiteSpace(model.ModelID));
                Assert.False(string.IsNullOrWhiteSpace(model.Description));
            }));
    }

    [Fact]
    public void ExampleConfig_GigaChatHasScopeAndImageModels()
    {
        var gigaChat = Assert.IsType<AIGigaChatProvider>(
            Providers.Single(provider => provider.Name == "gigachat"));

        Assert.False(string.IsNullOrWhiteSpace(gigaChat.Scope));
        Assert.True(gigaChat.SupportsImageGeneration);
        Assert.Contains(gigaChat.Models, model => model.SupportsImages);
    }

    [Fact]
    public void ExampleConfig_DeepSeekSupportsImages()
    {
        AIOpenAIProvider deepSeek = Assert.IsType<AIOpenAIProvider>(
            Providers.Single(provider => provider.Name == "deepseek"));

        Assert.Contains(deepSeek.Models, model => model.SupportsImages);
    }

    private static IConfigurationRoot LoadConfiguration() =>
        new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.example.json")
            .Build();

    private static List<AIServiceProvider> LoadProviders()
    {
        IConfigurationRoot configuration = LoadConfiguration();
        var providers = new List<AIServiceProvider>();

        foreach (IConfigurationSection section in
                 configuration.GetSection("AIProviders:AIServiceProviders").GetChildren())
        {
            AIServiceProvider? provider = section["ClassName"] switch
            {
                "OllamaApiClient" => section.Get<AIOllamaProvider>(),
                "GigaChatClient" => section.Get<AIGigaChatProvider>(),
                _ => section.Get<AIOpenAIProvider>()
            };

            if (provider is not null)
                providers.Add(provider);
        }

        return providers;
    }
}
