using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;

namespace CoboLoupe.Desktop.Controls;

/// <summary>表の 1 列。</summary>
public sealed class GridColumn
{
    public string Header { get; set; } = "";
    public string Tooltip { get; set; } = "";
    public double Width { get; set; } = 100;
    public bool RightAlign { get; set; }
    public ColumnDef? Column { get; set; }
    /// <summary>並べ替えの印（"" / "▲" / "▼"）。見出しの右端に出す。</summary>
    public string SortMark { get; set; } = "";
}

public enum GridSelectionMode { Cells, Rows, Columns }

public sealed class CellEditEventArgs : EventArgs
{
    public long Row { get; init; }
    public int Column { get; init; }
    public string Text { get; init; } = "";
    /// <summary>受け付けられなかった場合に理由を入れる（編集を続ける）。</summary>
    public string? Error { get; set; }
}

/// <summary>
/// 自前描画の仮想表。見えている行だけ CellProvider から取り出して描く。行数は 64 ビット
/// （縦の ScrollBar は double なので行番号をそのまま持てる）。
/// </summary>
public sealed class VirtualGrid : Grid
{
    private readonly Surface _surface;
    private readonly ScrollBar _vs = new() { Orientation = Orientation.Vertical, AllowAutoHide = false };
    private readonly ScrollBar _hs = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false };
    private readonly Canvas _overlay = new();
    private readonly TextBox _editor = new()
    {
        IsVisible = false, MinHeight = 0, MinWidth = 0, Padding = new Thickness(3, 0), BorderThickness = new Thickness(1),
        VerticalContentAlignment = VerticalAlignment.Center, AcceptsReturn = false, AcceptsTab = false,
    };
    private readonly DispatcherTimer _tipTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private List<GridColumn> _cols = new();
    private long _rowCount;
    private long _top;
    private double _hOffset;
    private bool _twoLine;
    private double _wheelAcc;
    private bool _updatingScroll;
    private long _editRow = -1;
    private int _editCol = -1;
    private long _editRowAfter;
    private int _editColAfter;

    public Func<long, int, CellView>? CellProvider { get; set; }
    public Func<long, string>? RowHeaderProvider { get; set; }
    public Func<long, bool>? RowMarkProvider { get; set; }
    public Func<long, int, string?>? CellTooltipProvider { get; set; }

    public long AnchorRow { get; private set; }
    public long FocusRow { get; private set; }
    public int AnchorCol { get; private set; }
    public int FocusCol { get; private set; }
    public GridSelectionMode SelectionMode { get; private set; } = GridSelectionMode.Cells;

    public event EventHandler? SelectionChanged;
    public event EventHandler<CellEditEventArgs>? CellEditCommitting;
    public event EventHandler<int>? ColumnWidthChanged;
    /// <summary>修飾キーなしで列見出しをクリックした（ドラッグで別の列へ動かさずに離した）。</summary>
    public event EventHandler<int>? ColumnHeaderClicked;
    /// <summary>読み取り専用のとき、行（セルか行見出し）をダブルクリックした。</summary>
    public event EventHandler<long>? RowActivated;

    /// <summary>編集させない（比較結果など）。</summary>
    public bool IsReadOnly { get; set; }
    /// <summary>行見出しの最小の幅（px）。行見出しに長い文言を出すとき。</summary>
    public double RowHeaderMinWidth { get; set; }
    /// <summary>右クリック。引数は表の中の位置。</summary>
    public event EventHandler<Point>? CellContextMenuRequested;

    public VirtualGrid()
    {
        _surface = new Surface(this);
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        RowDefinitions = new RowDefinitions("*,Auto");
        Children.Add(_surface);
        Children.Add(_overlay);
        SetColumn(_vs, 1); Children.Add(_vs);
        SetRow(_hs, 1); Children.Add(_hs);
        _overlay.Children.Add(_editor);
        _overlay.ClipToBounds = true;
        _overlay.IsHitTestVisible = true;
        _overlay.Background = null;

        _vs.SmallChange = 1;
        _vs.ValueChanged += (_, _) => SetTopFromScroll();
        _hs.SmallChange = 40;
        _hs.ValueChanged += (_, _) =>
        {
            if (_updatingScroll) return;
            _hOffset = _hs.Value; HideEditor(false); _surface.InvalidateVisual();
        };
        _editor.AddHandler(KeyDownEvent, EditorKeyDown, RoutingStrategies.Tunnel);
        _editor.LostFocus += (_, _) => { if (_editor.IsVisible) CommitEditor(keepFocusOnError: false); };
        _tipTimer.Tick += (_, _) => { _tipTimer.Stop(); ToolTip.SetIsOpen(_editor, false); ToolTip.SetTip(_editor, null); };
        _surface.SizeChanged += (_, _) => UpdateScrollBars();
        SetFont(new FontFamily("BIZ UDPGothic, Meiryo UI, Yu Gothic UI, Hiragino Sans, Noto Sans CJK JP, sans-serif"), 13);
    }

    // ---------------- 公開プロパティ ----------------

    public IReadOnlyList<GridColumn> Columns => _cols;

    public FontFamily GridFontFamily { get; private set; } = FontFamily.Default;
    public double GridFontSize { get; private set; } = 13;

    public void SetFont(FontFamily family, double size)
    {
        GridFontFamily = family; GridFontSize = size;
        _surface.ResetFont();
        _editor.FontFamily = family; _editor.FontSize = size;
        UpdateScrollBars();
        _surface.InvalidateVisual();
    }

    public void SetColumns(List<GridColumn> cols)
    {
        HideEditor(false);
        _cols = cols;
        if (FocusCol >= _cols.Count) FocusCol = AnchorCol = Math.Max(0, _cols.Count - 1);
        UpdateScrollBars();
        _surface.InvalidateVisual();
    }

    public long RowCount
    {
        get => _rowCount;
        set
        {
            _rowCount = Math.Max(0, value);
            if (FocusRow >= _rowCount) FocusRow = AnchorRow = Math.Max(0, _rowCount - 1);
            if (AnchorRow >= _rowCount) AnchorRow = Math.Max(0, _rowCount - 1);
            if (_top > MaxTop) _top = MaxTop;
            UpdateScrollBars();
            _surface.InvalidateVisual();
        }
    }

    public bool TwoLine
    {
        get => _twoLine;
        set { _twoLine = value; UpdateScrollBars(); _surface.InvalidateVisual(); }
    }

    public long TopRow => _top;
    public bool IsEditing => _editor.IsVisible;
    /// <summary>表（またはセル編集の入力欄）にキーボードの入力先があるか。</summary>
    public bool HasKeyboardFocus => _surface.IsFocused || _editor.IsFocused;
    public bool EditorHasFocus => _editor.IsVisible && _editor.IsFocused;

    public double LineHeight => _surface.LineHeight;
    public double RowHeight => LineHeight * (_twoLine ? 2 : 1);
    private double HeaderHeight => LineHeight + 2;
    private double RowHeaderWidth => Math.Max(Math.Max(60, RowHeaderMinWidth), _surface.MeasureWidth(new string('0', Math.Max(6, _rowCount.ToString().Length + 1))) + 12);
    private double DataTop => HeaderHeight;
    private double DataLeft => RowHeaderWidth;
    private double DataWidth => Math.Max(0, _surface.Bounds.Width - DataLeft);
    private double DataHeight => Math.Max(0, _surface.Bounds.Height - DataTop);
    public int VisibleRows => Math.Max(1, (int)(DataHeight / RowHeight));
    private long MaxTop => Math.Max(0, _rowCount - VisibleRows);
    private double TotalColumnsWidth => _cols.Sum(c => c.Width);

    /// <summary>開発用：描画にかかった時間（ms）を集める。null なら集めない。</summary>
    public static List<double>? RenderTimes;

    public void FocusGrid() => _surface.Focus();
    public double MeasureText(string s) => _surface.MeasureWidth(s);

    public void InvalidateData()
    {
        HideEditor(false);
        _surface.InvalidateVisual();
    }

    // ---------------- スクロール ----------------

    private void UpdateScrollBars()
    {
        if (_updatingScroll) return;
        _updatingScroll = true;
        try
        {
            long maxTop = MaxTop;
            if (_top > maxTop) _top = maxTop;
            _vs.Minimum = 0;
            _vs.Maximum = maxTop;
            _vs.ViewportSize = VisibleRows;
            _vs.LargeChange = VisibleRows;
            _vs.IsEnabled = maxTop > 0;
            if ((long)_vs.Value != _top) _vs.Value = _top;

            double maxH = Math.Max(0, TotalColumnsWidth - DataWidth);
            _hs.IsVisible = maxH > 0;
            if (_hOffset > maxH) _hOffset = maxH;
            _hs.Minimum = 0;
            _hs.Maximum = maxH;
            _hs.ViewportSize = Math.Max(1, DataWidth);
            _hs.LargeChange = Math.Max(1, DataWidth);
            if (_hs.Value != _hOffset) _hs.Value = _hOffset;
        }
        finally { _updatingScroll = false; }
    }

    private void SetTopFromScroll()
    {
        if (_updatingScroll) return;
        long t = (long)Math.Round(_vs.Value);
        t = Math.Max(0, Math.Min(MaxTop, t));
        if (t != _top) { _top = t; HideEditor(false); _surface.InvalidateVisual(); }
    }

    public void ScrollToRow(long row)
    {
        _top = Math.Max(0, Math.Min(MaxTop, row));
        UpdateScrollBars();
        _surface.InvalidateVisual();
    }

    public void EnsureVisible(long row, int col)
    {
        if (row < _top) _top = row;
        else if (row >= _top + VisibleRows) _top = row - VisibleRows + 1;
        _top = Math.Max(0, Math.Min(MaxTop, _top));
        if (col >= 0 && col < _cols.Count)
        {
            double x = ColumnX(col);
            if (x < 0) _hOffset += x;
            else if (x + _cols[col].Width > DataWidth) _hOffset += x + _cols[col].Width - DataWidth;
            _hOffset = Math.Max(0, _hOffset);
        }
        UpdateScrollBars();
        _surface.InvalidateVisual();
    }

    private void OnWheel(PointerWheelEventArgs e)
    {
        double dx = e.Delta.X, dy = e.Delta.Y;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && dx == 0) { dx = dy; dy = 0; }
        if (dx != 0)
            _hOffset = Math.Max(0, Math.Min(Math.Max(0, TotalColumnsWidth - DataWidth), _hOffset - dx * 50));
        if (dy != 0)
        {
            _wheelAcc += -dy * 3;
            long lines = (long)_wheelAcc;
            _wheelAcc -= lines;
            _top = Math.Max(0, Math.Min(MaxTop, _top + lines));
        }
        UpdateScrollBars();
        HideEditor(false);
        _surface.InvalidateVisual();
        e.Handled = true;
    }

    // ---------------- 位置計算 ----------------

    /// <summary>データ領域の左端からの列の x（横スクロールを反映）。</summary>
    private double ColumnX(int col)
    {
        double x = -_hOffset;
        for (int i = 0; i < col; i++) x += _cols[i].Width;
        return x;
    }

    private Rect CellRect(long row, int col)
    {
        double y = DataTop + (row - _top) * RowHeight;
        return new Rect(DataLeft + ColumnX(col), y, _cols[col].Width, RowHeight);
    }

    private (long Row, int Col, bool InHeader, bool InRowHeader) HitTest(Point p)
    {
        bool inHeader = p.Y < DataTop;
        bool inRowHeader = p.X < DataLeft;
        long row = inHeader ? -1 : _top + (long)((p.Y - DataTop) / RowHeight);
        if (row >= _rowCount) row = -1;
        int col = -1;
        if (!inRowHeader)
        {
            double x = p.X - DataLeft + _hOffset, acc = 0;
            for (int i = 0; i < _cols.Count; i++)
            {
                if (x >= acc && x < acc + _cols[i].Width) { col = i; break; }
                acc += _cols[i].Width;
            }
        }
        return (row, col, inHeader, inRowHeader);
    }

    private int ResizeBorderAt(Point p)
    {
        if (p.Y >= DataTop) return -1;
        for (int i = 0; i < _cols.Count; i++)
        {
            double right = DataLeft + ColumnX(i) + _cols[i].Width;
            if (Math.Abs(p.X - right) <= 3) return i;
        }
        return -1;
    }

    // ---------------- 選択 ----------------

    public (long First, long Last) SelectedRowRange()
    {
        if (_rowCount == 0) return (0, -1);
        if (SelectionMode == GridSelectionMode.Columns) return (0, _rowCount - 1);
        return (Math.Min(AnchorRow, FocusRow), Math.Max(AnchorRow, FocusRow));
    }

    public (int First, int Last) SelectedColumnRange()
    {
        if (_cols.Count == 0) return (0, -1);
        if (SelectionMode == GridSelectionMode.Rows) return (0, _cols.Count - 1);
        return (Math.Min(AnchorCol, FocusCol), Math.Max(AnchorCol, FocusCol));
    }

    public void SelectAll()
    {
        SelectionMode = GridSelectionMode.Rows;
        AnchorRow = 0; FocusRow = Math.Max(0, _rowCount - 1);
        _surface.InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectCell(long row, int col, bool extend = false)
    {
        if (_rowCount == 0 || _cols.Count == 0) return;
        row = Math.Max(0, Math.Min(_rowCount - 1, row));
        col = Math.Max(0, Math.Min(_cols.Count - 1, col));
        FocusRow = row; FocusCol = col;
        if (!extend) { AnchorRow = row; AnchorCol = col; SelectionMode = GridSelectionMode.Cells; }
        EnsureVisible(row, SelectionMode == GridSelectionMode.Rows ? -1 : col);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectRows(long row, bool extend)
    {
        SelectionMode = GridSelectionMode.Rows;
        if (!extend) AnchorRow = row;
        FocusRow = row;
        _surface.InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------------- マウス ----------------

    private int _resizeCol = -1;
    private double _resizeStartX, _resizeStartW;
    private bool _dragging;
    private int _headerClickCol = -1; // 修飾キーなしで押した列見出し（離したときに並べ替えの合図にする）
    private string _lastTip = "";

    private void OnPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(_surface);
        var props = e.GetCurrentPoint(_surface).Properties;
        _surface.Focus();
        if (_editor.IsVisible) CommitEditor(keepFocusOnError: false);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _headerClickCol = -1;
        if (props.IsLeftButtonPressed)
        {
            int rb = ResizeBorderAt(p);
            if (rb >= 0)
            {
                if (e.ClickCount == 2) { AutoFitColumn(rb); e.Handled = true; return; }
                _resizeCol = rb; _resizeStartX = p.X; _resizeStartW = _cols[rb].Width;
                e.Pointer.Capture(_surface);
                e.Handled = true;
                return;
            }
        }
        var h = HitTest(p);
        if (props.IsRightButtonPressed)
        {
            // 選択範囲の外で右クリックしたらそのセルを選ぶ
            var (r0, r1) = SelectedRowRange(); var (c0, c1) = SelectedColumnRange();
            bool inside = h.Row >= r0 && h.Row <= r1 && (h.InRowHeader || (h.Col >= c0 && h.Col <= c1));
            if (!inside && h.Row >= 0 && h.Col >= 0) SelectCell(h.Row, h.Col);
            else if (!inside && h.Row >= 0 && h.InRowHeader) SelectRows(h.Row, false);
            CellContextMenuRequested?.Invoke(this, p);
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        e.Handled = true;
        if (e.ClickCount == 2 && h.Row >= 0 && !h.InHeader && IsReadOnly) { RowActivated?.Invoke(this, h.Row); return; }
        if (e.ClickCount == 2 && h.Row >= 0 && h.Col >= 0 && !h.InHeader) { BeginEdit(null); return; }
        if (h.InHeader && h.Col >= 0)
        {
            SelectionMode = GridSelectionMode.Columns;
            if (e.KeyModifiers == KeyModifiers.None && e.ClickCount == 1) _headerClickCol = h.Col;
            if (!shift) AnchorCol = h.Col;
            FocusCol = h.Col;
            _surface.InvalidateVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            _dragging = true;
            e.Pointer.Capture(_surface);
            return;
        }
        if (h.InRowHeader && h.Row >= 0) { SelectRows(h.Row, shift); _dragging = true; e.Pointer.Capture(_surface); return; }
        if (h.Row >= 0 && h.Col >= 0)
        {
            SelectCell(h.Row, h.Col, shift);
            _dragging = true;
            e.Pointer.Capture(_surface);
        }
    }

    private void OnMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(_surface);
        if (_resizeCol >= 0)
        {
            _cols[_resizeCol].Width = Math.Max(24, _resizeStartW + p.X - _resizeStartX);
            UpdateScrollBars();
            _surface.InvalidateVisual();
            return;
        }
        _surface.Cursor = ResizeBorderAt(p) >= 0 ? SizeCursor : null;
        var h = HitTest(p);
        if (_dragging && e.GetCurrentPoint(_surface).Properties.IsLeftButtonPressed)
        {
            if (SelectionMode == GridSelectionMode.Columns && h.Col >= 0) { FocusCol = h.Col; _surface.InvalidateVisual(); }
            else if (SelectionMode == GridSelectionMode.Rows && h.Row >= 0) { FocusRow = h.Row; _surface.InvalidateVisual(); }
            else if (h.Row >= 0 && h.Col >= 0) { FocusRow = h.Row; FocusCol = h.Col; _surface.InvalidateVisual(); }
            else if (p.Y > DataTop + DataHeight && _top < MaxTop) { _top++; FocusRow = Math.Min(_rowCount - 1, FocusRow + 1); UpdateScrollBars(); _surface.InvalidateVisual(); }
            else if (p.Y < DataTop && _top > 0 && SelectionMode != GridSelectionMode.Columns) { _top--; FocusRow = Math.Max(0, FocusRow - 1); UpdateScrollBars(); _surface.InvalidateVisual(); }
            return;
        }
        string tip = "";
        if (h.InHeader && h.Col >= 0) tip = _cols[h.Col].Tooltip;
        else if (h.Row >= 0 && h.Col >= 0) tip = CellTooltipProvider?.Invoke(h.Row, h.Col) ?? "";
        if (tip != _lastTip)
        {
            _lastTip = tip;
            ToolTip.SetIsOpen(_surface, false);
            ToolTip.SetTip(_surface, tip.Length == 0 ? null : tip);
        }
    }

    private static readonly Cursor SizeCursor = new(StandardCursorType.SizeWestEast);

    private void OnReleased(PointerReleasedEventArgs e)
    {
        if (_resizeCol >= 0)
        {
            int c = _resizeCol;
            _resizeCol = -1;
            e.Pointer.Capture(null);
            ColumnWidthChanged?.Invoke(this, c);
        }
        if (_dragging)
        {
            _dragging = false;
            e.Pointer.Capture(null);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        int hc = _headerClickCol;
        _headerClickCol = -1;
        if (hc >= 0)
        {
            var h = HitTest(e.GetPosition(_surface));
            if (h.InHeader && h.Col == hc && AnchorCol == hc && FocusCol == hc) ColumnHeaderClicked?.Invoke(this, hc);
        }
    }

    /// <summary>表示中の行を見て列幅を合わせる。</summary>
    public void AutoFitColumn(int c)
    {
        double w = _surface.MeasureWidth(_cols[c].Header) + 16;
        for (int i = 0; i < VisibleRows && _top + i < _rowCount; i++)
        {
            var cell = CellProvider?.Invoke(_top + i, c);
            if (cell == null) continue;
            w = Math.Max(w, _surface.MeasureWidth(cell.Value.Text) + 12);
            if (_twoLine && cell.Value.Text2 != null) w = Math.Max(w, _surface.MeasureWidth(cell.Value.Text2) + 12);
        }
        _cols[c].Width = Math.Min(600, Math.Ceiling(w));
        UpdateScrollBars();
        _surface.InvalidateVisual();
        ColumnWidthChanged?.Invoke(this, c);
    }

    // ---------------- キーボード ----------------

    private void OnKey(KeyEventArgs e)
    {
        if (_rowCount == 0 || _cols.Count == 0) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        long r = FocusRow; int c = FocusCol;
        switch (e.Key)
        {
            case Key.Up: r = ctrl ? 0 : r - 1; break;
            case Key.Down: r = ctrl ? _rowCount - 1 : r + 1; break;
            case Key.Left: c = ctrl ? 0 : c - 1; break;
            case Key.Right: c = ctrl ? _cols.Count - 1 : c + 1; break;
            case Key.Tab: c = shift ? c - 1 : c + 1; shift = false; break;
            case Key.PageUp: r -= VisibleRows; break;
            case Key.PageDown: r += VisibleRows; break;
            case Key.Home: if (ctrl) r = 0; c = 0; break;
            case Key.End: if (ctrl) r = _rowCount - 1; c = _cols.Count - 1; break;
            case Key.F2: BeginEdit(null); e.Handled = true; return;
            case Key.Enter: r = r + 1; break;
            case Key.A when ctrl: SelectAll(); e.Handled = true; return;
            default: return;
        }
        e.Handled = true;
        bool keepMode = shift && SelectionMode != GridSelectionMode.Cells;
        if (keepMode)
        {
            FocusRow = Math.Max(0, Math.Min(_rowCount - 1, r));
            FocusCol = Math.Max(0, Math.Min(_cols.Count - 1, c));
            EnsureVisible(FocusRow, SelectionMode == GridSelectionMode.Rows ? -1 : FocusCol);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        else SelectCell(r, c, shift);
    }

    private void OnText(TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        BeginEdit(e.Text);
        e.Handled = true;
    }

    // ---------------- 編集 ----------------

    public void BeginEdit(string? initialText)
    {
        if (IsReadOnly || _rowCount == 0 || _cols.Count == 0) return;
        SelectCell(FocusRow, FocusCol);
        var rect = CellRect(FocusRow, FocusCol);
        _editRow = FocusRow; _editCol = FocusCol;
        var current = CellProvider?.Invoke(FocusRow, FocusCol).Text ?? "";
        _editor.Text = initialText ?? current;
        Canvas.SetLeft(_editor, rect.X);
        Canvas.SetTop(_editor, rect.Y);
        _editor.Width = Math.Max(rect.Width, 80);
        _editor.Height = LineHeight;
        _editor.IsVisible = true;
        _editor.Focus();
        if (initialText == null) _editor.SelectAll();
        else { _editor.SelectionStart = _editor.SelectionEnd = _editor.Text.Length; _editor.CaretIndex = _editor.Text.Length; }
    }

    private void EditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (CommitEditor(keepFocusOnError: true)) SelectCell(_editRowAfter + 1, _editColAfter);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideEditor(true);
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;
            if (CommitEditor(keepFocusOnError: true)) SelectCell(_editRowAfter, _editColAfter + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1));
        }
    }

    /// <summary>編集中なら確定する（メニュー操作の前など）。受け付けられなかったら false。</summary>
    public bool CommitPendingEdit() => CommitEditor(keepFocusOnError: true);

    private bool CommitEditor(bool keepFocusOnError)
    {
        if (!_editor.IsVisible || _editRow < 0) return true;
        var args = new CellEditEventArgs { Row = _editRow, Column = _editCol, Text = _editor.Text ?? "" };
        CellEditCommitting?.Invoke(this, args);
        if (args.Error != null)
        {
            ToolTip.SetTip(_editor, args.Error);
            ToolTip.SetPlacement(_editor, PlacementMode.Bottom);
            ToolTip.SetIsOpen(_editor, true);
            _tipTimer.Stop(); _tipTimer.Start();
            if (keepFocusOnError) { _editor.Focus(); return false; }
        }
        _editRowAfter = _editRow; _editColAfter = _editCol;
        HideEditor(true);
        return args.Error == null;
    }

    private void HideEditor(bool focusGrid)
    {
        if (!_editor.IsVisible) return;
        _editRow = -1;
        _editor.IsVisible = false;
        if (focusGrid) _surface.Focus();
        _surface.InvalidateVisual();
    }

    // ---------------- 描画面 ----------------

    private sealed class Surface : Control
    {
        private readonly VirtualGrid _g;
        private Typeface _face;
        private double _lineHeight = -1;
        private readonly Dictionary<(string, int, IBrush), FormattedText> _cache = new();

        private static readonly IBrush HeaderBack = new SolidColorBrush(Color.FromRgb(240, 242, 245));
        private static readonly IBrush HeaderSelBack = new SolidColorBrush(Color.FromRgb(220, 230, 245));
        private static readonly IPen GridLine = new Pen(new SolidColorBrush(Color.FromRgb(218, 222, 228)), 1);
        private static readonly IBrush SelBack = new SolidColorBrush(Color.FromRgb(204, 226, 255));
        private static readonly IPen FocusBorder = new Pen(new SolidColorBrush(Color.FromRgb(30, 100, 200)), 2);
        private static readonly IBrush ErrorBack = new SolidColorBrush(Color.FromRgb(255, 220, 220));
        private static readonly IBrush EditedBack = new SolidColorBrush(Color.FromRgb(255, 245, 190));
        private static readonly IBrush DiffBack = new SolidColorBrush(Color.FromRgb(255, 236, 150));
        private static readonly IBrush AddedBack = new SolidColorBrush(Color.FromRgb(214, 240, 214));
        private static readonly IBrush DeletedBack = new SolidColorBrush(Color.FromRgb(250, 214, 214));
        private static readonly IBrush MarkBack = new SolidColorBrush(Color.FromRgb(255, 200, 120));
        private static readonly IBrush Fore = Brushes.Black;
        private static readonly IBrush SortMarkFore = new SolidColorBrush(Color.FromRgb(30, 90, 180));
        private static readonly IBrush Sub = new SolidColorBrush(Color.FromRgb(90, 90, 110));
        private static readonly IBrush Dim = Brushes.DimGray;

        public Surface(VirtualGrid g)
        {
            _g = g;
            Focusable = true;
            ClipToBounds = true;
            _face = new Typeface(FontFamily.Default);
        }

        public void ResetFont()
        {
            _face = new Typeface(_g.GridFontFamily);
            _lineHeight = -1;
            _cache.Clear();
        }

        public double LineHeight
        {
            get
            {
                if (_lineHeight < 0) _lineHeight = Math.Ceiling(Make("あAg", Fore).Height) + 6;
                return _lineHeight;
            }
        }

        private FormattedText Make(string s, IBrush b) =>
            new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, _face, _g.GridFontSize, b);

        public double MeasureWidth(string s) => Make(s, Fore).WidthIncludingTrailingWhitespace;

        /// <summary>同じ文字列・幅・色なら作った FormattedText を使い回す。</summary>
        private FormattedText Text(string s, double maxWidth, IBrush brush)
        {
            int w = (int)Math.Max(1, maxWidth);
            var key = (s, w, brush);
            if (_cache.TryGetValue(key, out var ft)) return ft;
            if (_cache.Count > 6000) _cache.Clear();
            ft = Make(s, brush);
            ft.MaxTextWidth = w; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
            _cache[key] = ft;
            return ft;
        }

        private FormattedText Plain(string s, IBrush b, double maxWidth) => Text(s, maxWidth, b);

        private static void HLine(DrawingContext g, double x0, double x1, double y) => g.DrawLine(GridLine, new Point(x0, y - 0.5), new Point(x1, y - 0.5));
        private static void VLine(DrawingContext g, double x, double y0, double y1) => g.DrawLine(GridLine, new Point(x - 0.5, y0), new Point(x - 0.5, y1));

        public override void Render(DrawingContext g)
        {
            var sw = RenderTimes != null ? System.Diagnostics.Stopwatch.StartNew() : null;
            try { RenderCore(g); }
            catch (Exception ex) { File.AppendAllText(Path.Combine(Path.GetTempPath(), "coboloupe-render.log"), ex + "\n"); }
            if (sw != null) RenderTimes!.Add(sw.Elapsed.TotalMilliseconds);
        }

        private void RenderCore(DrawingContext g)
        {
            var size = Bounds.Size;
            g.FillRectangle(Brushes.White, new Rect(size));
            var cols = _g._cols;
            double rh = _g.RowHeight, lh = LineHeight;
            double dataTop = _g.DataTop, dataLeft = _g.DataLeft, dataW = _g.DataWidth, dataH = _g.DataHeight;
            var (r0, r1) = _g.SelectedRowRange();
            var (c0, c1) = _g.SelectedColumnRange();
            long top = _g._top, rowCount = _g._rowCount;
            int visible = _g.VisibleRows + 1;
            double textPad = Math.Max(0, (lh - Make("あ", Fore).Height) / 2);

            int firstCol = 0; double xAcc = -_g._hOffset;
            while (firstCol < cols.Count && xAcc + cols[firstCol].Width < 0) { xAcc += cols[firstCol].Width; firstCol++; }

            // データ
            using (g.PushClip(new Rect(dataLeft, dataTop, dataW, dataH)))
            {
                for (int i = 0; i < visible; i++)
                {
                    long row = top + i;
                    if (row >= rowCount) break;
                    double y = dataTop + i * rh;
                    double x = dataLeft + xAcc;
                    for (int c = firstCol; c < cols.Count && x < dataLeft + dataW; c++)
                    {
                        var col = cols[c];
                        var rect = new Rect(x, y, col.Width, rh);
                        var cell = _g.CellProvider?.Invoke(row, c) ?? new CellView("", null, CellFlags.None);
                        bool sel = row >= r0 && row <= r1 && c >= c0 && c <= c1;
                        if (sel) g.FillRectangle(SelBack, rect);
                        else if ((cell.Flags & CellFlags.Error) != 0) g.FillRectangle(ErrorBack, rect);
                        else if ((cell.Flags & CellFlags.Edited) != 0) g.FillRectangle(EditedBack, rect);
                        else if ((cell.Flags & CellFlags.Diff) != 0) g.FillRectangle(DiffBack, rect);
                        else if ((cell.Flags & CellFlags.Added) != 0) g.FillRectangle(AddedBack, rect);
                        else if ((cell.Flags & CellFlags.Deleted) != 0) g.FillRectangle(DeletedBack, rect);
                        double inner = col.Width - 8;
                        if (inner > 0 && cell.Text.Length > 0)
                        {
                            var ft = Text(cell.Text, inner, Fore);
                            double tx = col.RightAlign ? x + col.Width - 4 - ft.WidthIncludingTrailingWhitespace : x + 4;
                            g.DrawText(ft, new Point(Math.Max(x + 4, tx), y + textPad));
                        }
                        if (_g._twoLine && cell.Text2 != null && inner > 0)
                            g.DrawText(Text(cell.Text2, inner, Sub), new Point(x + 4, y + lh + textPad));
                        VLine(g, rect.Right, rect.Top, rect.Bottom);
                        HLine(g, rect.Left, rect.Right, rect.Bottom);
                        x += col.Width;
                    }
                }
                // フォーカス枠
                if (IsFocused && _g.FocusRow >= top && _g.FocusRow < top + visible && _g.FocusCol < cols.Count && _g.SelectionMode == GridSelectionMode.Cells)
                {
                    var fr = _g.CellRect(_g.FocusRow, _g.FocusCol);
                    g.DrawRectangle(FocusBorder, new Rect(fr.X + 1, fr.Y + 1, Math.Max(0, fr.Width - 3), Math.Max(0, fr.Height - 3)));
                }
            }

            // 列見出し
            using (g.PushClip(new Rect(dataLeft, 0, dataW, dataTop)))
            {
                double x = dataLeft + xAcc;
                for (int c = firstCol; c < cols.Count && x < dataLeft + dataW; c++)
                {
                    var rect = new Rect(x, 0, cols[c].Width, dataTop);
                    bool colSel = c >= c0 && c <= c1 && (_g.SelectionMode == GridSelectionMode.Columns || r0 <= r1);
                    g.FillRectangle(colSel ? HeaderSelBack : HeaderBack, rect);
                    double markW = cols[c].SortMark.Length > 0 ? _g.MeasureText(cols[c].SortMark) + 4 : 0;
                    if (cols[c].Width > 8 + markW) g.DrawText(Plain(cols[c].Header, Fore, cols[c].Width - 8 - markW), new Point(x + 4, textPad + 1));
                    if (markW > 0 && cols[c].Width > markW + 4) g.DrawText(Plain(cols[c].SortMark, SortMarkFore, markW), new Point(rect.Right - markW - 2, textPad + 1));
                    VLine(g, rect.Right, 0, rect.Bottom);
                    HLine(g, rect.Left, rect.Right, rect.Bottom);
                    x += cols[c].Width;
                }
            }

            // 行見出し（行番号）
            g.FillRectangle(HeaderBack, new Rect(0, 0, dataLeft, size.Height));
            using (g.PushClip(new Rect(0, dataTop, dataLeft, dataH)))
            {
                for (int i = 0; i < visible; i++)
                {
                    long row = top + i;
                    if (row >= rowCount) break;
                    var rect = new Rect(0, dataTop + i * rh, dataLeft, rh);
                    if (_g.RowMarkProvider?.Invoke(row) == true) g.FillRectangle(MarkBack, rect);
                    else if (row >= r0 && row <= r1) g.FillRectangle(HeaderSelBack, rect);
                    var label = _g.RowHeaderProvider?.Invoke(row) ?? (row + 1).ToString("N0");
                    var ft = Plain(label, Dim, dataLeft - 8);
                    g.DrawText(ft, new Point(dataLeft - 6 - ft.WidthIncludingTrailingWhitespace, rect.Y + textPad));
                    HLine(g, rect.Left, rect.Right, rect.Bottom);
                }
            }
            VLine(g, dataLeft, 0, size.Height);
            var no = Plain("No.", Dim, dataLeft);
            g.DrawText(no, new Point((dataLeft - no.Width) / 2, textPad + 1));
            HLine(g, 0, dataLeft, dataTop);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e) => _g.OnWheel(e);
        protected override void OnPointerPressed(PointerPressedEventArgs e) => _g.OnPressed(e);
        protected override void OnPointerMoved(PointerEventArgs e) => _g.OnMoved(e);
        protected override void OnPointerReleased(PointerReleasedEventArgs e) => _g.OnReleased(e);
        protected override void OnKeyDown(KeyEventArgs e) { _g.OnKey(e); if (!e.Handled) base.OnKeyDown(e); }
        protected override void OnTextInput(TextInputEventArgs e) { _g.OnText(e); if (!e.Handled) base.OnTextInput(e); }
        protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
        protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }
    }
}
