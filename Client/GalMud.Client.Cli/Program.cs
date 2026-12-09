using GalMud.Client.Core;

// galmud-cli: runs commands through the same client core and layout as the desktop client, then prints
// the raw log and the layout's windows. For automated checks and agent testing (ADR 003).
//
//   galmud-cli [--url ws://host:port/ws] [--layout file.lua] <command>... | -
//
// Each argument is one command; "-" reads commands from standard input, one per line.
// Exit code: 0 if every command got a reply, 1 on a connection or layout failure, 2 on bad usage.

var url = GameConnection.DefaultUri;
var layoutPath = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
var commands = new List<string>();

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
    session.Log.Added += e => Console.WriteLine(e.Kind switch
    {
        LogKind.Sent => "> ",
        LogKind.Received => "< ",
        _ => "! ",
    } + e.Text);

    if (!await session.ConnectAsync(url)) return 1;
    foreach (var command in commands)
    {
        await session.ExecuteAsync(command);
        if (!session.IsConnected) return 1;
    }

    foreach (var window in session.Layout.Windows)
    {
        Console.WriteLine();
        Console.WriteLine($"[{window.Title}]");
        if (window.Kind == WindowKind.Text)
            Console.WriteLine(window.Text);
        else
            foreach (var item in window.Items) Console.WriteLine(item);
    }
}
return 0;

static int Usage()
{
    Console.Error.WriteLine("usage: galmud-cli [--url ws://host:port/ws] [--layout file.lua] <command>... | -");
    return 2;
}
