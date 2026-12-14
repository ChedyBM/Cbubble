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
    private const int Segments = 10;
    private static readonly Brush Label = Ui.Make("#B8FFFFFF");
    private static readonly Brush Value = Ui.Make("#F2FFFFFF");
    private static readonly Brush Empty = Ui.Make("#38FFFFFF");
    private static readonly Brush Hover = Ui.Make("#1AFFFFFF");
    private static readonly Brush Idle = Ui.Make("#01000000");

    private IntPtr _hwnd;
    private DetailsWindow? _details;
    private readonly DispatcherTimer _place = new() { Interval = TimeSpan.FromMilliseconds(700) };

    public BarWindow()
    {
        InitializeComponent();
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
        Rows.Children.Clear();
        // The session window, then the weekly limit of the model in use (e.g. Fable); until
        // the usage service has told us that one, the all-models week stands in.
        var rows = new[] { snap.Find("five_hour"), snap.Scoped ?? snap.Find("seven_day") };
        if (rows.All(r => r is null))
        {
            Rows.Children.Add(new TextBlock
            {
                Text = snap.Error is null ? "Claude · …" : "Claude · no data",
                Foreground = Label,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        else
        {
            if (rows[0] is not null || snap.Find("five_hour") is null) AddRow("5h", rows[0]);
            AddRow("7d", rows[1]);
        }
        Ground.ToolTip = snap.Error ?? (snap.FetchedAt is { } at
            ? $"5h: {rows[0]?.Label ?? "–"}\n7d: {rows[1]?.Label ?? "–"}\nUpdated {at:HH:mm:ss}"
            : null);
        Ground.Opacity = snap.Error is null ? 1 : 0.6;
    }

    private void AddRow(string name, UsageLimit? limit)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
        row.Children.Add(new TextBlock { Text = name, Width = 20, Foreground = Label, VerticalAlignment = VerticalAlignment.Center });

        var percent = limit?.Percent ?? 0;
        var lit = limit is null ? 0 : Math.Clamp((int)Math.Round(percent / 100 * Segments), percent > 0 ? 1 : 0, Segments);
        var fill = Ui.Level(percent);
        for (var i = 0; i < Segments; i++)
        {
            row.Children.Add(new Rectangle
            {
                Width = 6,
                Height = 9,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Margin = new Thickness(0, 0, 2, 0),
                Fill = i < lit ? fill : Empty,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var text = limit is null ? "–" : limit.ResetShort.Length > 0 ? $"{limit.PercentText} · {limit.ResetShort}" : limit.PercentText;
        row.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = Value,
            Margin = new Thickness(5, 0, 0, 0),
            MinWidth = 54,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Rows.Children.Add(row);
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
            x = right - me.Width - 6;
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
        if (_details is { IsVisible: true })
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

    private void OnEnter(object sender, MouseEventArgs e) => Ground.Background = Hover;

    private void OnLeave(object sender, MouseEventArgs e) => Ground.Background = Idle;
}
