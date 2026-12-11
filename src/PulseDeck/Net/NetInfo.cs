using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PulseDeck.Net
{
    /// <summary>Détection automatique des interfaces réseau locales (aucune IP codée en dur).</summary>
    public static class NetInfo
    {
        /// <summary>IP de l'interface de la route par défaut. Un connect() UDP n'envoie aucun paquet.</summary>
        public static string PrimaryLanIp()
        {
            foreach (var probe in new[] { "10.255.255.255", "192.168.255.255", "172.31.255.255" })
            {
                try
                {
                    using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                    {
                        s.Connect(IPAddress.Parse(probe), 1);
                        var ip = ((IPEndPoint)s.LocalEndPoint).Address;
                        if (Security.IsPrivate(ip) && !IPAddress.IsLoopback(ip)) return ip.ToString();
                    }
                }
                catch (SocketException) { }
            }
            return null;
        }

        /// <summary>Toutes les IPv4 privées des interfaces actives (interface principale en premier).</summary>
        public static List<string> PrivateIPv4Addresses()
        {
            var list = new List<string>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    var ip = ua.Address;
                    if (ip.AddressFamily == AddressFamily.InterNetwork && Security.IsPrivate(ip) && !IPAddress.IsLoopback(ip))
                        list.Add(ip.ToString());
                }
            }
            list = list.Distinct().ToList();
            var primary = PrimaryLanIp();
            if (primary != null && list.Remove(primary)) list.Insert(0, primary);
            return list;
        }

        public static List<string> BindAddresses(object setting, ICollection<string> allowedPublicAdapters = null, bool autoPhysical = false)
        {
            if (setting is List<object> explicitList) return explicitList.Select(x => x?.ToString()).Where(x => x != null).ToList();
            switch (setting as string)
            {
                case "loopback": return new List<string> { "127.0.0.1" };
                case "all": return new List<string> { "0.0.0.0" }; // déconseillé
                default:
                    var l = new List<string> { "127.0.0.1" };
                    // Interfaces en profil Public (Wi-Fi public, VPN…) exclues : ni le pare-feu ni l'utilisateur ne les considèrent sûres
                    // sauf les vraies cartes (Ethernet, Wi-Fi) en mode automatique, et celles que l'utilisateur a autorisées
                    var adapters = NetworkCategory.Adapters();
                    foreach (var ip in PrivateIPv4Addresses())
                    {
                        var adapter = adapters.FirstOrDefault(a => a.Ips.Contains(ip));
                        if (adapter?.Category == NetworkCategory.Public)
                        {
                            if (autoPhysical && adapter.Physical)
                                Core.Log.Info($"Interface {ip} ({adapter.Name}) en profil Public : carte physique, autorisée automatiquement");
                            else if (allowedPublicAdapters != null && allowedPublicAdapters.Contains(adapter.Id))
                                Core.Log.Info($"Interface {ip} ({adapter.Name}) en profil Public, autorisée par l'utilisateur");
                            else
                            {
                                Core.Log.Info($"Interface {ip} ({adapter.Name}) ignorée : réseau en profil Public (autorisez-la depuis l'icône PulseDeck → Réseaux publics)");
                                continue;
                            }
                        }
                        l.Add(ip);
                    }
                    return l;
            }
        }
    }
}
