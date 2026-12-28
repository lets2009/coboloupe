using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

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
        // どのウィンドウも、× が画面の外に出ないようにする
        // （この時点では大きさと位置がまだ決まっていないので、決まった後に見る）
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
            Dispatcher.UIThread.Post(() => { if (w.IsVisible) WindowFit.KeepOnScreen(w); }, DispatcherPriority.Loaded));
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
            d.MainWindow = Startup.CreateMainWindow(d);
        base.OnFrameworkInitializationCompleted();
    }
}
