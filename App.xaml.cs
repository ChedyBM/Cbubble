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

    /// <summary>
    /// The Claude Desktop app is running (its window may be closed to the tray). While it
    /// isn't, the strip is hidden and nothing is read or sent: the widget only waits for it.
    /// </summary>
    public static bool ClaudeOpen { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, "Cbubble.SingleInstance", out var first);
        if (!first)
        {
            Shutdown();
            return;
        }

        Offline = e.Args.Contains("--offline");
        _bar = new BarWindow();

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

        SetClaudeOpen(SessionService.DesktopRunning());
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
                var running = SessionService.DesktopRunning();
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
            // Remembered rather than acted on at once: the check goes out when the minute since
            // the last call is over, and only if some session went idle in the meantime.
            if (finished > 0) _idleSeen = true;
            if (open && _idleSeen && DateTime.Now - _lastUsageCall >= MinBetweenCalls)
            {
                _idleSeen = false;
                Log("span over and a session went idle -> usage check");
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
