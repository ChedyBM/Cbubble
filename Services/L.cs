using System.Globalization;

namespace Cbubble.Services;

/// <summary>Tiny two-language (English / French) string table for the UI.</summary>
public static class L
{
    /// <summary>"en" or "fr". Changed from the settings menu; the UI re-renders live.</summary>
    public static string Lang { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr" ? "fr" : "en";

    private static readonly CultureInfo Fr = new("fr-FR"), En = new("en-US");
    /// <summary>The culture to format dates in for the current language.</summary>
    public static CultureInfo Culture => Lang == "fr" ? Fr : En;

    /// <summary>Raised when the language changes so open windows can re-apply their strings.</summary>
    public static event Action? Changed;

    public static void Set(string lang)
    {
        lang = lang == "fr" ? "fr" : "en";
        if (lang == Lang) return;
        Lang = lang;
        Changed?.Invoke();
    }

    private static readonly Dictionary<string, (string en, string fr)> S = new()
    {
        ["today"]       = ("Today on this PC", "Aujourd'hui sur ce PC"),
        ["replies"]     = ("Replies", "Réponses"),
        ["input"]       = ("Input", "Entrée"),
        ["output"]      = ("Output", "Sortie"),
        ["cached"]      = ("Cached", "Cache"),
        ["sessions"]    = ("Sessions", "Sessions"),
        ["agents"]      = ("Agents", "Agents"),
        ["running"]     = ("running", "actifs"),
        ["no_session"]  = ("No Claude Code session is open.", "Aucune session Claude Code ouverte."),
        ["no_agents"]   = ("Nothing to show for this session yet.", "Rien à afficher pour cette session."),
        ["no_activity"] = ("No activity recorded yet.", "Aucune activité pour l'instant."),
        ["refresh"]     = ("Refresh", "Actualiser"),
        ["startwin"]    = ("Start with Windows", "Démarrer avec Windows"),
        ["startwin_on"] = ("✓ Starts with Windows", "✓ Démarre avec Windows"),
        ["quit"]        = ("Quit", "Quitter"),
        ["close"]       = ("Close", "Fermer"),
        ["loading"]     = ("Loading usage…", "Chargement de l'usage…"),
        ["waiting"]     = ("waiting for data", "en attente de données"),
        ["updated"]     = ("updated", "mis à jour"),
        ["plan"]        = ("plan", "forfait"),
        ["usage"]       = ("Usage", "Usage"),

        // Settings menu
        ["m_style"]     = ("Widget style", "Style du widget"),
        ["m_wtheme"]    = ("Widget theme", "Thème du widget"),
        ["m_ptheme"]    = ("Menu theme", "Thème du menu"),
        ["m_lang"]      = ("Language", "Langue"),
        ["settings"]    = ("Settings", "Réglages"),
        ["gauge"]       = ("Gauge", "Jauge"),
        ["strip"]       = ("2 rows", "2 lignes"),
        ["th_light"]    = ("Light", "Clair"),
        ["th_dark"]     = ("Dark", "Sombre"),
        ["th_auto"]     = ("Auto", "Auto"),
        ["th_contrast"] = ("Contrast", "Contraste"),
        ["th_follow"]   = ("Follow", "Suivre"),
        ["show_widget"] = ("Show in the widget", "Afficher dans le widget"),

        // Tray
        ["tray_open"]   = ("Open Cbubble", "Ouvrir Cbubble"),
        ["tray_update"] = ("Check for updates", "Rechercher les mises à jour"),

        // Update banner / balloon
        ["upd_avail"]   = ("Version {0} available", "Version {0} disponible"),
        ["upd_have"]    = ("You have {0}. Click to install.", "Vous avez la {0}. Cliquez pour installer."),
        ["upd_install"] = ("Install", "Installer"),
        ["upd_working"] = ("Updating…", "Mise à jour en cours…"),
        ["upd_progress"]= ("Downloading then installing — the app will restart.",
                           "Téléchargement puis installation — l'app va redémarrer."),
        ["upd_balloon"] = ("Version {0} available — click to install.",
                           "Version {0} disponible — cliquez pour l'installer."),
        ["upd_fail"]    = ("Update download failed. Try again later.",
                           "Échec du téléchargement de la mise à jour. Réessayez plus tard."),

        // Agent states
        ["st_working"]  = ("Working", "En cours"),
        ["st_idle"]     = ("Idle", "Inactif"),
        ["st_running"]  = ("Running", "En cours"),
        ["st_done"]     = ("Done", "Terminé"),
        ["st_stopped"]  = ("Stopped", "Arrêté"),
        ["main_agent"]  = ("Main agent", "Agent principal"),

        // Reset / countdown
        ["no_reset"]    = ("No reset scheduled", "Aucune réinitialisation prévue"),
        ["reset_now"]   = ("Resetting now", "Réinitialisation en cours"),
        ["resets_in"]   = ("Resets in {0} · {1}", "Réinitialisation dans {0} · {1}"),
        ["as_of"]       = ("as of {0}", "à {0}"),
        ["t_now"]       = ("now", "maintenant"),

        // Usage limit labels
        ["lim_5h"]      = ("Current session · 5 hours", "Session en cours · 5 heures"),
        ["lim_7d"]      = ("This week · all models", "Cette semaine · tous les modèles"),
        ["lim_week"]    = ("This week · {0}", "Cette semaine · {0}"),

        // Usage sources
        ["src_headers"] = ("reply headers", "en-têtes de réponse"),
        ["src_service"] = ("usage service", "service d'usage"),
        ["src_status"]  = ("status line", "ligne d'état"),
    };

    public static string T(string key) =>
        S.TryGetValue(key, out var v) ? (Lang == "fr" ? v.fr : v.en) : key;

    public static string T(string key, params object[] args) => string.Format(T(key), args);

    /// <summary>Localize a usage source name that may arrive in English from the service.</summary>
    public static string Source(string s) => s switch
    {
        "reply headers" => T("src_headers"),
        "usage service" => T("src_service"),
        "status line" => T("src_status"),
        _ => s,
    };
}
