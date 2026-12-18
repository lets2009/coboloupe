using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.App.Dialogs;

/// <summary>データファイルとコピー句（またはレイアウト Excel）を選び、形式とレコード長を決める。</summary>
public sealed class OpenDialog : Form
{
    private readonly TextBox _data = new() { Width = 460 };
    private readonly TextBox _layout = new() { Width = 460 };
    private readonly ComboBox _format = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly NumericUpDown _length = new() { Minimum = 1, Maximum = 1_000_000, Width = 100 };
    private readonly Label _reason = new() { AutoSize = false, Width = 560, Height = 40, ForeColor = Color.DimGray };
    private readonly Label _layoutInfo = new() { AutoSize = false, Width = 560, Height = 20, ForeColor = Color.DimGray };
    private bool _userTouchedFormat;
    private LayoutSet? _set;

    public string DataPath => _data.Text.Trim();
    public string LayoutPath => _layout.Text.Trim();
    public FileFormat Format => (FileFormat)_format.SelectedIndex;
    public int RecordLength => (int)_length.Value;

    public OpenDialog(string dataPath, string layoutPath, FileFormat? format, int? recordLength)
    {
        Text = "データを開く";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _format.Items.AddRange(new object[] { "固定長", "固定長＋改行", "行順（改行区切り）" });
        var t = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Fill };
        Button Browse(TextBox box, string filter) => new Button { Text = "参照…", AutoSize = true, Tag = (box, filter) };
        var bData = Browse(_data, "データファイル|*.*");
        var bLayout = Browse(_layout, "コピー句・レイアウト|*.cpy;*.cbl;*.cob;*.txt;*.xlsx|すべてのファイル|*.*");
        foreach (var b in new[] { bData, bLayout })
            b.Click += (s, _) =>
            {
                var (box, filter) = ((TextBox, string))((Button)s!).Tag!;
                using var dlg = new System.Windows.Forms.OpenFileDialog { Filter = filter, FileName = box.Text };
                try { if (File.Exists(box.Text)) dlg.InitialDirectory = Path.GetDirectoryName(box.Text); } catch { }
                if (dlg.ShowDialog(this) == DialogResult.OK) box.Text = dlg.FileName;
            };
        t.Controls.Add(new Label { Text = "データファイル", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        t.Controls.Add(_data, 1, 0); t.Controls.Add(bData, 2, 0);
        t.Controls.Add(new Label { Text = "コピー句", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        t.Controls.Add(_layout, 1, 1); t.Controls.Add(bLayout, 2, 1);
        t.Controls.Add(_layoutInfo, 1, 2);
        t.Controls.Add(new Label { Text = "ファイル形式", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        t.Controls.Add(_format, 1, 3);
        t.Controls.Add(new Label { Text = "レコード長", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        var lenRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        lenRow.Controls.Add(_length);
        lenRow.Controls.Add(new Label { Text = "バイト", AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        t.Controls.Add(lenRow, 1, 4);
        t.Controls.Add(_reason, 1, 5);
        var ok = new Button { Text = "開く", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        t.Controls.Add(buttons, 1, 6);
        Controls.Add(t);
        AcceptButton = ok;
        CancelButton = cancel;

        _data.Text = dataPath;
        _layout.Text = layoutPath;
        _format.SelectedIndex = (int)(format ?? FileFormat.Fixed);
        _userTouchedFormat = format.HasValue;
        if (recordLength.HasValue) _length.Value = Math.Max(1, recordLength.Value);
        _data.TextChanged += (_, _) => { _userTouchedFormat = false; Recalc(); };
        _layout.TextChanged += (_, _) => { _userTouchedFormat = false; Recalc(); };
        _format.SelectionChangeCommitted += (_, _) => { _userTouchedFormat = true; _reason.Text = ""; };
        _length.ValueChanged += (_, _) => { if (!_recalcing) Detect(); };
        ok.Click += (_, e) =>
        {
            if (!File.Exists(DataPath)) { MessageBox.Show(this, "データファイルが見つかりません。", Text); DialogResult = DialogResult.None; return; }
            if (!File.Exists(LayoutPath)) { MessageBox.Show(this, "コピー句が見つかりません。", Text); DialogResult = DialogResult.None; return; }
            if (_set == null) { MessageBox.Show(this, _layoutInfo.Text, Text); DialogResult = DialogResult.None; }
        };
        Shown += (_, _) => Recalc(keepLength: recordLength.HasValue);
    }

    private bool _recalcing;

    private void Recalc(bool keepLength = false)
    {
        _recalcing = true;
        try
        {
            _set = null;
            if (File.Exists(LayoutPath))
            {
                try
                {
                    _set = LoadLayout(LayoutPath);
                    _layoutInfo.Text = $"レイアウト {_set.Layouts.Count} 種類、レコード長 {_set.MaxLength} バイト";
                    _layoutInfo.ForeColor = Color.DimGray;
                    if (!keepLength) _length.Value = Math.Max(1, _set.MaxLength);
                }
                catch (CopybookException ex)
                {
                    _layoutInfo.Text = ex.Message;
                    _layoutInfo.ForeColor = Color.Firebrick;
                }
            }
            else _layoutInfo.Text = "";
        }
        finally { _recalcing = false; }
        Detect();
    }

    private void Detect()
    {
        if (_userTouchedFormat || !File.Exists(DataPath)) return;
        try
        {
            var (fmt, reason) = RecordSourceFactory.Detect(DataPath, RecordLength, _set?.Layouts.Any(l => l.HasBinaryFields) ?? false);
            _format.SelectedIndex = (int)fmt;
            _reason.Text = "推定：" + reason;
        }
        catch (Exception ex) { _reason.Text = ex.Message; }
    }

    public static LayoutSet LoadLayout(string path) =>
        Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            ? new LayoutSet(new[] { LegacyXlsxLayoutReader.Read(path) })
            : LayoutSet.FromCopybook(CopybookParser.ParseFile(path));
}
