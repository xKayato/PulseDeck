using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PulseDeck.Core;

namespace PulseDeck.Net
{
    /// <summary>Erreur HTTP levée par un handler (convertie en réponse texte).</summary>
    public sealed class HttpError : Exception
    {
        public int Status { get; }
        public HttpError(int status, string message) : base(message) { Status = status; }
    }

    public sealed class HttpRequest
    {
        public string Method;
        public string Target;
        public string Path;
        public string Version;
        public IPAddress Remote;
        public bool Https;
        public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = new byte[0];
        private Dictionary<string, string> _cookies;

        public string RemoteString => Remote?.ToString() ?? "?";
        public string Host => Header("Host");

        public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

        public string QueryValue(string name) => Query.TryGetValue(name, out var v) ? v : null;

        public Dictionary<string, string> Cookies
        {
            get
            {
                if (_cookies != null) return _cookies;
                _cookies = new Dictionary<string, string>(StringComparer.Ordinal);
                var raw = Header("Cookie");
                if (raw == null) return _cookies;
                foreach (var part in raw.Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    _cookies[part.Substring(0, eq).Trim()] = part.Substring(eq + 1).Trim();
                }
                return _cookies;
            }
        }

        public string Cookie(string name) => Cookies.TryGetValue(name, out var v) ? v : null;

        public JObj BodyJson()
        {
            try { return Json.ParseObject(Encoding.UTF8.GetString(Body)); }
            catch (FormatException) { throw new HttpError(400, "JSON invalide"); }
        }

        public bool KeepAlive
        {
            get
            {
                var conn = Header("Connection") ?? "";
                if (conn.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                return Version == "HTTP/1.1" || conn.IndexOf("keep-alive", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
    }

    public sealed class HttpResponse
    {
        public int Status = 200;
        public string ContentType = "text/plain; charset=utf-8";
        public byte[] Body = new byte[0];
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> SetCookies = new List<string>();
        /// <summary>Prise de contrôle du flux après l'envoi des en-têtes (WebSocket).</summary>
        public Func<Stream, CancellationToken, Task> Upgrade;

        public static HttpResponse Text(int status, string text) => new HttpResponse
        {
            Status = status,
            Body = Encoding.UTF8.GetBytes(text ?? ""),
        };

        public static HttpResponse JsonBody(object obj, int status = 200) => new HttpResponse
        {
            Status = status,
            ContentType = "application/json; charset=utf-8",
            Body = Encoding.UTF8.GetBytes(Json.Serialize(obj)),
        };

        public static HttpResponse Redirect(string location)
        {
            var r = new HttpResponse { Status = 302 };
            r.Headers["Location"] = location;
            return r;
        }

        public static HttpResponse Bytes(byte[] data, string contentType) => new HttpResponse
        {
            Body = data,
            ContentType = contentType,
        };

        public HttpResponse WithCookie(string name, string value, int maxAge)
        {
            SetCookies.Add($"{name}={value}; Max-Age={maxAge}; Path=/; HttpOnly; SameSite=Strict");
            return this;
        }

        public static string Reason(int status)
        {
            switch (status)
            {
                case 101: return "Switching Protocols";
                case 200: return "OK";
                case 204: return "No Content";
                case 302: return "Found";
                case 304: return "Not Modified";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 408: return "Request Timeout";
                case 411: return "Length Required";
                case 413: return "Payload Too Large";
                case 426: return "Upgrade Required";
                case 429: return "Too Many Requests";
                case 431: return "Request Header Fields Too Large";
                case 500: return "Internal Server Error";
                case 501: return "Not Implemented";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }
    }

    /// <summary>Fichiers statiques locaux, protégés contre la remontée de dossier.</summary>
    public static class StaticFiles
    {
        private static readonly Dictionary<string, string> Mime = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8",
            [".js"] = "text/javascript; charset=utf-8",
            [".mjs"] = "text/javascript; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".json"] = "application/json; charset=utf-8",
            [".webmanifest"] = "application/manifest+json; charset=utf-8",
            [".svg"] = "image/svg+xml",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".ico"] = "image/x-icon",
            [".woff2"] = "font/woff2",
            [".txt"] = "text/plain; charset=utf-8",
            [".webm"] = "video/webm",
            [".mp4"] = "video/mp4",
        };

        /// <summary>Résout un chemin relatif sous root, ou null s'il sort du dossier.</summary>
        public static string Resolve(string root, string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.IndexOf('\0') >= 0 || relative.IndexOf('\\') >= 0 || relative.IndexOf(':') >= 0)
                return null;
            foreach (var seg in relative.Split('/'))
                if (seg == ".." || seg == ".") return null;
            string rootFull = System.IO.Path.GetFullPath(root).TrimEnd('\\') + "\\";
            string full;
            try { full = System.IO.Path.GetFullPath(System.IO.Path.Combine(rootFull, relative.Replace('/', '\\'))); }
            catch (Exception) { return null; }
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? full : null;
        }

        public static HttpResponse Serve(HttpRequest req, string fullPath, string cacheControl = "no-cache")
        {
            var fi = new FileInfo(fullPath);
            string etag = "\"" + fi.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture) + "-" + fi.Length.ToString("x", CultureInfo.InvariantCulture) + "\"";
            if (req.Header("If-None-Match") == etag)
            {
                var nm = new HttpResponse { Status = 304 };
                nm.Headers["ETag"] = etag;
                return nm;
            }
            string ext = System.IO.Path.GetExtension(fullPath);
            var resp = HttpResponse.Bytes(File.ReadAllBytes(fullPath), Mime.TryGetValue(ext, out var m) ? m : "application/octet-stream");
            resp.Headers["ETag"] = etag;
            resp.Headers["Cache-Control"] = cacheControl;
            return resp;
        }
    }
}
