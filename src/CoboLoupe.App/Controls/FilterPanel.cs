using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.App.Controls;

/// <summary>絞り込み条件の行（項目・条件・値）を並べるパネル。行どうしは AND。</summary>
public sealed class FilterPanel : UserControl
{
    private readonly FlowLayoutPanel _rows = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly FlowLayoutPanel _bar = new() { Dock = DockStyle.Top, Height = 32, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
    private readonly Button _add = new() { Text = "＋ 条件", AutoSize = true };
    private readonly Button _run = new() { Text = "絞り込む", AutoSize = true };
    private readonly Button _clear = new() { Text = "解除", AutoSize = true };
    private readonly Button _cancel = new() { Text = "中止", AutoSize = true, Enabled = false };
    private readonly CheckBox _trim = new() { Text = "末尾の空白を無視", AutoSize = true, Checked = true, Margin = new Padding(12, 7, 3, 3) };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(12, 8, 3, 3) };
    private IReadOnlyList<ColumnDef> _columns = Array.Empty<ColumnDef>();

    public event EventHandler? RunRequested;
    public event EventHandler? ClearRequested;
    public event EventHandler? CancelRequested;

    public bool TrimTrailingSpaces => _trim.Checked;

    private sealed class Row : FlowLayoutPanel
    {
        public readonly ComboBox Column = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        public readonly ComboBox Op = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
        public readonly TextBox Value = new() { Width = 180 };
        public readonly Label Tilde = new() { Text = "〜", AutoSize = true, Margin = new Padding(3, 7, 3, 3), Visible = false };
        public readonly TextBox Value2 = new() { Width = 180, Visible = false };
        public readonly Button Remove = new() { Text = "－", Width = 30 };
        public Row()
        {
            FlowDirection = FlowDirection.LeftToRight;
            WrapContents = false;
            AutoSize = true;
            Margin = new Padding(0);
            Controls.AddRange(new Control[] { Column, Op, Value, Tilde, Value2, Remove });
            foreach (FilterOp op in Enum.GetValues(typeof(FilterOp))) Op.Items.Add(new OpItem(op));
            Op.SelectedIndex = 0;
            Op.SelectedIndexChanged += (_, _) => UpdateVisibility();
        }
        public FilterOp SelectedOp => ((OpItem)Op.SelectedItem!).Op;
        public void UpdateVisibility()
        {
            Value.Visible = FilterOpText.NeedsValue(SelectedOp);
            Tilde.Visible = Value2.Visible = SelectedOp == FilterOp.Between;
        }
    }

    private sealed record OpItem(FilterOp Op) { public override string ToString() => FilterOpText.Label(Op); }
    private sealed record ColItem(ColumnDef Column) { public override string ToString() => $"{Column.DisplayName}  [{Column.Field.Picture}]"; }

    public FilterPanel()
    {
        _bar.Controls.AddRange(new Control[] { new Label { Text = "絞り込み：", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, _add, _run, _clear, _cancel, _trim, _status });
        Controls.Add(_rows);
        Controls.Add(_bar);
        _add.Click += (_, _) => AddRow();
        _run.Click += (_, _) => RunRequested?.Invoke(this, EventArgs.Empty);
        _clear.Click += (_, _) => ClearRequested?.Invoke(this, EventArgs.Empty);
        _cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        AddRow();
    }

    private Row AddRow()
    {
        var r = new Row();
        foreach (var c in _columns) r.Column.Items.Add(new ColItem(c));
        if (r.Column.Items.Count > 0) r.Column.SelectedIndex = 0;
        r.Remove.Click += (_, _) => { if (_rows.Controls.Count > 1) { _rows.Controls.Remove(r); r.Dispose(); } else r.Value.Text = ""; };
        r.Value.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; RunRequested?.Invoke(this, EventArgs.Empty); } };
        r.Value2.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; RunRequested?.Invoke(this, EventArgs.Empty); } };
        _rows.Controls.Add(r);
        return r;
    }

    public void SetColumns(IReadOnlyList<ColumnDef> columns)
    {
        _columns = columns;
        foreach (Row r in _rows.Controls)
        {
            var prev = (r.Column.SelectedItem as ColItem)?.Column.DisplayName;
            r.Column.Items.Clear();
            foreach (var c in columns) r.Column.Items.Add(new ColItem(c));
            int idx = columns.ToList().FindIndex(c => c.DisplayName == prev);
            r.Column.SelectedIndex = idx >= 0 ? idx : (columns.Count > 0 ? 0 : -1);
        }
    }

    /// <summary>入力済みの条件。</summary>
    public List<FilterCondition> GetConditions()
    {
        var list = new List<FilterCondition>();
        foreach (Row r in _rows.Controls)
        {
            if (r.Column.SelectedItem is not ColItem ci) continue;
            var op = r.SelectedOp;
            // 値の要る条件で値が空の行は使わない（空白を探すときは「空白」を選ぶ）
            if (FilterOpText.NeedsValue(op) && r.Value.Text.Length == 0) continue;
            list.Add(new FilterCondition(ci.Column, op, r.Value.Text, op == FilterOp.Between ? r.Value2.Text : null));
        }
        return list;
    }

    public void FocusValue(ColumnDef? column)
    {
        if (_rows.Controls.Count == 0) return;
        var r = (Row)_rows.Controls[_rows.Controls.Count - 1];
        if (column != null)
        {
            int idx = _columns.ToList().FindIndex(c => c.DisplayName == column.DisplayName);
            if (idx >= 0) r.Column.SelectedIndex = idx;
        }
        r.Value.Focus();
    }

    /// <summary>先頭の条件行に値を入れる（開発用の自動操作）。</summary>
    public bool SetCondition(string columnName, FilterOp op, string value)
    {
        if (_rows.Controls.Count == 0) return false;
        var r = (Row)_rows.Controls[0];
        int idx = _columns.ToList().FindIndex(c => c.DisplayName == columnName);
        if (idx < 0) return false;
        r.Column.SelectedIndex = idx;
        for (int i = 0; i < r.Op.Items.Count; i++)
            if (((OpItem)r.Op.Items[i]!).Op == op) r.Op.SelectedIndex = i;
        r.Value.Text = value;
        return true;
    }

    public void SetRunning(bool running)
    {
        _cancel.Enabled = running;
        _run.Enabled = !running;
    }

    public void SetStatus(string text, bool isError = false)
    {
        _status.Text = text;
        _status.ForeColor = isError ? Color.Firebrick : SystemColors.ControlText;
    }
}
