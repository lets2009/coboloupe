using CoboLoupe.Core.Layout;

namespace CoboLoupe.App.Dialogs;

/// <summary>レイアウト切り替え規則「項目 = 値 → 解釈」を編集する。</summary>
public sealed class LayoutRulesDialog : Form
{
    private readonly DataGridView _grid = new() { Dock = DockStyle.Fill, AllowUserToAddRows = true, AllowUserToDeleteRows = true, RowHeadersWidth = 30, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };

    public List<LayoutRule> Rules { get; } = new();

    public LayoutRulesDialog(LayoutSet set, IReadOnlyList<LayoutRule> rules)
    {
        Text = "レイアウトの切り替え規則";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(720, 360);
        MinimizeBox = false;
        var fieldCol = new DataGridViewComboBoxColumn { HeaderText = "項目", FlatStyle = FlatStyle.Flat };
        foreach (var n in set.Layouts.SelectMany(l => l.AllColumns).Select(c => c.DisplayName).Distinct()) fieldCol.Items.Add(n);
        var valueCol = new DataGridViewTextBoxColumn { HeaderText = "値" };
        var layoutCol = new DataGridViewComboBoxColumn { HeaderText = "このとき使う解釈（01 レベル）", FlatStyle = FlatStyle.Flat };
        foreach (var l in set.Layouts) layoutCol.Items.Add(l.Name);
        _grid.Columns.AddRange(fieldCol, valueCol, layoutCol);
        foreach (var r in rules)
            if (fieldCol.Items.Contains(r.FieldDisplayName) && layoutCol.Items.Contains(r.LayoutName))
                _grid.Rows.Add(r.FieldDisplayName, r.Value, r.LayoutName);
        var help = new Label
        {
            Dock = DockStyle.Top, Height = 40, Padding = new Padding(6),
            Text = "上から順に調べ、最初に当てはまった解釈でその行を表示します。例：区分 = 1 → 明細、区分 = 9 → トレーラ",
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
                if (string.IsNullOrEmpty(f) && string.IsNullOrEmpty(l)) continue;
                if (string.IsNullOrEmpty(f) || string.IsNullOrEmpty(l))
                {
                    MessageBox.Show(this, "項目と解釈を選んでください。", Text);
                    DialogResult = DialogResult.None;
                    return;
                }
                Rules.Add(new LayoutRule(f, v, l));
            }
        };
    }
}
