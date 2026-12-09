using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using PulseDeck.Core;

namespace PulseDeck.Sensors
{
    /// <summary>Description statique d'un GPU détecté via DXGI (aucun index codé en dur).</summary>
    public sealed class GpuDevice
    {
        /// <summary>Identifiant stable entre redémarrages : "vendor-device-subsys-ordinal".</summary>
        public string Id;
        /// <summary>LUID Windows (change à chaque démarrage) au format PDH : luid_0xHHHHHHHH_0xLLLLLLLL.</summary>
        public string Luid;
        public string Name;
        public uint VendorId, DeviceId, SubSysId;
        public string Vendor;
        public bool Integrated;
        public string IntegratedSource; // "DXCore" | "heuristique"
        public double DedicatedMb, SharedMb;
        public int Ordinal; // rang parmi les GPU identiques
        internal bool KnownToDxCore;

        public bool Matches(uint vendor, uint device, uint subsys) =>
            VendorId == vendor && DeviceId == device && (subsys == 0 || SubSysId == 0 || SubSysId == subsys);
    }

    /// <summary>Énumération des GPU via DXGI (+ DXCore pour iGPU/dGPU quand disponible).</summary>
    public static class GpuEnumerator
    {
        public const uint VendorNvidia = 0x10DE, VendorAmd = 0x1002, VendorAmdAlt = 0x1022, VendorIntel = 0x8086,
            VendorMicrosoft = 0x1414, VendorQualcomm = 0x5143;
        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        public static string VendorName(uint id)
        {
            switch (id)
            {
                case VendorNvidia: return "NVIDIA";
                case VendorAmd: case VendorAmdAlt: return "AMD";
                case VendorIntel: return "Intel";
                case VendorQualcomm: return "Qualcomm";
                default: return "0x" + id.ToString("X4");
            }
        }

