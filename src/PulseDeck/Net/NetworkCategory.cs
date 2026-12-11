using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PulseDeck.Net
{
    /// <summary>Profil réseau Windows (Public / Privé / Domaine) de chaque adresse IPv4, via le
    /// Network List Manager (API COM user-mode). Sert à prévenir quand le pare-feu bloque le téléphone.</summary>
    public static class NetworkCategory
    {
        public const string Public = "public", Private = "private", Domain = "domain";

        public sealed class Adapter
        {
            public string Id, Name, Description, Category;
            /// <summary>Vraie carte réseau (Ethernet, Wi-Fi) : ni VPN, ni Hyper-V, ni Bluetooth.</summary>
            public bool Physical;
            public List<string> Ips = new List<string>();
        }

        /// <summary>IP -> catégorie. Vide si l'information est indisponible.</summary>
        public static Dictionary<string, string> ByIp()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var a in Adapters())
                foreach (var ip in a.Ips) result[ip] = a.Category;
            return result;
        }

        /// <summary>Cartes réseau actives ayant une IPv4, avec leur profil Windows (null si inconnu).</summary>
        public static List<Adapter> Adapters()
        {
            var result = new List<Adapter>();
            var byAdapter = new Dictionary<Guid, string>();
            var physical = PhysicalAdapterIds();
            INetworkListManager nlm = null;
            try
            {
                nlm = (INetworkListManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")));
                if (nlm.GetNetworkConnections(out var en) != 0 || en == null) return result;
                var one = new INetworkConnection[1];
                for (int guard = 0; guard < 64 && en.Next(1, one, out uint fetched) == 0 && fetched == 1; guard++)
                {
                    var conn = one[0];
                    try
                    {
                        if (conn.GetAdapterId(out Guid adapter) != 0) continue;
                        if (conn.GetNetwork(out var net) != 0 || net == null) continue;
                        if (net.GetCategory(out int cat) != 0) continue;
                        byAdapter[adapter] = cat == 1 ? Private : cat == 2 ? Domain : Public;
                    }
                    finally { Marshal.ReleaseComObject(conn); }
                }

                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var a = new Adapter { Id = nic.Id, Name = nic.Name, Description = nic.Description, Physical = physical.Contains(nic.Id) };
                    if (Guid.TryParse(nic.Id, out var id) && byAdapter.TryGetValue(id, out var category)) a.Category = category;
                    foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) a.Ips.Add(ua.Address.ToString());
                    if (a.Ips.Count > 0) result.Add(a);
                }
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException || ex is NetworkInformationException)
            {
                Core.Log.Debug("Profil réseau indisponible : " + ex.Message);
            }
            finally
            {
                if (nlm != null) Marshal.ReleaseComObject(nlm);
            }
            return result;
        }

        /// <summary>Cartes matérielles selon Windows (MSFT_NetAdapter : HardwareInterface et non Virtual),
        /// comme « Get-NetAdapter -Physical ».</summary>
        private static HashSet<string> PhysicalAdapterIds()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var searcher = new System.Management.ManagementObjectSearcher(@"root\StandardCimv2",
                    "SELECT InterfaceGuid, HardwareInterface, Virtual FROM MSFT_NetAdapter"))
                using (var results = searcher.Get())
                {
                    foreach (System.Management.ManagementObject o in results)
                        using (o)
                        {
                            if (o["HardwareInterface"] is bool hw && hw && !(o["Virtual"] is bool v && v) && o["InterfaceGuid"] is string g)
                                set.Add(g);
                        }
                }
            }
            catch (Exception ex) when (ex is System.Management.ManagementException || ex is COMException || ex is UnauthorizedAccessException)
            {
                Core.Log.Debug("Type de carte réseau indisponible : " + ex.Message);
            }
            return set;
        }

        [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INetworkListManager
        {
            [PreserveSig] int GetNetworks(int flags, [MarshalAs(UnmanagedType.IUnknown)] out object networks);
            [PreserveSig] int GetNetwork(Guid networkId, out INetwork network);
            [PreserveSig] int GetNetworkConnections(out IEnumNetworkConnections connections);
        }

        [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IEnumNetworkConnections
        {
            [PreserveSig] int get__NewEnum([MarshalAs(UnmanagedType.IUnknown)] out object enumerator);
            [PreserveSig] int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] INetworkConnection[] items, out uint fetched);
        }

        [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INetworkConnection
        {
            [PreserveSig] int GetNetwork(out INetwork network);
            [PreserveSig] int get_IsConnectedToInternet(out short connected);
            [PreserveSig] int get_IsConnected(out short connected);
            [PreserveSig] int GetConnectivity(out int connectivity);
            [PreserveSig] int GetConnectionId(out Guid id);
            [PreserveSig] int GetAdapterId(out Guid id);
        }

        [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INetwork
        {
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string name);
            [PreserveSig] int SetName([MarshalAs(UnmanagedType.BStr)] string name);
            [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.BStr)] out string description);
            [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
            [PreserveSig] int GetNetworkId(out Guid id);
            [PreserveSig] int GetDomainType(out int domainType);
            [PreserveSig] int GetNetworkConnections([MarshalAs(UnmanagedType.IUnknown)] out object connections);
            [PreserveSig] int GetTimeCreatedAndConnected(out uint lowCreated, out uint highCreated, out uint lowConnected, out uint highConnected);
            [PreserveSig] int get_IsConnectedToInternet(out short connected);
            [PreserveSig] int get_IsConnected(out short connected);
            [PreserveSig] int GetConnectivity(out int connectivity);
            [PreserveSig] int GetCategory(out int category);
        }
    }
}
