using System.Text;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Settings;
using CoboLoupe.Core.Tests.Settings;

namespace CoboLoupe.Core.Tests.Layout;

/// <summary>v1.1.0：区分の値で REDEFINES の定義を切り替える規則。</summary>
public class RedefinesRuleTests
{
    // 1 つの 01 の中で、KBN によって DATA-A / DATA-B（REDEFINES）を読み分ける
    private const string Cpy =
        "01 REC.\n 05 KBN PIC X.\n 05 DATA-A PIC X(4).\n 05 DATA-B REDEFINES DATA-A.\n  10 B1 PIC 9(2).\n  10 B2 PIC X(2).\n" +
        "01 TRL.\n 05 KBN PIC X.\n 05 CNT PIC 9(4).\n";

    private static LayoutSet Set() => L.FromText(Cpy);

    [Fact] public void ResolveRedefines_ByAlternativeName()
    {
        var rec = Set().Layouts[0];
        var sel = rec.ResolveRedefines(new[] { "DATA-B" });
        Assert.Single(sel);
        Assert.Equal(1, sel.Values.Single());
        Assert.Contains(rec.Columns(sel), c => c.DisplayName == "B1");
        Assert.DoesNotContain(rec.Columns(sel), c => c.DisplayName == "DATA-A");
    }

    [Fact] public void ResolveRedefines_UnknownName_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => Set().Layouts[0].ResolveRedefines(new[] { "NOPE" }));
        Assert.Contains("NOPE", ex.Message);
    }

    [Fact] public void Views_GroupRulesByLayoutAndRedefines()
    {
        var sel = new LayoutSelector(Set(), new[]
        {
            new LayoutRule("KBN", "A", "REC"),
            new LayoutRule("KBN", "B", "REC", "DATA-B"),
            new LayoutRule("KBN", "C", "REC", "DATA-B"),
            new LayoutRule("KBN", "9", "TRL"),
        });
        Assert.Equal(new[] { "REC", "REC（DATA-B）", "TRL" }, sel.Views.Select(v => v.Label));
        Assert.Equal(new[] { 0, 0, 1 }, sel.Views.Select(v => v.LayoutIndex));
        Assert.Empty(sel.Views[0].Redefines);
        Assert.Equal(1, sel.Views[1].Redefines.Values.Single());

        Assert.Equal(0, sel.SelectView("Axxxx"u8));
        Assert.Equal(1, sel.SelectView("B12zz"u8));
        Assert.Equal(1, sel.SelectView("C12zz"u8));
        Assert.Equal(2, sel.SelectView("90003"u8));
        Assert.Equal(-1, sel.SelectView("Zxxxx"u8));
        Assert.Equal(0, sel.Select("B12zz"u8)); // 01 の判定はこれまでどおり
    }

    [Fact] public void UnknownRedefinesName_Throws()
    {
        Assert.Throws<ArgumentException>(() => new LayoutSelector(Set(), new[] { new LayoutRule("KBN", "B", "REC", "NOPE") }));
    }

    [Fact] public void ViewIndex_FiltersRowsOfThatView()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("AabcdB12zzA1234B34yy90004"));
        using var d = Docs.FromText(f, FileFormat.Fixed, Cpy);
        d.Selector = new LayoutSelector(d.Layouts, new[]
        {
            new LayoutRule("KBN", "A", "REC"),
            new LayoutRule("KBN", "B", "REC", "DATA-B"),
            new LayoutRule("KBN", "9", "TRL"),
        });
        Assert.True(FilterPredicate.TryCompile(new List<FilterCondition>(), new FilterOptions(ViewIndex: 1), d, out var p, out _));
        var r = FilterRunner.Start(d, p!, default);
        Assert.True(r.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(new long[] { 1, 3 }, Enumerable.Range(0, (int)r.Count).Select(i => r.GetRow(i)).ToArray());
    }

    [Fact] public void ViewIndex_IsAndedWithOrGroups()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("AabcdB12zzA1234B34yy90004"));
        using var d = Docs.FromText(f, FileFormat.Fixed, Cpy);
        d.Selector = new LayoutSelector(d.Layouts, new[]
        {
            new LayoutRule("KBN", "A", "REC"),
            new LayoutRule("KBN", "B", "REC", "DATA-B"),
            new LayoutRule("KBN", "9", "TRL"),
        });
        var rec = d.Layouts.Layouts[0];
        var b1 = rec.Columns(rec.ResolveRedefines(new[] { "DATA-B" })).Single(c => c.DisplayName == "B1");
        var conds = new List<FilterCondition>
        {
            new(rec.Find("KBN")!, FilterOp.Equals, "A"),
            new(b1, FilterOp.Equals, "34", null, FilterConnector.Or),
        };
        Assert.True(FilterPredicate.TryCompile(conds, new FilterOptions(ViewIndex: 1), d, out var p, out var err), err);
        var r = FilterRunner.Start(d, p!, default);
        Assert.True(r.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(new long[] { 3 }, Enumerable.Range(0, (int)r.Count).Select(i => r.GetRow(i)).ToArray());
    }

    [Fact] public void ViewIndex_WithoutSelector_IsError()
    {
        using var f = new TempFile(Encoding.ASCII.GetBytes("Aabcd"));
        using var d = Docs.FromText(f, FileFormat.Fixed, Cpy);
        Assert.False(FilterPredicate.TryCompile(new List<FilterCondition>(), new FilterOptions(ViewIndex: 0), d, out _, out var err));
        Assert.NotNull(err);
    }

    [Fact] public void Settings_RoundTripRedefines_AndReadOldRuleWithout()
    {
        using var exe = new TempDir(); using var app = new TempDir();
        var store = new SettingsStore(exe.Path, app.Path);
        var s = store.Load();
        s.GetPair("a", "b").Rules.Add(new LayoutRule("KBN", "B", "REC", "DATA-B"));
        store.Save(s);
        Assert.Equal(new LayoutRule("KBN", "B", "REC", "DATA-B"), new SettingsStore(exe.Path, app.Path).Load().GetPair("a", "b").Rules[0]);

        // v1.0.0 の設定（Redefines なし）も読める
        var path = System.IO.Path.Combine(exe.Path, "CoboLoupe.settings.json");
        var json = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(path), @",\s*""Redefines""\s*:\s*""DATA-B""", "");
        Assert.DoesNotContain("Redefines\"", json);
        File.WriteAllText(path, json);
        Assert.Equal(new LayoutRule("KBN", "B", "REC"), new SettingsStore(exe.Path, app.Path).Load().GetPair("a", "b").Rules[0]);
    }
}
