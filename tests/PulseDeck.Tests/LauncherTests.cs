using System;
using System.IO;
using PulseDeck.Actions;
using PulseDeck.Core;
using Xunit;

namespace PulseDeck.Tests
{
    public class LauncherTests
    {
        [Theory]
        [InlineData("steam://rungameid/252950")]
        [InlineData("com.epicgames.launcher://apps/Fortnite?action=launch")]
        [InlineData("https://example.org")]
        [InlineData("ms-settings:sound")]
        public void AllowedAddresses(string target) => Assert.Equal(target, Launchers.ValidateTarget(target));

        [Theory]
        [InlineData("file:///C:/Windows/System32/cmd.exe")]
        [InlineData("javascript:alert(1)")]
        [InlineData("search-ms:query=x")]
        [InlineData("vbscript:foo")]
        [InlineData(@"\\serveur\partage\app.exe")]
        [InlineData("app.exe")]
        [InlineData("")]
        public void RejectedTargets(string target) => Assert.Throws<ArgumentException>(() => Launchers.ValidateTarget(target));

        [Theory]
        [InlineData(".bat")]
        [InlineData(".cmd")]
        [InlineData(".ps1")]
        [InlineData(".vbs")]
        [InlineData(".js")]
        public void ScriptsAreRejected(string ext)
        {
            string f = Path.Combine(Path.GetTempPath(), "pulsedeck-test" + Guid.NewGuid().ToString("N") + ext);
            File.WriteAllText(f, "echo test");
            try { Assert.Throws<ArgumentException>(() => Launchers.ValidateTarget(f)); }
            finally { File.Delete(f); }
        }

        [Fact]
        public void ExistingExeAndFolderAreAccepted()
        {
            string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
            Assert.Equal(notepad, Launchers.ValidateTarget("\"" + notepad + "\""), ignoreCase: true);
            Assert.NotNull(Launchers.ValidateTarget(Path.GetTempPath()));
        }

        [Fact]
        public void ButtonOnlyCarriesAnId()
        {
            ActionRunner.Validate(new JObj { ["kind"] = "app.launch", ["launcher"] = "spotify" });
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(new JObj { ["kind"] = "app.launch", ["launcher"] = @"C:\Windows\System32\cmd.exe" }));
            Assert.Throws<ArgumentException>(() => ActionRunner.Validate(new JObj { ["kind"] = "app.launch" }));
        }
    }
}
