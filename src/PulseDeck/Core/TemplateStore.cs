using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PulseDeck.Core
{
    /// <summary>Templates de dashboard JSON : profils livrés (templates/) + profils utilisateur
    /// (%APPDATA%\PulseDeck\templates, prioritaires).</summary>
    public sealed class TemplateStore
    {
        public const int MaxBytes = 256 * 1024;
        public const int MaxWidgets = 64;
        private static readonly Regex IdPattern = new Regex("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

        public static bool IsValidId(string id) => id != null && IdPattern.IsMatch(id);

        private static IEnumerable<KeyValuePair<string, bool>> Dirs()
        {
            yield return new KeyValuePair<string, bool>(Paths.UserTemplatesDir, false);
            yield return new KeyValuePair<string, bool>(Paths.TemplatesDir, true);
        }

        public List<JObj> List()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<JObj>();
            foreach (var dir in Dirs())
            {
                if (!Directory.Exists(dir.Key)) continue;
                foreach (var file in Directory.GetFiles(dir.Key, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string id = Path.GetFileNameWithoutExtension(file);
                    if (!IsValidId(id) || !seen.Add(id)) continue;
                    var t = TryLoad(file);
                    if (t == null) continue;
                    list.Add(new JObj { ["id"] = id, ["name"] = t.Str("name", id), ["builtin"] = dir.Value });
                }
            }
            return list;
        }

        public JObj Get(string id)
        {
            if (!IsValidId(id)) return null;
            foreach (var dir in Dirs())
            {
                string file = Path.Combine(dir.Key, id + ".json");
                if (!File.Exists(file)) continue;
                var t = TryLoad(file);
                if (t == null) continue;
                t["id"] = id;
                t["builtin"] = dir.Value;
                return t;
            }
            return null;
        }

        private static JObj TryLoad(string file)
        {
            try
            {
                if (new FileInfo(file).Length > MaxBytes) return null;
                var t = Json.ParseObject(File.ReadAllText(file, Encoding.UTF8));
                Validate(t);
                return t;
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException)
            {
                Log.Warn($"Template ignoré {Path.GetFileName(file)} : {ex.Message}");
                return null;
            }
        }

        /// <summary>Validation structurelle minimale (le rendu reste défensif côté client).</summary>
        public static void Validate(JObj t)
        {
            if (!(t.Get("widgets") is List<object> widgets)) throw new FormatException("'widgets' doit être une liste");
            if (widgets.Count > MaxWidgets) throw new FormatException($"trop de widgets (max {MaxWidgets})");
            foreach (var w in widgets)
            {
                if (!(w is JObj o) || !(o.Get("type") is string)) throw new FormatException("widget sans 'type'");
            }
        }
    }
}
