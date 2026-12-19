using System.Text;
using CoboLoupe.Core.Compare;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Sorting;

namespace CoboLoupe.Core.Tests.Compare;

/// <summary>2 つのデータファイルの比較（A＝開いている DataDocument、B＝読み取り専用のソース）。</summary>
public class CompareTests
{
    public const string Cpy = "01 R.\n 05 K PIC X(3).\n 05 V PIC X(5).\n";

    /// <summary>"001aaaaa" のような 8 バイトのレコードを並べたファイル。</summary>
    public sealed class Pair : IDisposable
    {
        public readonly TempFile AFile, BFile;
        public readonly DataDocument A;
        public readonly IRecordSource B;
        public Pair(string[] a, string[] b, string bTail = "")
        {
            AFile = new TempFile(Encoding.ASCII.GetBytes(string.Concat(a)));
            BFile = new TempFile(Encoding.ASCII.GetBytes(string.Concat(b) + bTail));
            A = Docs.FromText(AFile.Path, FileFormat.Fixed, Cpy);
            B = RecordSourceFactory.Open(BFile.Path, FileFormat.Fixed, 8);
        }
        public SortKey[] Key => new[] { new SortKey(A.Col("K")) };
        public void Dispose() { B.Dispose(); A.Dispose(); AFile.Dispose(); BFile.Dispose(); }
    }

    public static CompareResult Run(Pair p, IReadOnlyList<SortKey>? keys, long maxDiffs = DataComparer.MaxDiffs)
    {
        var r = DataComparer.Start(p.A, p.B, keys, CancellationToken.None, maxDiffs);
        Assert.True(r.Wait(TimeSpan.FromSeconds(30)));
        return r;
    }

    private static string[] Entries(CompareResult r) =>
        Enumerable.Range(0, (int)r.Count).Select(i => r.Get(i)).Select(e => $"{e.Kind}({e.ARow},{e.BRow})").ToArray();

    [Fact] public void ByOrder_SameFiles_NoDiffs()
    {
        using var p = new Pair(new[] { "001aaaaa", "002bbbbb", "003ccccc" }, new[] { "001aaaaa", "002bbbbb", "003ccccc" });
        var r = Run(p, null);
        Assert.True(r.IsComplete);
        Assert.Equal(3, r.SameCount);
        Assert.Equal(0, r.Count);
    }

    [Fact] public void ByOrder_ChangedRow()
    {
        using var p = new Pair(new[] { "001aaaaa", "002bbbbb", "003ccccc" }, new[] { "001aaaaa", "002BBBBB", "003ccccc" });
        var r = Run(p, null);
        Assert.Equal(new[] { "Changed(1,1)" }, Entries(r));
        Assert.Equal(1, r.ChangedCount);
        Assert.Equal(2, r.SameCount);
    }

    [Fact] public void ByOrder_LengthMismatch_AddsAndDeletes()
    {
        using (var p = new Pair(new[] { "001aaaaa", "002bbbbb", "003ccccc" }, new[] { "001aaaaa", "002bbbbb", "003ccccc", "004ddddd", "005eeeee" }, "xy"))
        {
            var r = Run(p, null);
            Assert.Equal(new[] { "Added(-1,3)", "Added(-1,4)" }, Entries(r));
            Assert.Equal(2, r.AddedCount);
        }
        using (var p = new Pair(new[] { "001aaaaa", "002bbbbb" }, new[] { "001aaaaa" }))
            Assert.Equal(new[] { "Deleted(1,-1)" }, Entries(Run(p, null)));
    }

    [Fact] public void ByKey_InsertDeleteChange()
    {
        using var p = new Pair(new[] { "001aaaaa", "002bbbbb", "004ddddd" }, new[] { "001AAAAA", "003ccccc", "004ddddd" });
        var r = Run(p, p.Key);
        Assert.True(r.IsComplete);
        Assert.Equal(new[] { "Changed(0,0)", "Deleted(1,-1)", "Added(-1,1)" }, Entries(r));
        Assert.Equal(1, r.SameCount);
        Assert.Equal((1, 1, 1), (r.ChangedCount, r.DeletedCount, r.AddedCount));
    }

    [Fact] public void ByKey_DuplicateKeys_PairInOrder()
    {
        using var p = new Pair(new[] { "001xxxxx", "001yyyyy" }, new[] { "001xxxxx", "001yyyyy", "001zzzzz" });
        var r = Run(p, p.Key);
        Assert.Equal(new[] { "Added(-1,2)" }, Entries(r));
        Assert.Equal(2, r.SameCount);
    }

    [Fact] public void ByKey_OutOfOrder_StopsWithError()
    {
        using (var p = new Pair(new[] { "002bbbbb", "001aaaaa" }, new[] { "001aaaaa", "002bbbbb" }))
        {
            var r = Run(p, p.Key);
            Assert.False(r.IsComplete);
            Assert.Equal("A の 2 行目でキーの順番が逆になっています。並べ替えて書き出したファイル同士で比べてください", r.Error);
        }
        using (var p = new Pair(new[] { "001aaaaa", "002bbbbb", "003ccccc" }, new[] { "001aaaaa", "003ccccc", "002bbbbb" }))
            Assert.StartsWith("B の 3 行目で", Run(p, p.Key).Error);
    }

    [Fact] public void UsesUnsavedEditsOfA()
    {
        using var p = new Pair(new[] { "001aaaaa" }, new[] { "001zzzzz" });
        Assert.True(p.A.TrySetCell(0, p.A.Col("V"), "zzzzz", out _));
        var r = Run(p, null);
        Assert.Equal(1, r.SameCount);
        Assert.Equal(0, r.Count);
    }

    [Fact] public void StopsAtLimit()
    {
        using var p = new Pair(new[] { "001a", "002a", "003a" }.Select(s => s.PadRight(8, 'a')).ToArray(), new[] { "001b", "002b", "003b" }.Select(s => s.PadRight(8, 'b')).ToArray());
        var r = Run(p, null, maxDiffs: 2);
        Assert.True(r.StoppedAtLimit);
        Assert.Equal(2, r.Count);
        Assert.False(r.IsComplete);
    }

    [Fact] public void Cancel_EndsAsCancelled()
    {
        using var p = new Pair(new[] { "001aaaaa" }, new[] { "001aaaaa" });
        var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = DataComparer.Start(p.A, p.B, null, cts.Token);
        Assert.True(r.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(r.IsCancelled);
        Assert.False(r.IsComplete);
    }
}
