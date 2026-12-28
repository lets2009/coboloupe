using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Settings;
using CoboLoupe.Core.Sorting;
using System.Threading.Tasks;

namespace CoboLoupe.Core.Session
{
    /// <summary>
    /// 開いているデータ 1 件分の状態（画面に依存しない部分）：レイアウトと種別の選択、REDEFINES、表示する列、
    /// セルの表示文字、絞り込み、編集、ステータスの文言。画面はこれを表示して入力を渡すだけにする。
    /// UI スレッドから呼ぶ前提（絞り込みの結果は FilterRunner が別スレッドで集め、Tick で取り込む）。
    /// </summary>
    public sealed class ViewerSession : IDisposable
    {
        private readonly AppSettings _settings;
        private DataDocument? _doc;
        private PairSettings _pair = new PairSettings();
        private int _layoutIndex;
        private bool _allTypes;
        private int _viewIndex = -1; // 切り替え規則の種別（Selector.Views の添字）。-1 は全種別
        private Dictionary<int, int> _redefines = new Dictionary<int, int>();
        private List<ColumnDef> _visibleCols = new List<ColumnDef>();
        private List<ColumnView> _columns = new List<ColumnView>();
        private FilterResult? _view;
        private string _viewLabel = "";
        private CancellationTokenSource? _filterCts;
        private DisplayMode _mode = DisplayMode.Text;
        private readonly Dictionary<long, (byte[] Rec, CellValue[] Cells)> _cache = new Dictionary<long, (byte[], CellValue[])>();
        private long _lastRowCount = -1;
        private long _shownViewCount = -1;
        private int _lastStructureVersion;
        private bool _editedOnly;
        private (string Text, bool IsError) _filterStatus = ("", false);
        private bool _filterRunning;
        // 並べ替え：_sortKeys は表示に反映済みのキー（空なら並べていない）。_unsorted は並べる前の表示（null は全件）
        private List<SortKey> _sortKeys = new List<SortKey>();
        private FilterResult? _unsorted;
        private bool _sortActive;
        private Task<FilterResult>? _sortTask;
        private List<SortKey> _pendingKeys = new List<SortKey>();
        private FilterResult? _pendingBase;
        private CancellationTokenSource? _sortCts;

        public ViewerSession(AppSettings settings) { _settings = settings; }

        // ================= 状態 =================

        public DataDocument? Doc => _doc;
        public PairSettings Pair => _pair;
        public string DataPath { get; private set; } = "";
        public string LayoutPath { get; private set; } = "";
        public DisplayMode Mode => _mode;
        public IReadOnlyList<ColumnView> Columns => _columns;
        public IReadOnlyList<ColumnDef> VisibleColumns => _visibleCols;
        public IReadOnlyDictionary<int, int> Redefines => _redefines;
        public FilterResult? View => _view;
        public string ViewLabel => _viewLabel;
        public bool EditedOnly => _editedOnly;
        public (string Text, bool IsError) FilterStatus => _filterStatus;
        public bool FilterRunning => _filterRunning;
        public IReadOnlyList<SortKey> SortKeys => _sortKeys;
        public bool Sorting => _sortTask != null;
        public bool HasUnsavedEdits => _doc != null && _doc.Edits.HasChanges;
        public long ViewCount => _view?.Count ?? _doc?.RowCount ?? 0;
        public int LayoutChoice { get; private set; }

        public RecordLayout? CurrentLayout =>
            _doc != null && _doc.Layouts.Layouts.Count > 0 ? _doc.Layouts.Layouts[Math.Min(_layoutIndex, _doc.Layouts.Layouts.Count - 1)] : null;

        /// <summary>ツールバーの「レイアウト」の選択肢。規則があれば「全種別」＋種別、なければ 01 の名前。</summary>
        public IReadOnlyList<string> LayoutChoices
        {
            get
            {
                if (_doc == null) return Array.Empty<string>();
                if (_doc.Selector != null)
                {
                    var list = new List<string> { "全種別（先頭の解釈で表示）" };
                    list.AddRange(_doc.Selector.Views.Select(v => v.Label));
                    return list;
                }
                return _doc.Layouts.Layouts.Select(l => l.Name).ToList();
            }
        }

