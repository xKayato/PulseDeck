using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PulseDeck.Core
{
    /// <summary>Objet JSON (dictionnaire ordonné par insertion, clés sensibles à la casse).</summary>
    public sealed class JObj : Dictionary<string, object>
    {
        public JObj() : base(StringComparer.Ordinal) { }
        public JObj(IDictionary<string, object> src) : base(src, StringComparer.Ordinal) { }

        public object Get(string key) => TryGetValue(key, out var v) ? v : null;
        public JObj Obj(string key) => Get(key) as JObj;
        public string Str(string key, string def = null) => Get(key) as string ?? def;
        public bool Bool(string key, bool def = false) => Get(key) is bool b ? b : def;
        public double Num(string key, double def = 0) => Json.ToDouble(Get(key), def);
    }

    /// <summary>Sérialiseur/analyseur JSON minimal, sans dépendance.
    /// Types : JObj, List&lt;object&gt;, string, double, long, bool, null.</summary>
    public static class Json
    {
        public const int MaxDepth = 64;

        // ------------------------------------------------------------ écriture
        public static string Serialize(object value, bool indent = false)
        {
            var sb = new StringBuilder(256);
            Write(sb, value, indent, 0);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v, bool indent, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("JSON trop profond");
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case double d: WriteDouble(sb, d); return;
                case float f: WriteDouble(sb, f); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case uint ui: sb.Append(ui.ToString(CultureInfo.InvariantCulture)); return;
                case ulong ul: sb.Append(ul.ToString(CultureInfo.InvariantCulture)); return;
                case short sh: sb.Append(sh.ToString(CultureInfo.InvariantCulture)); return;
                case byte by: sb.Append(by.ToString(CultureInfo.InvariantCulture)); return;
                case decimal m: sb.Append(m.ToString(CultureInfo.InvariantCulture)); return;
                case Enum e: WriteString(sb, e.ToString()); return;
                case IDictionary dict:
                {
                    sb.Append('{');
                    bool first = true;
                    foreach (DictionaryEntry kv in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        if (indent) NewLine(sb, depth + 1);
                        WriteString(sb, Convert.ToString(kv.Key, CultureInfo.InvariantCulture));
                        sb.Append(indent ? ": " : ":");
                        Write(sb, kv.Value, indent, depth + 1);
                    }
                    if (indent && !first) NewLine(sb, depth);
                    sb.Append('}');
                    return;
                }
                case IEnumerable seq:
                {
                    sb.Append('[');
                    bool first = true;
                    foreach (var item in seq)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        if (indent) NewLine(sb, depth + 1);
                        Write(sb, item, indent, depth + 1);
                    }
                    if (indent && !first) NewLine(sb, depth);
                    sb.Append(']');
                    return;
                }
                default: WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture)); return;
            }
        }

        private static void NewLine(StringBuilder sb, int depth)
        {
            sb.Append('\n');
            sb.Append(' ', depth * 2);
        }

        private static void WriteDouble(StringBuilder sb, double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
            if (d == Math.Floor(d) && Math.Abs(d) < 1e15)
                sb.Append(((long)d).ToString(CultureInfo.InvariantCulture));
            else
                sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '<': sb.Append("\\u003c"); break; // sûr dans du HTML
                    default:
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ------------------------------------------------------------ lecture
        public static object Parse(string text)
        {
            if (text == null) throw new FormatException("JSON vide");
            int pos = 0;
            var v = ParseValue(text, ref pos, 0);
            SkipWs(text, ref pos);
            if (pos != text.Length) throw new FormatException($"Caractères en trop à la position {pos}");
            return v;
        }

        public static JObj ParseObject(string text) =>
            Parse(text) as JObj ?? throw new FormatException("Objet JSON attendu");

        private static void SkipWs(string s, ref int p)
        {
            while (p < s.Length && (s[p] == ' ' || s[p] == '\t' || s[p] == '\n' || s[p] == '\r')) p++;
        }

        private static object ParseValue(string s, ref int p, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("JSON trop profond");
            SkipWs(s, ref p);
            if (p >= s.Length) throw new FormatException("Fin inattendue");
            char c = s[p];
            switch (c)
            {
                case '{': return ParseObj(s, ref p, depth);
                case '[': return ParseArr(s, ref p, depth);
                case '"': return ParseStr(s, ref p);
                case 't': Expect(s, ref p, "true"); return true;
                case 'f': Expect(s, ref p, "false"); return false;
                case 'n': Expect(s, ref p, "null"); return null;
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ParseNum(s, ref p);
                    throw new FormatException($"Caractère inattendu '{c}' à la position {p}");
            }
        }

        private static void Expect(string s, ref int p, string word)
        {
            if (string.CompareOrdinal(s, p, word, 0, word.Length) != 0)
                throw new FormatException($"'{word}' attendu à la position {p}");
            p += word.Length;
        }

        private static JObj ParseObj(string s, ref int p, int depth)
        {
            var o = new JObj();
            p++;
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == '}') { p++; return o; }
            while (true)
            {
                SkipWs(s, ref p);
                if (p >= s.Length || s[p] != '"') throw new FormatException($"Clé attendue à la position {p}");
                string key = ParseStr(s, ref p);
                SkipWs(s, ref p);
                if (p >= s.Length || s[p] != ':') throw new FormatException($"':' attendu à la position {p}");
                p++;
                o[key] = ParseValue(s, ref p, depth + 1);
                SkipWs(s, ref p);
                if (p >= s.Length) throw new FormatException("Fin inattendue");
                if (s[p] == ',') { p++; continue; }
                if (s[p] == '}') { p++; return o; }
                throw new FormatException($"',' ou '}}' attendu à la position {p}");
            }
        }

        private static List<object> ParseArr(string s, ref int p, int depth)
        {
            var a = new List<object>();
            p++;
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == ']') { p++; return a; }
            while (true)
            {
                a.Add(ParseValue(s, ref p, depth + 1));
                SkipWs(s, ref p);
                if (p >= s.Length) throw new FormatException("Fin inattendue");
                if (s[p] == ',') { p++; continue; }
                if (s[p] == ']') { p++; return a; }
                throw new FormatException($"',' ou ']' attendu à la position {p}");
            }
        }

        private static string ParseStr(string s, ref int p)
        {
            p++; // guillemet ouvrant
            var sb = new StringBuilder();
            while (p < s.Length)
            {
                char c = s[p++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (p >= s.Length) break;
                char e = s[p++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (p + 4 > s.Length) throw new FormatException("Échappement \\u incomplet");
                        sb.Append((char)int.Parse(s.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        p += 4;
                        break;
                    default: throw new FormatException($"Échappement invalide \\{e}");
                }
            }
            throw new FormatException("Chaîne non terminée");
        }

        private static object ParseNum(string s, ref int p)
        {
            int start = p;
            if (s[p] == '-') p++;
            while (p < s.Length && "0123456789.eE+-".IndexOf(s[p]) >= 0) p++;
            string num = s.Substring(start, p - start);
            if (num.IndexOfAny(new[] { '.', 'e', 'E' }) < 0 &&
                long.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
                return l;
            if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                return d;
            throw new FormatException($"Nombre invalide '{num}'");
        }

        // ------------------------------------------------------------ utilitaires
        public static double ToDouble(object v, double def = 0)
        {
            switch (v)
            {
                case double d: return double.IsNaN(d) || double.IsInfinity(d) ? def : d;
                case long l: return l;
                case int i: return i;
                case float f: return float.IsNaN(f) || float.IsInfinity(f) ? def : f;
                case bool b: return b ? 1 : 0;
                case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
                                   && !double.IsNaN(r) && !double.IsInfinity(r): return r;
                default: return def;
            }
        }

        /// <summary>Copie profonde (pour ne jamais exposer l'état interne).</summary>
        public static object DeepCopy(object v)
        {
            switch (v)
            {
                case JObj o:
                {
                    var c = new JObj();
                    foreach (var kv in o) c[kv.Key] = DeepCopy(kv.Value);
                    return c;
                }
                case List<object> a:
                {
                    var c = new List<object>(a.Count);
                    foreach (var x in a) c.Add(DeepCopy(x));
                    return c;
                }
                default: return v;
            }
        }
    }
}
