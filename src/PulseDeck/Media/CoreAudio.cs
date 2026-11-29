using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PulseDeck.Media
{
    /// <summary>Audio Windows natif (Core Audio, user-mode) : volume général, micro, volume par appli.
    /// Fonctionne même quand un anti-cheat bloque SendInput (aucune touche simulée).</summary>
    public static class CoreAudio
    {
        private const int eRender = 0, eCapture = 1;
        private const int eConsole = 0, eCommunications = 2;
        private const int DEVICE_STATE_ACTIVE = 1;
        private const int CLSCTX_ALL = 23;
        private static Guid _ctx = Guid.NewGuid(); // identifiant d'événement de PulseDeck

        private static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

        private static T Activate<T>(IMMDevice device) where T : class
        {
            var iid = typeof(T).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o));
            return (T)o;
        }

        private static IMMDevice Default(int flow, int role)
        {
            int hr = Enumerator().GetDefaultAudioEndpoint(flow, role, out var dev);
            return hr == 0 ? dev : null; // aucun périphérique (ex. pas de micro)
        }

        // ------------------------------------------- lecture rapide (collecteur 1 Hz)
        private static readonly object CacheGate = new object();
        private static IMMDeviceEnumerator _cachedEnum;
        private static IAudioEndpointVolume _cachedMaster, _cachedMic;
        private static long _cacheAt = long.MinValue;
        private const long CacheMs = 5000;

        /// <summary>État audio pour l'affichage : interfaces COM gardées en cache et périphériques
        /// par défaut re-résolus toutes les 5 s (au lieu de tout recréer chaque seconde).</summary>
        public static (float? level, bool? muted, bool? micMuted) Snapshot()
        {
            lock (CacheGate)
            {
                long now = Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
                if (now - _cacheAt > CacheMs || _cachedEnum == null)
                {
                    _cacheAt = now;
                    _cachedEnum = _cachedEnum ?? Enumerator();
                    _cachedMaster = _cachedEnum.GetDefaultAudioEndpoint(eRender, eConsole, out var outDev) == 0 ? Activate<IAudioEndpointVolume>(outDev) : null;
                    _cachedMic = _cachedEnum.GetDefaultAudioEndpoint(eCapture, eCommunications, out var micDev) == 0
                                 || _cachedEnum.GetDefaultAudioEndpoint(eCapture, eConsole, out micDev) == 0
                        ? Activate<IAudioEndpointVolume>(micDev) : null;
                }
                float? level = null; bool? muted = null, mic = null;
                try
                {
                    if (_cachedMaster != null && _cachedMaster.GetMasterVolumeLevelScalar(out float l) == 0) level = l;
                    if (_cachedMaster != null && _cachedMaster.GetMute(out bool m) == 0) muted = m;
                    if (_cachedMic != null && _cachedMic.GetMute(out bool mm) == 0) mic = mm;
                }
                catch (COMException) { _cacheAt = long.MinValue; } // périphérique retiré : re-résolution au prochain tour
                return (level, muted, mic);
            }
        }

        /// <summary>Après une action (changement de périphérique possible) : relecture immédiate.</summary>
        public static void InvalidateCache()
        {
            lock (CacheGate) { _cacheAt = long.MinValue; _managersAt = long.MinValue; _sessionsAt = long.MinValue; }
        }

        // ----------------------------------------------------------- volume général
        public static (float level, bool muted)? Master()
        {
            var dev = Default(eRender, eConsole);
            if (dev == null) return null;
            var vol = Activate<IAudioEndpointVolume>(dev);
            vol.GetMasterVolumeLevelScalar(out float level);
            vol.GetMute(out bool muted);
            return (level, muted);
        }

        public static void SetMaster(float? level, float? delta, bool? mute)
        {
            var dev = Default(eRender, eConsole) ?? throw new InvalidOperationException("aucune sortie audio");
            var vol = Activate<IAudioEndpointVolume>(dev);
            if (delta.HasValue)
            {
                vol.GetMasterVolumeLevelScalar(out float cur);
                level = cur + delta.Value;
            }
            if (level.HasValue) Marshal.ThrowExceptionForHR(vol.SetMasterVolumeLevelScalar(Clamp(level.Value), ref _ctx));
            if (mute.HasValue) Marshal.ThrowExceptionForHR(vol.SetMute(mute.Value, ref _ctx));
        }

        public static void ToggleMasterMute()
        {
            var m = Master() ?? throw new InvalidOperationException("aucune sortie audio");
            SetMaster(null, null, !m.muted);
        }

        // -------------------------------------------------------------------- micro
        /// <summary>Micros par défaut (console + communications, sans doublon).</summary>
        private static List<IAudioEndpointVolume> Mics()
        {
            var list = new List<IAudioEndpointVolume>();
            var ids = new HashSet<string>();
            foreach (int role in new[] { eConsole, eCommunications })
            {
                var dev = Default(eCapture, role);
                if (dev == null) continue;
                dev.GetId(out string id);
                if (!ids.Add(id ?? role.ToString())) continue;
                list.Add(Activate<IAudioEndpointVolume>(dev));
            }
            return list;
        }

        public static bool? MicMuted()
        {
            var mics = Mics();
            if (mics.Count == 0) return null;
            mics[0].GetMute(out bool muted);
            return muted;
        }

        public static bool SetMicMute(bool? mute)
        {
            var mics = Mics();
            if (mics.Count == 0) throw new InvalidOperationException("aucun micro");
            bool target = mute ?? !(MicMuted() ?? false);
            foreach (var m in mics) Marshal.ThrowExceptionForHR(m.SetMute(target, ref _ctx));
            return target;
        }

        // ------------------------------------------------------- volume par appli
        /// <summary>Sessions audio d'un exécutable (ex. "Discord.exe") sur la sortie par défaut.</summary>
        private static List<ISimpleAudioVolume> AppSessions(string process)
        {
            string wanted = process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process.Substring(0, process.Length - 4) : process;
            var result = new List<ISimpleAudioVolume>();
            foreach (var en in SessionEnumerators())
            {
            en.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (en.GetSession(i, out var ctl) != 0 || ctl == null) continue;
                var ctl2 = ctl as IAudioSessionControl2;
                if (ctl2 == null || ctl2.GetProcessId(out uint pid) != 0) continue;
                if (pid == 0)
                {
                    if (wanted == "#system" && ctl is ISimpleAudioVolume sys) result.Add(sys); // sons système
                    continue;
                }
                string name;
                try { using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName; }
                catch (ArgumentException) { continue; }
                catch (InvalidOperationException) { continue; }
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase) && ctl is ISimpleAudioVolume vol) result.Add(vol);
            }
            }
            return result;
        }

        public static int SetAppVolume(string process, float? level, float? delta, bool? mute, bool toggleMute = false)
        {
            var sessions = AppSessions(process);
            if (sessions.Count == 0) throw new InvalidOperationException($"aucun son actif pour {process}");
            bool? target = mute;
            if (toggleMute)
            {
                sessions[0].GetMute(out bool cur);
                target = !cur;
            }
            foreach (var s in sessions)
            {
                if (delta.HasValue) { s.GetMasterVolume(out float cur); level = cur + delta.Value; }
                if (level.HasValue) s.SetMasterVolume(Clamp(level.Value), ref _ctx);
                if (target.HasValue) s.SetMute(target.Value, ref _ctx);
            }
            return sessions.Count;
        }

        private static float Clamp(float v) => Math.Max(0f, Math.Min(1f, v));

        // ------------------------------------------------------------ mélangeur
        public sealed class AppSession
        {
            public string Process;   // nom d'exécutable sans .exe (clé des commandes), "#system" = sons système
            public string Name;      // nom lisible (description du fichier)
            public float Volume;
            public bool Muted;
            public bool Active;      // en train de jouer
            internal bool ActiveSeen;
        }

        public sealed class Output
        {
            public string Id, Name;
            public bool Default;
        }

        private static readonly Dictionary<uint, (string proc, string name)> PidNames = new Dictionary<uint, (string, string)>();

        private static (string proc, string name)? NameOf(uint pid)
        {
            lock (PidNames)
            {
                if (PidNames.TryGetValue(pid, out var n)) return n;
                if (PidNames.Count > 256) PidNames.Clear();
                try
                {
                    using (var p = System.Diagnostics.Process.GetProcessById((int)pid))
                    {
                        string proc = p.ProcessName, name = proc;
                        try
                        {
                            var desc = p.MainModule?.FileVersionInfo?.FileDescription;
                            if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 40) name = desc.Trim();
                        }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) { } // processus protégé : nom d'exécutable
                        n = (proc, name);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException) { return null; }
                PidNames[pid] = n;
                return n;
            }
        }

        /// <summary>Sessions audio de toutes les sorties actives.</summary>
        private static List<IAudioSessionManager2> _managers;
        private static long _managersAt = long.MinValue;

        /// <summary>Gestionnaires de sessions des sorties actives, gardés 10 s (l'activation COM est la partie coûteuse).</summary>
        private static List<IAudioSessionManager2> Managers()
        {
            long now = Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
            lock (CacheGate)
            {
                if (_managers != null && now - _managersAt < 10000) return _managers;
                _managersAt = now;
                var list = new List<IAudioSessionManager2>();
                var e = Enumerator();
                if (e.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var coll) == 0 && coll != null)
                {
                    coll.GetCount(out int n);
                    for (int d = 0; d < n; d++)
                    {
                        if (coll.Item(d, out var dev) != 0 || dev == null) continue;
                        try { list.Add(Activate<IAudioSessionManager2>(dev)); }
                        catch (COMException) { }
                        catch (InvalidCastException) { }
                    }
                }
                return _managers = list;
            }
        }

        private static IEnumerable<IAudioSessionEnumerator> SessionEnumerators()
        {
            foreach (var mgr in Managers())
            {
                IAudioSessionEnumerator en = null;
                try { if (mgr.GetSessionEnumerator(out en) != 0) en = null; }
                catch (COMException) { lock (CacheGate) _managersAt = long.MinValue; } // sortie retirée
                if (en != null) yield return en;
            }
        }

        /// <summary>Applications ayant une session audio (toutes sorties), regroupées par exécutable.</summary>
        private sealed class CachedSession
        {
            public string Proc, Name;
            public IAudioSessionControl2 Ctl;
            public ISimpleAudioVolume Vol;
        }

        private static List<CachedSession> _sessions;
        private static long _sessionsAt = long.MinValue;

        /// <summary>Liste des sessions relue toutes les 6 s (énumérer est coûteux) ; entre-temps, seuls
        /// l'état, le volume et la sourdine des sessions connues sont lus (quelques microsecondes).</summary>
        private static List<CachedSession> CachedSessions()
        {
            long now = Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
            if (_sessions != null && now - _sessionsAt < 6000) return _sessions;
            _sessionsAt = now;
            var list = new List<CachedSession>();
            foreach (var en in SessionEnumerators())
            {
                en.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    if (en.GetSession(i, out var ctl) != 0 || ctl == null) continue;
                    if (!(ctl is IAudioSessionControl2 ctl2) || !(ctl is ISimpleAudioVolume vol)) continue;
                    if (ctl2.GetState(out int state) != 0 || state == 2) continue; // 2 = expirée
                    ctl2.GetProcessId(out uint pid);
                    (string proc, string name)? id = pid == 0 ? ("#system", "Sons système") : NameOf(pid);
                    if (id == null || id.Value.proc.Equals("audiodg", StringComparison.OrdinalIgnoreCase)) continue; // moteur audio de Windows
                    list.Add(new CachedSession { Proc = id.Value.proc, Name = id.Value.name, Ctl = ctl2, Vol = vol });
                }
            }
            return _sessions = list;
        }

        public static List<AppSession> Sessions()
        {
            var byProc = new Dictionary<string, AppSession>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in CachedSessions())
            {
                int state;
                float level;
                bool muted;
                try
                {
                    if (c.Ctl.GetState(out state) != 0 || state == 2) continue;
                    c.Vol.GetMasterVolume(out level);
                    c.Vol.GetMute(out muted);
                }
                catch (COMException) { _sessionsAt = long.MinValue; continue; }
                catch (InvalidComObjectException) { _sessionsAt = long.MinValue; continue; }
                if (!byProc.TryGetValue(c.Proc, out var s))
                    byProc[c.Proc] = s = new AppSession { Process = c.Proc, Name = c.Name, Volume = level, Muted = muted };
                s.Active |= state == 1;
                if (state == 1 && !s.ActiveSeen) { s.Volume = level; s.Muted = muted; s.ActiveSeen = true; } // la session qui joue fait foi
            }
            var list = new List<AppSession>(byProc.Values);
            list.Sort((a, b) => a.Process == "#system" ? 1 : b.Process == "#system" ? -1 : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }

        /// <summary>Sorties audio actives (casque, enceintes…) avec leur nom Windows.</summary>
        public static List<Output> Outputs()
        {
            var list = new List<Output>();
            var en = Enumerator();
            string def = null;
            if (en.GetDefaultAudioEndpoint(eRender, eConsole, out var d) == 0) d.GetId(out def);
            if (en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var coll) != 0 || coll == null) return list;
            coll.GetCount(out int n);
            for (int i = 0; i < n; i++)
            {
                if (coll.Item(i, out var dev) != 0 || dev == null) continue;
                dev.GetId(out string id);
                list.Add(new Output { Id = id, Name = FriendlyName(dev) ?? id, Default = id == def });
            }
            return list;
        }

        private static readonly Guid FriendlyNameKey = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");

        private static string FriendlyName(IMMDevice dev)
        {
            if (dev.OpenPropertyStore(0, out var store) != 0 || store == null) return null;
            var key = new PROPERTYKEY { fmtid = FriendlyNameKey, pid = 14 };
            var pv = new PROPVARIANT();
            try
            {
                if (store.GetValue(ref key, out pv) != 0 || pv.vt != 31) return null; // 31 = VT_LPWSTR
                return Marshal.PtrToStringUni(pv.p);
            }
            finally { PropVariantClear(ref pv); }
        }

        /// <summary>Change la sortie par défaut (tous rôles), comme le menu son de Windows.</summary>
        public static void SetDefaultOutput(string id)
        {
            if (!Outputs().Exists(o => o.Id == id)) throw new InvalidOperationException("sortie audio inconnue");
            var policy = (IPolicyConfig)new PolicyConfigClient();
            for (int role = 0; role < 3; role++) Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, role));
            InvalidateCache();
        }

        // ------------------------------------------------------------------ interop
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY { public Guid fmtid; public int pid; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p; public IntPtr p2; }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pv);

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }

        // Interface non documentée mais stable depuis Windows 7 (utilisée par SoundSwitch, EarTrumpet…)
        [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
        private class PolicyConfigClient { }

        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(IntPtr id, IntPtr format);
            [PreserveSig] int GetDeviceFormat(IntPtr id, int def, IntPtr format);
            [PreserveSig] int ResetDeviceFormat(IntPtr id);
            [PreserveSig] int SetDeviceFormat(IntPtr id, IntPtr endpointFormat, IntPtr mixFormat);
            [PreserveSig] int GetProcessingPeriod(IntPtr id, int def, IntPtr defaultPeriod, IntPtr minPeriod);
            [PreserveSig] int SetProcessingPeriod(IntPtr id, IntPtr period);
            [PreserveSig] int GetShareMode(IntPtr id, IntPtr mode);
            [PreserveSig] int SetShareMode(IntPtr id, IntPtr mode);
            [PreserveSig] int GetPropertyValue(IntPtr id, IntPtr key, IntPtr value);
            [PreserveSig] int SetPropertyValue(IntPtr id, IntPtr key, IntPtr value);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
            [PreserveSig] int SetEndpointVisibility(IntPtr id, int visible);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out int count);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            // IAudioSessionControl
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr name);
            [PreserveSig] int SetDisplayName(IntPtr name, ref Guid context);
            [PreserveSig] int GetIconPath(out IntPtr path);
            [PreserveSig] int SetIconPath(IntPtr path, ref Guid context);
            [PreserveSig] int GetGroupingParam(out Guid grouping);
            [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
            // IAudioSessionControl2
            [PreserveSig] int GetSessionIdentifier(out IntPtr id);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
            [PreserveSig] int GetProcessId(out uint pid);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid context);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