        // ================= 開く・閉じる =================

        public void Open(string data, string layout, LayoutSet set, FileFormat format, int recordLength, SourceEncoding encoding)
        {
            var source = RecordSourceFactory.Open(data, format, recordLength); // 開けなければ例外（今の状態は保つ）
            Close();
            _doc = new DataDocument(source, set);
            _lastStructureVersion = _doc.Edits.StructureVersion;
            DataPath = data;
            LayoutPath = layout;
            _pair = _settings.GetPair(data, layout);
            _pair.Format = format;
            _pair.RecordLength = recordLength;
            _pair.CopybookEncoding = encoding;
            _settings.PushRecent(data, layout);
            var ruleError = ApplySelectorCore();
            RuleWarning = ruleError;
            _layoutIndex = 0;
            _allTypes = _doc.Selector != null;
            _viewIndex = -1;
            LayoutChoice = 0;
            LoadRedefines();
            RebuildColumns();
            _lastRowCount = _doc.RowCount;
        }

        /// <summary>開いたときに切り替え規則が今のコピー句に合わなかった場合の説明（規則なしで開いている）。</summary>
        public string? RuleWarning { get; private set; }

        public void Close()
        {
            ResetSort();
            _filterCts?.Cancel();
            _view = null;
            _viewLabel = "";
            _editedOnly = false;
            _filterRunning = false;
            _filterStatus = ("", false);
            _cache.Clear();
            _doc?.Dispose();
            _doc = null;
            _columns = new List<ColumnView>();
            _visibleCols = new List<ColumnDef>();
        }

        public void Dispose() => Close();

        // ================= レイアウト・種別・REDEFINES =================

        private string? ApplySelectorCore()
        {
            if (_doc == null) return null;
            try
            {
                _doc.Selector = _pair.Rules.Count > 0 ? new LayoutSelector(_doc.Layouts, _pair.Rules) : null;
                return null;
            }
            catch (ArgumentException ex)
            {
                _doc.Selector = null;
                return $"切り替え規則が今のコピー句に合いません。規則を使わずに表示します。\n{ex.Message}";
            }
        }

        /// <summary>切り替え規則を入れ替える。合わなければ規則なしにして説明を返す。</summary>
        public string? ApplyRules(List<LayoutRule> rules)
        {
            _pair.Rules = rules;
            var err = ApplySelectorCore();
            _allTypes = true;
            _viewIndex = -1;
            _layoutIndex = 0;
            LayoutChoice = 0;
            ClearView();
            LoadRedefines();
            RebuildColumns();
            return err;
        }

        /// <summary>レイアウトの選択肢を選ぶ。種別を選んだときはその種別だけに絞り込みを始めて true を返す。</summary>
        public bool ChooseLayout(int index)
        {
            if (_doc == null) return false;
            ClearSort();
            LayoutChoice = index;
            if (_doc.Selector != null)
            {
                _allTypes = index <= 0;
                _viewIndex = _allTypes ? -1 : index - 1;
                _layoutIndex = _allTypes ? 0 : _doc.Selector.Views[_viewIndex].LayoutIndex;
            }
            else { _allTypes = false; _viewIndex = -1; _layoutIndex = Math.Max(0, index); }
            LoadRedefines();
            RebuildColumns();
            if (_doc.Selector != null)
            {
                if (_allTypes && _view != null && _viewLabel.StartsWith("種別", StringComparison.Ordinal)) ClearView();
                else if (!_allTypes) { RunFilter(Array.Empty<FilterCondition>(), true); return true; }
            }
            return false;
        }

        /// <summary>選んでいる種別が強制する REDEFINES の選択（なければ空）。</summary>
        private IReadOnlyDictionary<int, int> ForcedRedefines =>
            _doc?.Selector != null && !_allTypes && _viewIndex >= 0 && _viewIndex < _doc.Selector.Views.Count
                ? _doc.Selector.Views[_viewIndex].Redefines : (IReadOnlyDictionary<int, int>)new Dictionary<int, int>();

        private int? CurrentViewFilter => _doc?.Selector != null && !_allTypes && _viewIndex >= 0 ? _viewIndex : (int?)null;

