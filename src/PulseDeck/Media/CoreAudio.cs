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
            lock (CacheGate) _cacheAt = long.MinValue;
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
            var dev = Default(eRender, eConsole);
            if (dev == null) return result;
            var mgr = Activate<IAudioSessionManager2>(dev);
            Marshal.ThrowExceptionForHR(mgr.GetSessionEnumerator(out var en));
            en.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (en.GetSession(i, out var ctl) != 0 || ctl == null) continue;
                var ctl2 = ctl as IAudioSessionControl2;
                if (ctl2 == null || ctl2.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                string name;
                try { using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName; }
                catch (ArgumentException) { continue; }
                catch (InvalidOperationException) { continue; }
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase) && ctl is ISimpleAudioVolume vol) result.Add(vol);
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

        // ------------------------------------------------------------------ interop
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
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
