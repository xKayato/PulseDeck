using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PulseDeck.Actions;

namespace PulseDeck.Core
{
    /// <summary>Templates de dashboard JSON : profils livrés (templates/) + profils utilisateur
    /// (%APPDATA%\PulseDeck\templates, prioritaires).</summary>
    public sealed class TemplateStore
    {
        public const int MaxBytes = 256 * 1024;
        public const int MaxWidgets = 64;
        public const int MaxUserTemplates = 100;
        public const int MaxGrid = 48;

        public static readonly string[] WidgetTypes = { "gauge", "value", "card", "chart", "clock", "fps", "htop", "selfmon", "media", "button", "discord", "cores", "mixer", "obs" };
        public static readonly string[] Themes = { "dark", "light", "oled", "neon", "cyberpunk" };

        private static readonly Regex IdPattern = new Regex("^[a-z0-9][a-z0-9_-]{0,63}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex WidgetIdPattern = new Regex("^[a-zA-Z0-9_-]{1,40}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex ColorPattern = new Regex("^#[0-9a-fA-F]{6}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex IconPattern = new Regex("^[a-z0-9-]{1,48}\\z", RegexOptions.CultureInvariant);
        private readonly object _gate = new object();

        private static readonly Regex ReservedNames = new Regex("^(con|prn|aux|nul|com[0-9]|lpt[0-9])\\z", RegexOptions.CultureInvariant);

        /// <summary>Identifiant = nom de fichier : a-z, 0-9, - et _, sans noms réservés de Windows.</summary>
        public static bool IsValidId(string id) => id != null && IdPattern.IsMatch(id) && !ReservedNames.IsMatch(id);

        private static IEnumerable<KeyValuePair<string, bool>> Dirs()
        {
            yield return new KeyValuePair<string, bool>(Paths.UserTemplatesDir, false);
            yield return new KeyValuePair<string, bool>(Paths.TemplatesDir, true);
        }

        public bool IsBuiltin(string id) => IsValidId(id) && File.Exists(Path.Combine(Paths.TemplatesDir, id + ".json"));
        public bool HasUserCopy(string id) => IsValidId(id) && File.Exists(Path.Combine(Paths.UserTemplatesDir, id + ".json"));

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
                    list.Add(new JObj
                    {
                        ["id"] = id,
                        ["name"] = t.Str("name", id),
                        ["builtin"] = IsBuiltin(id),
                        ["modified"] = IsBuiltin(id) && !dir.Value,
                    });
                }
            }
            return list.OrderBy(x => x.Str("name"), StringComparer.CurrentCultureIgnoreCase).ToList();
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
                t["builtin"] = IsBuiltin(id);
                t["modified"] = IsBuiltin(id) && !dir.Value;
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
                if (!(t.Get("widgets") is List<object>)) throw new FormatException("'widgets' doit être une liste");
                return t;
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException)
            {
                Log.Warn($"Template ignoré {Path.GetFileName(file)} : {ex.Message}");
                return null;
            }
        }

        // -------------------------------------------------------------- écriture
        /// <summary>Valide, nettoie et enregistre un template dans le dossier utilisateur.</summary>
        public JObj Save(string id, JObj raw)
        {
            if (!IsValidId(id)) throw new FormatException("identifiant invalide (a-z, 0-9, - et _)");
            var clean = Sanitize(raw);
            string json = Json.Serialize(clean, indent: true);
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new FormatException("template trop volumineux");
            lock (_gate)
            {
                string file = Path.Combine(Paths.UserTemplatesDir, id + ".json");
                if (!File.Exists(file) && Directory.GetFiles(Paths.UserTemplatesDir, "*.json").Length >= MaxUserTemplates)
                    throw new FormatException($"limite de {MaxUserTemplates} profils atteinte");
                string tmp = file + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
            }
            return Get(id);
        }

        /// <summary>Supprime la copie utilisateur (un profil livré modifié revient à l'original).</summary>
        public bool Delete(string id)
        {
            if (!IsValidId(id)) return false;
            lock (_gate)
            {
                string file = Path.Combine(Paths.UserTemplatesDir, id + ".json");
                if (!File.Exists(file)) return false;
                File.Delete(file);
                return true;
            }
        }

        // ------------------------------------------------------------ validation
        /// <summary>Nettoyage strict : types et options en liste blanche, bornes numériques,
        /// actions de boutons validées. Lève FormatException en cas de problème bloquant.</summary>
        public static JObj Sanitize(JObj t)
        {
            if (t == null) throw new FormatException("template vide");
            var grid = t.Obj("grid") ?? new JObj();
            int cols = ClampInt(grid.Get("columns"), 1, MaxGrid, 12);
            int rows = ClampInt(grid.Get("rows"), 1, MaxGrid, 6);
            string theme = t.Str("theme");
            string orientation = t.Str("orientation");
            var outT = new JObj
            {
                ["$schema"] = "pulsedeck/template-v1",
                ["name"] = Text(t.Str("name"), 60) ?? "Sans titre",
                ["version"] = 1L,
                ["theme"] = Themes.Contains(theme) ? theme : "dark",
                ["orientation"] = orientation == "portrait" || orientation == "any" ? orientation : "landscape",
                ["grid"] = new JObj { ["columns"] = (long)cols, ["rows"] = (long)rows },
            };
            if (!(t.Get("widgets") is List<object> widgets)) throw new FormatException("'widgets' doit être une liste");
            if (widgets.Count > MaxWidgets) throw new FormatException($"trop de widgets (max {MaxWidgets})");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var outW = new List<object>();
            int n = 0;
            foreach (var item in widgets)
            {
                n++;
                if (!(item is JObj w)) throw new FormatException($"widget {n} invalide");
                string type = w.Str("type");
                if (!WidgetTypes.Contains(type)) throw new FormatException($"type de widget inconnu : {type}");
                string id = w.Str("id");
                if (id == null || !WidgetIdPattern.IsMatch(id) || ids.Contains(id)) id = $"{type}-{n}";
                while (!ids.Add(id)) id += "x";
                int x = ClampInt(w.Get("x"), 0, cols - 1, 0), y = ClampInt(w.Get("y"), 0, rows - 1, 0);
                int ww = ClampInt(w.Get("w"), 1, cols - x, 1), hh = ClampInt(w.Get("h"), 1, rows - y, 1);
                outW.Add(new JObj
                {
                    ["id"] = id, ["type"] = type,
                    ["x"] = (long)x, ["y"] = (long)y, ["w"] = (long)ww, ["h"] = (long)hh,
                    ["options"] = SanitizeOptions(type, w.Obj("options") ?? new JObj(), id),
                });
            }
            outT["widgets"] = outW;
            return outT;
        }

        private static JObj SanitizeOptions(string type, JObj o, string widgetId)
        {
            var r = new JObj();
            void Str(string key, int max) { var v = Text(o.Str(key), max); if (v != null) r[key] = v; }
            void Num(string key, double min, double max) { if (o.Get(key) != null) r[key] = Math.Max(min, Math.Min(max, o.Num(key))); }
            void Bool(string key) { if (o.Get(key) is bool b) r[key] = b; }
            void Pick(string key, params string[] allowed) { var v = o.Str(key); if (v != null && allowed.Contains(v)) r[key] = v; }

            Str("label", 40);
            Str("gpu", 64);
            Str("subtitle", 40);          // "auto" | "none" | texte libre
            foreach (var key in new[] { "color", "background" })
            {
                var c = o.Str(key);
                if (c != null && ColorPattern.IsMatch(c)) r[key] = c;
            }
            if (o.Obj("thresholds") is JObj th)
            {
                var tr = new JObj();
                if (th.Get("warn") != null) tr["warn"] = Math.Max(-1000, Math.Min(100000, th.Num("warn")));
                if (th.Get("crit") != null) tr["crit"] = Math.Max(-1000, Math.Min(100000, th.Num("crit")));
                if (tr.Count > 0) r["thresholds"] = tr;
            }
            switch (type)
            {
                case "gauge":
                case "value":
                    Str("metric", 32); Str("unit", 12); Num("min", -100000, 100000); Num("max", -100000, 100000); Num("digits", 0, 3);
                    break;
                case "card": Pick("kind", "cpu", "gpu", "ram"); break;
                case "chart":
                    if (o.Get("metrics") is List<object> ms)
                        r["metrics"] = ms.OfType<string>().Where(m => m.Length <= 32).Distinct().Take(4).Cast<object>().ToList();
                    Num("window", 30, 900);
                    break;
                case "clock": Bool("seconds"); Bool("date"); break;
                case "htop": Num("count", 1, 30); Pick("sortBy", "cpu", "ram", "disk"); break;
                case "selfmon": Bool("showModules"); break;
                case "cores": Bool("numbers"); break;
                case "obs": Bool("showScenes"); Bool("showControls"); break;
                case "mixer":
                    Bool("showOutput"); Bool("showSystem"); Bool("activeOnly");
                    if (o.Get("apps") is List<object> apps)
                        r["apps"] = apps.OfType<string>().Where(a => a.Length <= 64).Distinct().Take(12).Cast<object>().ToList();
                    break;
                case "media": Bool("showVolume"); break;
                case "discord": Bool("showMembers"); Bool("showControls"); break;
                case "button":
                    Str("labelActive", 40);
                    var icon = o.Str("icon");
                    if (icon != null && IconPattern.IsMatch(icon)) r["icon"] = icon;
                    if (o.Obj("action") is JObj a)
                    {
                        try { ActionRunner.Validate(a); }
                        catch (ArgumentException ex) { throw new FormatException($"bouton « {widgetId} » : {ex.Message}"); }
                        r["action"] = SanitizeAction(a);
                    }
                    break;
            }
            return r;
        }

        private static JObj SanitizeAction(JObj a)
        {
            var r = new JObj { ["kind"] = a.Str("kind") };
            if (a.Str("kind") == "macro" && a.Get("steps") is List<object> steps)
            {
                r["steps"] = steps.OfType<JObj>().Select(s => s.Get("delay_ms") != null
                    ? (object)new JObj { ["delay_ms"] = Math.Max(0, Math.Min(ActionRunner.MacroMaxDelayMs, Math.Round(s.Num("delay_ms")))) }
                    : SanitizeAction(s)).ToList();
                return r;
            }
            if (a.Get("keys") is List<object> keys) r["keys"] = Keyboard.Validate(keys.OfType<string>()).Cast<object>().ToList();
            foreach (var key in new[] { "process", "theme", "template", "launcher", "scene", "input" })
            {
                var v = Text(a.Str(key), 64);
                if (v != null) r[key] = v;
            }
            foreach (var key in new[] { "level", "delta" })
                if (a.Get(key) != null) r[key] = Math.Max(-100, Math.Min(100, a.Num(key)));
            if (a.Get("delta_s") != null) r["delta_s"] = Math.Max(-600, Math.Min(600, a.Num("delta_s")));
            return r;
        }

        /// <summary>Texte affichable : sans caractères de contrôle ni de mise en forme invisibles (bidi), borné.</summary>
        public static string CleanText(string s, int max) => Text(s, max);

        private static string Text(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var clean = new string(s.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
            if (clean.Length == 0) return null;
            return clean.Length > max ? clean.Substring(0, max) : clean;
        }

        private static int ClampInt(object v, int min, int max, int def)
        {
            if (v == null) return Math.Max(min, Math.Min(max, def));
            double d = Json.ToDouble(v, def);
            if (double.IsNaN(d)) d = def;
            return (int)Math.Max(min, Math.Min(max, Math.Round(d)));
        }

        /// <summary>Identifiant de fichier à partir d'un nom (pour l'import).</summary>
        public static string Slug(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in (name ?? "").Normalize(NormalizationForm.FormD).ToLowerInvariant())
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }
            var s = sb.ToString().Trim('-');
            if (s.Length > 48) s = s.Substring(0, 48).Trim('-');
            return s.Length == 0 ? "profil" : s;
        }
    }
}
