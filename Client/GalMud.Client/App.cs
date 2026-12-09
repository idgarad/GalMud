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
            var (url, layout) = ParseArgs(desktop.Args ?? Array.Empty<string>());
            desktop.MainWindow = new MainWindow(url, layout);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static (Uri Url, string LayoutPath) ParseArgs(string[] args)
    {
        var url = GameConnection.DefaultUri;
        var layout = Path.Combine(AppContext.BaseDirectory, "layouts", "default.lua");
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--url" && Uri.TryCreate(args[i + 1], UriKind.Absolute, out var u)) url = u;
            else if (args[i] == "--layout") layout = args[i + 1];
        }
        return (url, layout);
    }
}
