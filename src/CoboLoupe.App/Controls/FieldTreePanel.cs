using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.App.Controls;

/// <summary>項目一覧（レベル構造の木）。チェックで列の表示／非表示、REDEFINES は解釈を選べる。</summary>
public sealed class FieldTreePanel : UserControl
{
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, CheckBoxes = true, HideSelection = false, ShowNodeToolTips = true };
    private readonly Label _title = new() { Dock = DockStyle.Top, Height = 22, Text = "項目一覧", TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) };
    private RecordLayout? _layout;
    private HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<int, int> _selection = new Dictionary<int, int>();
    private bool _updating;

    /// <summary>非表示の列（DisplayName）が変わった。</summary>
    public event EventHandler<HashSet<string>>? HiddenChanged;
    /// <summary>REDEFINES の解釈が選ばれた（グループ ID, 解釈番号）。</summary>
    public event EventHandler<(int GroupId, int Alternative)>? RedefinesChosen;
    /// <summary>項目がクリックされた（その列へ移動する）。</summary>
    public event EventHandler<string>? ColumnActivated;

    private sealed class NodeInfo
    {
        public string Path = "";
        public (int GroupId, int Alt)? Redefines;
    }

    public FieldTreePanel()
    {
        Controls.Add(_tree);
        Controls.Add(_title);
        _tree.AfterCheck += OnAfterCheck;
        _tree.NodeMouseDoubleClick += OnDoubleClick;
        _tree.NodeMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) _tree.SelectedNode = e.Node;
            else if (e.Node?.Tag is NodeInfo ni)
            {
                var first = ColumnsUnder(ni.Path).FirstOrDefault();
                if (first != null) ColumnActivated?.Invoke(this, first.DisplayName);
            }
        };
        var menu = new ContextMenuStrip();
        var choose = new ToolStripMenuItem("この定義（REDEFINES）で表示する", null, (_, _) => ChooseRedefines(_tree.SelectedNode));
        menu.Items.Add(choose);
        menu.Opening += (_, e) => choose.Enabled = (_tree.SelectedNode?.Tag as NodeInfo)?.Redefines != null;
        _tree.ContextMenuStrip = menu;
    }

    public void SetLayout(RecordLayout? layout, HashSet<string> hidden, IReadOnlyDictionary<int, int> selection)
    {
        _layout = layout;
        _hidden = hidden;
        _selection = selection;
        _updating = true;
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        if (layout != null)
        {
            if (layout.Root != null) _tree.Nodes.Add(BuildNode(layout.Root, layout.Root.Name, layout));
            else
            {
                var root = new TreeNode(layout.Name) { Tag = new NodeInfo { Path = layout.Name } };
                foreach (var c in layout.AllColumns)
                    root.Nodes.Add(new TreeNode($"{c.DisplayName}   {c.Field.Picture}  ({c.Field.Offset + 1}, {c.Field.Length})") { Tag = new NodeInfo { Path = c.Path } });
                _tree.Nodes.Add(root);
            }
            _tree.ExpandAll();
            RefreshChecks();
            if (_tree.Nodes.Count > 0) _tree.Nodes[0].EnsureVisible();
        }
        _tree.EndUpdate();
        _updating = false;
    }

    private TreeNode BuildNode(DataItem item, string path, RecordLayout layout)
    {
        var info = new NodeInfo { Path = path };
        for (int g = 0; g < layout.Groups.Count; g++)
        {
            var grp = layout.Groups[g];
            int alt = grp.AlternativeNames.ToList().FindIndex(n => string.Equals(n, item.Name, StringComparison.OrdinalIgnoreCase));
            if (alt >= 0) { info.Redefines = (grp.Id, alt); break; }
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
        var node = new TreeNode(text) { Tag = info };
        if (item.Conditions.Count > 0)
            node.ToolTipText = string.Join("\n", item.Conditions.Select(c => $"88 {c.Name} = {c.ValueText}"));
        foreach (var ch in item.Children) node.Nodes.Add(BuildNode(ch, path + "." + ch.Name, layout));
        return node;
    }

    private IEnumerable<ColumnDef> ColumnsUnder(string path) =>
        _layout?.AllColumns.Where(c => c.Path == path || c.Path.StartsWith(path + ".", StringComparison.OrdinalIgnoreCase)
                                       || c.Path.StartsWith(path + "(", StringComparison.OrdinalIgnoreCase)) ?? Enumerable.Empty<ColumnDef>();

    private void RefreshChecks()
    {
        _updating = true;
        foreach (TreeNode n in _tree.Nodes) RefreshNode(n);
        _updating = false;
    }

    private void RefreshNode(TreeNode n)
    {
        if (n.Tag is NodeInfo ni)
        {
            var cols = ColumnsUnder(ni.Path).ToList();
            n.Checked = cols.Count == 0 || cols.Any(c => !_hidden.Contains(c.DisplayName));
            bool active = cols.Count == 0 || cols.Any(c => c.IsVisible(_selection));
            n.ForeColor = active ? SystemColors.WindowText : SystemColors.GrayText;
            if (ni.Redefines != null) n.NodeFont = active ? new Font(_tree.Font, FontStyle.Bold) : _tree.Font;
        }
        foreach (TreeNode c in n.Nodes) RefreshNode(c);
    }

    private void OnAfterCheck(object? sender, TreeViewEventArgs e)
    {
        if (_updating || e.Node?.Tag is not NodeInfo ni) return;
        foreach (var c in ColumnsUnder(ni.Path))
        {
            if (e.Node.Checked) _hidden.Remove(c.DisplayName); else _hidden.Add(c.DisplayName);
        }
        RefreshChecks();
        HiddenChanged?.Invoke(this, _hidden);
    }

    private void OnDoubleClick(object? sender, TreeNodeMouseClickEventArgs e) => ChooseRedefines(e.Node);

    private void ChooseRedefines(TreeNode? node)
    {
        if (node?.Tag is NodeInfo { Redefines: { } r }) RedefinesChosen?.Invoke(this, r);
    }

    public void UpdateSelection(IReadOnlyDictionary<int, int> selection)
    {
        _selection = selection;
        RefreshChecks();
    }
}
