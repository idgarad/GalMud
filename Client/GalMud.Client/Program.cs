using Avalonia;

namespace GalMud.Client;

internal static class Program
{
    // GalMud [--url ws://host:port/ws] [--layout file.lua]
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
