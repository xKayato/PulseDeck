namespace PulseDeck.Core
{
    /// <summary>Mode test (« --safe-actions ») : toutes les requêtes sont validées normalement, mais aucune
    /// action n'a d'effet sur le PC (touches, média, volume, micro, sortie audio, lancement d'applis,
    /// OBS, Discord, boîtes de dialogue). Sert aux audits de sécurité et tests automatisés.</summary>
    public static class SafeMode
    {
        public static bool On;
    }
}
