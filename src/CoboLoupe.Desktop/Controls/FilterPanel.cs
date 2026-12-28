using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Desktop.Controls;

/// <summary>絞り込み条件の行（かつ／または・項目・条件・値）を並べるパネル。「かつ」が「または」より先に結び付く。</summary>
public sealed class FilterPanel : DockPanel
{
    private readonly StackPanel _rows = new() { Spacing = 4, Margin = new Thickness(10, 8) };
    private readonly Button _add = new() { Content = Look.IconText(Look.IconAdd, "条件") };
    private readonly Button _run = new() { Content = Look.IconText(Look.IconFilter, "絞り込む"), Classes = { "accent" } };
    private readonly Button _clear = new() { Content = "解除" };
    private readonly Button _cancel = new() { Content = "中止", IsEnabled = false };
    private readonly CheckBox _trim = new() { Content = "末尾の空白を無視", IsChecked = true, Margin = new Thickness(12, 0, 0, 0) };
    private readonly TextBlock _status = new() { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<ColumnDef> _columns = Array.Empty<ColumnDef>();

    public event EventHandler? RunRequested;
    public event EventHandler? ClearRequested;
    public event EventHandler? CancelRequested;

    public bool TrimTrailingSpaces => _trim.IsChecked == true;

    private sealed class Row : StackPanel
    {
        public readonly ComboBox Connector = new() { Width = 84, ItemsSource = new[] { "かつ", "または" }, SelectedIndex = 0 };
        public readonly ComboBox Column = new() { Width = 240 };
        public readonly ComboBox Op = new() { Width = 170 };
        public readonly TextBox Value = new() { Width = 180 };
        public readonly TextBlock Tilde = new() { Text = "〜", VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        public readonly TextBox Value2 = new() { Width = 180, IsVisible = false };
        public readonly Button Remove = new() { Content = Look.Icon(Look.IconRemove), Classes = { "icon" } };
        public Row()
        {
            Orientation = Orientation.Horizontal;
            Spacing = 6;
            ToolTip.SetTip(Remove, "この条件を消す");
            Children.Add(Connector); Children.Add(Column); Children.Add(Op); Children.Add(Value); Children.Add(Tilde); Children.Add(Value2); Children.Add(Remove);
            Op.ItemsSource = Enum.GetValues(typeof(FilterOp)).Cast<FilterOp>().Select(o => new OpItem(o)).ToList();
            Op.SelectedIndex = 0;
            Op.SelectionChanged += (_, _) => UpdateVisibility();
        }
        public FilterConnector SelectedConnector => Connector.SelectedIndex == 1 ? FilterConnector.Or : FilterConnector.And;
        public FilterOp SelectedOp => (Op.SelectedItem as OpItem)?.Op ?? FilterOp.Equals;
        public void UpdateVisibility()
        {
            Value.IsVisible = FilterOpText.NeedsValue(SelectedOp);
            Tilde.IsVisible = Value2.IsVisible = SelectedOp == FilterOp.Between;
        }
    }

    private sealed record OpItem(FilterOp Op) { public override string ToString() => FilterOpText.Label(Op); }
    private sealed record ColItem(ColumnDef Column) { public override string ToString() => $"{Column.DisplayName}  [{Column.Field.Picture}]"; }

    public FilterPanel()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        bar.Children.Add(new TextBlock { Text = "絞り込み", Classes = { "title" }, Margin = new Thickness(0, 0, 8, 0) });
        bar.Children.Add(_add); bar.Children.Add(_run); bar.Children.Add(_clear); bar.Children.Add(_cancel);
        _trim.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_trim); bar.Children.Add(_status);
        var head = Look.HeaderStrip(bar);
        SetDock(head, Dock.Top);
        Children.Add(head);
        Children.Add(new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        _add.Click += (_, _) => AddRow();
        _run.Click += (_, _) => RunRequested?.Invoke(this, EventArgs.Empty);
        _clear.Click += (_, _) => ClearRequested?.Invoke(this, EventArgs.Empty);
        _cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        AddRow();
    }

    private IEnumerable<Row> Rows => _rows.Children.OfType<Row>();

    private Row AddRow()
    {
        var r = new Row();
        r.Column.ItemsSource = _columns.Select(c => new ColItem(c)).ToList();
        if (_columns.Count > 0) r.Column.SelectedIndex = 0;
        r.Remove.Click += (_, _) => { if (_rows.Children.Count > 1) { _rows.Children.Remove(r); UpdateConnectors(); } else r.Value.Text = ""; };
        void Enter(object? s, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; RunRequested?.Invoke(this, EventArgs.Empty); } }
        r.Value.KeyDown += Enter;
        r.Value2.KeyDown += Enter;
        _rows.Children.Add(r);
        UpdateConnectors();
        return r;
    }

