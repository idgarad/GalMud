using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using GalMud.Client.Core;

namespace GalMud.Client;

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var (url, layout, run, view) = ParseArgs(desktop.Args ?? Array.Empty<string>());
            desktop.MainWindow = new MainWindow(url, layout, run, view);
        }
        base.OnFrameworkInitializationCompleted();
    }

    // GalMud [--url ws://host:port/ws] [--layout file.lua] [--view <id>] [--run "command"]...
    // Each --run command is sent, in order, once the client has connected. --view picks the tab to open on.
    private static (Uri Url, string LayoutPath, IReadOnlyList<string> Run, string? View) ParseArgs(string[] args)
    {
        string? view = null;
        var url = GameConnection.DefaultUri;
        var layout = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        var run = new List<string>();
        for (var i = 0; i + 1 < args.Length; i++)
        {
            switch (args[i])
            {
                case "--url" when Uri.TryCreate(args[i + 1], UriKind.Absolute, out var u): url = u; i++; break;
                case "--layout": layout = args[++i]; break;
                case "--run": run.Add(args[++i]); break;
                case "--view": view = args[++i]; break;
            }
        }
        return (url, layout, run, view);
    }
}
