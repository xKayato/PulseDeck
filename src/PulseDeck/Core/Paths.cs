using System;
using System.IO;

namespace PulseDeck.Core
{
    /// <summary>Chemins de l'application. Aucun chemin matériel/utilisateur codé en dur.</summary>
    public static class Paths
    {
        public const string AppName = "PulseDeck";

        /// <summary>Dossier de l'exe.</summary>
        public static string AppDir => AppDomain.CurrentDomain.BaseDirectory;

        /// <summary>Ressources web : à côté de l'exe (release), sinon à la racine du dépôt (dev).</summary>
        public static string WebDir { get; } = FindResourceDir("web", Path.Combine("dashboard", "index.html"));

        public static string TemplatesDir { get; } = FindResourceDir("templates", null);

        /// <summary>%APPDATA%\PulseDeck : config locale, secrets, logs (hors dépôt Git).</summary>
        public static string DataDir
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string ConfigFile => Path.Combine(DataDir, "config.local.json");
        public static string LogFile => Path.Combine(DataDir, "pulsedeck.log");

        public static string UserTemplatesDir
        {
            get
            {
                var dir = Path.Combine(DataDir, "templates");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string FindResourceDir(string name, string marker)
        {
            var dir = new DirectoryInfo(AppDir);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, name);
                if (Directory.Exists(candidate) && (marker == null || File.Exists(Path.Combine(candidate, marker))))
                    return Path.GetFullPath(candidate);
            }
            return Path.Combine(AppDir, name);
        }
    }
}
