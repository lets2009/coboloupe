using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Desktop.Dialogs;

/// <summary>レイアウト切り替え規則「項目 = 値 → 解釈（＋REDEFINES の定義）」を編集する。</summary>
public sealed class LayoutRulesDialog : Window
{
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly List<string> _fields;
    private readonly List<string> _layouts;
    private readonly string _redefTip;
    private bool _ok;

    public List<LayoutRule> Rules { get; } = new();

    private sealed class Row : StackPanel
    {
        public readonly ComboBox Field = new() { Width = 230 };
        public readonly TextBox Value = new() { Width = 120 };
        public readonly ComboBox Layout = new() { Width = 220 };
        public readonly TextBox Redefines = new() { Width = 220 };
        public readonly Button Remove = new() { Content = "－", Width = 32, HorizontalContentAlignment = HorizontalAlignment.Center };
        public Row()
        {
            Orientation = Orientation.Horizontal;
            Spacing = 4;
            Children.Add(Field); Children.Add(Value); Children.Add(Layout); Children.Add(Redefines); Children.Add(Remove);
        }
    }

    public LayoutRulesDialog(LayoutSet set, IReadOnlyList<LayoutRule> rules)
    {
        Title = "レイアウトの切り替え規則";
        Width = 920; Height = 440;
        MinWidth = 600; MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _fields = set.Layouts.SelectMany(l => l.AllColumns).Select(c => c.DisplayName).Distinct().ToList();
        _layouts = set.Layouts.Select(l => l.Name).ToList();
        var candidates = set.Layouts
            .Select(l => (l.Name, Names: l.Groups.SelectMany(g => g.AlternativeNames).ToList()))
            .Where(x => x.Names.Count > 0)
            .Select(x => $"{x.Name}: {string.Join(", ", x.Names)}")
            .ToList();
        _redefTip = candidates.Count == 0
            ? "このコピー句には REDEFINES がありません"
            : "この値のとき使う REDEFINES の定義名。複数はカンマ区切り。\n" + string.Join("\n", candidates);

        var help = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
            Text = "上から順に調べ、最初に当てはまった解釈でその行を表示します。例：区分 = 1 → 明細、区分 = 9 → トレーラ\n" +
                   "同じ 01 の中で区分によって読み方が変わるときは「REDEFINES の定義」に定義名を書きます。例：区分 = B → 明細、DATA-B" +
                   (candidates.Count == 0 ? "" : "\n定義名の候補：" + string.Join(" ／ ", candidates)),
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (label, w) in new[] { ("項目", 230.0), ("値", 120.0), ("このとき使う解釈（01 レベル）", 220.0), ("REDEFINES の定義（省略可）", 220.0) })
            head.Children.Add(new TextBlock { Text = label, Width = w, Foreground = Brushes.DimGray });
        var add = new Button { Content = "＋ 規則を追加" };
        add.Click += (_, _) => AddRow(null);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);

        var top = new StackPanel();
        top.Children.Add(help); top.Children.Add(head);
        var bottom = new DockPanel();
        DockPanel.SetDock(add, Dock.Left);
        bottom.Children.Add(add); bottom.Children.Add(buttons);
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top); root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = _rows, Margin = new Thickness(0, 4, 0, 0) });
        Content = root;

        foreach (var r in rules)
            if (_fields.Contains(r.FieldDisplayName) && _layouts.Contains(r.LayoutName)) AddRow(r);
        if (_rows.Children.Count == 0) AddRow(null);

        cancel.Click += (_, _) => Close();
        ok.Click += async (_, _) =>
        {
            Rules.Clear();
            foreach (var row in _rows.Children.OfType<Row>())
            {
                var f = row.Field.SelectedItem as string; var v = row.Value.Text ?? ""; var l = row.Layout.SelectedItem as string;
                var rd = (row.Redefines.Text ?? "").Trim();
                if (string.IsNullOrEmpty(f) && string.IsNullOrEmpty(l)) continue;
                if (string.IsNullOrEmpty(f) || string.IsNullOrEmpty(l))
                {
                    await MessageDialog.Show(this, "項目と解釈を選んでください。", Title!);
                    return;
                }
                Rules.Add(new LayoutRule(f, v, l, rd.Length == 0 ? null : rd));
            }
            // 定義名の誤りなどはここで知らせる
            try { _ = new LayoutSelector(set, Rules); }
            catch (ArgumentException ex)
            {
                await MessageDialog.Show(this, ex.Message, Title!);
                return;
            }
            _ok = true;
            Close();
        };
    }

    private void AddRow(LayoutRule? r)
    {
        var row = new Row();
        row.Field.ItemsSource = _fields;
        row.Layout.ItemsSource = _layouts;
        ToolTip.SetTip(row.Redefines, _redefTip);
        if (r != null)
        {
            row.Field.SelectedItem = r.FieldDisplayName;
            row.Value.Text = r.Value;
            row.Layout.SelectedItem = r.LayoutName;
            row.Redefines.Text = r.Redefines ?? "";
        }
        row.Remove.Click += (_, _) => _rows.Children.Remove(row);
        _rows.Children.Add(row);
    }

    /// <summary>表示して閉じるまで待つ。OK なら true（Rules に結果）。</summary>
    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _ok;
    }
}
