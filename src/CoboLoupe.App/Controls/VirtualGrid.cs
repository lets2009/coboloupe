using System.ComponentModel;
using System.Drawing.Drawing2D;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.App.Controls;

/// <summary>グリッドの 1 列。</summary>
public sealed class GridColumn
{
    public string Header { get; set; } = "";
    public string Tooltip { get; set; } = "";
    public int Width { get; set; } = 100;
    public bool RightAlign { get; set; }
    public ColumnDef? Column { get; set; }
}

[Flags]
public enum GridCellFlags { None = 0, Error = 1, Edited = 2 }

/// <summary>1 セル分の表示内容。Text2 は 2 段表示（文字＋16進）の下段。</summary>
public readonly record struct GridCell(string Text, string? Text2, GridCellFlags Flags);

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
/// 自作描画の仮想グリッド。表示している行だけ CellProvider から取り出して描く。行数は 64 ビット。
/// </summary>
public sealed class VirtualGrid : Control
{
    private readonly VScrollBar _vs = new() { Dock = DockStyle.None };
    private readonly HScrollBar _hs = new() { Dock = DockStyle.None };
    private readonly ToolTip _tip = new() { AutomaticDelay = 300, AutoPopDelay = 15000 };
    private readonly TextBox _editor = new() { Visible = false, BorderStyle = BorderStyle.FixedSingle };
    private List<GridColumn> _cols = new();
    private long _rowCount;
    private long _top;
    private int _hOffset;
    private bool _twoLine;
    private string _lastTip = "";
    private int _resizeCol = -1, _resizeStartX, _resizeStartW;
    private bool _dragging;
    private long _editRow = -1;
    private int _editCol = -1;

    public Func<long, int, GridCell>? CellProvider { get; set; }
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
    public event EventHandler<MouseEventArgs>? CellContextMenuRequested;

