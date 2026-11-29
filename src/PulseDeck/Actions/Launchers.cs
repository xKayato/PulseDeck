using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PulseDeck.Core;

namespace PulseDeck.Actions
{
    /// <summary>Applications que les boutons peuvent lancer : LISTE BLANCHE définie uniquement sur le PC
    /// (éditeur local). Un bouton ne contient qu'un identifiant ; le chemin ne transite jamais par le
    /// téléphone et ne peut pas être modifié depuis le réseau.</summary>
    public sealed class Launchers
    {
        public const int MaxLaunchers = 64;
        private static readonly Regex IdPattern = new Regex("^[a-z0-9-]{1,40}\\z", RegexOptions.CultureInvariant);
        /// <summary>Fichiers acceptés : programmes, raccourcis et liens (jamais de scripts .bat/.cmd/.ps1/.vbs…).</summary>
        private static readonly string[] AllowedExtensions = { ".exe", ".lnk", ".url" };
        /// <summary>Adresses acceptées : lanceurs de jeux, sites web, paramètres Windows, quelques applis.</summary>
        private static readonly string[] AllowedSchemes =
        {
            "http", "https", "steam", "com.epicgames.launcher", "heroic", "battlenet", "uplay", "origin2", "eadesktop",
            "goggalaxy", "spotify", "discord", "ms-settings", "obsproject", "xbox", "msxbox",
        };

        private readonly Config _config;
        private readonly Dictionary<string, DateTime> _lastRun = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        public Launchers(Config config) { _config = config; }

        public static bool IsValidId(string id) => id != null && IdPattern.IsMatch(id);

        public List<JObj> List() =>
            (_config.Get("launchers") as List<object>)?.OfType<JObj>().Where(l => IsValidId(l.Str("id"))).ToList() ?? new List<JObj>();

        public JObj Get(string id) => List().FirstOrDefault(l => l.Str("id") == id);

        /// <summary>Vérifie une cible : fichier/dossier existant d'un type autorisé, ou adresse d'un schéma autorisé.</summary>
        public static string ValidateTarget(string target) => ValidateTarget(target, 0);

        /// <summary>Interpréteurs et outils système capables d'exécuter du code arbitraire : refusés
        /// directement ET comme cible d'un raccourci (audit : .lnk vers l'invite de commandes).</summary>
        private static readonly HashSet<string> BlockedPrograms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cmd", "powershell", "powershell_ise", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32",
            "msiexec", "wmic", "certutil", "bitsadmin", "bash", "wsl", "wslhost", "conhost", "schtasks", "reg", "regedit",
            "msdt", "installutil", "msbuild", "forfiles", "pcalua", "scriptrunner", "hh", "control", "cmstp", "odbcconf",
            "msxsl", "regasm", "regsvcs", "runas", "at", "sc", "net", "net1", "taskkill", "format", "diskpart", "bcdedit",
        };

        private static string ValidateTarget(string target, int depth)
        {
            target = target?.Trim().Trim('"');
            if (string.IsNullOrEmpty(target) || target.Length > 1024) throw new ArgumentException("cible vide ou trop longue");
            if (target.Any(char.IsControl)) throw new ArgumentException("cible invalide");
            var m = Regex.Match(target, @"^([a-zA-Z][a-zA-Z0-9+.-]{1,30}):");
            if (m.Success && !(m.Groups[1].Value.Length == 1)) // "C:" = lecteur, pas un schéma
            {
                string scheme = m.Groups[1].Value.ToLowerInvariant();
                if (!AllowedSchemes.Contains(scheme)) throw new ArgumentException($"adresse « {scheme}: » non autorisée");
                if (target.IndexOf('"') >= 0) throw new ArgumentException("adresse invalide");
                // http(s) : vraie adresse web (refuse « http:C:\… »)
                if ((scheme == "http" || scheme == "https") &&
                    !(Uri.TryCreate(target, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) && !u.IsFile && !u.IsUnc))
                    throw new ArgumentException("adresse web invalide");
                return target;
            }
            if (!Path.IsPathRooted(target)) throw new ArgumentException("chemin local complet attendu");
            string full;
            try { full = Path.GetFullPath(target); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is System.Security.SecurityException)
            { throw new ArgumentException("chemin invalide"); }
            // Partages réseau et chemins de périphérique (\\serveur, //serveur, \\?\, \\.\) refusés APRÈS normalisation
            if (full.StartsWith(@"\\") || full.IndexOf(':', 2) >= 0) throw new ArgumentException("chemin local attendu (pas de partage réseau ni de flux NTFS)");
            if (Directory.Exists(full)) return full;
            if (!File.Exists(full)) throw new ArgumentException("fichier introuvable");
            string ext = Path.GetExtension(full).ToLowerInvariant();
            if (!AllowedExtensions.Contains(ext)) throw new ArgumentException($"type de fichier non autorisé ({ext}) : programme .exe, raccourci .lnk/.url ou dossier");
            if (ext == ".exe" && BlockedPrograms.Contains(Path.GetFileNameWithoutExtension(full)))
                throw new ArgumentException("interpréteur de commandes ou outil système non autorisé");
            // Le CONTENU des raccourcis est vérifié : un .lnk/.url ne doit pas mener à ce qui est refusé en direct
            if (ext == ".url")
            {
                string url = ReadUrlFile(full) ?? throw new ArgumentException("raccourci Internet sans adresse");
                if (depth > 0) throw new ArgumentException("raccourci imbriqué non autorisé");
                ValidateTarget(url, depth + 1);
            }
            else if (ext == ".lnk")
            {
                string linkTarget = ReadShortcutTarget(full);
                // Raccourcis « annoncés » (MSI, applis Store) : pas de cible fichier lisible → acceptés
                if (!string.IsNullOrEmpty(linkTarget))
                {
                    if (depth > 0) throw new ArgumentException("raccourci imbriqué non autorisé");
                    string lext = Path.GetExtension(linkTarget).ToLowerInvariant();
                    if (lext == ".lnk" || lext == ".url") throw new ArgumentException("raccourci vers un raccourci non autorisé");
                    if (File.Exists(linkTarget) && lext != ".exe") throw new ArgumentException($"le raccourci mène à un fichier non autorisé ({lext})");
                    if (File.Exists(linkTarget) || Directory.Exists(linkTarget)) ValidateTarget(linkTarget, depth + 1);
                }
            }
            return full;
        }

