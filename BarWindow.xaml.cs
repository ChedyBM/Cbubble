using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Cbubble.Services;

namespace Cbubble;

/// <summary>
/// The strip in the taskbar: "5h ▮▮▮▮▮▮▮▯▯▯ 69% · 2h" over "7d ▮▮▮▮▯▯▯▯▯▯ 39% · 4d".
/// A borderless always-on-top window that never takes focus, kept just left of the tray.
/// </summary>
public partial class BarWindow : Window
{
    private const double Cx = 22, Cy = 22, R = 18, Start = 225, Span = 270;
    private static readonly Brush Hover = Ui.Make("#1AFFFFFF");
    private static readonly Brush Idle = Ui.Make("#01000000");
    private static readonly Brush PctIdle = Ui.Make("#F2FFFFFF");
    private static readonly Brush TagBrush = Ui.Make("#9FFFFFFF");
    private static readonly Brush TrackBrush = Ui.Make("#2EFFFFFF");
    private static readonly Brush ResetBrush = Ui.Make("#88FFFFFF");
    private FontFamily? _display;

    private IntPtr _hwnd;
    private DetailsWindow? _details;
    private readonly DispatcherTimer _place = new() { Interval = TimeSpan.FromMilliseconds(700) };

    public BarWindow()
    {
        InitializeComponent();
        _display = (FontFamily)FindResource("Display");
        Render(App.Snapshot);
        App.UsageChanged += Render;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            var ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        };
        Loaded += (_, _) => Place();
        SizeChanged += (_, _) => Place();
        // The taskbar is topmost too and comes forward when it is used: keep re-asserting our
        // place, which also follows a tray that grows or a taskbar that moves.
        _place.Tick += (_, _) => Place();
        _place.Start();
    }

    private void Render(UsageSnapshot snap)
    {
        if (App.WidgetStyle == "strip")
        {
            Ground.Visibility = Visibility.Collapsed;
            StripGround.Visibility = Visibility.Visible;
            RenderStrip(snap);
        }
        else
        {
            StripGround.Visibility = Visibility.Collapsed;
            Ground.Visibility = Visibility.Visible;
            RenderGauge(snap);
        }
    }

    private void RenderGauge(UsageSnapshot snap)
    {
        Track.Data = MakeArc(Start, Span);
        // Green percentage while a Claude session is working right now.
        Pct.Foreground = App.SessionActive ? Ui.Green : PctIdle;
        var limit = snap.Find(App.GaugeKey);
        if (limit is null)
        {
            MetricTag.Text = App.GaugeKey.StartsWith("five") ? "5h" : "7d";
            Pct.Text = snap.Error is null ? "…" : "–";
            Pct.FontSize = 13;
            Arc.Data = null;
        }
        else
        {
            var p = Math.Clamp(limit.Percent, 0, 100);
            MetricTag.Text = limit.Short;
            Pct.Text = $"{Math.Round(p)}%";
            Pct.FontSize = p >= 100 ? 11 : 13;
            Arc.Stroke = Ui.Level(p);
            Arc.Data = p > 0 ? MakeArc(Start, Span * p / 100) : null;
        }
        Ground.ToolTip = snap.Error ?? (limit is not null
            ? $"{limit.Label}\n{limit.ResetLong}" + (snap.FetchedAt is { } at ? $"\nUpdated {at:HH:mm:ss}" : "")
            : "Claude · no data");
        Ground.Opacity = snap.Error is null ? 1 : 0.6;
    }

    /// <summary>The old two-row strip: each chosen limit as a small bar with percentage and reset.</summary>
    private void RenderStrip(UsageSnapshot snap)
    {
        StripRows.Children.Clear();
        var shown = 0;
        foreach (var key in App.StripKeys)
        {
            if (snap.Find(key) is { } lim) { StripRows.Children.Add(StripRow(lim)); shown++; }
        }
        if (shown == 0)
            StripRows.Children.Add(new TextBlock { Text = snap.Error ?? "Claude · …", Foreground = TagBrush, FontSize = 10 });
        StripGround.ToolTip = snap.Error ?? (snap.FetchedAt is { } at ? $"Claude usage · updated {at:HH:mm:ss}" : "Claude usage");
        StripGround.Opacity = snap.Error is null ? 1 : 0.6;
    }

    private UIElement StripRow(UsageLimit limit)
    {
        var p = Math.Clamp(limit.Percent, 0, 100);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1.5, 0, 1.5) };
        row.Children.Add(new TextBlock { Text = limit.Short, Foreground = TagBrush, FontSize = 9, Width = 15, VerticalAlignment = VerticalAlignment.Center });
        var track = new Border
        {
            Width = 58, Height = 5, CornerRadius = new CornerRadius(2.5), Background = TrackBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
            Child = new Border { Width = 58 * p / 100, Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ui.Level(p), HorizontalAlignment = HorizontalAlignment.Left },
        };
        row.Children.Add(track);
        row.Children.Add(new TextBlock
        {
            Text = $"{Math.Round(p)}%", FontWeight = FontWeights.SemiBold, FontSize = 10.5, MinWidth = 30,
            VerticalAlignment = VerticalAlignment.Center, FontFamily = _display,
            Foreground = App.SessionActive ? Ui.Green : PctIdle,
        });
        if (limit.ResetShort.Length > 0)
            row.Children.Add(new TextBlock { Text = " · " + limit.ResetShort, Foreground = ResetBrush, FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        return row;
    }

    /// <summary>A rounded arc of the gauge ring, measured clockwise from the bottom-left (225°).</summary>
    private static Geometry MakeArc(double startDeg, double sweepDeg)
    {
        static Point P(double deg)
        {
            var a = deg * Math.PI / 180;
            return new Point(Cx + R * Math.Sin(a), Cy - R * Math.Cos(a));
        }
        var fig = new PathFigure { StartPoint = P(startDeg), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(startDeg + sweepDeg), new Size(R, R), 0, sweepDeg > 180, SweepDirection.Clockwise, true));
        return new PathGeometry(new[] { fig });
    }

    /// <summary>Just left of the tray, centred in the taskbar's height (physical pixels).</summary>
    private void Place()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var me)) return;
        int x, y;
        var bar = Native.FindWindow("Shell_TrayWnd", null);
        if (bar != IntPtr.Zero && Native.GetWindowRect(bar, out var barRect))
        {
            var tray = Native.FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            var right = tray != IntPtr.Zero && Native.GetWindowRect(tray, out var trayRect) && trayRect.Left > barRect.Left
                ? trayRect.Left
                : barRect.Right - 320;
            x = right - me.Width - 1;
            y = barRect.Top + (barRect.Height - me.Height) / 2;
        }
        else
        {
            x = Native.GetSystemMetrics(Native.SM_CXSCREEN) - me.Width - 16;
            y = Native.GetSystemMetrics(Native.SM_CYSCREEN) - me.Height - 8;
        }
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        // Toggle. Clicking the strip while the card is open deactivates the card first, so by the
        // time this fires the card may have just hidden itself — treat a hide within the last
        // moment as "this click closed it" and don't reopen.
        if (_details is not null &&
            (_details.IsVisible || DateTime.Now - _details.HiddenAt < TimeSpan.FromMilliseconds(350)))
        {
            _details.Dismiss();
            return;
        }
        OpenDetails(false);
    }

    /// <summary>Claude Code closed: the card goes and the strip leaves the taskbar.</summary>
    public void Sleep()
    {
        _details?.Dismiss();
        Hide();
    }

    public void OpenDetails(bool withFeed)
    {
        _details ??= new DetailsWindow();
        _details.Open(this, withFeed);
    }

    private void OnEnter(object sender, MouseEventArgs e) => ((Border)sender).Background = Hover;

    private void OnLeave(object sender, MouseEventArgs e) => ((Border)sender).Background = Idle;
}