    public VirtualGrid()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = SystemColors.Window;
        Controls.Add(_vs);
        Controls.Add(_hs);
        Controls.Add(_editor);
        _vs.Scroll += (_, e) => { if (e.Type != ScrollEventType.EndScroll) SetTopFromScroll(); };
        _vs.ValueChanged += (_, _) => SetTopFromScroll();
        _hs.ValueChanged += (_, _) => { _hOffset = _hs.Value; HideEditor(false); Invalidate(); };
        _editor.KeyDown += EditorKeyDown;
        _editor.LostFocus += (_, _) => { if (_editor.Visible) CommitEditor(keepFocusOnError: false); };
    }

    // ---------------- 公開プロパティ ----------------

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<GridColumn> Columns => _cols;

    public void SetColumns(List<GridColumn> cols)
    {
        HideEditor(false);
        _cols = cols;
        if (FocusCol >= _cols.Count) FocusCol = AnchorCol = Math.Max(0, _cols.Count - 1);
        UpdateScrollBars();
        Invalidate();
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public long RowCount
    {
        get => _rowCount;
        set
        {
            _rowCount = Math.Max(0, value);
            if (FocusRow >= _rowCount) FocusRow = AnchorRow = Math.Max(0, _rowCount - 1);
            if (_top > MaxTop) _top = MaxTop;
            UpdateScrollBars();
            Invalidate();
        }
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool TwoLine
    {
        get => _twoLine;
        set { _twoLine = value; UpdateScrollBars(); Invalidate(); }
    }

    public int RowHeight => (TextRenderer.MeasureText("あAg", Font).Height + 6) * (_twoLine ? 2 : 1);
    private int LineHeight => TextRenderer.MeasureText("あAg", Font).Height + 6;
    private int HeaderHeight => LineHeight + 2;
    private int RowHeaderWidth => Math.Max(60, TextRenderer.MeasureText(new string('0', Math.Max(6, _rowCount.ToString().Length + 1)), Font).Width + 12);
    private int DataTop => HeaderHeight;
    private int DataLeft => RowHeaderWidth;
    private int DataWidth => Math.Max(0, ClientSize.Width - (_vs.Visible ? _vs.Width : 0) - DataLeft);
    private int DataHeight => Math.Max(0, ClientSize.Height - (_hs.Visible ? _hs.Height : 0) - DataTop);
    private int VisibleRows => Math.Max(1, DataHeight / RowHeight);
    private long MaxTop => Math.Max(0, _rowCount - VisibleRows);
    private int TotalColumnsWidth => _cols.Sum(c => c.Width);

    public void InvalidateData()
    {
        HideEditor(false);
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        _editor.Font = Font;
        UpdateScrollBars();
    }

    // ---------------- スクロール ----------------

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScrollBars();
    }

    private bool _updatingScroll;

    private void UpdateScrollBars()
    {
        if (_updatingScroll) return;
        _updatingScroll = true;
        try
        {
            int sw = SystemInformation.VerticalScrollBarWidth, sh = SystemInformation.HorizontalScrollBarHeight;
            bool needH = TotalColumnsWidth > ClientSize.Width - DataLeft - sw;
            _hs.Visible = needH;
            _vs.Visible = true;
            _vs.SetBounds(ClientSize.Width - sw, 0, sw, Math.Max(0, ClientSize.Height - (needH ? sh : 0)));
            _hs.SetBounds(0, ClientSize.Height - sh, Math.Max(0, ClientSize.Width - sw), sh);

            long maxTop = MaxTop;
            if (_top > maxTop) _top = maxTop;
            int span = ScrollMapper.ToScroll(maxTop, maxTop + 1);
            int large = maxTop <= ScrollMapper.Max ? VisibleRows : Math.Max(1, (int)(VisibleRows * (double)ScrollMapper.Max / Math.Max(1, maxTop)));
            _vs.Minimum = 0;
            _vs.LargeChange = Math.Max(1, large);
            _vs.SmallChange = Math.Max(1, large / Math.Max(1, VisibleRows));
            _vs.Maximum = span + _vs.LargeChange - 1;
            _vs.Enabled = maxTop > 0;
            int v = ScrollMapper.ToScroll(_top, maxTop + 1);
            if (_vs.Value != v) _vs.Value = Math.Min(v, Math.Max(0, _vs.Maximum - _vs.LargeChange + 1));

            int maxH = Math.Max(0, TotalColumnsWidth - DataWidth);
            if (_hOffset > maxH) _hOffset = maxH;
            _hs.Minimum = 0;
            _hs.LargeChange = Math.Max(1, DataWidth);
            _hs.SmallChange = 40;
            _hs.Maximum = Math.Max(0, TotalColumnsWidth - 1);
            if (_hs.Value != _hOffset) _hs.Value = Math.Min(_hOffset, Math.Max(0, _hs.Maximum - _hs.LargeChange + 1));
        }
        finally { _updatingScroll = false; }
    }

    private void SetTopFromScroll()
    {
        if (_updatingScroll) return;
        long maxTop = MaxTop;
        var t = ScrollMapper.ToRow(_vs.Value, maxTop + 1);
        if (_vs.Value >= _vs.Maximum - _vs.LargeChange + 1) t = maxTop;
        if (t != _top) { _top = t; HideEditor(false); Invalidate(); }
    }

    public void ScrollToRow(long row)
    {
        _top = Math.Max(0, Math.Min(MaxTop, row));
        UpdateScrollBars();
        Invalidate();
    }

    public void EnsureVisible(long row, int col)
    {
        if (row < _top) _top = row;
        else if (row >= _top + VisibleRows) _top = row - VisibleRows + 1;
        _top = Math.Max(0, Math.Min(MaxTop, _top));
        if (col >= 0 && col < _cols.Count)
        {
            int x = ColumnX(col);
            if (x < 0) _hOffset += x;
            else if (x + _cols[col].Width > DataWidth) _hOffset += x + _cols[col].Width - DataWidth;
            _hOffset = Math.Max(0, _hOffset);
        }
        UpdateScrollBars();
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((ModifierKeys & Keys.Shift) != 0)
        {
            _hOffset = Math.Max(0, Math.Min(Math.Max(0, TotalColumnsWidth - DataWidth), _hOffset - e.Delta / 2));
            UpdateScrollBars();
        }
        else
        {
            long lines = -(long)e.Delta * SystemInformation.MouseWheelScrollLines / 120;
            _top = Math.Max(0, Math.Min(MaxTop, _top + lines));
            UpdateScrollBars();
        }
        HideEditor(false);
        Invalidate();
    }

    // ---------------- 位置計算 ----------------

    /// <summary>データ領域の左端からの列の x（横スクロールを反映）。</summary>
    private int ColumnX(int col)
    {
        int x = -_hOffset;
        for (int i = 0; i < col; i++) x += _cols[i].Width;
        return x;
    }

    private Rectangle CellRect(long row, int col)
    {
        int y = DataTop + (int)(row - _top) * RowHeight;
        return new Rectangle(DataLeft + ColumnX(col), y, _cols[col].Width, RowHeight);
    }

    private (long Row, int Col, bool InHeader, bool InRowHeader) HitTest(Point p)
    {
        bool inHeader = p.Y < DataTop;
        bool inRowHeader = p.X < DataLeft;
        long row = inHeader ? -1 : _top + (p.Y - DataTop) / RowHeight;
        if (row >= _rowCount) row = -1;
        int col = -1;
        if (!inRowHeader)
        {
            int x = p.X - DataLeft + _hOffset;
            int acc = 0;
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
            int right = DataLeft + ColumnX(i) + _cols[i].Width;
            if (Math.Abs(p.X - right) <= 3) return i;
        }
        return -1;
    }

    // ---------------- 描画 ----------------

    private static readonly Color HeaderBack = Color.FromArgb(240, 242, 245);
    private static readonly Color GridLine = Color.FromArgb(218, 222, 228);
    private static readonly Color SelBack = Color.FromArgb(204, 226, 255);
    private static readonly Color FocusBorder = Color.FromArgb(30, 100, 200);
    private static readonly Color ErrorBack = Color.FromArgb(255, 220, 220);
    private static readonly Color EditedBack = Color.FromArgb(255, 245, 190);
    private static readonly Color MarkBack = Color.FromArgb(255, 200, 120);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        int rh = RowHeight, lh = LineHeight;
        var (r0, r1) = SelectedRowRange();
        var (c0, c1) = SelectedColumnRange();
        using var linePen = new Pen(GridLine);
        using var selBrush = new SolidBrush(SelBack);
        using var headBrush = new SolidBrush(HeaderBack);
        var fmtL = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        var fmtR = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        var fmtC = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;

        int visible = VisibleRows + 1;
        // データ
        var clipData = new Rectangle(DataLeft, DataTop, DataWidth, DataHeight);
        g.SetClip(clipData);
        int firstCol = 0, xAcc = -_hOffset;
        while (firstCol < _cols.Count && xAcc + _cols[firstCol].Width < 0) { xAcc += _cols[firstCol].Width; firstCol++; }
        for (int i = 0; i < visible; i++)
        {
            long row = _top + i;
            if (row >= _rowCount) break;
            int y = DataTop + i * rh;
            int x = DataLeft + xAcc;
            for (int c = firstCol; c < _cols.Count && x < DataLeft + DataWidth; c++)
            {
                var col = _cols[c];
                var rect = new Rectangle(x, y, col.Width, rh);
                var cell = CellProvider?.Invoke(row, c) ?? new GridCell("", null, GridCellFlags.None);
                bool sel = row >= r0 && row <= r1 && c >= c0 && c <= c1;
                if (sel) g.FillRectangle(selBrush, rect);
                else if ((cell.Flags & GridCellFlags.Error) != 0) { using var b = new SolidBrush(ErrorBack); g.FillRectangle(b, rect); }
                else if ((cell.Flags & GridCellFlags.Edited) != 0) { using var b = new SolidBrush(EditedBack); g.FillRectangle(b, rect); }
                var textRect = new Rectangle(rect.X + 4, rect.Y, rect.Width - 8, lh);
                TextRenderer.DrawText(g, cell.Text, Font, textRect, ForeColor, col.RightAlign ? fmtR : fmtL);
                if (_twoLine && cell.Text2 != null)
                    TextRenderer.DrawText(g, cell.Text2, Font, new Rectangle(rect.X + 4, rect.Y + lh, rect.Width - 8, lh), Color.FromArgb(90, 90, 110), fmtL);
                g.DrawLine(linePen, rect.Right - 1, rect.Top, rect.Right - 1, rect.Bottom - 1);
                g.DrawLine(linePen, rect.Left, rect.Bottom - 1, rect.Right - 1, rect.Bottom - 1);
                x += col.Width;
            }
        }
        // フォーカス枠
        if (Focused && FocusRow >= _top && FocusRow < _top + visible && FocusCol < _cols.Count && SelectionMode == GridSelectionMode.Cells)
        {
            var fr = CellRect(FocusRow, FocusCol);
            using var fp = new Pen(FocusBorder, 2);
            g.DrawRectangle(fp, fr.X + 1, fr.Y + 1, fr.Width - 3, fr.Height - 3);
        }
        g.ResetClip();

        // 列見出し
        g.SetClip(new Rectangle(DataLeft, 0, DataWidth, DataTop));
        {
            int x = DataLeft + xAcc;
            for (int c = firstCol; c < _cols.Count && x < DataLeft + DataWidth; c++)
            {
                var rect = new Rectangle(x, 0, _cols[c].Width, DataTop);
                bool colSel = c >= c0 && c <= c1 && (SelectionMode == GridSelectionMode.Columns || r0 <= r1);
                using (var hb = new SolidBrush(colSel ? Color.FromArgb(220, 230, 245) : HeaderBack)) g.FillRectangle(hb, rect);
                TextRenderer.DrawText(g, _cols[c].Header, Font, new Rectangle(rect.X + 4, rect.Y, rect.Width - 8, rect.Height), ForeColor, fmtL);
                g.DrawLine(linePen, rect.Right - 1, 0, rect.Right - 1, rect.Bottom - 1);
                g.DrawLine(linePen, rect.Left, rect.Bottom - 1, rect.Right, rect.Bottom - 1);
                x += _cols[c].Width;
            }
        }
        g.ResetClip();

        // 行見出し（行番号）
        g.FillRectangle(headBrush, 0, 0, DataLeft, ClientSize.Height);
        g.SetClip(new Rectangle(0, DataTop, DataLeft, DataHeight));
        for (int i = 0; i < visible; i++)
        {
            long row = _top + i;
            if (row >= _rowCount) break;
            var rect = new Rectangle(0, DataTop + i * rh, DataLeft, rh);
            if (RowMarkProvider?.Invoke(row) == true) { using var mb = new SolidBrush(MarkBack); g.FillRectangle(mb, rect); }
            else if (row >= r0 && row <= r1) { using var sb = new SolidBrush(Color.FromArgb(220, 230, 245)); g.FillRectangle(sb, rect); }
            var label = RowHeaderProvider?.Invoke(row) ?? (row + 1).ToString("N0");
            TextRenderer.DrawText(g, label, Font, new Rectangle(rect.X, rect.Y, rect.Width - 6, lh), Color.DimGray, fmtR);
            g.DrawLine(linePen, rect.Left, rect.Bottom - 1, rect.Right, rect.Bottom - 1);
        }
        g.ResetClip();
        g.DrawLine(linePen, DataLeft - 1, 0, DataLeft - 1, ClientSize.Height);
        TextRenderer.DrawText(g, "No.", Font, new Rectangle(0, 0, DataLeft, DataTop), Color.DimGray, fmtC);
        g.DrawLine(linePen, 0, DataTop - 1, DataLeft, DataTop - 1);
        if (_vs.Visible && _hs.Visible)
            g.FillRectangle(SystemBrushes.Control, _vs.Left, _hs.Top, _vs.Width, _hs.Height);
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
        Invalidate();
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

    // ---------------- マウス ----------------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_editor.Visible) CommitEditor(keepFocusOnError: false);
        if (e.Button == MouseButtons.Left)
        {
            int rb = ResizeBorderAt(e.Location);
            if (rb >= 0) { _resizeCol = rb; _resizeStartX = e.X; _resizeStartW = _cols[rb].Width; Capture = true; return; }
        }
        var h = HitTest(e.Location);
        bool shift = (ModifierKeys & Keys.Shift) != 0;
        if (e.Button == MouseButtons.Right)
        {
            // 選択範囲の外で右クリックしたらそのセルを選ぶ
            var (r0, r1) = SelectedRowRange(); var (c0, c1) = SelectedColumnRange();
            bool inside = h.Row >= r0 && h.Row <= r1 && (h.InRowHeader || (h.Col >= c0 && h.Col <= c1));
            if (!inside && h.Row >= 0 && h.Col >= 0) SelectCell(h.Row, h.Col);
            else if (!inside && h.Row >= 0 && h.InRowHeader) SelectRows(h.Row, false);
            CellContextMenuRequested?.Invoke(this, e);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (h.InHeader && h.Col >= 0)
        {
            SelectionMode = GridSelectionMode.Columns;
            if (!shift) AnchorCol = h.Col;
            FocusCol = h.Col;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            _dragging = true;
            return;
        }
        if (h.InRowHeader && h.Row >= 0) { SelectRows(h.Row, shift); _dragging = true; return; }
        if (h.Row >= 0 && h.Col >= 0)
        {
            SelectCell(h.Row, h.Col, shift);
            _dragging = true;
        }
    }

    private void SelectRows(long row, bool extend)
    {
        SelectionMode = GridSelectionMode.Rows;
        if (!extend) AnchorRow = row;
        FocusRow = row;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_resizeCol >= 0)
        {
            _cols[_resizeCol].Width = Math.Max(24, _resizeStartW + e.X - _resizeStartX);
            UpdateScrollBars();
            Invalidate();
            return;
        }
        Cursor = ResizeBorderAt(e.Location) >= 0 ? Cursors.SizeWE : Cursors.Default;
        var h = HitTest(e.Location);
        if (_dragging && e.Button == MouseButtons.Left)
        {
            if (SelectionMode == GridSelectionMode.Columns && h.Col >= 0) { FocusCol = h.Col; Invalidate(); }
            else if (SelectionMode == GridSelectionMode.Rows && h.Row >= 0) { FocusRow = h.Row; Invalidate(); }
            else if (h.Row >= 0 && h.Col >= 0) { FocusRow = h.Row; FocusCol = h.Col; Invalidate(); }
            else if (e.Y > DataTop + DataHeight && _top < MaxTop) { _top++; FocusRow = Math.Min(_rowCount - 1, FocusRow + 1); UpdateScrollBars(); Invalidate(); }
            else if (e.Y < DataTop && _top > 0 && SelectionMode != GridSelectionMode.Columns) { _top--; FocusRow = Math.Max(0, FocusRow - 1); UpdateScrollBars(); Invalidate(); }
            return;
        }
        string tip = "";
        if (h.InHeader && h.Col >= 0) tip = _cols[h.Col].Tooltip;
        else if (h.Row >= 0 && h.Col >= 0) tip = CellTooltipProvider?.Invoke(h.Row, h.Col) ?? "";
        if (tip != _lastTip)
        {
            _lastTip = tip;
            _tip.SetToolTip(this, tip);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_resizeCol >= 0)
        {
            int c = _resizeCol;
            _resizeCol = -1;
            Capture = false;
            ColumnWidthChanged?.Invoke(this, c);
        }
        if (_dragging) { _dragging = false; SelectionChanged?.Invoke(this, EventArgs.Empty); }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        int rb = ResizeBorderAt(e.Location);
        if (rb >= 0) { AutoFitColumn(rb); return; }
        var h = HitTest(e.Location);
        if (h.Row >= 0 && h.Col >= 0 && !h.InHeader) BeginEdit(null);
    }

    /// <summary>表示中の行を見て列幅を合わせる。</summary>
    public void AutoFitColumn(int c)
    {
        int w = TextRenderer.MeasureText(_cols[c].Header, Font).Width + 16;
        for (int i = 0; i < VisibleRows && _top + i < _rowCount; i++)
        {
            var cell = CellProvider?.Invoke(_top + i, c);
            if (cell == null) continue;
            w = Math.Max(w, TextRenderer.MeasureText(cell.Value.Text, Font).Width + 12);
            if (_twoLine && cell.Value.Text2 != null) w = Math.Max(w, TextRenderer.MeasureText(cell.Value.Text2, Font).Width + 12);
        }
        _cols[c].Width = Math.Min(600, w);
        UpdateScrollBars();
        Invalidate();
        ColumnWidthChanged?.Invoke(this, c);
    }

    // ---------------- キーボード ----------------

    protected override bool IsInputKey(Keys keyData)
    {
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
            case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End: case Keys.Tab:
                return true;
        }
        return base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_rowCount == 0 || _cols.Count == 0) return;
        bool shift = e.Shift, ctrl = e.Control;
        long r = FocusRow; int c = FocusCol;
        switch (e.KeyCode)
        {
            case Keys.Up: r = ctrl ? 0 : r - 1; break;
            case Keys.Down: r = ctrl ? _rowCount - 1 : r + 1; break;
            case Keys.Left: c = ctrl ? 0 : c - 1; break;
            case Keys.Right: c = ctrl ? _cols.Count - 1 : c + 1; break;
            case Keys.Tab: c = shift ? c - 1 : c + 1; shift = false; break;
            case Keys.PageUp: r -= VisibleRows; break;
            case Keys.PageDown: r += VisibleRows; break;
            case Keys.Home: if (ctrl) r = 0; c = 0; break;
            case Keys.End: if (ctrl) r = _rowCount - 1; c = _cols.Count - 1; break;
            case Keys.F2: BeginEdit(null); e.Handled = true; return;
            case Keys.Enter: r = r + 1; break;
            case Keys.A when ctrl: SelectAll(); e.Handled = true; return;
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

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (!char.IsControl(e.KeyChar) && (ModifierKeys & (Keys.Control | Keys.Alt)) == 0)
        {
            BeginEdit(e.KeyChar.ToString());
            e.Handled = true;
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ---------------- 編集 ----------------

    public bool IsEditing => _editor.Visible;

    public void BeginEdit(string? initialText)
    {
        if (_rowCount == 0 || _cols.Count == 0) return;
        SelectCell(FocusRow, FocusCol);
        var rect = CellRect(FocusRow, FocusCol);
        _editRow = FocusRow; _editCol = FocusCol;
        var current = CellProvider?.Invoke(FocusRow, FocusCol).Text ?? "";
        _editor.Font = Font;
        _editor.Text = initialText ?? current;
        _editor.SetBounds(rect.X, rect.Y, Math.Max(rect.Width, 80), LineHeight);
        _editor.Visible = true;
        _editor.Focus();
        if (initialText == null) _editor.SelectAll(); else _editor.SelectionStart = _editor.Text.Length;
    }

    private void EditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            if (CommitEditor(keepFocusOnError: true)) SelectCell(_editRowAfter + 1, _editColAfter);
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            HideEditor(true);
        }
        else if (e.KeyCode == Keys.Tab)
        {
            e.SuppressKeyPress = true;
            if (CommitEditor(keepFocusOnError: true)) SelectCell(_editRowAfter, _editColAfter + (e.Shift ? -1 : 1));
        }
    }

    private long _editRowAfter;
    private int _editColAfter;

    private bool CommitEditor(bool keepFocusOnError)
    {
        if (!_editor.Visible || _editRow < 0) return true;
        var args = new CellEditEventArgs { Row = _editRow, Column = _editCol, Text = _editor.Text };
        CellEditCommitting?.Invoke(this, args);
        if (args.Error != null)
        {
            _tip.Show(args.Error, this, _editor.Left, _editor.Bottom + 2, 4000);
            if (keepFocusOnError) { _editor.Focus(); return false; }
        }
        _editRowAfter = _editRow; _editColAfter = _editCol;
        HideEditor(true);
        return args.Error == null;
    }

    private void HideEditor(bool focusGrid)
    {
        if (!_editor.Visible) return;
        _editor.Visible = false;
        _editRow = -1;
        if (focusGrid) Focus();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
