using System.Windows;
using System.Windows.Threading;
using Cbubble.Services;

namespace Cbubble;

public partial class App : Application
{
    private Mutex? _single;
    private DispatcherTimer? _usageTimer;
    private DispatcherTimer? _watchTimer;
    private DispatcherTimer? _updateTimer;
    private BarWindow? _bar;
    private System.Windows.Forms.NotifyIcon? _tray;
    private System.Windows.Forms.ToolStripItem? _trayOpen, _trayUpdate, _trayQuit;
    private bool _checking;
    private HashSet<string> _busy = new();
    private static readonly TimeSpan MinBetweenCalls = TimeSpan.FromMinutes(1);
    private static DateTime _lastUsageCall = DateTime.MinValue;
    private bool _idleSeen;

    public static UsageService Usage { get; } = new();
    public static SessionService Sessions { get; } = new();

    /// <summary>The latest usage reading; raised on the UI thread.</summary>
    public static event Action<UsageSnapshot>? UsageChanged;
    public static UsageSnapshot Snapshot { get; private set; } = new();

    /// <summary>--offline: never read the sign-in token or call the usage service (UI testing).</summary>
    public static bool Offline { get; private set; }

    private const string SettingsKey = @"Software\Cbubble";

    /// <summary>The taskbar widget's style: "gauge" (round dial, one metric) or "strip" (two rows).</summary>
    public static string WidgetStyle { get; private set; } = "gauge";

    /// <summary>Which limit the gauge shows (its key). Chosen in the card, kept across runs.</summary>
    public static string GaugeKey { get; private set; } = "five_hour";

    /// <summary>Which two limits the two-row strip shows (their keys), in order.</summary>
    public static List<string> StripKeys { get; private set; } = new() { "five_hour", "seven_day" };

    /// <summary>Widget look: "light" marks, "dark" marks, "auto" (follow the taskbar), "contrast" (pill).</summary>
    public static string WidgetTheme { get; private set; } = "light";
    /// <summary>Card look: "dark", "light", or "follow" (match the widget).</summary>
    public static string PopupTheme { get; private set; } = "dark";

