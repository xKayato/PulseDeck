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
            public string Category;     // public | private | domain | null (inconnu)
            public bool PublicAllowed;
            public bool IsPublic => Category == NetworkCategory.Public && !PublicAllowed;
        }

        public const string PublicWarning =
            "Ce réseau est en profil « Public » : le pare-feu bloque le téléphone. S'il s'agit de votre réseau " +
            "domestique, passez-le en « Privé » (Paramètres → Réseau et Internet → votre connexion → Type de profil réseau), " +
            "ou autorisez-le : icône PulseDeck → Réseaux en profil Public.";

        public static List<Link> Build(PulseApp app)
        {
            var ips = app.BoundAddresses.Where(a => a != "127.0.0.1" && a != "0.0.0.0").ToList();
            if (ips.Count == 0 || app.BoundAddresses.Contains("0.0.0.0")) ips = NetInfo.PrivateIPv4Addresses();
            var adapters = NetworkCategory.Adapters();
            var allowed = app.AllowedPublicAdapters();
            var links = ips.Select(ip =>
            {
                var a = adapters.FirstOrDefault(x => x.Ips.Contains(ip));
                return new Link
                {
                    Ip = ip,
                    Url = $"http://{ip}:{app.Port}/auth?token={Uri.EscapeDataString(app.Config.Token)}",
                    PublicUrl = $"http://{ip}:{app.Port}/dashboard",
                    Category = a?.Category,
                    PublicAllowed = a != null && allowed.Contains(a.Id) && app.BoundAddresses.Contains(ip),
                };
            }).ToList();
            // Les réseaux privés d'abord (ce sont ceux que le téléphone peut joindre)
            return links.OrderBy(l => l.IsPublic ? 1 : 0).ToList();
        }
    }
}
