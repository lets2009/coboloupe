using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;

namespace CoboLoupe.Core.Compare
{
    /// <summary>
    /// 比較結果を表に出すための窓口：1 行＝違い 1 件。変更は B の値（A と違うセルに Diff）、追加は B、削除は A の値。
    /// UI スレッドから呼ぶ前提（B の読み出しは IRecordSource がスレッドセーフなので比較中でもよい）。
    /// </summary>
    public sealed class CompareView
    {
        private readonly CompareResult _r;
        private readonly DataDocument _a;
        private readonly IRecordSource _b;
        private readonly IReadOnlyList<ColumnDef> _cols;
        private readonly DisplayMode _mode;
        private readonly Dictionary<long, (byte[]? A, byte[]? B)> _cache = new Dictionary<long, (byte[]?, byte[]?)>();

        public CompareView(CompareResult r, DataDocument a, IRecordSource b, IReadOnlyList<ColumnDef> cols, DisplayMode mode)
        {
            _r = r; _a = a; _b = b; _cols = cols; _mode = mode;
        }

        public IReadOnlyList<ColumnDef> Columns => _cols;

        public const string StaleText = "A の行を追加・削除したため、この結果は古くなりました。比べ直してください";

        /// <summary>比べた後に A の行を追加・削除した（違いの行番号がずれている）。表には何も出さない。</summary>
        public bool IsStale => _a.Edits.StructureVersion != _r.AStructureVersion;
        public long RowCount => _r.Count;

        private (byte[]? A, byte[]? B) Records(long i)
        {
            if (_cache.TryGetValue(i, out var hit)) return hit;
            if (_cache.Count > 4096) _cache.Clear();
            var e = _r.Get(i);
            byte[]? a = e.ARow >= 0 ? _a.GetRecordBytes(e.ARow) : null;
            byte[]? b = null;
            if (e.BRow >= 0)
            {
                b = new byte[_b.GetRecordLength(e.BRow)];
                _b.ReadRecord(e.BRow, b);
            }
            var v = (a, b);
            _cache[i] = v;
            return v;
        }

        private static ReadOnlySpan<byte> FieldBytes(byte[] rec, FieldDef f)
        {
            int start = Math.Min(f.Offset, rec.Length);
            return new ReadOnlySpan<byte>(rec, start, Math.Min(f.End, rec.Length) - start);
        }

        private static bool FieldDiffers(byte[] a, byte[] b, FieldDef f) => !FieldBytes(a, f).SequenceEqual(FieldBytes(b, f));

        public string RowHeader(long i)
        {
            if (i < 0 || i >= RowCount || IsStale) return "";
            var e = _r.Get(i);
            switch (e.Kind)
            {
                case DiffKind.Added: return $"追加 B{e.BRow + 1:N0}";
                case DiffKind.Deleted: return $"削除 A{e.ARow + 1:N0}";
            }
            var (a, b) = Records(i);
            bool visible = _cols.Any(c => FieldDiffers(a!, b!, c.Field));
            return $"変更 A{e.ARow + 1:N0} / B{e.BRow + 1:N0}" + (visible ? "" : "（表示外の項目が違う）");
        }

        /// <summary>メイン画面で移動する先（A の行番号）。追加の行は null。</summary>
        public long? ARowOf(long i)
        {
            if (i < 0 || i >= RowCount || IsStale) return null;
            var e = _r.Get(i);
            return e.ARow >= 0 ? e.ARow : (long?)null;
        }

        private string Show(byte[] rec, FieldDef f) => FieldCodec.Decode(f, rec).Text;

