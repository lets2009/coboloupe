using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Sorting;

namespace CoboLoupe.Desktop.Dialogs;

/// <summary>比べる相手のファイル（B）と、行の対応のさせ方を選ぶ。コピー句は今開いているもの（A）と同じ。</summary>
public sealed class CompareDialog : Window
{
    private const string None = "（なし）";
    private readonly TextBox _path = new() { Width = 420 };
    private readonly ComboBox _format = new() { Width = 160, ItemsSource = new[] { "固定長", "固定長＋改行", "行順" } };
    private readonly NumericUpDown _length = new() { Width = 130, Minimum = 1, Maximum = 1_000_000, FormatString = "0", Increment = 1 };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };
    private readonly RadioButton _byOrder = new() { Content = "行の順番どおり（A の i 行目と B の i 行目）", GroupName = "how", IsChecked = true };
    private readonly RadioButton _byKey = new() { Content = "キー項目で（両方のファイルがキーの昇順に並んでいること）", GroupName = "how" };
    private readonly List<ComboBox> _keys = new();
    private readonly List<ColumnDef> _columns;
    private readonly FileFormat _aFormat;
    private readonly int _aLength;
    private readonly bool _hasBinary;
    private bool _ok;

    public string OtherPath => (_path.Text ?? "").Trim();
    public FileFormat Format => (FileFormat)Math.Max(0, _format.SelectedIndex);
    public int RecordLength => (int)(_length.Value ?? _aLength);
    public List<SortKey> Keys { get; } = new();

    public CompareDialog(string aPath, FileFormat aFormat, int aLength, IReadOnlyList<ColumnDef> columns, bool hasBinary)
    {
        Title = "別のファイルと比較";
        Width = 640; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        _columns = columns.ToList();
        _aFormat = aFormat; _aLength = aLength; _hasBinary = hasBinary;
        _format.SelectedIndex = (int)aFormat;
        _length.Value = aLength;

        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = $"基準（A）：{Path.GetFileName(aPath)}（未書き出しの編集を含む）\n比べる相手（B）を選んでください。コピー句は A と同じものを使います。" });

        var browse = new Button { Content = "参照…" };
        browse.Click += async (_, _) => await Browse(aPath);
        panel.Children.Add(Row("相手のファイル", _path, browse));
        panel.Children.Add(Row("形式", _format, new TextBlock { Text = "レコード長", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) }, _length));
        panel.Children.Add(_note);
        _path.TextChanged += (_, _) => CheckFormat();

        panel.Children.Add(new TextBlock { Text = "行の対応のさせ方", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_byOrder);
        panel.Children.Add(_byKey);
        var names = new List<string> { None };
        names.AddRange(_columns.Select(c => c.DisplayName));
        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(24, 0, 0, 0) };
        for (int i = 0; i < 3; i++)
        {
            var cb = new ComboBox { Width = 190, ItemsSource = names, SelectedIndex = 0, IsEnabled = false };
            _keys.Add(cb);
            keyRow.Children.Add(cb);
        }
        panel.Children.Add(keyRow);
        _byKey.IsCheckedChanged += (_, _) => { foreach (var cb in _keys) cb.IsEnabled = _byKey.IsChecked == true; };

        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(error);
        var ok = new Button { Content = "比較する", IsDefault = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        cancel.Click += (_, _) => Close();
        ok.Click += (_, _) =>
        {
            if (!File.Exists(OtherPath)) { error.Text = "相手のファイルを選んでください。"; return; }
            Keys.Clear();
            if (_byKey.IsChecked == true)
            {
                foreach (var cb in _keys) if (cb.SelectedIndex > 0) Keys.Add(new SortKey(_columns[cb.SelectedIndex - 1]));
                if (Keys.Count == 0) { error.Text = "キー項目を 1 つ以上選んでください。"; return; }
            }
            _ok = true;
            Close();
        };
    }

    /// <summary>開発用：相手とキーを入れた状態にする。</summary>
    public void Preset(string path, IReadOnlyList<string> keyNames)
    {
        _path.Text = path;
        if (keyNames.Count == 0) return;
        _byKey.IsChecked = true;
        for (int i = 0; i < Math.Min(3, keyNames.Count); i++)
            _keys[i].SelectedIndex = _columns.FindIndex(c => c.DisplayName == keyNames[i]) + 1;
    }

    private static StackPanel Row(string label, params Control[] controls)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new TextBlock { Text = label, Width = 100, VerticalAlignment = VerticalAlignment.Center });
        foreach (var c in controls) sp.Children.Add(c);
        return sp;
    }

    private async Task Browse(string aPath)
    {
        var opts = new FilePickerOpenOptions { Title = "比べる相手のデータファイル", AllowMultiple = false };
        try
        {
            var dir = Path.GetDirectoryName(File.Exists(OtherPath) ? OtherPath : aPath);
            if (!string.IsNullOrEmpty(dir)) opts.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(dir);
        }
        catch { /* 既定の場所から */ }
        var files = await StorageProvider.OpenFilePickerAsync(opts);
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path != null) _path.Text = path;
    }

    /// <summary>相手のファイルの形式を推定し、A と違えば知らせる（指定は変えない）。</summary>
    private void CheckFormat()
    {
        _note.Text = "";
        if (!File.Exists(OtherPath)) return;
        try
        {
            var (fmt, reason) = RecordSourceFactory.Detect(OtherPath, RecordLength, _hasBinary);
            if (fmt != Format)
            {
                _note.Text = $"相手のファイルは「{_format.Items[(int)fmt]}」のようです（{reason}）。形式を確かめてください。";
                _note.Foreground = Brushes.Firebrick;
            }
            else
            {
                _note.Text = "推定：" + reason;
                _note.Foreground = Brushes.DimGray;
            }
        }
        catch (Exception ex) { _note.Text = ex.Message; _note.Foreground = Brushes.Firebrick; }
    }

    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _ok;
    }
}
