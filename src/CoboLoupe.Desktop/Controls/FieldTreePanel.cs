using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Desktop.Controls;

/// <summary>項目一覧（レベル構造の木）。チェックで列の表示／非表示、REDEFINES は解釈を選べる。</summary>
public sealed class FieldTreePanel : DockPanel
{
    private readonly TreeView _tree = new();
    private RecordLayout? _layout;
    private HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<int, int> _selection = new Dictionary<int, int>();
    private readonly List<Node> _nodes = new();
    private bool _updating;

    /// <summary>非表示の列（DisplayName）が変わった。</summary>
    public event EventHandler<HashSet<string>>? HiddenChanged;
    /// <summary>REDEFINES の解釈が選ばれた（グループ ID, 解釈番号）。</summary>
    public event EventHandler<(int GroupId, int Alternative)>? RedefinesChosen;
    /// <summary>項目がクリックされた（その列へ移動する）。</summary>
    public event EventHandler<string>? ColumnActivated;

    private sealed class Node
    {
        public string Path = "";
        public (int GroupId, int Alt)? Redefines;
        public TreeViewItem Item = null!;
        public CheckBox Check = null!;
        public TextBlock Label = null!;
    }

    public FieldTreePanel()
    {
        var title = Look.HeaderStrip(new TextBlock { Text = "項目一覧", Classes = { "title" }, Margin = new Thickness(0, 2) });
        SetDock(title, Dock.Top);
        Children.Add(title);
        Children.Add(_tree);
    }

    public void SetLayout(RecordLayout? layout, HashSet<string> hidden, IReadOnlyDictionary<int, int> selection)
    {
        _layout = layout;
        _hidden = hidden;
        _selection = selection;
        _updating = true;
        _nodes.Clear();
        var roots = new List<TreeViewItem>();
        if (layout != null)
        {
            if (layout.Root != null) roots.Add(BuildNode(layout.Root, layout.Root.Name, layout));
            else
            {
                var root = MakeItem(new Node { Path = layout.Name }, layout.Name, null);
                var children = new List<TreeViewItem>();
                foreach (var c in layout.AllColumns)
                    children.Add(MakeItem(new Node { Path = c.Path }, $"{c.DisplayName}   {c.Field.Picture}  ({c.Field.Offset + 1}, {c.Field.Length})", null));
                root.ItemsSource = children;
                roots.Add(root);
            }
        }
        _tree.ItemsSource = roots;
        _updating = false;
        RefreshChecks();
    }

    private TreeViewItem MakeItem(Node node, string text, string? tip)
    {
        node.Check = new CheckBox { MinWidth = 0, Padding = new Thickness(0), Margin = new Thickness(-2, -5), RenderTransform = new ScaleTransform(0.8, 0.8), VerticalAlignment = VerticalAlignment.Center };
        // 「05 名前   PIC   (位置)」のうち、名前だけを濃くして目で追いやすくする
        node.Label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        int nameStart = text.Length > 3 && char.IsDigit(text[0]) && char.IsDigit(text[1]) && text[2] == ' ' ? 3 : 0;
        int nameEnd = text.IndexOf("   ", nameStart, StringComparison.Ordinal);
        if (nameEnd < 0) nameEnd = text.Length;
        if (nameStart > 0) node.Label.Inlines!.Add(new Run(text[..nameStart]) { Foreground = Look.Sub });
        node.Label.Inlines!.Add(new Run(text[nameStart..nameEnd]));
        if (nameEnd < text.Length) node.Label.Inlines!.Add(new Run(text[nameEnd..]) { Foreground = Look.Sub });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Background = Brushes.Transparent };
        row.Children.Add(node.Check);
        row.Children.Add(node.Label);
        if (tip != null) ToolTip.SetTip(row, tip);
        node.Item = new TreeViewItem { Header = row, IsExpanded = true, MinHeight = 24, Height = double.NaN, Padding = new Thickness(0) };
        node.Check.IsCheckedChanged += (_, _) => OnChecked(node);
        node.Label.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            var first = ColumnsUnder(node.Path).FirstOrDefault();
            if (first != null) ColumnActivated?.Invoke(this, first.DisplayName);
        };
        row.DoubleTapped += (_, _) => ChooseRedefines(node);
        if (node.Redefines != null)
        {
            var mi = new MenuItem { Header = "この定義（REDEFINES）で表示する" };
            mi.Click += (_, _) => ChooseRedefines(node);
            row.ContextMenu = new ContextMenu { ItemsSource = new[] { mi } };
        }
        _nodes.Add(node);
        return node.Item;
    }

    private TreeViewItem BuildNode(DataItem item, string path, RecordLayout layout)
    {
        var node = new Node { Path = path };
        for (int g = 0; g < layout.Groups.Count; g++)
        {
            var grp = layout.Groups[g];
            int alt = grp.AlternativeNames.ToList().FindIndex(n => string.Equals(n, item.Name, StringComparison.OrdinalIgnoreCase));
            if (alt >= 0) { node.Redefines = (grp.Id, alt); break; }
        }
        var cols = ColumnsUnder(path).ToList();
        string text = $"{item.Level:00} {item.Name}";
        if (item.Picture != null) text += $"   {cols.FirstOrDefault()?.Field.Picture ?? item.Picture}";
        if (item.Occurs > 1) text += $"   OCCURS {item.Occurs}";
        if (cols.Count > 0)
        {
            int start = cols.Min(c => c.Field.Offset) + 1, end = cols.Max(c => c.Field.End);
            text += $"   ({start}〜{end})";
        }
        if (item.Redefines != null) text += $"   REDEFINES {item.Redefines}";
        string? tip = item.Conditions.Count > 0 ? string.Join("\n", item.Conditions.Select(c => $"88 {c.Name} = {c.ValueText}")) : null;
        var tvi = MakeItem(node, text, tip);
        if (item.Children.Count > 0)
            tvi.ItemsSource = item.Children.Select(ch => BuildNode(ch, path + "." + ch.Name, layout)).ToList();
        return tvi;
    }

    private IEnumerable<ColumnDef> ColumnsUnder(string path) =>
        _layout?.AllColumns.Where(c => c.Path == path || c.Path.StartsWith(path + ".", StringComparison.OrdinalIgnoreCase)
                                       || c.Path.StartsWith(path + "(", StringComparison.OrdinalIgnoreCase)) ?? Enumerable.Empty<ColumnDef>();

    private void RefreshChecks()
    {
        _updating = true;
        foreach (var n in _nodes)
        {
            var cols = ColumnsUnder(n.Path).ToList();
            n.Check.IsChecked = cols.Count == 0 || cols.Any(c => !_hidden.Contains(c.DisplayName));
            bool active = cols.Count == 0 || cols.Any(c => c.IsVisible(_selection));
            n.Label.Opacity = active ? 1 : 0.55;
            if (n.Redefines != null) n.Label.FontWeight = active ? FontWeight.Bold : FontWeight.Normal;
        }
        _updating = false;
    }

    private void OnChecked(Node n)
    {
        if (_updating) return;
        bool on = n.Check.IsChecked == true;
        foreach (var c in ColumnsUnder(n.Path))
        {
            if (on) _hidden.Remove(c.DisplayName); else _hidden.Add(c.DisplayName);
        }
        RefreshChecks();
        HiddenChanged?.Invoke(this, _hidden);
    }

    private void ChooseRedefines(Node n)
    {
        if (n.Redefines is { } r) RedefinesChosen?.Invoke(this, r);
    }

    public void UpdateSelection(IReadOnlyDictionary<int, int> selection)
    {
        _selection = selection;
        RefreshChecks();
    }
}
