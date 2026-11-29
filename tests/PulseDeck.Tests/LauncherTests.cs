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
        [InlineData(@"http:C:\Windows\System32\cmd.exe")]          // audit : fausse adresse web
        [InlineData("//?/C:/Windows/System32/notepad.exe")]         // audit : chemin de périphérique
        [InlineData("//./C:/Windows/System32/notepad.exe")]
        [InlineData("//serveur/partage/app.exe")]                   // audit : partage réseau en barres obliques
        [InlineData(@"C:\Windows\System32\cmd.exe")]               // audit : interpréteurs refusés
        [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")]
        [InlineData(@"C:\Windows\System32\mshta.exe")]
        [InlineData(@"C:\Windows\notepad.exe:flux")]               // audit : flux NTFS → refus propre
        [InlineData("C:\\x.exe\n")]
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

        private static string Temp(string ext, string content)
        {
            string f = Path.Combine(Path.GetTempPath(), "pulsedeck-test" + Guid.NewGuid().ToString("N") + ext);
            File.WriteAllText(f, content);
            return f;
        }

        [Theory]
        [InlineData("file:///C:/Windows/System32/cmd.exe")]
        [InlineData("ms-msdt:/id PCWDiagnostic")]
        [InlineData("search-ms:query=x")]
        public void UrlShortcutContentIsChecked(string url)
        {
            string f = Temp(".url", "[InternetShortcut]\r\nURL=" + url + "\r\n");
            try { Assert.Throws<ArgumentException>(() => Launchers.ValidateTarget(f)); }
            finally { File.Delete(f); }
        }

        [Fact]
        public void UrlShortcutToGameIsAccepted()
        {
            string f = Temp(".url", "[InternetShortcut]\r\nURL=steam://rungameid/252950\r\n");
            try { Assert.Equal(f, Launchers.ValidateTarget(f), ignoreCase: true); }
            finally { File.Delete(f); }
        }

        private static string Shortcut(string target, string args)
        {
            string f = Path.Combine(Path.GetTempPath(), "pulsedeck-test" + Guid.NewGuid().ToString("N") + ".lnk");
            var type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            object link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { f });
            link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { target });
            link.GetType().InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { args });
            link.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
            return f;
        }

        [Fact]
        public void ShortcutToCommandInterpreterIsRejected()
        {
            string f = Shortcut(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c echo test");
            try { Assert.Throws<ArgumentException>(() => Launchers.ValidateTarget(f)); }
            finally { File.Delete(f); }
        }

        [Fact]
        public void ShortcutToScriptIsRejected()
        {
            string bat = Temp(".bat", "echo test");
            string f = Shortcut(bat, "");
            try { Assert.Throws<ArgumentException>(() => Launchers.ValidateTarget(f)); }
            finally { File.Delete(f); File.Delete(bat); }
        }

        [Fact]
        public void ShortcutToProgramIsAccepted()
        {
            string f = Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"), "");
            try { Assert.Equal(f, Launchers.ValidateTarget(f), ignoreCase: true); }
            finally { File.Delete(f); }
        }
    }
}
