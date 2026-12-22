using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>Issue #44, M11: status responses name settings files without the absolute path (and account name).</summary>
public sealed class RedactTests
{
    [Theory]
    [InlineData(@"C:\Users\someone\AppData\LocalLow\Game\BepInEx\config\autosell_rules.json", "autosell_rules.json")]
    [InlineData("/home/someone/.config/game/global_depots.json", "global_depots.json")]
    [InlineData("rules.json", "rules.json")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void FileName_DropsTheDirectory(string path, string expected)
        => Assert.Equal(expected, Redact.FileName(path));
}
