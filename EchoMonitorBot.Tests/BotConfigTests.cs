using System.Text.RegularExpressions;
using EchoMonitorBot;
using Xunit;

namespace EchoMonitorBot.Tests;

/// <summary>
/// Issue #44, M9: the README's sample config used camelCase keys and an array, which the loader does not read, so the
/// bot exited at startup saying the token was missing. These tests feed the documented files to the real loader.
/// </summary>
public sealed class BotConfigTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "echomonitor-bot-test-" + Guid.NewGuid().ToString("N"));
    private static readonly Func<string, string?> NoEnv = _ => null;

    public BotConfigTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private string Dir(string name)
    {
        string dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void TheReadmeSample_LoadsThroughTheRealLoader()
    {
        string readme = File.ReadAllText(Fixture("README.md"));
        var match = Regex.Match(readme, @"### 4\. Create `echomonitor_bot\.json`.*?```json\s*(\{.*?\})\s*```", RegexOptions.Singleline);
        Assert.True(match.Success, "README section 4 has no JSON sample");
        string dir = Dir("plugin");
        File.WriteAllText(Path.Combine(dir, "echomonitor_bot.json"), match.Groups[1].Value);

        var config = BotConfig.LoadFrom(new[] { dir }, NoEnv);

        Assert.Equal("YOUR_DISCORD_BOT_TOKEN", config.DiscordBotToken);
        Assert.Equal("123456789012345678", config.DiscordChannelId);
        Assert.True(config.IsAllowed("987654321098765432"));
        Assert.Equal("http://127.0.0.1:8778", config.EchoMonitorUrl);
    }

    [Theory]
    [InlineData("echomonitor_bot.example.json")]
    [InlineData("echomonitor_bot.linux.example.json")]
    public void TheCheckedInExamples_LoadOnceFilledIn(string example)
    {
        string text = File.ReadAllText(Fixture(example))
            .Replace("\"DISCORD_BOT_TOKEN\": \"\"", "\"DISCORD_BOT_TOKEN\": \"tok\"")
            .Replace("\"DISCORD_CHANNEL_ID\": \"\"", "\"DISCORD_CHANNEL_ID\": \"1\"")
            .Replace("\"DISCORD_ALLOWED_USER_IDS\": \"\"", "\"DISCORD_ALLOWED_USER_IDS\": \"2, 3\"");
        string dir = Dir("example");
        File.WriteAllText(Path.Combine(dir, "echomonitor_bot.json"), text);

        var config = BotConfig.LoadFrom(new[] { dir }, NoEnv);

        Assert.Equal("tok", config.DiscordBotToken);
        Assert.True(config.IsAllowed("2"));
        Assert.True(config.IsAllowed("3"));
    }

    [Fact]
    public void TheUnfilledExample_ExplainsWhatIsMissing()
    {
        string dir = Dir("empty");
        File.Copy(Fixture("echomonitor_bot.example.json"), Path.Combine(dir, "echomonitor_bot.json"));
        var ex = Assert.Throws<InvalidOperationException>(() => BotConfig.LoadFrom(new[] { dir }, NoEnv));
        Assert.Contains("DISCORD_BOT_TOKEN", ex.Message);
    }

    [Fact]
    public void XdgFolder_IsReadFirst_AndLaterFoldersAndTheEnvironmentOverride()
    {
        string xdgRoot = Dir("xdg");
        string xdg = BotConfig.XdgConfigDirectory(k => k == "XDG_CONFIG_HOME" ? xdgRoot : null)!;
        Assert.Equal(Path.Combine(xdgRoot, "echomonitor-bot"), xdg);
        Directory.CreateDirectory(xdg);
        File.WriteAllText(Path.Combine(xdg, "echomonitor_bot.json"),
            "{\"DISCORD_BOT_TOKEN\":\"from-xdg\",\"DISCORD_CHANNEL_ID\":\"10\",\"ECHOMONITOR_URL\":\"http://xdg:1\"}");
        string exe = Dir("exe");
        File.WriteAllText(Path.Combine(exe, ".env"), "ECHOMONITOR_URL=http://exe:2\n");

        var dirs = BotConfig.ConfigDirectories(exe, exe, xdg);
        Assert.Equal(new[] { xdg, exe }, dirs);

        var config = BotConfig.LoadFrom(dirs, k => k == "DISCORD_CHANNEL_ID" ? "20" : null);
        Assert.Equal("from-xdg", config.DiscordBotToken);
        Assert.Equal("http://exe:2", config.EchoMonitorUrl);
        Assert.Equal("20", config.DiscordChannelId);
    }

    [Fact]
    public void XdgFolder_FallsBackToHomeConfig()
    {
        Assert.Equal(Path.Combine("/home/someone", ".config", "echomonitor-bot"),
            BotConfig.XdgConfigDirectory(k => k == "HOME" ? "/home/someone" : null));
        Assert.Null(BotConfig.XdgConfigDirectory(_ => null));
    }
}