    private static void LoadSettings()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (k?.GetValue("Gauge") is string g && g.Length > 0) GaugeKey = g;
            if (k?.GetValue("Style") is string s && (s == "gauge" || s == "strip")) WidgetStyle = s;
            if (k?.GetValue("Strip") is string st && st.Length > 0)
            {
                var keys = st.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (keys.Count > 0) StripKeys = keys.Take(2).ToList();
            }
            if (k?.GetValue("WTheme") is string w && (w is "light" or "dark")) WidgetTheme = w;
            if (k?.GetValue("PTheme") is string p && (p is "dark" or "light")) PopupTheme = p;
            if (k?.GetValue("Lang") is string lg && (lg is "en" or "fr")) L.Lang = lg;
        }
        catch { }
    }

    /// <summary>Change the UI language ("en"/"fr"), remember it, and re-render everything live.</summary>
    public static void SetLang(string lang)
    {
        if (lang == L.Lang) return;
        L.Set(lang);
        SaveSetting("Lang", lang);
        UsageChanged?.Invoke(Snapshot);
    }

    /// <summary>Change the widget's theme, remember it, re-theme the card (follow) and redraw.</summary>
    public static void SetWidgetTheme(string theme)
    {
        if (theme == WidgetTheme || theme is not ("light" or "dark")) return;
        WidgetTheme = theme;
        SaveSetting("WTheme", theme);
        ApplyPopupTheme();
        UsageChanged?.Invoke(Snapshot);
    }

    /// <summary>Change the card's theme, remember it, and re-theme the card live.</summary>
    public static void SetPopupTheme(string theme)
    {
        if (theme == PopupTheme || theme is not ("dark" or "light")) return;
        PopupTheme = theme;
        SaveSetting("PTheme", theme);
        ApplyPopupTheme();
    }

    /// <summary>Is the Windows taskbar on the light theme right now?</summary>
    public static bool TaskbarLight()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    /// <summary>Should the widget draw dark marks (for a light taskbar)?</summary>
    public static bool WidgetMarksDark() => WidgetTheme == "dark";

    public static bool WidgetContrast() => false;

    /// <summary>Should the card use the light theme?</summary>
    public static bool PopupLight() => PopupTheme == "light";

    /// <summary>Repaint the card's shared brushes for the resolved light/dark theme (live).</summary>
    public static void ApplyPopupTheme()
    {
        var light = PopupLight();
        var r = Current.Resources;
        // The resources are DynamicResource-bound; replacing the entry re-themes every user, even
        // though WPF froze the original brushes.
        void Set(string key, string hex) =>
            r[key] = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        Set("Card",  light ? "#FBF7F0" : "#1B1B1D");
        Set("Panel", light ? "#EFE8DC" : "#272729");
        Set("Edge",  light ? "#22000000" : "#18FFFFFF");
        Set("Text",  light ? "#201C17" : "#F6EEE3");
        Set("Text2", light ? "#6F695F" : "#9C978F");
        Set("Text3", light ? "#9A948B" : "#6F6A63");
        Set("Track", light ? "#D8D1C4" : "#3A3A3D");
        Set("Hover", light ? "#14000000" : "#12FFFFFF");
        Set("Thumb", light ? "#44000000" : "#40FFFFFF");
        Ui.SetChip(light);
    }

    private static void SaveSetting(string name, string value)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SettingsKey);
            k?.SetValue(name, value);
        }
        catch { }
    }

    /// <summary>Switch the widget style (gauge / two-row strip), remember it, and redraw.</summary>
    public static void SetWidgetStyle(string style)
    {
        if (style == WidgetStyle || (style != "gauge" && style != "strip")) return;
        WidgetStyle = style;
        SaveSetting("Style", style);
        UsageChanged?.Invoke(Snapshot);
    }

    /// <summary>Change the gauge's single limit, remember it, and redraw the widget and the card.</summary>
    public static void SetGaugeKey(string key)
    {
        if (key == GaugeKey || key.Length == 0) return;
        GaugeKey = key;
        SaveSetting("Gauge", key);
        UsageChanged?.Invoke(Snapshot);
    }

    /// <summary>Add or remove a limit from the two-row strip (one or two, in click order).</summary>
    public static void ToggleStripKey(string key)
    {
        if (key.Length == 0) return;
        var keys = new List<string>(StripKeys);
        if (keys.Contains(key))
        {
            if (keys.Count > 1) keys.Remove(key); // always keep at least one row
        }
        else
        {
            keys.Add(key);
            while (keys.Count > 2) keys.RemoveAt(0); // at most two rows
        }
        StripKeys = keys;
        SaveSetting("Strip", string.Join(",", keys));
        UsageChanged?.Invoke(Snapshot);
    }

    /// <summary>
    /// Claude is in use right now: a Claude Desktop window is open, or a Claude Code terminal
    /// session is running. While it isn't, the strip is hidden and nothing is read or sent —
    /// Cbubble itself keeps running in the background (tray icon) and waits.
    /// </summary>
    public static bool ClaudeOpen { get; private set; }

    /// <summary>A Claude Code session is working right now (at least one is busy). The gauge shows
    /// its percentage in green while this holds.</summary>
    public static bool SessionActive { get; private set; }

    /// <summary>A newer release is available (null until one is found). Shown in the card and the tray.</summary>
    public static UpdateInfo? UpdateAvailable { get; private set; }
    /// <summary>An update download/install is under way.</summary>
    public static bool Updating { get; private set; }
    /// <summary>Raised when an update is first found.</summary>
    public static event Action? UpdateFound;
    /// <summary>Raised when the update install starts or fails (so the card can reflect it).</summary>
    public static event Action? UpdateStateChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, "Cbubble.SingleInstance", out var first);
        if (!first)
        {
            Shutdown();
            return;
        }

        // A background widget: closing its card or hiding its strip must never quit it. Only the
        // tray menu's Quit (or the card's Quit button) shuts it down.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        Offline = e.Args.Contains("--offline");
        LoadSettings();
        ApplyPopupTheme();
        _bar = new BarWindow();
        SetupTray();

        // No polling: usage is asked when a session finishes working (WatchAsync). This tick only
        // catches up on a usage-service call that was due too soon after the previous one, and
        // otherwise redraws the countdowns ("2h" becomes "1h") without calling anyone.
        _usageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _usageTimer.Tick += (_, _) =>
        {
            if (!Offline && Usage.ServiceDue) _ = RefreshUsageAsync();
            else UsageChanged?.Invoke(Snapshot);
        };

        _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _watchTimer.Tick += (_, _) => _ = WatchAsync();
        _watchTimer.Start();

        SetClaudeOpen(Sessions.ClaudePresent());
        // --open / --feed: start with the card (and the first agent's feed) open, for screenshots.
        if (ClaudeOpen && (e.Args.Contains("--open") || e.Args.Contains("--feed")))
            _bar.OpenDetails(e.Args.Contains("--feed"));

        // Offer updates from GitHub: check shortly after start, then every 6 hours.
        if (!Offline)
        {
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
            _updateTimer.Tick += (_, _) => _ = CheckUpdatesAsync();
            _updateTimer.Start();
            _ = CheckUpdatesAsync();
        }
    }

    private async Task CheckUpdatesAsync()
    {
        if (UpdateAvailable is not null) return;
        // CBUBBLE_FAKE_UPDATE=<version>: show the banner without a real release (UI testing).
        var info = Environment.GetEnvironmentVariable("CBUBBLE_FAKE_UPDATE") is { Length: > 0 } fake
                   && Version.TryParse(fake, out var fv)
            ? new UpdateInfo(fv, "test")
            : await UpdateService.CheckAsync();
        if (info is null) return;
        UpdateAvailable = info;
        Log($"update available: {info.Version}");
        UpdateFound?.Invoke();
        try
        {
            _tray?.ShowBalloonTip(6000, "Cbubble",
                L.T("upd_balloon", info.Version),
                System.Windows.Forms.ToolTipIcon.Info);
        }
        catch { }
    }

    /// <summary>Download the latest MSI and let the helper install it, then exit so the exe can be
    /// replaced. Called from the card button or the tray balloon.</summary>
    public async void InstallUpdate()
    {
        if (UpdateAvailable is null || Updating) return;
        Updating = true;
        UpdateStateChanged?.Invoke();
        var ok = await UpdateService.DownloadAndRunAsync();
        if (ok)
        {
            Log($"update {UpdateAvailable.Version}: installer launched, exiting");
            Shutdown();
            return;
        }
        Updating = false;
        UpdateStateChanged?.Invoke();
        try
        {
            _tray?.ShowBalloonTip(6000, "Cbubble",
                L.T("upd_fail"),
                System.Windows.Forms.ToolTipIcon.Warning);
        }
        catch { }
    }

    private async Task WatchAsync()
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var (open, busy) = await Task.Run(() =>
            {
                var running = Sessions.ClaudePresent();
                var working = running
                    ? Sessions.GetSessions().Where(x => x.Busy).Select(x => x.SessionId).ToHashSet()
                    : new HashSet<string>();
                return (running, working);
            });
            SetClaudeOpen(open);
            // A session that was working and no longer is (finished its turn, or closed) has
            // just spent usage: that is the moment to ask for the new figures.
            var finished = _busy.Count(id => !busy.Contains(id));
            _busy = busy;
            // A session working right now -> the gauge turns its percentage green.
            var active = busy.Count > 0;
            if (active != SessionActive)
            {
                SessionActive = active;
                UsageChanged?.Invoke(Snapshot);
            }
            if (finished > 0) _idleSeen = true;
            // Refresh once a minute while a session is still working (a long turn updates the
            // figures as it goes, instead of only when it finally stops), and also right after a
            // session goes idle. Either way, no more than once per MinBetweenCalls.
            if (open && DateTime.Now - _lastUsageCall >= MinBetweenCalls && (active || _idleSeen))
            {
                _idleSeen = false;
                Log(active ? "session still running -> periodic usage refresh" : "span over and a session went idle -> usage check");
                _ = RefreshUsageAsync();
            }
        }
        finally
        {
            _checking = false;
        }
    }

    private void SetClaudeOpen(bool open)
    {
        if (open == ClaudeOpen) return;
        ClaudeOpen = open;
        if (open)
        {
            _bar?.Show();
            _usageTimer?.Start();
            _ = RefreshUsageAsync();
        }
        else
        {
            _usageTimer?.Stop();
            _bar?.Sleep();
        }
    }

    public static async Task RefreshUsageAsync()
    {
        if (!ClaudeOpen) return;
        _lastUsageCall = DateTime.Now;
        var snap = Offline
            ? new UsageSnapshot { Error = "Usage check is off (--offline)" }
            : await Usage.FetchAsync();
        if (snap.Error != Snapshot.Error || snap.Source != Snapshot.Source)
            Log(snap.Error ?? $"usage ok via {snap.Source}");
        Snapshot = snap;
        UsageChanged?.Invoke(snap);
    }

    /// <summary>A tray icon so Cbubble is clearly a background app: open the card, or quit, from it.</summary>
    private void SetupTray()
    {
        System.Drawing.Icon? icon = null;
        try
        {
            using var s = typeof(App).Assembly.GetManifestResourceStream("Cbubble.icon.ico");
            if (s is not null) icon = new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        catch { }
        try { if (icon is null && Environment.ProcessPath is { } exe) icon = System.Drawing.Icon.ExtractAssociatedIcon(exe); }
        catch { }

        var menu = new System.Windows.Forms.ContextMenuStrip();
        _trayOpen = menu.Items.Add(L.T("tray_open"), null, (_, _) => _bar?.OpenDetails(false));
        _trayUpdate = menu.Items.Add(L.T("tray_update"), null, (_, _) =>
        {
            if (UpdateAvailable is not null) InstallUpdate();
            else _ = CheckUpdatesAsync();
        });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _trayQuit = menu.Items.Add(L.T("quit"), null, (_, _) => Shutdown());
        L.Changed += () => Dispatcher.Invoke(RelabelTray);

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Text = "Cbubble",
            Icon = icon ?? System.Drawing.SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => _bar?.OpenDetails(false);
        _tray.BalloonTipClicked += (_, _) => InstallUpdate();
    }

    private void RelabelTray()
    {
        if (_trayOpen is not null) _trayOpen.Text = L.T("tray_open");
        if (_trayUpdate is not null) _trayUpdate.Text = L.T("tray_update");
        if (_trayQuit is not null) _trayQuit.Text = L.T("quit");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        base.OnExit(e);
    }

    /// <summary>cbubble.log beside the exe: why the usage check failed (never the token).</summary>
    internal static void Log(string line)
    {
        try
        {
            System.IO.File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "cbubble.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
