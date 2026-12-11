using System;
using System.Collections;
using System.Reflection;
using PulseDeck.Core;

namespace PulseDeck.Net
{
    /// <summary>Lecture (sans droits administrateur) des règles du Pare-feu Windows qui concernent PulseDeck,
    /// via l'API COM HNetCfg.FwPolicy2. Sert uniquement à prévenir l'utilisateur ; rien n'est modifié ici.</summary>
    public static class FirewallCheck
    {
        private const int ProfilePublic = 4, ActionBlock = 0;

        /// <summary>Une règle active bloque-t-elle cet exécutable sur le profil Public ?</summary>
        public static bool BlocksPublic(string exePath)
        {
            object policy = null;
            try
            {
                var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
                if (type == null) return false;
                policy = Activator.CreateInstance(type);
                var rules = type.InvokeMember("Rules", BindingFlags.GetProperty, null, policy, null) as IEnumerable;
                if (rules == null) return false;
                foreach (var rule in rules)
                {
                    var t = rule.GetType();
                    object Get(string name) => t.InvokeMember(name, BindingFlags.GetProperty, null, rule, null);
                    if (!(Get("Enabled") is bool enabled) || !enabled) continue;
                    if (!(Get("Action") is int action) || action != ActionBlock) continue;
                    if (!(Get("Profiles") is int profiles) || (profiles & ProfilePublic) == 0) continue;
                    if (Get("Direction") is int dir && dir != 1) continue; // 1 = entrant
                    if (string.Equals(Get("ApplicationName") as string, exePath, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is TargetInvocationException || ex is InvalidCastException)
            {
                Log.Debug("Pare-feu illisible : " + ex.GetBaseException().Message);
                return false;
            }
            finally
            {
                if (policy != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(policy);
            }
        }
    }
}