    /// <summary>先頭の行には「かつ／または」を出さない（前の条件がないため）。2 行目以降の幅をそろえるため、先頭は見えない場所取りにする。</summary>
    private void UpdateConnectors()
    {
        bool first = true;
        foreach (var r in Rows) { r.Connector.Opacity = first ? 0 : 1; r.Connector.IsHitTestVisible = !first; r.Connector.IsTabStop = !first; first = false; }
    }

    public void SetColumns(IReadOnlyList<ColumnDef> columns)
    {
        _columns = columns;
        foreach (var r in Rows)
        {
            var prev = (r.Column.SelectedItem as ColItem)?.Column.DisplayName;
            r.Column.ItemsSource = columns.Select(c => new ColItem(c)).ToList();
            int idx = columns.ToList().FindIndex(c => c.DisplayName == prev);
            r.Column.SelectedIndex = idx >= 0 ? idx : (columns.Count > 0 ? 0 : -1);
        }
    }

    /// <summary>入力済みの条件。</summary>
    public List<FilterCondition> GetConditions()
    {
        var list = new List<FilterCondition>();
        foreach (var r in Rows)
        {
            if (r.Column.SelectedItem is not ColItem ci) continue;
            var op = r.SelectedOp;
            var v = r.Value.Text ?? "";
            // 値の要る条件で値が空の行は使わない（空白を探すときは「空白」を選ぶ）
            if (FilterOpText.NeedsValue(op) && v.Length == 0) continue;
            list.Add(new FilterCondition(ci.Column, op, v, op == FilterOp.Between ? r.Value2.Text ?? "" : null, list.Count == 0 ? FilterConnector.And : r.SelectedConnector));
        }
        return list;
    }

    public void FocusValue(ColumnDef? column)
    {
        var r = Rows.LastOrDefault();
        if (r == null) return;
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
        var r = Rows.FirstOrDefault();
        if (r == null) return false;
        int idx = _columns.ToList().FindIndex(c => c.DisplayName == columnName);
        if (idx < 0) return false;
        r.Column.SelectedIndex = idx;
        var ops = (List<OpItem>)r.Op.ItemsSource!;
        r.Op.SelectedIndex = ops.FindIndex(o => o.Op == op);
        r.Value.Text = value;
        return true;
    }

    /// <summary>条件行を足して値を入れる（開発用の自動操作）。</summary>
    public bool AddCondition(string columnName, FilterOp op, string value, FilterConnector connector)
    {
        int idx = _columns.ToList().FindIndex(c => c.DisplayName == columnName);
        if (idx < 0) return false;
        var r = AddRow();
        r.Connector.SelectedIndex = connector == FilterConnector.Or ? 1 : 0;
        r.Column.SelectedIndex = idx;
        var ops = (List<OpItem>)r.Op.ItemsSource!;
        r.Op.SelectedIndex = ops.FindIndex(o => o.Op == op);
        r.Value.Text = value;
        return true;
    }

    public void SetRunning(bool running)
    {
        _cancel.IsEnabled = running;
        _run.IsEnabled = !running;
    }

    public void SetStatus(string text, bool isError = false)
    {
        _status.Text = text;
        _status.Foreground = isError ? Look.Error : Look.Sub;
    }
}
