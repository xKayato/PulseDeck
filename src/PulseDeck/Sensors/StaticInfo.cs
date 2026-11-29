using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PulseDeck.Core;
using PulseDeck.Native;

namespace PulseDeck.Sensors
{
    /// <summary>Informations matérielles lues UNE SEULE FOIS au démarrage (aucun polling).
    /// RAM MT/s lue dans la table SMBIOS du firmware (plus léger que WMI, sans admin).</summary>
    public sealed class StaticInfo
    {
        public string CpuName = "CPU";
        public int CpuCores;
        public int CpuThreads = Environment.ProcessorCount;
        public double? CpuBaseMhz;
        public double? RamSpeedMts;
        public int RamModules;
        public double? RamInstalledGb;

        public static StaticInfo Read()
        {
            var s = new StaticInfo();
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (key?.GetValue("ProcessorNameString") is string name) s.CpuName = CollapseSpaces(name);
                    if (key?.GetValue("~MHz") is int mhz && mhz > 0) s.CpuBaseMhz = mhz;
                }
            }
            catch (Exception ex) { Log.Debug("Registre CPU : " + ex.Message); }
            s.CpuCores = CountPhysicalCores();
            try { ReadSmbiosMemory(s); }
            catch (Exception ex) { Log.Debug("SMBIOS : " + ex.Message); }
            Log.Info($"Matériel : {s.CpuName} ({s.CpuCores}C/{s.CpuThreads}T), RAM {s.RamInstalledGb} Go @ {s.RamSpeedMts} MT/s ({s.RamModules} barrette(s))");
            return s;
        }

        private static string CollapseSpaces(string v)
        {
            v = v.Trim();
            while (v.Contains("  ")) v = v.Replace("  ", " ");
            return v;
        }

        private static int CountPhysicalCores()
        {
            uint len = 0;
            Win32.GetLogicalProcessorInformation(IntPtr.Zero, ref len);
            if (len == 0) return 0;
            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!Win32.GetLogicalProcessorInformation(buf, ref len)) return 0;
                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION : ULONG_PTR mask, int relationship, union 16 octets
                int size = IntPtr.Size + 4 + 4 + 16;
                if (IntPtr.Size == 4) size = 24;
                int cores = 0;
                for (int off = 0; off + size <= len; off += size)
                {
                    int relationship = Marshal.ReadInt32(buf, off + IntPtr.Size);
                    if (relationship == 0) cores++; // RelationProcessorCore
                }
                return cores;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        private static void ReadSmbiosMemory(StaticInfo s)
        {
            const uint RSMB = 0x52534D42; // 'RSMB'
            uint size = Win32.GetSystemFirmwareTable(RSMB, 0, null, 0);
            if (size == 0) return;
            var buf = new byte[size];
            if (Win32.GetSystemFirmwareTable(RSMB, 0, buf, size) == 0) return;
            int tableLen = BitConverter.ToInt32(buf, 4);
            int p = 8, end = Math.Min(buf.Length, 8 + tableLen);
            double maxSpeed = 0, totalMb = 0;
            while (p + 4 <= end)
            {
                byte type = buf[p];
                byte len = buf[p + 1];
                if (len < 4 || p + len > end) break;
                if (type == 17 && len >= 0x17)
                {
                    int sizeField = BitConverter.ToUInt16(buf, p + 0x0C);
                    if (sizeField != 0 && sizeField != 0xFFFF)
                    {
                        double mb;
                        if (sizeField == 0x7FFF && len >= 0x20) mb = BitConverter.ToUInt32(buf, p + 0x1C) & 0x7FFFFFFF;
                        else mb = (sizeField & 0x8000) != 0 ? (sizeField & 0x7FFF) / 1024.0 : sizeField;
                        totalMb += mb;
                        s.RamModules++;
                        double speed = BitConverter.ToUInt16(buf, p + 0x15);
                        if (speed == 0xFFFF && len >= 0x58) speed = BitConverter.ToUInt32(buf, p + 0x54);
                        if (len >= 0x22)
                        {
                            double configured = BitConverter.ToUInt16(buf, p + 0x20);
                            if (configured == 0xFFFF && len >= 0x5C) configured = BitConverter.ToUInt32(buf, p + 0x58);
                            if (configured > 0) speed = configured;
                        }
                        if (speed > maxSpeed) maxSpeed = speed;
                    }
                }
                if (type == 127) break; // fin de table
                // sauter la zone de chaînes (terminée par double \0)
                int q = p + len;
                while (q + 1 < end && !(buf[q] == 0 && buf[q + 1] == 0)) q++;
                p = q + 2;
            }
            if (maxSpeed > 0) s.RamSpeedMts = maxSpeed;
            if (totalMb > 0) s.RamInstalledGb = Math.Round(totalMb / 1024.0, 1);
        }
    }
}
