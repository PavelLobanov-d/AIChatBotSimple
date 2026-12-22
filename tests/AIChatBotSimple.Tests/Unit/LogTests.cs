using AIChatBotSimple;
using Xunit;

namespace AIChatBotSimple.Tests.Unit;

[Trait("Category", "Unit")]
public class LogTests
{
    [Fact]
    public void Write_StartsWithMoscowTimestamp()
    {
        string output = Capture(() => Log.Write("проверка"));

        Assert.Matches(@"^\[\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\] проверка", output);
    }

    [Fact]
    public void BeginChat_AddsChatId()
    {
        string output = Capture(() =>
        {
            using (Log.BeginChat(123456))
                Log.Write("сообщение");
        });

        Assert.Contains("[123456] сообщение", output);
    }

    [Fact]
    public void BeginChat_NestedScopesRestorePreviousChat()
    {
        string output = Capture(() =>
        {
            using (Log.BeginChat(1))
            {
                using (Log.BeginChat(2))
                    Log.Write("внутри");

                Log.Write("снаружи");
            }

            Log.Write("без чата");
        });

        Assert.Contains("[2] внутри", output);
        Assert.Contains("[1] снаружи", output);
        Assert.Matches(@"\] без чата", output);
        Assert.DoesNotContain("[1] без чата", output);
    }

    private static string Capture(Action action)
    {
        TextWriter original = Console.Out;
        using var writer = new StringWriter();

        try
        {
            Console.SetOut(writer);
            action();
            return writer.ToString().TrimEnd('\r', '\n');
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
