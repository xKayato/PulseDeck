using System;
using System.IO;
using System.Text;

namespace PulseDeck.Core
{
    public enum LogLevel { Debug, Info, Warn, Error }

    /// <summary>Journal fichier minimal avec rotation (512 Ko × 2), thread-safe.</summary>
    public static class Log
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly object Gate = new object();
        private static string _path;
        public static LogLevel Level = LogLevel.Info;
        public static bool ToConsole;

        public static void Init(string path, LogLevel level, bool toConsole)
        {
            _path = path;
            Level = level;
            ToConsole = toConsole;
        }

        public static void Debug(string msg) => Write(LogLevel.Debug, msg);
        public static void Info(string msg) => Write(LogLevel.Info, msg);
        public static void Warn(string msg) => Write(LogLevel.Warn, msg);
        public static void Error(string msg, Exception ex = null) =>
            Write(LogLevel.Error, ex == null ? msg : msg + " : " + ex);

        /// <summary>Retours à la ligne et caractères de contrôle neutralisés, 2000 caractères maximum :
        /// une donnée venant du réseau ne peut ni forger de fausse ligne ni remplir le journal.</summary>
        internal static string Sanitize(string msg)
        {
            if (msg == null) return "";
            var sb = new System.Text.StringBuilder(Math.Min(msg.Length, 2000));
            foreach (char c in msg)
            {
                if (sb.Length >= 2000) { sb.Append("…"); break; }
                sb.Append(c == '\n' ? '⏎' : char.IsControl(c) ? ' ' : c);
            }
            return sb.ToString();
        }

        private static void Write(LogLevel level, string msg)
        {
            if (level < Level) return;
            msg = Sanitize(msg);
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level.ToString().ToUpperInvariant(),-5} {msg}";
            lock (Gate)
            {
                if (ToConsole) Console.WriteLine(line);
                if (_path == null) return;
                try
                {
                    var fi = new FileInfo(_path);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = _path + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(_path, old);
                    }
                    File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
                }
                catch (IOException) { /* journal best-effort */ }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