        private void LoadRedefines()
        {
            _redefines = new Dictionary<int, int>();
            foreach (var kv in _pair.RedefinesSelection)
                if (kv.Key / 1000 == _layoutIndex) _redefines[kv.Key % 1000] = kv.Value;
            // 種別の規則で REDEFINES の定義が決まっていれば、それを優先する
            foreach (var kv in ForcedRedefines) _redefines[kv.Key] = kv.Value;
        }

        private void SaveRedefines()
        {
            foreach (var k in _pair.RedefinesSelection.Keys.Where(k => k / 1000 == _layoutIndex).ToList()) _pair.RedefinesSelection.Remove(k);
            var forced = ForcedRedefines;
            foreach (var kv in _redefines)
                if (!forced.ContainsKey(kv.Key)) _pair.RedefinesSelection[_layoutIndex * 1000 + kv.Key] = kv.Value; // 規則で決まる分は保存しない
        }

        public void ChooseRedefines(int groupId, int alternative)
        {
            _redefines[groupId] = alternative;
            SaveRedefines();
            RebuildColumns();
        }

        public void SetHidden(IEnumerable<string> hidden)
        {
            _pair.HiddenColumns = hidden.ToList();
            RebuildColumns();
        }

        public void SetShowFiller(bool show)
        {
            _pair.ShowFiller = show;
            RebuildColumns();
        }

        public void SetMode(DisplayMode mode)
        {
            _mode = mode;
            RebuildColumns();
        }

        public void SetColumnWidth(string displayName, int width) => _pair.ColumnWidths[displayName] = width;

        private void RebuildColumns()
        {
            var layout = CurrentLayout;
            _cache.Clear();
            if (layout == null) { _visibleCols = new List<ColumnDef>(); _columns = new List<ColumnView>(); return; }
            var hidden = new HashSet<string>(_pair.HiddenColumns, StringComparer.OrdinalIgnoreCase);
            _visibleCols = layout.Columns(_redefines).Where(c => !hidden.Contains(c.DisplayName) && (_pair.ShowFiller || !c.IsFiller)).ToList();
            var cols = new List<ColumnView>();
            foreach (var c in _visibleCols)
            {
                var f = c.Field;
                var tip = new StringBuilder();
                tip.AppendLine(c.DisplayName);
                tip.AppendLine($"PIC {f.Picture}");
                tip.AppendLine($"位置 {f.Offset + 1}〜{f.End}（{f.Length} バイト）");
                tip.Append("型 ").Append(KindLabel(f));
                foreach (var cn in f.Conditions) tip.AppendLine().Append($"88 {cn.Name} = {cn.ValueText}");
                int? saved = _pair.ColumnWidths.TryGetValue(c.DisplayName, out var w) ? w : (int?)null;
                cols.Add(new ColumnView(c, tip.ToString(), f.IsNumeric && _mode != DisplayMode.Hex, WidthChars(c), saved));
            }
            _columns = cols;
        }

        public static string KindLabel(FieldDef f)
        {
            switch (f.Kind)
            {
                case FieldKind.Alphanumeric: return "英数字（半角）";
                case FieldKind.National: return "日本語（全角 EUC）";
                case FieldKind.Zoned: return f.Signed ? "数字（符号付き）" : "数字";
                case FieldKind.Packed: return "パック10進";
                case FieldKind.Binary: return "2進";
                case FieldKind.NativeBinary: return "2進（COMP-5）";
                default: return f.Kind.ToString();
            }
        }

        /// <summary>列の内容の幅（半角の文字数。3〜60）。</summary>
        private int WidthChars(ColumnDef c)
        {
            int chars;
            switch (c.Field.Kind)
            {
                case FieldKind.National: chars = c.Field.Length; break;
                case FieldKind.Packed: case FieldKind.Binary: case FieldKind.NativeBinary: chars = c.Field.Digits + 3; break;
                default: chars = c.Field.Length + 1; break;
            }
            if (_mode == DisplayMode.Hex || _mode == DisplayMode.Both) chars = Math.Max(chars, c.Field.Length * 3);
            return Math.Min(60, Math.Max(3, chars));
        }

        // ================= セルの表示 =================

        public long MapRow(long viewRow) => _view != null ? _view.GetRow(viewRow) : viewRow;

