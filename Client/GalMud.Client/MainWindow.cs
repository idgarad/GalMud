using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using GalMud.Client.Core;

namespace GalMud.Client;

/// <summary>
/// The reference client's window. It holds no game logic: it shows the session's raw log, renders the
/// layout's windows and buttons, and passes typed commands and button presses to <see cref="ClientSession"/>.
/// The raw log is drawn by this class, not by Lua, so it works even when the layout fails to load.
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
    private readonly List<string> _history = new();
    private int _historyIndex;
    private bool _busy;

    /// <param name="startupCommands">Sent in order once connected (for scripted and multi-client testing).</param>
    public MainWindow(Uri url, string layoutPath, IReadOnlyList<string> startupCommands)
    {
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
        top.Children.Add(new TextBlock { Text = "Server", VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(_url);
        top.Children.Add(_connect);
        top.Children.Add(_connection);

        var send = new Button { Content = "Send" };
        send.Click += async (_, _) => await SendTypedCommandAsync();
        var commandRow = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(send, Dock.Right);
        commandRow.Children.Add(send);
        commandRow.Children.Add(_command);

        var macros = new WrapPanel { Margin = new Thickness(8, 0) };
        foreach (var button in _session.Layout.Buttons)
        {
            var b = new Button { Content = button.Label, Margin = new Thickness(0, 0, 6, 0) };
            ToolTip.SetTip(b, button.Command);
            b.Click += async (_, _) => await RunAsync(() => _session.PressAsync(button));
            macros.Children.Add(b);
        }

        var bottom = new StackPanel();
        bottom.Children.Add(macros);
        bottom.Children.Add(commandRow);

        var windows = new UniformGrid { Columns = 2, Margin = new Thickness(8, 0, 4, 0) };
        foreach (var w in _session.Layout.Windows) windows.Children.Add(BuildWindow(w));

        var logPanel = Panel("Raw log (every command sent and reply received)", _log);
        logPanel.Margin = new Thickness(4, 0, 8, 0);

        var centre = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,5,2*") };
        Grid.SetColumn(windows, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(logPanel, 2);
        centre.Children.Add(windows);
        centre.Children.Add(splitter);
        centre.Children.Add(logPanel);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(centre);
        return root;
    }

    /// <summary>Renders one layout window and keeps it in step with the model.</summary>
    private static Control BuildWindow(LayoutWindow window)
    {
        Control body;
        if (window.Kind == WindowKind.Text)
        {
            var text = new SelectableTextBlock { FontFamily = Mono, TextWrapping = TextWrapping.Wrap, Text = window.Text };
            window.Changed += w => Dispatcher.UIThread.Post(() => text.Text = w.Text);
            body = new ScrollViewer { Content = text };
        }
        else
        {
            var items = new ObservableCollection<string>(window.Items);
            window.Changed += w => Dispatcher.UIThread.Post(() =>
            {
                items.Clear();
                foreach (var item in w.Items) items.Add(item);
            });
            var list = new ListBox { ItemsSource = items, FontFamily = Mono, FontSize = 12 };
            // Lines are fixed-width columns: scroll sideways instead of cutting them off.
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            body = list;
        }
        var panel = Panel(window.Title, body);
        panel.Margin = new Thickness(0, 0, 6, 6);
        return panel;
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
        var (prefix, brush) = entry.Kind switch
        {
            LogKind.Sent => ("> ", Brushes.LightSkyBlue),
            LogKind.Received => ("< ", Brushes.LightGreen),
            _ => ("! ", Brushes.Khaki),
        };
        var line = new SelectableTextBlock
        {
            Text = $"{entry.At:HH:mm:ss} {prefix}{entry.Text}",
            Foreground = brush,
            TextWrapping = TextWrapping.Wrap,
        };
        _logLines.Add(line);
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
