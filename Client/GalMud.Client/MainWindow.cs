using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GalMud.Client.Core;

namespace GalMud.Client;

/// <summary>
/// The reference client's window. It holds no game logic: it shows one tab per view with the layout's windows
/// and buttons for that view, an Options tab for client settings, and the session's raw log, and passes typed
/// commands and button presses to <see cref="ClientSession"/>. The raw log is drawn by this class, not by Lua,
/// so it works even when the layout fails to load.
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, monospace");

    private readonly ClientSession _session;
    private readonly TextBox _url = new() { Width = 300 };
    private readonly Button _connect = new() { Content = "Connect" };
    private readonly TextBlock _connection = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
    private readonly TextBox _command = new() { PlaceholderText = "Command, e.g. LOGON <name> <password>   (Enter sends, Up/Down recalls)", FontFamily = Mono };
    private readonly ObservableCollection<Control> _logLines = new();
    private readonly ListBox _log = new() { FontFamily = Mono, FontSize = 12 };
    private readonly CheckBox _showFeeds = new() { Content = "Show channel entries in the raw log (several a second)" };
    private readonly TabControl _tabs = new() { Margin = new Thickness(8, 0, 4, 0) };
    private readonly string _layoutPath;
    private readonly string? _initialView;
    private const int MaxLogLines = 3000;
    private readonly List<string> _history = new();
    private int _historyIndex;
    private bool _busy;

    /// <param name="startupCommands">Sent in order once connected (for scripted and multi-client testing).</param>
    /// <param name="initialView">The view to open on, so one device can show one station.</param>
    public MainWindow(Uri url, string layoutPath, IReadOnlyList<string> startupCommands, string? initialView = null)
    {
        _layoutPath = layoutPath;
        _initialView = initialView;
        Title = "GalMud reference client";
        Width = 1400;
        Height = 850;

        string? layoutError = null;
        try
        {
            _session = ClientSession.FromLayoutFile(layoutPath);
        }
        catch (Exception ex) when (ex is LayoutException or IOException or UnauthorizedAccessException)
        {
            // Keep the raw console usable without a layout.
            layoutError = ex.Message;
            var empty = new LayoutHost();
            empty.Load("", "(none)");
            _session = new ClientSession(empty);
        }

        // Compact list rows: layouts and the log are dense, monospaced data.
        var compactRows = new Style(x => x.OfType<ListBoxItem>());
        compactRows.Setters.Add(new Setter(ListBoxItem.PaddingProperty, new Thickness(6, 1)));
        compactRows.Setters.Add(new Setter(ListBoxItem.MinHeightProperty, 0.0));
        Styles.Add(compactRows);

        _url.Text = url.ToString();
        _log.ItemsSource = _logLines;
        _session.Log.Added += entry => Dispatcher.UIThread.Post(() => AppendLog(entry));
        // The server can end the connection at any time, e.g. when it shuts down (INC-013).
        _session.ConnectionClosed += () => Dispatcher.UIThread.Post(UpdateConnectionState);

        Content = BuildLayout();
        _session.Log.Add(LogKind.Client, layoutError ?? $"Layout loaded: {layoutPath}");

        _connect.Click += async (_, _) => await ToggleConnectionAsync();
        _command.AddHandler(KeyDownEvent, OnCommandKeyDown, RoutingStrategies.Tunnel);
        Opened += async (_, _) =>
        {
            _command.Focus();
            await ToggleConnectionAsync();
            foreach (var command in startupCommands)
            {
                if (!_session.IsConnected) break;
                await RunAsync(() => _session.ExecuteAsync(command));
            }
        };
        Closed += async (_, _) => await _session.DisposeAsync();
        UpdateConnectionState();
    }

    private Control BuildLayout()
    {
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8) };
        top.Children.Add(_connection);

        var send = new Button { Content = "Send" };
        send.Click += async (_, _) => await SendTypedCommandAsync();
        var commandRow = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(send, Dock.Right);
        commandRow.Children.Add(send);
        commandRow.Children.Add(_command);

        var tabs = new List<TabItem>();
        foreach (var view in _session.Layout.Views) tabs.Add(new TabItem { Header = view.Title, Content = BuildView(view), Tag = view.Id });
        tabs.Add(new TabItem { Header = "Options", Content = BuildOptions(), Tag = "options" });
        _tabs.ItemsSource = tabs;
        _tabs.SelectedItem = tabs.FirstOrDefault(t => string.Equals((string)t.Tag!, _initialView, StringComparison.OrdinalIgnoreCase)) ?? tabs[0];

        var logPanel = Panel("Raw log (every command sent and reply received)", _log);
        logPanel.Margin = new Thickness(4, 0, 8, 0);

        var centre = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,5,2*") };
        Grid.SetColumn(_tabs, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(logPanel, 2);
        centre.Children.Add(_tabs);
        centre.Children.Add(splitter);
        centre.Children.Add(logPanel);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(commandRow, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(commandRow);
        root.Children.Add(centre);
        return root;
    }

    /// <summary>One view's tab: its macro buttons above its windows.</summary>
    private Control BuildView(LayoutView view)
    {
        var buttons = _session.Layout.Buttons.Where(b => b.View == view.Id).ToList();
        var windows = _session.Layout.Windows.Where(w => w.View == view.Id && w.Kind != WindowKind.Banner).ToList();
        var banners = _session.Layout.Windows.Where(w => w.View == view.Id && w.Kind == WindowKind.Banner).ToList();
        if (buttons.Count == 0 && windows.Count == 0 && banners.Count == 0)
            return new TextBlock
            {
                Text = $"No systems report to the {view.Title} view yet.",
                Margin = new Thickness(12),
                Foreground = Brushes.Gray,
            };

        var macros = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
        foreach (var button in buttons)
        {
            var b = new Button { Content = button.Label, Margin = new Thickness(0, 0, 6, 0) };
            ToolTip.SetTip(b, button.Command);
            b.Click += async (_, _) => await RunAsync(() => _session.PressAsync(button));
            macros.Children.Add(b);
        }

        var grid = new UniformGrid { Columns = windows.Count == 1 ? 1 : 2 };
        foreach (var w in windows) grid.Children.Add(BuildWindow(w));

        var dock = new DockPanel();
        // Banners first, across the top (INC-021), then the buttons, then the windows.
        foreach (var banner in banners)
        {
            var strip = BuildBanner(banner);
            DockPanel.SetDock(strip, Dock.Top);
            dock.Children.Add(strip);
        }
        DockPanel.SetDock(macros, Dock.Top);
        dock.Children.Add(macros);
        dock.Children.Add(grid);
        return dock;
    }

    /// <summary>Client settings. Not part of the ship, so never a view and never granted.</summary>
    private Control BuildOptions()
    {
        var server = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        server.Children.Add(new TextBlock { Text = "Server", VerticalAlignment = VerticalAlignment.Center });
        server.Children.Add(_url);
        server.Children.Add(_connect);

        var panel = new StackPanel { Spacing = 12, Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "Client options (not part of the ship)", FontWeight = FontWeight.SemiBold });
        panel.Children.Add(server);
        panel.Children.Add(new SelectableTextBlock { Text = "Layout: " + _layoutPath, FontFamily = Mono });
        panel.Children.Add(new SelectableTextBlock
        {
            Text = "Channels the layout subscribes to after logon: " +
                   (_session.Layout.Channels.Count == 0 ? "none" : string.Join(", ", _session.Layout.Channels)),
            FontFamily = Mono,
        });
        panel.Children.Add(_showFeeds);
        return panel;
    }

    /// <summary>Renders one layout window and keeps it in step with the model.</summary>
    private Control BuildWindow(LayoutWindow window)
    {
        Control body;
        if (window.Kind == WindowKind.Plot)
        {
            var plot = new PlotControl { Data = window.Plot };
            window.Changed += w => Dispatcher.UIThread.Post(() => plot.Data = w.Plot);
            body = plot;
        }
        else if (window.Kind == WindowKind.Chart)
        {
            var chart = new ChartControl { Data = window.Chart };
            window.Changed += w => Dispatcher.UIThread.Post(() => chart.Data = w.Chart);
            body = chart;
        }
        else if (window.Kind == WindowKind.Text)
        {
            var text = new SelectableTextBlock { FontFamily = Mono, TextWrapping = TextWrapping.Wrap, Text = window.Text };
            window.Changed += w => Dispatcher.UIThread.Post(() => text.Text = w.Text);
            body = new ScrollViewer { Content = text };
        }
        else
        {
            // Rows are updated in place, so the row under the pointer survives each push (INC-021).
            var rows = new ObservableCollection<RowModel>();
            LiveRows.Update(rows, window.Entries);
            window.Changed += w => Dispatcher.UIThread.Post(() => LiveRows.Update(rows, w.Entries));
            var list = new ListBox
            {
                ItemsSource = rows, FontFamily = Mono, FontSize = 12,
                ItemTemplate = new FuncDataTemplate<RowModel>((_, _) => RowBlock()),
            };
            list.ContextRequested += (_, e) =>
            {
                if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not RowModel row) return;
                if (OpenMenu(list, row.Item)) e.Handled = true;
            };
            // Lines are fixed-width columns: scroll sideways instead of cutting them off.
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            body = list;
        }
        var panel = Panel(window.Title, body);
        panel.Margin = new Thickness(0, 0, 6, 6);
        return panel;
    }

    /// <summary>
    /// Opens the menu the layout declares for a line's object kind (INC-011). The line is taken when the menu opens,
    /// so later pushes do not change what its commands refer to.
    /// </summary>
    private bool OpenMenu(Control owner, ListItem line)
    {
        var entries = _session.Layout.MenuFor(line);
        if (entries.Count == 0) return false;
        new ContextMenu { ItemsSource = entries.Select(MenuItemFor).ToList() }.Open(owner);
        return true;
    }

    /// <summary>A banner (INC-021): its lines in a strip across the top of the view, sized to them.</summary>
    private Control BuildBanner(LayoutWindow window)
    {
        var rows = new ObservableCollection<RowModel>();
        LiveRows.Update(rows, window.Entries);
        window.Changed += w => Dispatcher.UIThread.Post(() => LiveRows.Update(rows, w.Entries));
        var lines = new ItemsControl { ItemsSource = rows, ItemTemplate = new FuncDataTemplate<RowModel>((_, _) => RowBlock(14)) };
        lines.ContextRequested += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is RowModel row && OpenMenu(lines, row.Item)) e.Handled = true;
        };
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(40, 100, 149, 237)),
            BorderBrush = Brushes.SteelBlue,
            BorderThickness = new Thickness(0, 0, 0, 2),
            Padding = new Thickness(8, 4),
            Margin = new Thickness(0, 6, 0, 0),
            Child = lines,
        };
    }

    /// <summary>
    /// The text of one row, in its line's style (INC-021): bold, dim, or alert (bold, in orange-red). It follows
    /// its row as the row's line changes.
    /// </summary>
    private static TextBlock RowBlock(double fontSize = 12)
    {
        var block = new TextBlock { FontFamily = Mono, FontSize = fontSize };
        RowModel? row = null;
        void Apply()
        {
            if (row is null) return;
            var item = row.Item;
            block.Text = item.Text;
            block.FontWeight = item.Style is "bold" or "alert" ? FontWeight.Bold : FontWeight.Normal;
            block.Opacity = item.Style == "dim" ? 0.55 : 1;
            if (item.Style == "alert") block.Foreground = Brushes.OrangeRed;
            else block.ClearValue(TextBlock.ForegroundProperty);
        }
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Apply();
        void Bind(RowModel? next)
        {
            if (row is not null) row.PropertyChanged -= Changed;
            row = next;
            if (row is not null) row.PropertyChanged += Changed;
            Apply();
        }
        block.DataContextChanged += (_, _) => Bind(block.DataContext as RowModel);
        block.DetachedFromVisualTree += (_, _) => { if (row is not null) row.PropertyChanged -= Changed; };
        block.AttachedToVisualTree += (_, _) => Bind(block.DataContext as RowModel);
        return block;
    }

    /// <summary>A menu item that sends its entry's command, as a button would, or opens its submenu.</summary>
    private MenuItem MenuItemFor(MenuEntry entry)
    {
        var item = new MenuItem { Header = entry.Label };
        if (entry.Command is { } command)
        {
            ToolTip.SetTip(item, command);
            item.Click += async (_, _) => await RunAsync(() => _session.ChooseAsync(entry));
        }
        else
        {
            item.ItemsSource = entry.Items.Select(MenuItemFor).ToList();
        }
        return item;
    }

    private static Border Panel(string title, Control body)
    {
        var header = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(body);
        return new Border
        {
            BorderBrush = Brushes.DimGray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6),
            Child = dock,
        };
    }

    private void AppendLog(LogEntry entry)
    {
        if (entry.Kind == LogKind.Feed && _showFeeds.IsChecked != true) return;
        var (prefix, brush) = entry.Kind switch
        {
            LogKind.Sent => ("> ", Brushes.LightSkyBlue),
            LogKind.Received => ("< ", Brushes.LightGreen),
            LogKind.Feed => ("~ ", Brushes.Gray),
            _ => ("! ", Brushes.Khaki),
        };
        var line = new SelectableTextBlock
        {
            Text = $"{entry.At:HH:mm:ss} {prefix}{entry.Text}",
            Foreground = brush,
            TextWrapping = TextWrapping.Wrap,
        };
        _logLines.Add(line);
        while (_logLines.Count > MaxLogLines) _logLines.RemoveAt(0);
        _log.ScrollIntoView(line);
        UpdateConnectionState();
    }

    private async Task ToggleConnectionAsync()
    {
        if (_session.IsConnected)
        {
            await RunAsync(() => _session.DisconnectAsync());
            return;
        }
        if (!Uri.TryCreate(_url.Text?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
        {
            _session.Log.Add(LogKind.Client, "Server address must be a ws:// or wss:// URL.");
            return;
        }
        await RunAsync(() => _session.ConnectAsync(uri));
    }

    private void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                _ = SendTypedCommandAsync();
                break;
            case Key.Up when _history.Count > 0:
                e.Handled = true;
                _historyIndex = Math.Max(0, _historyIndex - 1);
                ShowHistory();
                break;
            case Key.Down when _history.Count > 0:
                e.Handled = true;
                _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                ShowHistory();
                break;
        }
    }

    private void ShowHistory()
    {
        _command.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
        _command.CaretIndex = _command.Text.Length;
    }

    private async Task SendTypedCommandAsync()
    {
        var command = _command.Text?.Trim() ?? "";
        if (command.Length == 0) return;
        _command.Text = "";
        // History keeps the masked form, so a password is never recalled onto the screen.
        _history.Add(Redaction.ForLog(command));
        _historyIndex = _history.Count;
        await RunAsync(() => _session.ExecuteAsync(command));
    }

    /// <summary>Runs one session action at a time; the session logs its own failures.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        UpdateConnectionState();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _session.Log.Add(LogKind.Client, "Client error: " + ex.Message);
        }
        finally
        {
            _busy = false;
            UpdateConnectionState();
        }
    }

    private void UpdateConnectionState()
    {
        var connected = _session.IsConnected;
        _connect.Content = connected ? "Disconnect" : "Connect";
        _url.IsEnabled = !connected && !_busy;
        _connection.Text = _busy ? "Working..." : connected ? "Connected" : "Not connected";
        _connection.Foreground = connected ? Brushes.LightGreen : Brushes.Khaki;
    }
}
