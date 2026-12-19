using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Sorting;

namespace CoboLoupe.Desktop.Dialogs;

/// <summary>並べ替えのキー（最大 3 項目、それぞれ昇順／降順）を選ぶ。</summary>
public sealed class SortDialog : Window
{
    private const string None = "（なし）";
    private readonly List<ColumnDef> _columns;
    private readonly List<(ComboBox Column, ComboBox Order)> _rows = new();
    private bool _ok;

    public List<SortKey> Keys { get; } = new();

    public SortDialog(IReadOnlyList<ColumnDef> columns, IReadOnlyList<SortKey> current)
    {
        Title = "並べ替え";
        Width = 520; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        _columns = columns.ToList();

        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
            Text = "表示している行（絞り込み中はその結果）を並べ替えます。1 番目の項目が同じ行は 2 番目、3 番目の順で比べます。\n" +
                   "数値項目は値の大小、文字項目はバイト順（英数字は ASCII 順、日本語は JIS 順）です。",
        });
        var names = new List<string> { None };
        names.AddRange(_columns.Select(c => $"{c.DisplayName}  [{c.Field.Picture}]"));
        for (int i = 0; i < 3; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock { Text = i == 0 ? "1 番目" : $"{i + 1} 番目", Width = 50, VerticalAlignment = VerticalAlignment.Center });
            var col = new ComboBox { Width = 300, ItemsSource = names, SelectedIndex = 0 };
            var ord = new ComboBox { Width = 100, ItemsSource = new[] { "昇順", "降順" }, SelectedIndex = 0 };
            if (i < current.Count)
            {
                int idx = _columns.FindIndex(c => c.DisplayName == current[i].Column.DisplayName);
                if (idx >= 0) { col.SelectedIndex = idx + 1; ord.SelectedIndex = current[i].Descending ? 1 : 0; }
            }
            row.Children.Add(col); row.Children.Add(ord);
            panel.Children.Add(row);
            _rows.Add((col, ord));
        }
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        cancel.Click += (_, _) => Close();
        ok.Click += (_, _) =>
        {
            Keys.Clear();
            foreach (var (col, ord) in _rows)
                if (col.SelectedIndex > 0) Keys.Add(new SortKey(_columns[col.SelectedIndex - 1], ord.SelectedIndex == 1));
            _ok = true;
            Close();
        };
    }

    /// <summary>表示して閉じるまで待つ。OK なら true（Keys に結果。空なら並べ替えの解除）。</summary>
    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _ok;
    }
}