        public string RowHeader(long viewRow) => (MapRow(viewRow) + 1).ToString("N0");

        private (byte[] Rec, CellValue[] Cells) RowData(long docRow)
        {
            if (_cache.TryGetValue(docRow, out var hit)) return hit;
            if (_cache.Count > 4096) _cache.Clear();
            var rec = _doc!.ReadRow(docRow).ToArray();
            var cells = new CellValue[_visibleCols.Count];
            for (int i = 0; i < cells.Length; i++) cells[i] = FieldCodec.Decode(_visibleCols[i].Field, rec);
            var v = (rec, cells);
            _cache[docRow] = v;
            return v;
        }

        public static string Hex(ReadOnlySpan<byte> rec, FieldDef f)
        {
            var sb = new StringBuilder(f.Length * 3);
            for (int i = f.Offset; i < f.End; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(i < rec.Length ? rec[i].ToString("X2") : "··");
            }
            return sb.ToString();
        }

        public CellView GetCell(long viewRow, int col)
        {
            if (_doc == null || col < 0 || col >= _visibleCols.Count) return default;
            try
            {
                long docRow = MapRow(viewRow);
                var (rec, cells) = RowData(docRow);
                var cv = cells[col];
                var f = _visibleCols[col].Field;
                var flags = CellFlags.None;
                if (cv.Status != CellStatus.Ok && !(f.IsNumeric && cv.Text.Length == 0)) flags |= CellFlags.Error;
                if (_doc.Edits.IsFieldEdited(docRow, f)) flags |= CellFlags.Edited;
                switch (_mode)
                {
                    case DisplayMode.Hex: return new CellView(Hex(rec, f), null, flags);
                    case DisplayMode.Both: return new CellView(cv.Text, Hex(rec, f), flags);
                    default: return new CellView(cv.Text, null, flags);
                }
            }
            catch (ArgumentOutOfRangeException) { return default; }
        }

