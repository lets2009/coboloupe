using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace CoboLoupe.Desktop;

public sealed class App : Application
{
    public override void Initialize()
    {
        Name = "コボルーペ";
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
            d.MainWindow = Startup.CreateMainWindow(d);
        base.OnFrameworkInitializationCompleted();
    }
}
