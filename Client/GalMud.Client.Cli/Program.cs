using GalMud.Client.Core;

// galmud-cli: runs commands through the same client core and layout as the desktop client, then prints
// the raw log and the layout's windows. For automated checks and agent testing (ADR 003).
//
//   galmud-cli [--url ws://host:port/ws] [--layout file.lua] [--wait <seconds>] <command>... | -
//
// Each argument is one command; "-" reads commands from standard input, one per line.
// --wait keeps the connection open that long after the last command, so pushed feeds (ADR 005) update the
// layout's windows before they are printed. Feed messages are counted, not printed.
// Exit code: 0 if every command got a reply, 1 on a connection or layout failure, 2 on bad usage.

var url = GameConnection.DefaultUri;
var layoutPath = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
var commands = new List<string>();
var wait = TimeSpan.Zero;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--url" when i + 1 < args.Length && Uri.TryCreate(args[i + 1], UriKind.Absolute, out var u):
            url = u;
            i++;
            break;
        case "--layout" when i + 1 < args.Length:
            layoutPath = args[++i];
            break;
        case "--wait" when i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                                                     System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and <= 3600:
            wait = TimeSpan.FromSeconds(seconds);
            i++;
            break;
        case "-":
            while (Console.ReadLine() is { } line)
                if (line.Trim().Length > 0) commands.Add(line);
            break;
        case "-h" or "--help":
            return Usage();
        default:
            if (args[i].StartsWith("--", StringComparison.Ordinal)) return Usage();
            commands.Add(args[i]);
            break;
    }
}
if (commands.Count == 0) return Usage();

ClientSession session;
try
{
    session = ClientSession.FromLayoutFile(layoutPath);
}
catch (Exception ex) when (ex is LayoutException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"! {ex.Message}");
    return 1;
}

await using (session)
{
    session.Log.Added += e =>
    {
        if (e.Kind == LogKind.Feed) return;
        Console.WriteLine(e.Kind switch
    {
        LogKind.Sent => "> ",
        LogKind.Received => "< ",
        _ => "! ",
    } + e.Text);
    };

    if (!await session.ConnectAsync(url)) return 1;
    foreach (var command in commands)
    {
        await session.ExecuteAsync(command);
        if (!session.IsConnected) return 1;
    }

    if (wait > TimeSpan.Zero)
    {
        await Task.Delay(wait);
        Console.WriteLine($"! {session.Log.FeedCount} feed messages in {wait.TotalSeconds:0.#} s.");
    }

    foreach (var view in session.Layout.Views)
    foreach (var window in session.Layout.Windows.Where(w => w.View == view.Id))
    {
        Console.WriteLine();
        Console.WriteLine($"[{view.Title} / {window.Title}]");
        switch (window.Kind)
        {
            case WindowKind.Text:
                Console.WriteLine(window.Text);
                break;
            case WindowKind.List:
                foreach (var item in window.Items) Console.WriteLine(item);
                break;
            case WindowKind.Plot when window.Plot is { } plot:
                Console.WriteLine($"range {plot.RangeKm:0.#} km, {plot.Points.Count} points");
                foreach (var p in plot.Points)
                    Console.WriteLine(FormattableString.Invariant($"  {p.Style,-8} {p.Label,-4} x {p.X,10:0.000} km  y {p.Y,10:0.000} km"));
                break;
        }
    }
}
return 0;

static int Usage()
{
    Console.Error.WriteLine("usage: galmud-cli [--url ws://host:port/ws] [--layout file.lua] [--wait <seconds>] <command>... | -");
    return 2;
}
