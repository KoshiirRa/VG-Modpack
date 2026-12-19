using System;
using System.IO;
using Xunit;

namespace MainMenuMods.Tests
{
    public sealed class StartupReportTests
    {
        private const string Source = "Main Menu Mods";
        private const string Marker = "Main Menu Mods launch test-marker";
        private const string Missing = "Could not load [Missing 1.0] because it has missing dependencies: other.plugin";
        private const string Broken = "Error loading [Broken [Dev] 2.0] : Could not load file or assembly";

        [Fact]
        public void RegistryEntriesAndVerifiedSkipsRemainVisibleWithIncompleteLogs()
        {
            var disabled = new LoadedMod("echo.disabled", "EchoMonitor", new Version(1, 0));
            var thirdParty = new LoadedMod("other.mod", "Another Mod", new Version(2, 0));
            var report = new StartupReport(new[] { disabled, thirdParty },
                new[]
                {
                    Missing,
                    "Skipping [Dependent 1.0] because it has a dependency that was not loaded.",
                    "Plugin [EchoMonitor 1.0] targets a wrong version of BepInEx (5.4.23) and might not work until you update"
                }, new[] { StartupReport.ParseFailure(Broken), StartupReport.ParseFailure(Missing) }, false);

            Assert.Equal(new[] { thirdParty, disabled }, report.Loaded);
            Assert.False(report.Complete);
            Assert.Collection(report.Failures,
                failed =>
                {
                    Assert.Equal(FailureKind.Failed, failed.Kind);
                    Assert.Equal("Broken [Dev] 2.0", failed.Plugin);
                    Assert.Equal("Could not load file or assembly", failed.Reason);
                },
                skipped => Assert.Equal("Dependent 1.0", skipped.Plugin),
                skipped =>
                {
                    Assert.Equal(FailureKind.Skipped, skipped.Kind);
                    Assert.Equal("Missing 1.0", skipped.Plugin);
                });
        }

        [Fact]
        public void AppendedLogUsesOnlyTheMarkedChainloaderRun()
        {
            var result = Read(
                Log("Message", StartupReport.StartMessage),
                Log("Error", "Error loading [Prior 1.0] : Old error"),
                Log("Message", StartupReport.EndMessage),
                Log("Message", StartupReport.StartMessage),
                Log("Error", Broken),
                Log("Message", Marker, Source),
                Log("Error", Missing),
                Log("Error", "Error loading [Unrelated 1.0] : Other source", "Third Party"),
                Log("Warning", "Skipping [Duplicate 1.0] because a newer version exists (Duplicate 2.0)"),
                Log("Message", StartupReport.EndMessage),
                Log("Error", "Error loading [Later 1.0] : Outside startup"),
                Log("Message", StartupReport.StartMessage),
                Log("Error", "Error loading [OtherRun 1.0] : Other launch"));

            Assert.True(result.Complete);
            Assert.Collection(result.Failures,
                failed => Assert.Equal("Broken [Dev] 2.0", failed.Plugin),
                skipped => Assert.Equal("Missing 1.0", skipped.Plugin),
                skipped => Assert.Equal("Duplicate 1.0", skipped.Plugin));
        }

        [Fact]
        public void APreviousRunWithoutAnEndMarkerIsStillExcluded()
        {
            var result = Read(
                Log("Message", StartupReport.StartMessage),
                Log("Error", "Error loading [Prior 1.0] : Old error"),
                Log("Message", StartupReport.StartMessage),
                Log("Error", Broken),
                Log("Message", Marker, Source));

            Assert.False(result.Complete);
            Assert.Equal("Broken [Dev] 2.0", Assert.Single(result.Failures).Plugin);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void ALogNeedsAStartAndAMarkerInsideStartup(bool includeStart, bool includeMarker)
        {
            var result = Read(
                includeStart ? Log("Message", StartupReport.StartMessage) : "",
                Log("Error", Broken),
                includeMarker ? Log("Message", Marker, Source) : "",
                Log("Message", StartupReport.EndMessage),
                Log("Message", Marker, Source));

            Assert.False(result.Complete);
            Assert.Empty(result.Failures);
        }

        [Fact]
        public void AbortedChainloaderRetainsErrorsWithIncompleteCoverage()
        {
            var result = Read(
                Log("Message", StartupReport.StartMessage),
                Log("Message", Marker, Source),
                Log("Error", Broken),
                Log("Fatal", "Error occurred starting the game"),
                Log("Message", StartupReport.EndMessage));

            Assert.False(result.Complete);
            Assert.Single(result.Failures);
        }

        private static (StartupFailure[] Failures, bool Complete) Read(params string[] lines) =>
            StartupReport.ReadLaunch(new StringReader(string.Join("\r\n", lines)), Marker, Source);

        private static string Log(string level, string message, string source = "BepInEx") =>
            $"[{level,-7}:{source,10}] {message}";
    }

    public sealed class PanelLayoutTests
    {
        [Theory]
        [InlineData(1280, 450, 450, (int)PanelSide.Compact)]
        [InlineData(1359, 450, 450, (int)PanelSide.Compact)]
        [InlineData(1360, 0, 293, (int)PanelSide.Right)]
        [InlineData(1422, 293, 292, (int)PanelSide.Left)]
        [InlineData(1422, 292, 292, (int)PanelSide.Compact)]
        [InlineData(1422, 500, 500, (int)PanelSide.Right)]
        public void ChoosesASideOnlyWhenThereIsSpace(float width, float left, float right, int expected) =>
            Assert.Equal((PanelSide)expected, PanelLayout.Choose(width, left, right));
    }
}
