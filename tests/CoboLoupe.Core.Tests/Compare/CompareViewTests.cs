using CoboLoupe.Core.Compare;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;

namespace CoboLoupe.Core.Tests.Compare;

/// <summary>比較結果の表示（行見出し・セルの色分け・ツールチップ・CSV）。</summary>
public class CompareViewTests
{
    // 変更(A1/B1) ・ 削除(A2) ・ 追加(B2)、004 は同じ
    private static CompareTests.Pair MakePair() =>
        new(new[] { "001aaaaa", "002bbbbb", "004ddddd" }, new[] { "001AAAAA", "003ccccc", "004ddddd" });

    private static CompareView View(CompareTests.Pair p, IReadOnlyList<ColumnDef>? cols = null, DisplayMode mode = DisplayMode.Text)
    {
        var r = CompareTests.Run(p, p.Key);
        return new CompareView(r, p.A, p.B, cols ?? new[] { p.A.Col("K"), p.A.Col("V") }, mode);
    }

    [Fact] public void Headers_And_Flags()
    {
        using var p = MakePair();
        var v = View(p);
        Assert.Equal(3, v.RowCount);
        Assert.Equal(new[] { "変更 A1 / B1", "削除 A2", "追加 B2" }, Enumerable.Range(0, 3).Select(i => v.RowHeader(i)));
        Assert.Equal("AAAAA", v.GetCell(0, 1).Text);
        Assert.True(v.GetCell(0, 1).Flags.HasFlag(CellFlags.Diff));
        Assert.Equal("001", v.GetCell(0, 0).Text);
        Assert.False(v.GetCell(0, 0).Flags.HasFlag(CellFlags.Diff));
        Assert.Equal("bbbbb", v.GetCell(1, 1).Text);
        Assert.True(v.GetCell(1, 1).Flags.HasFlag(CellFlags.Deleted));
        Assert.Equal("ccccc", v.GetCell(2, 1).Text);
        Assert.True(v.GetCell(2, 1).Flags.HasFlag(CellFlags.Added));
        Assert.Equal(0, v.ARowOf(0));
        Assert.Equal(1, v.ARowOf(1));
        Assert.Null(v.ARowOf(2));
        Assert.Equal("同じ 1 件・変更 1 件・追加（B だけ）1 件・削除（A だけ）1 件", v.Summary);
    }

    [Fact] public void HexMode_ShowsBytes()
    {
        using var p = MakePair();
        var v = View(p, mode: DisplayMode.Hex);
        Assert.Equal("30 30 31", v.GetCell(0, 0).Text);
    }

    [Fact] public void HiddenOnlyDiff_IsMarked()
    {
        using var p = MakePair();
        var v = View(p, new[] { p.A.Col("K") });
        Assert.Equal("変更 A1 / B1（表示外の項目が違う）", v.RowHeader(0));
    }

    [Fact] public void Tooltip_ShowsBoth()
    {
        using var p = MakePair();
        var v = View(p);
        Assert.Equal("A: aaaaa\nB: AAAAA", v.GetTooltip(0, 1));
        Assert.Null(v.GetTooltip(0, 0));
        Assert.Null(v.GetTooltip(2, 1));
    }

    [Fact] public void Summary_ShowsStopReason()
    {
        using var p = new CompareTests.Pair(new[] { "002bbbbb", "001aaaaa" }, new[] { "001aaaaa", "002bbbbb" });
        var v = View(p);
        Assert.EndsWith("　A の 2 行目でキーの順番が逆になっています。並べ替えて書き出したファイル同士で比べてください", v.Summary);
    }

    [Fact] public void Csv_Format()
    {
        using var p = MakePair();
        var v = View(p);
        var w = new StringWriter { NewLine = "\n" };
        v.WriteCsv(w);
        Assert.Equal(new[]
        {
            "種類,A 行番号,B 行番号,K,V",
            "変更,1,1,001,aaaaa → AAAAA",
            "削除,2,,002,bbbbb",
            "追加,,2,003,ccccc",
        }, w.ToString().TrimEnd('\n').Split('\n'));
    }

    // ---- レビューの指摘 ----
    /// <summary>最初の書き込みで止まる TextWriter（書き出しの途中を作る）。</summary>
    private sealed class BlockingWriter : TextWriter
    {
        public readonly ManualResetEventSlim Entered = new(false), Release = new(false);
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
        public override void Write(char value) { Entered.Set(); Release.Wait(); }
        public override void Write(string? value) { Entered.Set(); Release.Wait(); }
    }

    [Fact] public void Csv_HoldsALease_AndStopsWhenAIsClosed()
    {
        using var p = MakePair();
        var v = View(p);
        var w = new BlockingWriter();
        var export = Task.Run(() => v.WriteCsv(w, CancellationToken.None));
        Assert.True(w.Entered.Wait(TimeSpan.FromSeconds(10)));
        var closing = p.A.Closing;
        var close = Task.Factory.StartNew(() => p.A.Dispose(), TaskCreationOptions.LongRunning);
        Assert.True(closing.WaitHandle.WaitOne(TimeSpan.FromSeconds(10))); // 閉じ始めるまで待つ（時間だけで待つと、混んでいるときに先に書き出しが終わる）
        Assert.False(close.Wait(300)); // 書き出しが読み終わるまで A は閉じない
        w.Release.Set();
        Assert.True(close.Wait(TimeSpan.FromSeconds(10)));
        var ex = Assert.ThrowsAny<Exception>(() => { export.Wait(); });
        Assert.True(ex.InnerException is OperationCanceledException, ex.ToString());
    }

    [Fact] public void Csv_Cancel_Throws()
    {
        using var p = MakePair();
        var v = View(p);
        Assert.Throws<OperationCanceledException>(() => v.WriteCsv(new StringWriter(), new CancellationToken(true)));
    }

    [Fact] public void RowsDeletedFromA_MakeResultStale_WithoutThrowing()
    {
        using var p = MakePair();
        var v = View(p);
        p.A.DeleteRows(new long[] { 2 });
        Assert.True(v.IsStale);
        Assert.Equal("", v.GetCell(1, 1).Text);
        Assert.Null(v.GetTooltip(0, 1));
        Assert.Null(v.ARowOf(1));
        Assert.StartsWith("A の行を追加・削除したため、この結果は古くなりました。比べ直してください", v.Summary);
    }
}
