using CoboLoupe.Core.Layout;

namespace CoboLoupe.App.Dialogs;

/// <summary>レイアウト切り替え規則「項目 = 値 → 解釈（＋REDEFINES の定義）」を編集する。</summary>
public sealed class LayoutRulesDialog : Form
{
    private readonly DataGridView _grid = new() { Dock = DockStyle.Fill, AllowUserToAddRows = true, AllowUserToDeleteRows = true, RowHeadersWidth = 30, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };

    public List<LayoutRule> Rules { get; } = new();

    public LayoutRulesDialog(LayoutSet set, IReadOnlyList<LayoutRule> rules)
    {
        Text = "レイアウトの切り替え規則";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(900, 400);
        MinimizeBox = false;
        var fieldCol = new DataGridViewComboBoxColumn { HeaderText = "項目", FlatStyle = FlatStyle.Flat };
        foreach (var n in set.Layouts.SelectMany(l => l.AllColumns).Select(c => c.DisplayName).Distinct()) fieldCol.Items.Add(n);
        var valueCol = new DataGridViewTextBoxColumn { HeaderText = "値" };
        var layoutCol = new DataGridViewComboBoxColumn { HeaderText = "このとき使う解釈（01 レベル）", FlatStyle = FlatStyle.Flat };
        foreach (var l in set.Layouts) layoutCol.Items.Add(l.Name);
        var redefCol = new DataGridViewTextBoxColumn { HeaderText = "REDEFINES の定義（省略可）" };
        var candidates = set.Layouts
            .Select(l => (l.Name, Names: l.Groups.SelectMany(g => g.AlternativeNames).ToList()))
            .Where(x => x.Names.Count > 0)
            .Select(x => $"{x.Name}: {string.Join(", ", x.Names)}")
            .ToList();
        redefCol.ToolTipText = candidates.Count == 0
            ? "このコピー句には REDEFINES がありません"
            : "この値のとき使う REDEFINES の定義名。複数はカンマ区切り。\n" + string.Join("\n", candidates);
        _grid.Columns.AddRange(fieldCol, valueCol, layoutCol, redefCol);
        foreach (var r in rules)
            if (fieldCol.Items.Contains(r.FieldDisplayName) && layoutCol.Items.Contains(r.LayoutName))
                _grid.Rows.Add(r.FieldDisplayName, r.Value, r.LayoutName, r.Redefines ?? "");
        var help = new Label
        {
            Dock = DockStyle.Top, Height = 58, Padding = new Padding(6),
            Text = "上から順に調べ、最初に当てはまった解釈でその行を表示します。例：区分 = 1 → 明細、区分 = 9 → トレーラ\n" +
                   "同じ 01 の中で区分によって読み方が変わるときは「REDEFINES の定義」に定義名を書きます。例：区分 = B → 明細、DATA-B" +
                   (candidates.Count == 0 ? "" : "\n定義名の候補：" + string.Join(" ／ ", candidates)),
        };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36 };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        Controls.Add(_grid);
        Controls.Add(help);
        Controls.Add(buttons);
        AcceptButton = ok; CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            _grid.EndEdit();
            Rules.Clear();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.IsNewRow) continue;
                var f = row.Cells[0].Value as string; var v = row.Cells[1].Value as string ?? ""; var l = row.Cells[2].Value as string;
                var rd = (row.Cells[3].Value as string ?? "").Trim();
                if (string.IsNullOrEmpty(f) && string.IsNullOrEmpty(l)) continue;
                if (string.IsNullOrEmpty(f) || string.IsNullOrEmpty(l))
                {
                    MessageBox.Show(this, "項目と解釈を選んでください。", Text);
                    DialogResult = DialogResult.None;
                    return;
                }
                Rules.Add(new LayoutRule(f, v, l, rd.Length == 0 ? null : rd));
            }
            // 定義名の誤りなどはここで知らせる
            try { _ = new LayoutSelector(set, Rules); }
            catch (ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, Text);
                DialogResult = DialogResult.None;
            }
        };
    }
}
