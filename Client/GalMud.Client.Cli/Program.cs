using GalMud.Client.Core;

// galmud-cli: runs commands through the same client core and layout as the desktop client, then prints
// the raw log and the layout's windows. For automated checks and agent testing (ADR 003).
//
//   galmud-cli [--url ws://host:port/ws] [--layout file.lua] [--wait <seconds>] (<command> | --pick <pick>)... | -
//
// Each argument is one command; "-" reads commands from standard input, one per line.
// --pick "<window>:<line>:<label> > <label>" chooses an entry from the menu of a list line (INC-011), as a
// right-click would, and sends its command. It runs in order with the commands, so LIST can fill the list first.
// --wait keeps the connection open that long after the last command, so pushed feeds (ADR 005) update the
// layout's windows before they are printed. Feed messages are counted, not printed.
// Exit code: 0 if every command got a reply, 1 on a connection or layout failure or a failed pick, 2 on bad usage.

var url = GameConnection.DefaultUri;
var layoutPath = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
// Commands and picks, in order; a pick is (window, line, path).
var commands = new List<(string? Command, (string Window, int Line, string Path)? Pick)>();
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
        case "--pick" when i + 1 < args.Length && ParsePick(args[i + 1]) is { } pick:
            commands.Add((null, pick));
            i++;
            break;
        case "-":
            while (Console.ReadLine() is { } line)
                if (line.Trim().Length > 0) commands.Add((line, null));
            break;
        case "-h" or "--help":
            return Usage();
        default:
            if (args[i].StartsWith("--", StringComparison.Ordinal)) return Usage();
            commands.Add((args[i], null));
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
    foreach (var (command, pick) in commands)
    {
        if (pick is { } p)
        {
            string picked;
            try
            {
                picked = session.Layout.Pick(p.Window, p.Line, p.Path);
            }
            catch (ArgumentException ex)
            {
                Console.WriteLine($"! pick failed: {ex.Message}");
                return 1;
            }
            Console.WriteLine($"! pick {p.Window}:{p.Line}:{p.Path} -> {picked}");
            await session.ExecuteAsync(picked);
        }
        else
        {
            await session.ExecuteAsync(command!);
        }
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
            // Styled lines are marked (INC-021): "* " bold, "! " alert, "- " dim.
            case WindowKind.List or WindowKind.Banner or WindowKind.Log:
                foreach (var item in window.Entries)
                    Console.WriteLine(item.Style switch { "bold" => "* ", "alert" => "! ", "dim" => "- ", _ => "" } + item.Text);
                break;
            case WindowKind.Plot when window.Plot is { } plot:
                Console.WriteLine($"range {plot.RangeKm:0.#} km, {plot.Points.Count} points");
                foreach (var p in plot.Points)
                    Console.WriteLine(FormattableString.Invariant($"  {p.Style,-8} {p.Label,-4} x {p.X,10:0.000} km  y {p.Y,10:0.000} km"));
                break;
            // A chart (INC-015): the scene at the layout's focus; positions in chart units (1 = the edge).
            case WindowKind.Chart when window.Chart is { } chart:
                var scene = ChartScene.Build(chart, chart.Focus);
                Console.WriteLine(FormattableString.Invariant(
                    $"{chart.Projection}, centre {scene.Centre?.Name ?? "none"}, log radius {scene.MinKm:0.#} to {scene.MaxKm:0.#} km, {scene.Bodies.Count} bodies, {scene.Markers.Count} markers, {scene.OffChart} off chart"));
                foreach (var b in scene.Bodies)
                    Console.WriteLine(FormattableString.Invariant(
                        $"  {b.Body.Kind,-8} {b.Body.Name,-18} orbit {b.OrbitKm,16:#,0.0} km  at {b.At.X,6:0.000} {b.At.Y,6:0.000} {b.At.Z,6:0.000}{(b.HasChildren ? "  (has children)" : "")}"));
                foreach (var m in scene.Markers)
                    Console.WriteLine(FormattableString.Invariant(
                        $"  {m.Marker.Style,-8} {m.Marker.Label,-18} range {m.RangeKm,16:#,0.0} km  at {m.At.X,6:0.000} {m.At.Y,6:0.000} {m.At.Z,6:0.000}"));
                break;
        }
    }
}
return 0;

static int Usage()
{
    Console.Error.WriteLine("usage: galmud-cli [--url ws://host:port/ws] [--layout file.lua] [--wait <seconds>] (<command> | --pick <window>:<line>:<label> > <label>)... | -");
    return 2;
}

static (string Window, int Line, string Path)? ParsePick(string text)
{
    var parts = text.Split(':', 3);
    return parts.Length == 3 && parts[0].Length > 0 && parts[2].Length > 0
        && int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var line)
        ? (parts[0], line, parts[2]) : null;
}
