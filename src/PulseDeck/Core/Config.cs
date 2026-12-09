using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PulseDeck.Core
{
    /// <summary>Configuration : défauts + surcharge %APPDATA%\PulseDeck\config.local.json.
    /// Le token et le PIN y sont générés au premier lancement (jamais dans le dépôt Git).</summary>
    public sealed class Config
    {
        private readonly object _gate = new object();
        private readonly string _path;
        private JObj _data;

        public static JObj Defaults() => new JObj
        {
            ["server"] = new JObj
            {
                ["port"] = 8787L,
                // "auto" = 127.0.0.1 + IPv4 privées des interfaces actives ; "loopback" ; ou liste d'IP
                ["bind"] = "auto",
            },
            ["security"] = new JObj
            {
                ["token"] = "",
                ["pin"] = "",
                ["pin_max_attempts"] = 5L,
                ["pin_lockout_seconds"] = 300L,
            },
            ["modules"] = new JObj
            {
                ["clock"] = true,
                ["sensors"] = true,
                ["cpu_ram"] = true,
                ["afterburner"] = true,
                ["hwinfo"] = true,
                ["nvml"] = true,
                ["pdh_gpu"] = true,
                ["d3dkmt"] = true,
                ["processes"] = true,
                ["media"] = true,
                ["audio"] = true,
                ["mixer"] = true,
                ["obs"] = true,
                ["autoprofile"] = true,
                ["discord"] = true,
                // Actif par défaut : ne fait rien tant que PresentMon n'est pas installé
                // et qu'aucun écran n'affiche de FPS
                ["presentmon"] = true,
                ["selfmon"] = true,
            },
            ["sensors"] = new JObj
            {
                ["gpu"] = "auto",          // "auto" (GPU dédié) ou "luid:0x..."
                ["history_seconds"] = 300L, // 120 / 300 / 900
            },
            // Module Discord : application créée par l'utilisateur (secrets locaux, jamais exposés par l'API)
            ["discord"] = new JObj
            {
                ["client_id"] = "",
                ["client_secret"] = "",
                ["access_token"] = "",
                ["refresh_token"] = "",
                ["expires_at"] = 0L,
            },
            ["dashboard"] = new JObj
            {
                ["template"] = "gaming-paysage",
                ["theme"] = "dark",
            },
        };

        public Config(string path = null)
        {
            _path = path ?? Paths.ConfigFile;
            _data = Defaults();
            Load();
            EnsureSecrets();
        }

        // ------------------------------------------------------------------ I/O
        private void Load()
        {
            if (!File.Exists(_path)) return;
            try
            {
                var local = Json.ParseObject(File.ReadAllText(_path, Encoding.UTF8));
                _data = Merge(Defaults(), local);
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException)
            {
                Log.Error("Config locale illisible, valeurs par défaut utilisées", ex);
            }
        }

        private static JObj Merge(JObj baseObj, JObj over)
        {
            foreach (var kv in over)
            {
                if (kv.Value is JObj sub && baseObj.Get(kv.Key) is JObj target)
                    baseObj[kv.Key] = Merge(target, sub);
                else
                    baseObj[kv.Key] = kv.Value;
            }
            return baseObj;
        }

        /// <summary>Port imposé par --port (instance de test) : prioritaire, jamais enregistré.</summary>
        public int? PortOverride;

        public void Save()
        {
            lock (_gate)
            {
                string tmp = _path + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(_data, indent: true), new UTF8Encoding(false));
                if (File.Exists(_path)) File.Replace(tmp, _path, null);
                else File.Move(tmp, _path);
            }
        }

        private void EnsureSecrets()
        {
            lock (_gate)
            {
                var sec = _data.Obj("security");
                bool changed = false;
                if (string.IsNullOrEmpty(sec.Str("token"))) { sec["token"] = NewToken(); changed = true; }
                if (string.IsNullOrEmpty(sec.Str("pin"))) { sec["pin"] = NewPin(); changed = true; }
                if (changed || !File.Exists(_path))
                {
                    Save();
                    Log.Info("Secrets générés dans " + _path);
                }
            }
        }

        public static string NewToken()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static string NewPin()
        {
            var bytes = new byte[4];
            using (var rng = RandomNumberGenerator.Create())
            {
                // rejet pour éviter le biais modulo
                while (true)
                {
                    rng.GetBytes(bytes);
                    uint v = BitConverter.ToUInt32(bytes, 0);
                    if (v < uint.MaxValue - uint.MaxValue % 1000000u) return (v % 1000000u).ToString("D6");
                }
            }
        }

        public void RegenerateSecrets()
        {
            lock (_gate)
            {
                var sec = _data.Obj("security");
                sec["token"] = "";
                sec["pin"] = "";
            }
            EnsureSecrets();
        }

        // --------------------------------------------------------------- accès
        public object Get(string dotted)
        {
            lock (_gate)
            {
                object node = _data;
                foreach (var part in dotted.Split('.'))
                {
                    if (!(node is JObj o) || !o.TryGetValue(part, out node)) return null;
                }
                return Json.DeepCopy(node);
            }
        }

        public string GetString(string dotted, string def = null) => Get(dotted) as string ?? def;
        public bool GetBool(string dotted, bool def = false) => Get(dotted) is bool b ? b : def;
        public int GetInt(string dotted, int def = 0) => (int)Json.ToDouble(Get(dotted), def);

        public void Set(string dotted, object value, bool persist = true)
        {
            lock (_gate)
            {
                var parts = dotted.Split('.');
                var node = _data;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    if (!(node.Get(parts[i]) is JObj next)) { next = new JObj(); node[parts[i]] = next; }
                    node = next;
                }
                node[parts[parts.Length - 1]] = value;
                if (persist) Save();
            }
        }

        public string Token { get { lock (_gate) return _data.Obj("security").Str("token"); } }
        public string Pin { get { lock (_gate) return _data.Obj("security").Str("pin"); } }

        /// <summary>Config sans secrets (API / éditeur).</summary>
        public JObj PublicView()
        {
            lock (_gate)
            {
                var copy = (JObj)Json.DeepCopy(_data);
                var sec = copy.Obj("security");
                sec.Remove("token");
                sec.Remove("pin");
                sec.Remove("tls_password");
                copy.Remove("discord"); // secret et jetons Discord : jamais renvoyés
                copy.Remove("launchers"); // chemins locaux : éditeur du PC uniquement
                copy.Remove("obs"); // mot de passe obs-websocket
                return copy;
            }
        }
    }
}