        public string? GetTooltip(long viewRow, int col)
        {
            if (_doc == null || col < 0 || col >= _visibleCols.Count) return null;
            try
            {
                long docRow = MapRow(viewRow);
                var (rec, cells) = RowData(docRow);
                var cv = cells[col];
                var f = _visibleCols[col].Field;
                if (cv.Status == CellStatus.Ok && _mode == DisplayMode.Text) return null;
                var sb = new StringBuilder();
                if ((cv.Status & CellStatus.Unconvertible) != 0) sb.AppendLine("文字に変換できないバイトがあります（· や 〓 で表示）");
                if ((cv.Status & CellStatus.InvalidNumber) != 0) sb.AppendLine(cv.Text.Length == 0 ? "数値項目が空白です" : "数値として正しくないデータです");
                sb.Append("16進: ").Append(Hex(rec, f));
                if (_mode != DisplayMode.Text) sb.AppendLine().Append("値: ").Append(cv.Text);
                return sb.ToString();
            }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        /// <summary>行順ファイルで、レコード長より長い行（切り詰めて表示している）か。</summary>
        public bool IsLongLine(long viewRow)
        {
            if (_doc == null || _doc.Source.Format != FileFormat.LineSequential) return false;
            try
            {
                var r = _doc.Edits.Resolve(MapRow(viewRow));
                return !r.IsInserted && _doc.Source.IsLongLine(r.SourceIndex);
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        public ColumnDef? ColumnAt(int col) => col >= 0 && col < _visibleCols.Count ? _visibleCols[col] : null;

        /// <summary>16 進表示の「文字」欄（1 バイト＝1 文字）。隠している列も、今のレイアウトの項目として扱う。</summary>
        public string HexText(ReadOnlySpan<byte> record) =>
            Text.HexText.Of(record, CurrentLayout?.Columns(_redefines) ?? (IEnumerable<ColumnDef>)Array.Empty<ColumnDef>());

        /// <summary>16 進表示の中身：レコードのバイト・強調する範囲・見出し。</summary>
        public (byte[] Rec, int HlOffset, int HlLength, string Caption)? HexFor(long viewRow, int col)
        {
            if (_doc == null || ViewCount == 0) return null;
            try
            {
                long docRow = MapRow(Math.Min(Math.Max(0, viewRow), ViewCount - 1));
                var rec = _doc.GetRecordBytes(docRow);
                var c = ColumnAt(col);
                string caption = $"レコード {docRow + 1:N0}（{rec.Length} バイト）";
                if (c != null)
                {
                    var cv = FieldCodec.Decode(c.Field, rec);
                    caption += $"   選択セル {c.DisplayName}（位置 {c.Field.Offset + 1}, {c.Field.Length} バイト, {c.Field.Picture}）= {cv.Text}";
                }
                if (_doc.Selector != null)
                {
                    int vi = _doc.Selector.SelectView(rec);
                    caption += vi >= 0 ? $"   種別: {_doc.Selector.Views[vi].Label}" : "   種別: 規則に当てはまらない";
                }
                return (rec, c?.Field.Offset ?? 0, c?.Field.Length ?? 0, caption);
            }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        /// <summary>行番号（元のファイルの 0 始まり）へ移動するときの表示行。絞り込み中はその行以降で最初に一致した行。</summary>
        public long GoToTarget(long docRow)
        {
            long count = ViewCount;
            if (count == 0) return 0;
            long target = docRow;
            if (_sortActive && _view != null)
            {
                // 並べた表示の中を探す（並べ替えは 2,000 万件までなので順に見て足りる）
                for (long i = 0; i < _view.Count; i++) if (_view.GetRow(i) == docRow) return i;
                return -1;
            }
            if (_view != null)
            {
                long lo = 0, hi = _view.Count - 1, found = _view.Count - 1;
                while (lo <= hi) { long mid = (lo + hi) / 2; if (_view.GetRow(mid) >= docRow) { found = mid; hi = mid - 1; } else lo = mid + 1; }
                target = found;
            }
            return Math.Max(0, Math.Min(count - 1, target));
        }

        /// <summary>元の行番号が今の表示の何行目か。表示に無ければ -1（絞り込み・並べ替え中）。</summary>
        public long FindInView(long docRow)
        {
            if (_doc == null || docRow < 0) return -1;
            if (_view == null) return docRow < _doc.RowCount ? docRow : -1;
            if (_sortActive)
            {
                for (long i = 0; i < _view.Count; i++) if (_view.GetRow(i) == docRow) return i;
                return -1;
            }
            long lo = 0, hi = _view.Count - 1;
            while (lo <= hi)
            {
                long mid = (lo + hi) / 2, r = _view.GetRow(mid);
                if (r == docRow) return mid;
                if (r < docRow) lo = mid + 1; else hi = mid - 1;
            }
            return -1;
        }

        // ================= 絞り込み =================

        /// <summary>条件で絞り込みを始める。条件がなく種別も選んでいなければ解除。条件が正しくなければエラー文を返す。</summary>
        public string? RunFilter(IReadOnlyList<FilterCondition> conds, bool trimTrailingSpaces)
        {
            if (_doc == null) return null;
            int? viewIndex = CurrentViewFilter;
            if (conds.Count == 0 && viewIndex == null) { ClearView(); return null; }
            if (!FilterPredicate.TryCompile(conds, new FilterOptions(trimTrailingSpaces, ViewIndex: viewIndex), _doc, out var pred, out var err))
            {
                _filterStatus = (err ?? "条件を確認してください", true);
                return _filterStatus.Text;
            }
            StartView(pred!, conds.Count == 0 ? $"種別 {_doc.Selector!.Views[_viewIndex].Label} のみ" : "絞り込み結果");
            return null;
        }

        /// <summary>そのセルの値で絞り込む（空なら「空白」）。</summary>
        public string? FilterByValue(long viewRow, int col)
        {
            var c = ColumnAt(col);
            if (_doc == null || c == null || ViewCount == 0) return null;
            var text = _doc.GetCell(MapRow(viewRow), c).Text;
            var conds = new List<FilterCondition> { new FilterCondition(c, text.Length == 0 ? FilterOp.IsBlank : FilterOp.Equals, text) };
            if (!FilterPredicate.TryCompile(conds, new FilterOptions(true, ViewIndex: CurrentViewFilter), _doc, out var pred, out var err))
            {
                _filterStatus = (err ?? "", true);
                return _filterStatus.Text;
            }
            StartView(pred!, $"{c.DisplayName} ＝ 「{text}」");
            return null;
        }

        private void StartView(Func<ReadOnlyMemory<byte>, bool> pred, string label)
        {
            ResetSort();
            _filterCts?.Cancel();
            _filterCts = new CancellationTokenSource();
            _editedOnly = false;
            _view = FilterRunner.Start(_doc!, pred, _filterCts.Token);
            _viewLabel = label;
            _filterRunning = true;
            _shownViewCount = -1;
            UpdateFilterStatus();
        }

        public void CancelFilter() => _filterCts?.Cancel();

        public void ClearView()
        {
            ResetSort();
            _filterCts?.Cancel();
            _view = null;
            _viewLabel = "";
            _editedOnly = false;
            _filterRunning = false;
            _filterStatus = ("", false);
            if (_doc != null && _doc.Selector != null && !_allTypes)
            {
                // 種別を選んでいる場合は、全種別に戻す
                LayoutChoice = 0;
                _allTypes = true;
                _viewIndex = -1;
                _layoutIndex = 0;
                LoadRedefines();
                RebuildColumns();
            }
            _cache.Clear();
        }

        public void ToggleEditedOnly()
        {
            if (_doc == null) return;
            if (_editedOnly) { ClearView(); return; }
            ResetSort();
            _filterCts?.Cancel();
            _view = FilterResult.FromRows(_doc.Edits.EditedRowNumbers(), _doc.RowCount);
            _viewLabel = "編集した行だけ";
            _editedOnly = true;
            _filterRunning = false;
            _filterStatus = ("", false);
        }

        private void UpdateFilterStatus()
        {
            if (_view == null || _editedOnly || _sortActive) return;
            long scanned = _view.ScannedRows, total = Math.Max(1, _view.TotalRows);
            if (_view.Error != null) _filterStatus = ("エラー: " + _view.Error.Message, true);
            else if (_view.IsCancelled) _filterStatus = ($"中止しました（一致 {_view.Count:N0} 件 / 走査 {scanned:N0} 件）", false);
            else if (_view.IsComplete) _filterStatus = ($"一致 {_view.Count:N0} 件 / 全 {_view.TotalRows:N0} 件", false);
            else _filterStatus = ($"一致 {_view.Count:N0} 件 / 走査 {scanned * 100 / total}%…", false);
            if (_view.IsComplete || _view.IsCancelled || _view.Error != null) _filterRunning = false;
        }

        /// <summary>定期的に呼ぶ（300 ms ごと）。絞り込みの進み具合・行順ファイルの数え上げを取り込む。</summary>
        public SessionChange Tick()
        {
            if (_doc == null) return SessionChange.None;
            var change = SessionChange.None;
            if (_sortTask != null && _sortTask.IsCompleted) change |= TakeSortResult();
            if (_view != null)
            {
                if (_view.Count != _shownViewCount) { _shownViewCount = _view.Count; change |= SessionChange.RowCount; }
                UpdateFilterStatus();
                change |= SessionChange.Status;
            }
            if (_doc.RowCount != _lastRowCount)
            {
                _lastRowCount = _doc.RowCount;
                if (_view == null) change |= SessionChange.RowCount;
                change |= SessionChange.Status;
            }
            else if (!_doc.Source.IsCountFinal) change |= SessionChange.Status;
            return change;
        }

        // ================= 並べ替え =================

        /// <summary>今の表示（絞り込み中ならその結果）をキーで並べ替え始める。キーが空なら解除。だめなら理由を返す。</summary>
        public string? Sort(IReadOnlyList<SortKey> keys)
        {
            if (_doc == null) return null;
            if (keys.Count == 0) { ClearSort(); return null; }
            if (_filterRunning) return "絞り込みが終わってから並べ替えてください";
            var baseView = _sortActive ? _unsorted : _view;
            long count = baseView?.Count ?? _doc.RowCount;
            var err = RowSorter.CheckSize(count, keys);
            if (err != null) return err;
            CancelSort();
            _sortCts = new CancellationTokenSource();
            _pendingKeys = keys.ToList();
            _pendingBase = baseView;
            Func<long, long>? sel = baseView == null ? null : (Func<long, long>)baseView.GetRow;
            _sortTask = RowSorter.SortAsync(_doc, sel, count, _pendingKeys, null, _sortCts.Token);
            _filterStatus = ("並べ替え中…", false);
            return null;
        }

        /// <summary>見出しのクリック：先頭キーでない列は昇順、昇順なら降順、降順なら解除。</summary>
        public string? ToggleSort(int col)
        {
            var c = ColumnAt(col);
            if (_doc == null || c == null) return null;
            var current = Sorting ? _pendingKeys : _sortKeys;
            var first = current.Count > 0 ? current[0] : null;
            bool same = first != null && first.Column.DisplayName == c.DisplayName && first.Column.Field == c.Field;
            if (!same) return Sort(new[] { new SortKey(c) });
            if (!first!.Descending) return Sort(new[] { new SortKey(c, true) });
            ClearSort();
            return null;
        }

        /// <summary>並べ替えをやめて、並べる前の表示に戻す。</summary>
        public void ClearSort()
        {
            bool wasActive = _sortActive;
            var before = _unsorted;
            ResetSort();
            if (wasActive)
            {
                _view = before;
                _shownViewCount = -1;
                _cache.Clear();
                _filterStatus = ("", false);
                UpdateFilterStatus();
            }
            else if (_filterStatus.Text == "並べ替え中…") _filterStatus = ("", false);
        }

        public void CancelSort()
        {
            if (_sortTask != null && _filterStatus.Text == "並べ替え中…") _filterStatus = ("並べ替えを中止しました", false);
            _sortCts?.Cancel();
            _sortCts = null;
            _sortTask = null;
        }

        /// <summary>並べ替えの状態だけを消す（表示は呼び出し側が決める）。</summary>
        private void ResetSort()
        {
            CancelSort();
            _sortKeys = new List<SortKey>();
            _unsorted = null;
            _sortActive = false;
        }

        private SessionChange TakeSortResult()
        {
            var t = _sortTask!;
            _sortTask = null;
            _sortCts = null;
            if (t.IsCanceled || (t.Exception?.InnerException is OperationCanceledException))
            {
                _filterStatus = ("並べ替えを中止しました", false);
                return SessionChange.Status;
            }
            if (t.Exception?.InnerException is InvalidOperationException tooMany)
            {
                _filterStatus = (tooMany.Message, true);
                return SessionChange.Status;
            }
            if (t.IsFaulted)
            {
                _filterStatus = ("並べ替えのエラー: " + (t.Exception?.InnerException?.Message ?? ""), true);
                return SessionChange.Status;
            }
            if (!_sortActive) _unsorted = _pendingBase;
            _sortActive = true;
            _sortKeys = _pendingKeys;
            _view = t.Result;
            _shownViewCount = -1;
            _cache.Clear();
            _filterStatus = ($"並べ替えました（{_view.Count:N0} 件）", false);
            return SessionChange.RowCount | SessionChange.Data | SessionChange.Status;
        }

        // ================= 編集 =================

        /// <summary>セルの編集を確定する。受け付けられなければ理由を返す。</summary>
        public string? CommitEdit(long viewRow, int col, string text)
        {
            if (_doc == null || col < 0 || col >= _visibleCols.Count) return null;
            if (_mode == DisplayMode.Hex) return "16進表示では編集できません。表示を「文字」にしてください。";
            long docRow = MapRow(viewRow);
            _doc.TrySetCell(docRow, _visibleCols[col], text, out var err);
            _cache.Remove(docRow);
            return err;
        }

        /// <summary>編集（元に戻す・行の追加削除を含む）のあとに呼ぶ。</summary>
        public SessionChange OnEditsChanged()
        {
            _cache.Clear();
            if (_doc == null) return SessionChange.None;
            var change = SessionChange.Data | SessionChange.Status | SessionChange.RowCount;
            bool structural = _doc.Edits.StructureVersion != _lastStructureVersion;
            _lastStructureVersion = _doc.Edits.StructureVersion;
            if (_editedOnly)
            {
                ResetSort(); // 作り直すと元の順に戻るので、並べ替えは解除する
                // 「編集した行だけ」は編集のたびに作り直す（行の追加・削除で行番号がずれても追従する）
                _view = FilterResult.FromRows(_doc.Edits.EditedRowNumbers(), _doc.RowCount);
            }
            else if (structural && (_view != null || _sortTask != null))
            {
                // 行の追加・削除で行番号がずれたので、絞り込み・並べ替え（実行中も）を解除する
                bool wasTypeView = !_allTypes;
                bool sorting = _sortActive || _sortTask != null;
                bool filtered = _view != null && (!_sortActive || _unsorted != null);
                ClearView();
                _filterStatus = ($"行の追加・削除をしたので、{(filtered && sorting ? "絞り込みと並べ替え" : sorting ? "並べ替え" : "絞り込み")}を解除しました", false);
                if (wasTypeView) change |= SessionChange.Columns;
            }
            return change;
        }

        /// <summary>表示行の範囲を元の行番号の一覧にする。</summary>
        public List<long> DocRows(long r0, long r1)
        {
            var list = new List<long>();
            for (long r = r0; r <= r1 && r < ViewCount; r++) list.Add(MapRow(r));
            return list;
        }

        // ================= コピー =================

        /// <summary>表示行 r0..r1・列 c0..c1 を Excel に貼れる形（TSV と CF_HTML）にする。</summary>
        public (string Tsv, string Html, long Rows, int Cols)? BuildCopy(long r0, long r1, int c0, int c1, bool withHeader)
        {
            if (_doc == null || ViewCount == 0) return null;
            long rows = r1 - r0 + 1;
            if (rows <= 0 || c1 < c0) return null;
            var headers = withHeader ? Enumerable.Range(c0, c1 - c0 + 1).Select(c => _columns[c].Header).ToList() : null;
            var data = new List<IReadOnlyList<string>>((int)Math.Min(rows, int.MaxValue));
            for (long r = r0; r <= r1; r++)
            {
                var row = new string[c1 - c0 + 1];
                for (int c = c0; c <= c1; c++) row[c - c0] = GetCell(r, c).Text;
                data.Add(row);
                if (_cache.Count > 4096) _cache.Clear();
            }
            var (tsv, html) = ClipboardFormatter.Build(headers, data);
            return (tsv, html, rows, c1 - c0 + 1);
        }

        // ================= ステータス =================

        public string StatusFile
        {
            get
            {
                if (_doc == null) return "データを開いてください（ファイル → データを開く、またはデータとコピー句をドラッグ＆ドロップ）";
                var src = _doc.Source;
                string fmt = src.Format == FileFormat.Fixed ? "固定長" : src.Format == FileFormat.FixedWithNewline ? "固定長＋改行" : "行順";
                return $"{fmt} {src.RecordLength} バイト";
            }
        }

        public string StatusCount
        {
            get
            {
                if (_doc == null) return "";
                var src = _doc.Source;
                var s = src.IsCountFinal ? $"{_doc.RowCount:N0} 件" : $"走査中 {_doc.RowCount:N0} 件〜";
                if (src.TrailingBytes > 0) s += $"（端数 {src.TrailingBytes} バイト）";
                return s;
            }
        }

        public string StatusEdits
        {
            get
            {
                if (_doc == null) return "";
                var e = _doc.Edits;
                return e.HasChanges ? $"編集 {e.ChangedRecordCount:N0} 件・削除 {e.DeletedCount:N0}・追加 {e.InsertedCount:N0}（未書き出し）" : "編集なし";
            }
        }

        public string StatusView
        {
            get
            {
                if (_doc == null || _view == null) return "";
                if (!_sortActive) return $"表示中: {_viewLabel}";
                var k = _sortKeys[0];
                var keys = $"並べ替え：{k.Column.DisplayName} {(k.Descending ? "▼" : "▲")}{(_sortKeys.Count > 1 ? " ほか" : "")}";
                return _unsorted == null ? $"表示中: {keys}" : $"表示中: {_viewLabel}・{keys}";
            }
        }

        /// <summary>書き出しの既定のファイル名（元のデータと同じフォルダ）。</summary>
        public string SuggestName(string suffix, string? ext = null)
        {
            var dir = Path.GetDirectoryName(DataPath) ?? "";
            var name = Path.GetFileNameWithoutExtension(DataPath) + suffix + (ext ?? Path.GetExtension(DataPath));
            return Path.Combine(dir, name);
        }
    }
}
