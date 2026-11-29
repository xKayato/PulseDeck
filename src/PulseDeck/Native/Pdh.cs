using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PulseDeck.Native
{
    /// <summary>Compteurs de performance Windows (PDH) natifs, sans System.Diagnostics.PerformanceCounter
    /// (plus léger, supporte les jokers d'instance).</summary>
    internal sealed class PdhQuery : IDisposable
    {
        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const uint PDH_FMT_NOCAP100 = 0x00008000;
        private const int PDH_MORE_DATA = unchecked((int)0x800007D2);
        private const uint PDH_CSTATUS_VALID_DATA = 0;
        private const uint PDH_CSTATUS_NEW_DATA = 1;

        [StructLayout(LayoutKind.Explicit)]
        private struct PDH_FMT_COUNTERVALUE
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double DoubleValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern int PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

        [DllImport("pdh.dll")]
        private static extern int PdhCloseQuery(IntPtr query);

        private IntPtr _query;
        private IntPtr _buffer = IntPtr.Zero;
        private uint _bufferSize;

        public PdhQuery()
        {
            int rc = PdhOpenQuery(null, IntPtr.Zero, out _query);
            if (rc != 0) throw new InvalidOperationException($"PdhOpenQuery 0x{rc:X8}");
        }

        /// <summary>Ajoute un compteur (chemin anglais, indépendant de la langue de Windows).</summary>
        public IntPtr Add(string englishPath)
        {
            int rc = PdhAddEnglishCounter(_query, englishPath, IntPtr.Zero, out IntPtr counter);
            if (rc != 0) throw new InvalidOperationException($"Compteur indisponible {englishPath} (0x{rc:X8})");
            return counter;
        }

        public bool Collect() => PdhCollectQueryData(_query) == 0;

        public double? Value(IntPtr counter)
        {
            int rc = PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v);
            if (rc != 0 || (v.CStatus != PDH_CSTATUS_VALID_DATA && v.CStatus != PDH_CSTATUS_NEW_DATA)) return null;
            return v.DoubleValue;
        }

        /// <summary>Valeurs de toutes les instances d'un compteur à joker. Appelle onItem(nom, valeur).</summary>
        public int ForEach(IntPtr counter, Action<string, double> onItem)
        {
            uint size = _bufferSize;
            int rc = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, _buffer);
            if (rc == PDH_MORE_DATA)
            {
                if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                _bufferSize = size + 4096;
                _buffer = Marshal.AllocHGlobal((int)_bufferSize);
                size = _bufferSize;
                rc = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, _buffer);
            }
            if (rc != 0) return 0;
            // PDH_FMT_COUNTERVALUE_ITEM_W { LPWSTR szName; PDH_FMT_COUNTERVALUE (aligné sur 8) }
            const int itemSize = 24, statusOffset = 8, valueOffset = 16;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = _buffer + i * itemSize;
                uint status = (uint)Marshal.ReadInt32(item, statusOffset);
                if (status != PDH_CSTATUS_VALID_DATA && status != PDH_CSTATUS_NEW_DATA) continue;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, valueOffset));
                onItem(name, value);
            }
            return (int)count;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
            if (_buffer != IntPtr.Zero) { Marshal.FreeHGlobal(_buffer); _buffer = IntPtr.Zero; }
        }
    }
}