        /// <summary>Ligne « URL= » d'un fichier .url (format INI).</summary>
        private static string ReadUrlFile(string path)
        {
            foreach (var line in File.ReadLines(path).Take(200))
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line.Substring(4).Trim();
            return null;
        }

        /// <summary>Cible d'un .lnk via le composant Windows WScript.Shell (lecture seule).</summary>
        private static string ReadShortcutTarget(string path)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new ArgumentException("raccourcis illisibles sur ce PC");
            object shell = Activator.CreateInstance(type), link = null;
            try
            {
                link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
                return (string)link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null);
            }
            catch (System.Reflection.TargetInvocationException) { throw new ArgumentException("raccourci illisible"); }
            finally
            {
                if (link != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(link);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
        }

        public JObj Add(string name, string target)
        {
            target = ValidateTarget(target);
            name = (name ?? "").Trim();
            if (name.Length == 0) name = Path.GetFileNameWithoutExtension(target.TrimEnd('\\', '/'));
            if (name.Length == 0) name = target;
            if (name.Length > 40) name = name.Substring(0, 40);
            var list = List();
            if (list.Count >= MaxLaunchers) throw new ArgumentException($"{MaxLaunchers} applications maximum");
            string baseId = TemplateStore.Slug(name);
            if (!IsValidId(baseId)) baseId = "app";
            if (baseId.Length > 34) baseId = baseId.Substring(0, 34);
            string id = baseId;
            for (int i = 2; list.Any(l => l.Str("id") == id); i++) id = $"{baseId}-{i}";
            var entry = new JObj { ["id"] = id, ["name"] = name, ["target"] = target };
            list.Add(entry);
            _config.Set("launchers", list.Cast<object>().ToList());
            Log.Info($"Lanceur ajouté : {name} → {target}");
            return entry;
        }

        public bool Remove(string id)
        {
            var list = List();
            int n = list.RemoveAll(l => l.Str("id") == id);
            if (n > 0) _config.Set("launchers", list.Cast<object>().ToList());
            return n > 0;
        }

        /// <summary>Lance l'application (anti-rebond : 2 s entre deux lancements du même lanceur).</summary>
        public string Launch(string id)
        {
            var l = Get(id) ?? throw new InvalidOperationException("application inconnue (supprimée de la liste du PC ?)");
            string target = ValidateTarget(l.Str("target")); // revalidée : le fichier peut avoir changé
            lock (_lastRun)
            {
                if (_lastRun.TryGetValue(id, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(2))
                    throw new InvalidOperationException("déjà lancée à l'instant");
                _lastRun[id] = DateTime.UtcNow;
            }
            var psi = new ProcessStartInfo(target) { UseShellExecute = true };
            if (File.Exists(target)) psi.WorkingDirectory = Path.GetDirectoryName(target);
            using (Process.Start(psi)) { }
            Log.Info($"Lancement : {l.Str("name")}");
            return l.Str("name");
        }

        /// <summary>Raccourcis du menu Démarrer (utilisateur + commun) pour l'éditeur.</summary>
        public static List<JObj> StartMenu()
        {
            var dirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<JObj>();
            foreach (var dir in dirs.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)))
            {
                foreach (var f in Walk(dir, 0))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".lnk" && ext != ".url") continue;
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (Regex.IsMatch(name, @"(?i)\b(uninstall|désinstaller|desinstaller|readme|help|aide|website|site web)\b")) continue;
                    if (!seen.Add(name)) continue;
                    list.Add(new JObj { ["name"] = name, ["target"] = f });
                }
            }
            return list.OrderBy(x => x.Str("name"), StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Parcours dossier par dossier : un sous-dossier protégé n'interrompt pas la liste.</summary>
        private static IEnumerable<string> Walk(string dir, int depth)
        {
            string[] files = Array.Empty<string>(), subs = Array.Empty<string>();
            try { files = Directory.GetFiles(dir); subs = depth < 6 ? Directory.GetDirectories(dir) : subs; }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException) { }
            foreach (var f in files) yield return f;
            foreach (var s in subs)
                foreach (var f in Walk(s, depth + 1)) yield return f;
        }
    }
}
