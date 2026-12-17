using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
    private DateTime _menuClosedAt;

    public DetailsWindow()
    {
        InitializeComponent();
        App.UsageChanged += ShowUsage;
        App.UpdateFound += () => Dispatcher.Invoke(ShowUpdate);
        App.UpdateStateChanged += () => Dispatcher.Invoke(ShowUpdate);
        L.Changed += () => Dispatcher.Invoke(ApplyLang);
        StylePopup.Closed += (_, _) => _menuClosedAt = DateTime.Now;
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
        App.ApplyPopupTheme(); // re-resolve auto/follow in case the taskbar theme changed
        ApplyLang();
        ShowUsage(App.Snapshot);
        ShowUpdate();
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
        StylePopup.IsOpen = false;
        _feed?.Hide();
        Hide();
        HiddenAt = DateTime.Now;
    }

    private void DismissIfInactive()
    {
        if (IsActive || _feed is { IsActive: true }) return;
        // Keep the card up only while one of our own windows has focus (the settings menu or its
        // open dropdown); a click on another app closes the card and the menu together.
        if (Native.ForegroundProcessId() == Environment.ProcessId) return;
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

        var updated = snap.FetchedAt is { } at ? $"{L.T("updated")} {at:HH:mm}" : L.T("waiting");
        if (snap.FetchedAt is not null && snap.Source.Length > 0) updated += $" · {L.Source(snap.Source)}";
        Sub.Text = snap.Plan.Length > 0 ? $"{snap.Plan} {L.T("plan")} · {updated}" : $"{L.T("usage")} · {updated}";
        UsageNote.Text = snap.Error ?? (snap.Limits.Count == 0 ? L.T("loading") : "");
        UsageNote.Visibility = UsageNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Set every fixed label from the current language (on open and on language change).</summary>
    private void ApplyLang()
    {
        StyleButton.ToolTip = L.T("settings");
        CloseBtn.ToolTip = L.T("close");
        TodayLbl.Text = L.T("today");
        RepliesLbl.Text = L.T("replies");
        InputLbl.Text = L.T("input");
        OutputLbl.Text = L.T("output");
        CachedLbl.Text = L.T("cached");
        SessionsLbl.Text = L.T("sessions");
        AgentsLbl.Text = L.T("agents");
        NoSessions.Text = L.T("no_session");
        NoAgents.Text = L.T("no_agents");
        RefreshBtn.Content = L.T("refresh");
        QuitBtn.Content = L.T("quit");
        Autostart.Content = AutostartOn() ? L.T("startwin_on") : L.T("startwin");
        if (StylePopup.IsOpen) BuildMenu();
        _signature = "";               // re-render sessions/agents in the new language
        if (IsVisible) _ = RefreshAsync();
        ShowUpdate();
        ShowUsage(App.Snapshot);
    }

    /// <summary>The gear toggles the settings menu. A click on the gear while it is open closes it
    /// first (outside-click), so treat a just-closed menu as "toggle off" and don't reopen.</summary>
    private void OnStyleMenu(object sender, RoutedEventArgs e)
    {
        if (StylePopup.IsOpen || DateTime.Now - _menuClosedAt < TimeSpan.FromMilliseconds(250))
        {
            StylePopup.IsOpen = false;
            return;
        }
        BuildMenu();
        StylePopup.IsOpen = true;
    }

    /// <summary>Fill the settings menu: the style icons, and dropdowns for themes and language.</summary>
    private void BuildMenu()
    {
        StyleLbl.Text = L.T("m_style");
        WThemeLbl.Text = L.T("m_wtheme");
        PThemeLbl.Text = L.T("m_ptheme");
        LangLbl.Text = L.T("m_lang");
        HighlightStyle();

        WidgetThemeSel.Content = MakeToggle(App.WidgetTheme == "dark", d => App.SetWidgetTheme(d ? "dark" : "light"));
        PopupThemeSel.Content = MakeToggle(App.PopupTheme == "dark", d => App.SetPopupTheme(d ? "dark" : "light"));

        LangSel.Content = MakeDropdown(L.Lang == "fr" ? "Français" : "English", new[]
        {
            ("Français", "fr"), ("English", "en"),
        }, L.Lang, App.SetLang);
    }

    /// <summary>A day/night selector: sun = light, moon = dark, the active side highlighted.</summary>
    private FrameworkElement MakeToggle(bool dark, Action<bool> set)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.Add(ThemeSeg("", !dark, () => set(false))); // sun → light
        row.Children.Add(ThemeSeg("", dark, () => set(true)));   // moon → dark
        return new Border
        {
            Background = Ui.Chip,
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = row,
        };
    }

    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private Button ThemeSeg(string glyph, bool active, Action onClick)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("Flat"),
            Background = active ? Ui.Selected : Brushes.Transparent,
            Padding = new Thickness(12, 4, 12, 4),
            Content = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 13 },
        };
        btn.Click += (_, _) => { onClick(); BuildMenu(); };
        return btn;
    }

    /// <summary>A small dropdown (button + popup list) for the settings menu.</summary>
    private FrameworkElement MakeDropdown(string current, (string label, string value)[] options, string active, Action<string> apply)
    {
        var host = new Grid();
        var btn = new Button
        {
            Style = (Style)FindResource("Flat"),
            Background = Ui.Chip,
            Padding = new Thickness(11, 4, 9, 4),
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = current, FontSize = 11.5 });
        head.Children.Add(new TextBlock { Text = "⌄", FontSize = 12, Margin = new Thickness(7, -3, 0, 0), Opacity = 0.6 });
        btn.Content = head;

        var list = new StackPanel();
        var pop = new Popup { PlacementTarget = btn, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 3, MinWidth = 132 };
        foreach (var (label, value) in options)
        {
            var v = value;
            var item = new Button
            {
                Style = (Style)FindResource("Flat"),
                Background = v == active ? Ui.Selected : Brushes.Transparent,
                Padding = new Thickness(12, 7, 12, 7),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock { Text = label, FontSize = 12 },
            };
            item.Click += (_, _) => { pop.IsOpen = false; apply(v); BuildMenu(); };
            list.Children.Add(item);
        }
        pop.Child = new Border
        {
            Background = (Brush)FindResource("Card"),
            BorderBrush = (Brush)FindResource("Edge"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3),
            Child = list,
        };
        btn.Click += (_, _) => pop.IsOpen = !pop.IsOpen;
        host.Children.Add(btn);
        host.Children.Add(pop);
        return host;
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
            UpdateTitle.Text = App.Updating ? L.T("upd_working") : L.T("upd_avail", info.Version);
            UpdateSub.Text = App.Updating ? L.T("upd_progress") : L.T("upd_have", UpdateService.Current);
            UpdateButton.Content = App.Updating ? "…" : L.T("upd_install");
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
                AgentCount.Text = agents.Count == 0 ? "" : $"{agents.Count} · {running} {L.T("running")}";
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
        Autostart.Content = AutostartOn() ? L.T("startwin_on") : L.T("startwin");
    }

    private static bool AutostartOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("Cbubble") is not null;
    }
}
