using System;
using System.IO;
using System.Reflection;
using PulseDeck.Core;

namespace PulseDeck.Tray
{
    /// <summary>Démarrage automatique : raccourci dans le dossier Démarrage de l'utilisateur
    /// (%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup). Aucune élévation, facile à retirer.</summary>
    public static class Startup
    {
        public static string ShortcutPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "PulseDeck.lnk");

        public static bool IsEnabled => File.Exists(ShortcutPath);

        public static void Enable()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell indisponible");
            object shell = Activator.CreateInstance(shellType);
            try
            {
                object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { ShortcutPath });
                var t = link.GetType();
                t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exe });
                t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(exe) });
                t.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "PulseDeck — monitoring PC et Stream Deck" });
                t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { exe + ",0" });
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
            Log.Info("Démarrage automatique activé");
        }

        public static void Disable()
        {
            if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath);
            Log.Info("Démarrage automatique désactivé");
        }
    }
}
