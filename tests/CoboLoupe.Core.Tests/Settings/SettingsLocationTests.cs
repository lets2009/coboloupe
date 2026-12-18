using CoboLoupe.Core.Settings;

namespace CoboLoupe.Core.Tests.Settings;

/// <summary>設定ファイルの置き場所（OS ごと）。SettingsStore(exeDir, appDataDir) に渡す 2 つを決める。</summary>
public class SettingsLocationTests
{
    [Fact] public void Windows_NextToExe_ThenAppData()
    {
        var (primary, fallbackParent) = SettingsLocation.For(OSKind.Windows, @"C:\tools\CoboLoupe", @"C:\Users\a", @"C:\Users\a\AppData\Roaming", null);
        Assert.Equal(@"C:\tools\CoboLoupe", primary);
        Assert.Equal(@"C:\Users\a\AppData\Roaming", fallbackParent);
    }

    [Fact] public void Mac_ApplicationSupport_NeverInsideApp()
    {
        var (primary, fallbackParent) = SettingsLocation.For(OSKind.MacOS, "/Applications/CoboLoupe.app/Contents/MacOS", "/Users/a", null, null);
        Assert.Equal("/Users/a/Library/Application Support/CoboLoupe", primary);
        Assert.Equal("/Users/a/Library/Application Support", fallbackParent);
        Assert.DoesNotContain(".app", primary);
    }

    [Fact] public void Linux_XdgConfigOrDotConfig()
    {
        Assert.Equal(("/home/a/.config/CoboLoupe", "/home/a/.config"), SettingsLocation.For(OSKind.Linux, "/opt/coboloupe", "/home/a", null, null));
        Assert.Equal(("/x/cfg/CoboLoupe", "/x/cfg"), SettingsLocation.For(OSKind.Linux, "/opt/coboloupe", "/home/a", null, "/x/cfg"));
    }

    [Fact] public void Mac_SaveCreatesFolder()
    {
        using var home = new TempDir();
        var (primary, fallbackParent) = SettingsLocation.For(OSKind.MacOS, "/nonexistent/CoboLoupe.app/Contents/MacOS", home.Path, null, null);
        var store = new SettingsStore(primary, fallbackParent);
        var s = store.Load();
        s.FontSize = 12;
        store.Save(s);
        Assert.True(File.Exists(Path.Combine(home.Path, "Library", "Application Support", "CoboLoupe", SettingsStore.FileName)));
        Assert.Equal(12, new SettingsStore(primary, fallbackParent).Load().FontSize);
    }
}
