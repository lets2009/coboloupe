using System.Text.Json;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Settings;

namespace CoboLoupe.Core.Tests.Settings;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "coboloupe_set_" + Guid.NewGuid().ToString("N"));
    public TempDir() { Directory.CreateDirectory(Path); }
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public class AppSettingsTests
{
    [Fact] public void RoundTrip()
    {
        using var exe = new TempDir(); using var app = new TempDir();
        var store = new SettingsStore(exe.Path, app.Path);
        var s = store.Load();
        s.PushRecent(@"C:\d\a.dat", @"C:\d\a.cpy");
        var p = s.GetPair(@"C:\d\a.dat", @"C:\d\a.cpy");
        p.Format = FileFormat.FixedWithNewline;
        p.RecordLength = 120;
        p.Rules.Add(new LayoutRule("KUBUN", "1", "MEISAI"));
        p.RedefinesSelection[2] = 1;
        p.HiddenColumns.Add("FILLER");
        p.ColumnWidths["A"] = 80;
        s.FontSize = 11f;
        store.Save(s);
        Assert.Equal(System.IO.Path.Combine(exe.Path, "CoboLoupe.settings.json"), store.ActivePath);

        var t = new SettingsStore(exe.Path, app.Path).Load();
        Assert.Equal(@"C:\d\a.dat", t.Recent[0].DataPath);
        var q = t.GetPair(@"c:\D\A.dat", @"C:\d\a.cpy");
        Assert.Equal(FileFormat.FixedWithNewline, q.Format);
        Assert.Equal(120, q.RecordLength);
        Assert.Equal(new LayoutRule("KUBUN", "1", "MEISAI"), q.Rules[0]);
        Assert.Equal(1, q.RedefinesSelection[2]);
        Assert.Equal("FILLER", q.HiddenColumns[0]);
        Assert.Equal(80, q.ColumnWidths["A"]);
        Assert.Equal(11f, t.FontSize);
    }

    [Fact] public void Recent_LimitAndDedupe()
    {
        var s = new AppSettings();
        for (int i = 0; i < 12; i++) s.PushRecent($"d{i}", "c");
        Assert.Equal(10, s.Recent.Count);
        Assert.Equal("d11", s.Recent[0].DataPath);
        s.PushRecent("d5", "c");
        Assert.Equal("d5", s.Recent[0].DataPath);
        Assert.Equal(10, s.Recent.Count);
        Assert.Single(s.Recent, r => r.DataPath == "d5");
    }

    [Fact] public void UnwritableExeDir_FallsBackToAppData()
    {
        using var tmp = new TempDir(); using var app = new TempDir();
        var fileAsDir = System.IO.Path.Combine(tmp.Path, "not-a-dir");
        File.WriteAllText(fileAsDir, "x");
        var store = new SettingsStore(fileAsDir, app.Path);
        store.Save(new AppSettings { FontSize = 12f });
        Assert.Equal(System.IO.Path.Combine(app.Path, "CoboLoupe", "CoboLoupe.settings.json"), store.ActivePath);
        Assert.Equal(12f, new SettingsStore(fileAsDir, app.Path).Load().FontSize);
    }

    [Fact] public void BrokenJson_LoadsDefaults()
    {
        using var exe = new TempDir(); using var app = new TempDir();
        File.WriteAllText(System.IO.Path.Combine(exe.Path, "CoboLoupe.settings.json"), "{ broken");
        var s = new SettingsStore(exe.Path, app.Path).Load();
        Assert.Empty(s.Recent);
        Assert.Equal(9f, s.FontSize);
    }

    [Fact] public void Json_HasNoDataOrFilterValues()
    {
        using var exe = new TempDir(); using var app = new TempDir();
        var store = new SettingsStore(exe.Path, app.Path);
        var s = new AppSettings();
        s.GetPair("a", "b").Rules.Add(new LayoutRule("K", "1", "L"));
        store.Save(s);
        using var j = JsonDocument.Parse(File.ReadAllText(store.ActivePath));
        var top = j.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Subset(new HashSet<string> { "Recent", "Pairs", "WindowBounds", "FontName", "FontSize", "CopyWithHeader" }, top);
        var pair = j.RootElement.GetProperty("Pairs").EnumerateObject().First().Value.EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Subset(new HashSet<string> { "Format", "RecordLength", "Rules", "RedefinesSelection", "HiddenColumns", "ColumnWidths", "ShowFiller", "CopybookEncoding" }, pair);
    }
}
