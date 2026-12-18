using System.Text;
using Avalonia;
using CoboLoupe.Core.Settings;

namespace CoboLoupe.Desktop;

internal static class Program
{
    public static string[] Args = Array.Empty<string>();
    public static SettingsStore Store = null!;
    public static AppSettings Settings = null!;

    [STAThread]
    public static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Args = args;
        var (primary, fallbackParent) = SettingsLocation.ForCurrent(AppContext.BaseDirectory);
        Store = new SettingsStore(primary, fallbackParent);
        Settings = Store.Load();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().With(new MacOSPlatformOptions { ShowInDock = true });
}