        public CellView GetCell(long i, int col)
        {
            if (i < 0 || i >= RowCount || col < 0 || col >= _cols.Count || IsStale) return new CellView("", null, CellFlags.None);
            var e = _r.Get(i);
            var f = _cols[col].Field;
            var (a, b) = Records(i);
            var rec = e.Kind == DiffKind.Deleted ? a! : b!;
            var flags = e.Kind == DiffKind.Added ? CellFlags.Added : e.Kind == DiffKind.Deleted ? CellFlags.Deleted
                : FieldDiffers(a!, b!, f) ? CellFlags.Diff : CellFlags.None;
            switch (_mode)
            {
                case DisplayMode.Hex: return new CellView(ViewerSession.Hex(rec, f), null, flags);
                case DisplayMode.Both: return new CellView(Show(rec, f), ViewerSession.Hex(rec, f), flags);
                default: return new CellView(Show(rec, f), null, flags);
            }
        }

        public string? GetTooltip(long i, int col)
        {
            if (i < 0 || i >= RowCount || col < 0 || col >= _cols.Count || IsStale) return null;
            var e = _r.Get(i);
            if (e.Kind != DiffKind.Changed) return null;
            var f = _cols[col].Field;
            var (a, b) = Records(i);
            if (!FieldDiffers(a!, b!, f)) return null;
            return _mode == DisplayMode.Text
                ? $"A: {Show(a!, f)}\nB: {Show(b!, f)}"
                : $"A: {Show(a!, f)}（{ViewerSession.Hex(a!, f)}）\nB: {Show(b!, f)}（{ViewerSession.Hex(b!, f)}）";
        }

        public string Summary
        {
            get
            {
                if (IsStale) return StaleText;
                var s = $"同じ {_r.SameCount:N0} 件・変更 {_r.ChangedCount:N0} 件・追加（B だけ）{_r.AddedCount:N0} 件・削除（A だけ）{_r.DeletedCount:N0} 件";
                if (!_r.IsFinished) s += $"（比較中 {_r.Scanned * 100 / Math.Max(1, _r.Total)}%）";
                else if (_r.Error != null) s += "　" + _r.Error;
                else if (_r.StoppedAtLimit) s += $"　違いが多すぎるため {DataComparer.MaxDiffs / 10_000:N0} 万件で止めました";
                else if (_r.IsCancelled) s += "　中止しました";
                return s;
            }
        }

        /// <summary>
        /// 違いの一覧を CSV で書く（種類・A 行番号・B 行番号・表示中の各列。変更で違うセルは「A の値 → B の値」）。
        /// 別スレッドから呼んでよい（このインスタンスを画面と共有しないこと）。A を読む間は閉じさせず、A を閉じ始めたら止める。
        /// B は呼び出し側が、これが返るまで閉じないこと。
        /// </summary>
        public void WriteCsv(TextWriter w, CancellationToken ct = default)
        {
            using (_a.AcquireReader())
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _a.Closing))
                WriteCsvCore(w, linked.Token);
        }

        private void WriteCsvCore(TextWriter w, CancellationToken ct)
        {
            const char d = ',';
            ct.ThrowIfCancellationRequested();
            w.WriteLine(string.Join(",", new[] { "種類", "A 行番号", "B 行番号" }.Concat(_cols.Select(c => CsvExporter.Quote(c.DisplayName, d)))));
            long n = RowCount;
            for (long i = 0; i < n; i++)
            {
                if ((i & 1023) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsStale) throw new InvalidOperationException(StaleText);
                }
                var e = _r.Get(i);
                var (a, b) = Records(i);
                var cells = new List<string>
                {
                    e.Kind == DiffKind.Changed ? "変更" : e.Kind == DiffKind.Added ? "追加" : "削除",
                    e.ARow >= 0 ? (e.ARow + 1).ToString() : "",
                    e.BRow >= 0 ? (e.BRow + 1).ToString() : "",
                };
                foreach (var c in _cols)
                {
                    var f = c.Field;
                    string v = e.Kind == DiffKind.Added ? Show(b!, f)
                        : e.Kind == DiffKind.Deleted ? Show(a!, f)
                        : FieldDiffers(a!, b!, f) ? $"{Show(a!, f)} → {Show(b!, f)}" : Show(b!, f);
                    cells.Add(CsvExporter.Quote(v, d));
                }
                w.WriteLine(string.Join(",", cells));
                if (_cache.Count > 4096) _cache.Clear();
            }
        }
    }
}
