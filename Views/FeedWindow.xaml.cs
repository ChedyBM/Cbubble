using System.Windows;
using System.Windows.Threading;
using Cbubble.Services;

namespace Cbubble;

/// <summary>One agent's latest steps, beside the details card; follows the transcript live.</summary>
public partial class FeedWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private AgentInfo? _agent;
    private string _signature = "";
    private bool _busy;

    public FeedWindow()
    {
        InitializeComponent();
        EmptyNote.Text = L.T("no_activity");
        L.Changed += () => Dispatcher.Invoke(() => EmptyNote.Text = L.T("no_activity"));
        _timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _timer.Start();
            else _timer.Stop();
        };
    }

    public void Open(AgentInfo agent, Window beside)
    {
        _agent = agent;
        _signature = "";
        Items.ItemsSource = null;
        Heading.Text = agent.Title;
        Subheading.Text = agent.Description.Length > 0 ? $"{agent.State} · {agent.Description}" : agent.State;
        Dot.Fill = agent.Dot;
        Anchor(beside);
        Show();
        Activate();
        _ = RefreshAsync();
    }

    /// <summary>Left of the details card, bottoms aligned; on its right when there's no room.</summary>
    public void Anchor(Window beside)
    {
        var work = SystemParameters.WorkArea;
        var left = beside.Left - Width + 24;
        if (left < work.Left - 10) left = beside.Left + beside.Width - 24;
        Left = left;
        Top = work.Bottom - Height + 8;
    }

    private async Task RefreshAsync()
    {
        if (_busy || _agent is not { } agent) return;
        _busy = true;
        try
        {
            var items = await Task.Run(() => App.Sessions.GetFeed(agent.Path));
            if (agent != _agent) return;
            var signature = items.Count == 0 ? "0" : $"{items.Count}|{items[^1].Time.Ticks}|{items[^1].Text.Length}";
            if (signature == _signature) return;
            var firstLoad = _signature.Length == 0;
            _signature = signature;

            // Only follow new activity to the bottom when the reader is already there (or on first
            // load); if they scrolled up to read, keep their place instead of yanking them down.
            var stick = firstLoad || Scroller.ScrollableHeight <= 0
                        || Scroller.VerticalOffset >= Scroller.ScrollableHeight - 4;
            var keepAt = Scroller.VerticalOffset;

            Items.ItemsSource = items;
            EmptyNote.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            await Dispatcher.BeginInvoke(() =>
            {
                if (stick) Scroller.ScrollToEnd();
                else Scroller.ScrollToVerticalOffset(keepAt);
            }, DispatcherPriority.Loaded);
        }
        catch
        {
        }
        finally
        {
            _busy = false;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Hide();
}
