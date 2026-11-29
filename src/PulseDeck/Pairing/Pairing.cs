using System;
using System.Collections.Generic;
using System.Linq;
using PulseDeck.Net;

namespace PulseDeck.Pairing
{
    /// <summary>Liens d'appairage téléphone : http://IP-LAN:port/auth?token=… (une entrée par interface).</summary>
    public static class PairingLinks
    {
        public sealed class Link
        {
            public string Ip;
            public string Url;          // avec token : à n'afficher que sur le PC
            public string PublicUrl;    // sans token : à saisir à la main + PIN
        }

        public static List<Link> Build(PulseApp app)
        {
            var ips = app.BoundAddresses.Where(a => a != "127.0.0.1" && a != "0.0.0.0").ToList();
            if (ips.Count == 0 || app.BoundAddresses.Contains("0.0.0.0")) ips = NetInfo.PrivateIPv4Addresses();
            return ips.Select(ip => new Link
            {
                Ip = ip,
                Url = $"http://{ip}:{app.Port}/auth?token={Uri.EscapeDataString(app.Config.Token)}",
                PublicUrl = $"http://{ip}:{app.Port}/dashboard",
            }).ToList();
        }
    }
}
