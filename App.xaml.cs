using System.Windows;
using System.Windows.Threading;
using Cbubble.Services;

namespace Cbubble;

public partial class App : Application
{
    private Mutex? _single;
    private DispatcherTimer? _usageTimer;
    private DispatcherTimer? _watchTimer;
    private BarWindow? _bar;
    private System.Windows.Forms.NotifyIcon? _tray;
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

    /// <summary>Which limit the taskbar gauge shows (its key). Chosen in the card, kept across runs.</summary>
    public static string GaugeKey { get; private set; } = "five_hour";

    private static void LoadGauge()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (k?.GetValue("Gauge") is string g && g.Length > 0) GaugeKey = g;
        }
        catch { }
    }

    /// <summary>Change the gauge's limit, remember it, and redraw the strip and the card.</summary>
    public static void SetGaugeKey(string key)
    {
        if (key == GaugeKey || key.Length == 0) return;
        GaugeKey = key;
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(SettingsKey);
            k?.SetValue("Gauge", key);
        }
        catch { }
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
        LoadGauge();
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
        menu.Items.Add("Ouvrir Cbubble", null, (_, _) => _bar?.OpenDetails(false));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => Shutdown());

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Text = "Cbubble",
            Icon = icon ?? System.Drawing.SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => _bar?.OpenDetails(false);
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