        public static List<GpuDevice> Enumerate()
        {
            var list = new List<GpuDevice>();
            var iid = typeof(IDXGIFactory1).GUID;
            int hr = CreateDXGIFactory1(ref iid, out var factory);
            if (hr != 0 || factory == null) throw new InvalidOperationException($"CreateDXGIFactory1 0x{hr:X8}");
            IDXCoreAdapterFactory dxcore = TryCreateDxCore();
            try
            {
                for (uint i = 0; ; i++)
                {
                    if (factory.EnumAdapters1(i, out var adapter) != 0 || adapter == null) break;
                    try
                    {
                        if (adapter.GetDesc1(out var d) != 0) continue;
                        if ((d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue;   // Microsoft Basic Render Driver
                        if (d.VendorId == VendorMicrosoft) continue;
                        double dedicated = d.DedicatedVideoMemory.ToUInt64() / 1048576.0;
                        bool knownVendor = d.VendorId == VendorNvidia || d.VendorId == VendorAmd || d.VendorId == VendorAmdAlt
                                           || d.VendorId == VendorIntel || d.VendorId == VendorQualcomm;
                        if (!knownVendor && dedicated <= 0) continue;                // écrans virtuels / indirects
                        var gpu = new GpuDevice
                        {
                            Name = (d.Description ?? "").Trim(),
                            VendorId = d.VendorId,
                            DeviceId = d.DeviceId,
                            SubSysId = d.SubSysId,
                            Vendor = VendorName(d.VendorId),
                            DedicatedMb = dedicated,
                            SharedMb = d.SharedSystemMemory.ToUInt64() / 1048576.0,
                            Luid = $"luid_0x{(uint)d.LuidHigh:X8}_0x{d.LuidLow:X8}",
                        };
                        bool? integrated = dxcore != null ? QueryIntegrated(dxcore, d.LuidLow, d.LuidHigh, d.DedicatedVideoMemory.ToUInt64()) : null;
                        gpu.Integrated = integrated ?? GuessIntegrated(gpu);
                        gpu.IntegratedSource = integrated.HasValue ? "DXCore" : "heuristique";
                        // DXCore se trompe parfois (iGPU AMD à côté d'une Radeon dédiée) : moins de 1 Go de VRAM
                        // réservée et un nom d'iGPU ne laissent aucun doute
                        if (integrated == false && gpu.DedicatedMb < 1024 && GuessIntegrated(gpu))
                        {
                            gpu.Integrated = true;
                            gpu.IntegratedSource = "DXCore corrigé";
                        }
                        gpu.KnownToDxCore = integrated.HasValue;
                        Log.Debug($"DXGI : {gpu.Name} {gpu.Luid} ven=0x{d.VendorId:X4} dev=0x{d.DeviceId:X4} sub=0x{d.SubSysId:X8} vram={dedicated:0} Mo flags={d.Flags} dxcore={integrated?.ToString() ?? "-"}");
                        if (list.Any(g => g.Luid == gpu.Luid)) continue;
                        list.Add(gpu);
                    }
                    finally { Marshal.ReleaseComObject(adapter); }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
                if (dxcore != null) Marshal.ReleaseComObject(dxcore);
            }

            // Doublons : certains pilotes d'écran virtuel (IDD) ré-exposent un GPU physique sous un
            // second LUID. Si DXCore connaît une copie et pas l'autre, la copie inconnue est retirée.
            if (dxcore != null || list.Any(g => g.KnownToDxCore))
            {
                list.RemoveAll(g => !g.KnownToDxCore && list.Any(o => o != g && o.KnownToDxCore
                    && o.VendorId == g.VendorId && o.DeviceId == g.DeviceId && o.SubSysId == g.SubSysId));
            }

            foreach (var group in list.GroupBy(g => (g.VendorId, g.DeviceId, g.SubSysId)))
            {
                int n = 0;
                foreach (var g in group)
                {
                    g.Ordinal = n++;
                    g.Id = string.Format(CultureInfo.InvariantCulture, "{0:x4}-{1:x4}-{2:x8}-{3}", g.VendorId, g.DeviceId, g.SubSysId, g.Ordinal);
                }
            }
            return list;
        }

        /// <summary>GPU par défaut : le dédié avec le plus de VRAM, sinon le premier.</summary>
        public static GpuDevice PickDefault(IList<GpuDevice> gpus) =>
            gpus.Where(g => !g.Integrated).OrderByDescending(g => g.DedicatedMb).FirstOrDefault() ?? gpus.FirstOrDefault();

        private static bool GuessIntegrated(GpuDevice g)
        {
            string n = g.Name.ToUpperInvariant();
            if (g.VendorId == VendorNvidia) return false;
            if (g.VendorId == VendorIntel) return !(n.Contains("ARC") && g.DedicatedMb >= 2048);
            if (g.VendorId == VendorAmd || g.VendorId == VendorAmdAlt)
                return g.DedicatedMb <= 2048 && !n.Contains(" RX ") && !n.Contains("PRO W") && !n.Contains("FIREPRO");
            return g.DedicatedMb < 1024;
        }

        // ------------------------------------------------------------------ DXCore
        private static IDXCoreAdapterFactory TryCreateDxCore()
        {
            try
            {
                var iid = typeof(IDXCoreAdapterFactory).GUID;
                return DXCoreCreateAdapterFactory(ref iid, out var f) == 0 ? f : null;
            }
            catch (DllNotFoundException) { return null; }     // Windows 10 < 2004
            catch (EntryPointNotFoundException) { return null; }
        }

        private const uint DXCoreProp_DedicatedAdapterMemory = 7;
        private const uint DXCoreProp_IsIntegrated = 12;

        private static bool? QueryIntegrated(IDXCoreAdapterFactory f, uint luidLow, int luidHigh, ulong dxgiDedicated)
        {
            IDXCoreAdapter adapter = null;
            try
            {
                var luid = new LUID { Low = luidLow, High = luidHigh };
                var iid = typeof(IDXCoreAdapter).GUID;
                if (f.GetAdapterByLuid(ref luid, ref iid, out adapter) != 0 || adapter == null) return null;
                if (!adapter.IsPropertySupported(DXCoreProp_IsIntegrated)) return null;
                // Contrôle de cohérence : la VRAM DXCore doit égaler celle de DXGI
                var mem = Marshal.AllocHGlobal(8);
                try
                {
                    if (adapter.GetProperty(DXCoreProp_DedicatedAdapterMemory, (UIntPtr)8, mem) != 0) return null;
                    if ((ulong)Marshal.ReadInt64(mem) != dxgiDedicated) return null;
                    Marshal.WriteByte(mem, 0);
                    if (adapter.GetProperty(DXCoreProp_IsIntegrated, (UIntPtr)1, mem) != 0) return null;
                    return Marshal.ReadByte(mem) != 0;
                }
                finally { Marshal.FreeHGlobal(mem); }
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException)
            {
                Log.Debug("DXCore : " + ex.Message);
                return null;
            }
            finally { if (adapter != null) Marshal.ReleaseComObject(adapter); }
        }

        // ------------------------------------------------------------------ interop
        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

        [DllImport("dxcore.dll")]
        private static extern int DXCoreCreateAdapterFactory(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXCoreAdapterFactory factory);

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;
        }

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            [PreserveSig] int SetPrivateData(ref Guid name, uint size, IntPtr data);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint size, IntPtr data);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            [PreserveSig] int EnumAdapters(uint index, out IntPtr adapter);
            [PreserveSig] int MakeWindowAssociation(IntPtr hwnd, uint flags);
            [PreserveSig] int GetWindowAssociation(out IntPtr hwnd);
            [PreserveSig] int CreateSwapChain(IntPtr device, IntPtr desc, out IntPtr swapChain);
            [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr adapter);
            [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 adapter);
            [PreserveSig] int IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            [PreserveSig] int SetPrivateData(ref Guid name, uint size, IntPtr data);
            [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
            [PreserveSig] int GetPrivateData(ref Guid name, ref uint size, IntPtr data);
            [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
            [PreserveSig] int EnumOutputs(uint index, out IntPtr output);
            [PreserveSig] int GetDesc(IntPtr desc);
            [PreserveSig] int CheckInterfaceSupport(ref Guid name, out long umdVersion);
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
        }

        [ComImport, Guid("78ee5945-c36e-4b13-a669-005dd11c0f06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXCoreAdapterFactory
        {
            [PreserveSig] int CreateAdapterList(uint numAttributes, IntPtr filterAttributes, ref Guid riid, out IntPtr list);
            [PreserveSig] int GetAdapterByLuid(ref LUID luid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXCoreAdapter adapter);
        }

        [ComImport, Guid("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXCoreAdapter
        {
            [PreserveSig] [return: MarshalAs(UnmanagedType.U1)] bool IsValid();
            [PreserveSig] [return: MarshalAs(UnmanagedType.U1)] bool IsAttributeSupported(ref Guid attribute);
            [PreserveSig] [return: MarshalAs(UnmanagedType.U1)] bool IsPropertySupported(uint property);
            [PreserveSig] int GetProperty(uint property, UIntPtr bufferSize, IntPtr buffer);
        }
    }
}
