using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Cbubble.Services;
using Microsoft.Win32;

namespace Cbubble;

/// <summary>The card that opens above the strip: limits, today's tokens, sessions and agents.</summary>
public partial class DetailsWindow : Window
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Window? _anchor;
    private FeedWindow? _feed;
    private string? _pickedSession;
    private string _signature = "";
    private int _tick;
    private bool _busy;

    public DetailsWindow()
    {
        InitializeComponent();
        App.UsageChanged += ShowUsage;
        App.UpdateFound += () => Dispatcher.Invoke(ShowUpdate);
        App.UpdateStateChanged += () => Dispatcher.Invoke(ShowUpdate);
        _timer.Tick += (_, _) => _ = RefreshAsync();
        SizeChanged += (_, _) => Anchor();
        Deactivated += (_, _) => Dispatcher.BeginInvoke(DismissIfInactive, DispatcherPriority.Background);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _timer.Start();
            else _timer.Stop();
        };
    }

    public async void Open(Window anchor, bool withFeed = false)
    {
        _anchor = anchor;
        ShowUsage(App.Snapshot);
        ShowUpdate();
        Autostart.Content = AutostartOn() ? "✓ Starts with Windows" : "Start with Windows";
        Show();
        Activate();
        Anchor();
        var refresh = RefreshAsync();
        if (withFeed)
        {
            await refresh;
            if (Agents.ItemsSource is List<AgentInfo> { Count: > 0 } agents) ShowFeed(agents[0]);
        }
    }

    /// <summary>When the card was last hidden — lets the strip tell a toggle-close from a reopen.</summary>
    public DateTime HiddenAt { get; private set; }

    public void Dismiss()
    {
        _feed?.Hide();
        Hide();
        HiddenAt = DateTime.Now;
    }

    private void DismissIfInactive()
    {
        if (IsActive || _feed is { IsActive: true }) return;
        Dismiss();
    }

    /// <summary>Sits on the taskbar, its right edge over the strip's (kept on screen).</summary>
    private void Anchor()
    {
        if (_anchor is null) return;
        var work = SystemParameters.WorkArea;
        var right = _anchor.Left + _anchor.ActualWidth + 18;
        Left = Math.Max(work.Left, Math.Min(right, work.Right + 10) - Width);
        Top = work.Bottom - ActualHeight + 8;
        _feed?.Anchor(this);
    }

    private void ShowUsage(UsageSnapshot snap)
    {
        // Mark which limits are shown in the widget (one for the gauge, two for the strip), then
        // re-bind so the highlight refreshes even when the snapshot object has not changed (a
        // style or metric change raises UsageChanged with the same snapshot).
        var strip = App.WidgetStyle == "strip";
        foreach (var l in snap.Limits)
            l.Selected = strip ? App.StripKeys.Contains(l.Key) : l.Key == App.GaugeKey;
        Limits.ItemsSource = null;
        Limits.ItemsSource = snap.Limits;

        var updated = snap.FetchedAt is { } at ? $"updated {at:HH:mm}" : "waiting for data";
        if (snap.FetchedAt is not null && snap.Source.Length > 0) updated += $" · {snap.Source}";
        Sub.Text = snap.Plan.Length > 0 ? $"{snap.Plan} plan · {updated}" : $"Usage · {updated}";
        UsageNote.Text = snap.Error ?? (snap.Limits.Count == 0 ? "Loading usage…" : "");
        UsageNote.Visibility = UsageNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The gear opens a small menu to choose the widget style (icons only).</summary>
    private void OnStyleMenu(object sender, RoutedEventArgs e)
    {
        HighlightStyle();
        StylePopup.IsOpen = true;
    }

    // Picking a style applies it but leaves the menu open, so styles can be compared quickly.
    private void PickGauge(object sender, RoutedEventArgs e) { App.SetWidgetStyle("gauge"); HighlightStyle(); }

    private void PickStrip(object sender, RoutedEventArgs e) { App.SetWidgetStyle("strip"); HighlightStyle(); }

    private void HighlightStyle()
    {
        StyleGauge.Background = App.WidgetStyle == "gauge" ? Ui.Selected : System.Windows.Media.Brushes.Transparent;
        StyleStrip.Background = App.WidgetStyle == "strip" ? Ui.Selected : System.Windows.Media.Brushes.Transparent;
    }

    /// <summary>Click a limit row to show it in the widget: one for the gauge, up to two for the strip.</summary>
    private void OnLimitClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not UsageLimit lim) return;
        if (App.WidgetStyle == "strip") App.ToggleStripKey(lim.Key);
        else App.SetGaugeKey(lim.Key);
    }

    /// <summary>The "update available" banner, shown only once a newer release has been found.</summary>
    private void ShowUpdate()
    {
        if (App.UpdateAvailable is { } info)
        {
            UpdateBanner.Visibility = Visibility.Visible;
            UpdateTitle.Text = App.Updating ? "Mise à jour en cours…" : $"Version {info.Version} disponible";
            UpdateSub.Text = App.Updating
                ? "Téléchargement puis installation — l'app va redémarrer."
                : $"Vous avez la {UpdateService.Current}. Cliquez pour installer.";
            UpdateButton.Content = App.Updating ? "…" : "Installer";
            UpdateButton.IsEnabled = !App.Updating;
        }
        else
        {
            UpdateBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void OnUpdate(object sender, RoutedEventArgs e) => (Application.Current as App)?.InstallUpdate();

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var picked = _pickedSession;
            var withStats = _tick++ % 5 == 0;
            var (sessions, current, agents, stats) = await Task.Run(() =>
            {
                var all = App.Sessions.GetSessions();
                var cur = all.FirstOrDefault(s => s.SessionId == picked) ?? all.FirstOrDefault();
                var list = cur is null ? new List<AgentInfo>() : App.Sessions.GetAgents(cur);
                return (all, cur, list, withStats ? App.Sessions.GetTodayStats() : null);
            });

            if (current is not null) current.IsSelected = true;
            var signature = string.Join(";", sessions.Select(s => $"{s.SessionId}|{s.Status}|{s.Name}|{s.IsSelected}"))
                            + "#" + string.Join(";", agents.Select(a => a.Signature))
                            + "#" + DateTime.Now.Minute;
            if (signature != _signature)
            {
                _signature = signature;
                SessionChips.ItemsSource = sessions;
                Agents.ItemsSource = agents;
                NoSessions.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                NoAgents.Visibility = agents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                var running = agents.Count(a => a.Running);
                AgentCount.Text = agents.Count == 0 ? "" : $"{agents.Count} · {running} running";
            }

            if (stats is not null)
            {
                StatMsgs.Text = stats.Messages.ToString("N0");
                StatIn.Text = Ui.Tokens(stats.Input + stats.CacheWrite);
                StatOut.Text = Ui.Tokens(stats.Output);
                StatCache.Text = Ui.Tokens(stats.CacheRead);
            }
        }
        catch
        {
            // Files move under us while Claude works; the next pass reads them again.
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnSession(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not SessionInfo session) return;
        _pickedSession = session.SessionId;
        _feed?.Hide();
        _ = RefreshAsync();
    }

    private void OnAgent(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is AgentInfo agent) ShowFeed(agent);
    }

    private void ShowFeed(AgentInfo agent)
    {
        if (_feed is null)
        {
            _feed = new FeedWindow { Owner = this };
            _feed.Deactivated += (_, _) => Dispatcher.BeginInvoke(DismissIfInactive, DispatcherPriority.Background);
        }
        _feed.Open(agent, this);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Dismiss();

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        _signature = "";
        _ = App.RefreshUsageAsync();
        _ = RefreshAsync();
    }

    private void OnQuit(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    private void OnAutostart(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (AutostartOn()) key.DeleteValue("Cbubble", false);
            else key.SetValue("Cbubble", $"\"{Environment.ProcessPath}\"");
        }
        catch
        {
        }
        Autostart.Content = AutostartOn() ? "✓ Starts with Windows" : "Start with Windows";
    }

    private static bool AutostartOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("Cbubble") is not null;
    }
}
