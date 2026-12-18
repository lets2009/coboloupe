using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Desktop.Dialogs;

/// <summary>データファイルとコピー句（またはレイアウト Excel）を選び、形式とレコード長を決める。</summary>
public sealed class OpenDialog : Window
{
    private readonly TextBox _data = new() { Width = 460 };
    private readonly TextBox _layout = new() { Width = 460 };
    private readonly ComboBox _format = new() { Width = 220, ItemsSource = new[] { "固定長", "固定長＋改行", "行順（改行区切り）" } };
    private readonly NumericUpDown _length = new() { Minimum = 1, Maximum = 1_000_000, Width = 150, FormatString = "0", Increment = 1 };
    private readonly TextBlock _reason = new() { Width = 460, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, MinHeight = 36 };
    private readonly ComboBox _encoding = new() { Width = 150, ItemsSource = new[] { "自動判定", "Shift-JIS", "EUC", "UTF-8" } };
    private readonly TextBlock _encodingInfo = new() { Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _layoutInfo = new() { Width = 460, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };
    private bool _userTouchedFormat;
    private bool _recalcing;
    private bool _ok;
    private LayoutSet? _set;

    public string DataPath => (_data.Text ?? "").Trim();
    public string LayoutPath => (_layout.Text ?? "").Trim();
    public FileFormat Format => (FileFormat)Math.Max(0, _format.SelectedIndex);
    public int RecordLength => (int)(_length.Value ?? 1);
    public SourceEncoding CopybookEncoding => (SourceEncoding)Math.Max(0, _encoding.SelectedIndex);

    public OpenDialog() : this("", "", null, null) { }

    public OpenDialog(string dataPath, string layoutPath, FileFormat? format, int? recordLength, SourceEncoding encoding = SourceEncoding.Auto)
    {
        Title = "データを開く";
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var t = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"), Margin = new Thickness(16), RowSpacing = 6, ColumnSpacing = 8 };
        for (int i = 0; i < 8; i++) t.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        void Put(Control c, int col, int row) { Grid.SetColumn(c, col); Grid.SetRow(c, row); t.Children.Add(c); }
        TextBlock Label(string s) => new() { Text = s, VerticalAlignment = VerticalAlignment.Center };

        var bData = new Button { Content = "参照…" };
        var bLayout = new Button { Content = "参照…" };
        bData.Click += async (_, _) => await Browse(_data, "データファイル", null);
        bLayout.Click += async (_, _) => await Browse(_layout, "コピー句・レイアウト", new[] { "*.cpy", "*.cbl", "*.cob", "*.txt", "*.copy", "*.xlsx" });

        Put(Label("データファイル"), 0, 0); Put(_data, 1, 0); Put(bData, 2, 0);
        Put(Label("コピー句"), 0, 1); Put(_layout, 1, 1); Put(bLayout, 2, 1);
        Put(Label("コピー句の文字コード"), 0, 2);
        var encRow = new StackPanel { Orientation = Orientation.Horizontal };
        encRow.Children.Add(_encoding); encRow.Children.Add(_encodingInfo);
        Put(encRow, 1, 2);
        Put(_layoutInfo, 1, 3);
        Put(Label("ファイル形式"), 0, 4); Put(_format, 1, 4);
        Put(Label("レコード長"), 0, 5);
        var lenRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        lenRow.Children.Add(_length); lenRow.Children.Add(new TextBlock { Text = "バイト", VerticalAlignment = VerticalAlignment.Center });
        Put(lenRow, 1, 5);
        Put(_reason, 1, 6);
        var ok = new Button { Content = "開く", IsDefault = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        Put(buttons, 1, 7);
        Content = t;

        _data.Text = dataPath;
        _layout.Text = layoutPath;
        _encoding.SelectedIndex = (int)encoding;
        _format.SelectedIndex = (int)(format ?? FileFormat.Fixed);
        _userTouchedFormat = format.HasValue;
        if (recordLength.HasValue) _length.Value = Math.Max(1, recordLength.Value);
        _data.TextChanged += (_, _) => { if (!IsVisible) return; _userTouchedFormat = false; Recalc(); };
        _layout.TextChanged += (_, _) => { if (!IsVisible) return; _userTouchedFormat = false; Recalc(); };
        _encoding.SelectionChanged += (_, _) => { if (IsVisible) Recalc(keepLength: true); };
        _format.SelectionChanged += (_, _) => { if (IsVisible && !_recalcing) { _userTouchedFormat = true; _reason.Text = ""; } };
        _length.ValueChanged += (_, _) => { if (IsVisible && !_recalcing) Detect(); };
        ok.Click += async (_, _) =>
        {
            if (!File.Exists(DataPath)) { await MessageDialog.Show(this, "データファイルが見つかりません。", Title!); return; }
            if (!File.Exists(LayoutPath)) { await MessageDialog.Show(this, "コピー句が見つかりません。", Title!); return; }
            if (_set == null) { await MessageDialog.Show(this, _layoutInfo.Text ?? "", Title!); return; }
            _ok = true;
            Close();
        };
        cancel.Click += (_, _) => Close();
        Opened += (_, _) => Recalc(keepLength: recordLength.HasValue);
    }

    /// <summary>表示して閉じるまで待つ。「開く」なら true。</summary>
    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _ok;
    }

    private async Task Browse(TextBox box, string title, string[]? patterns)
    {
        var opts = new FilePickerOpenOptions { Title = title, AllowMultiple = false };
        if (patterns != null)
            opts.FileTypeFilter = new[] { new FilePickerFileType("コピー句・レイアウト") { Patterns = patterns }, new FilePickerFileType("すべてのファイル") { Patterns = new[] { "*" } } };
        try
        {
            var cur = box.Text ?? "";
            var dir = File.Exists(cur) ? Path.GetDirectoryName(cur) : Directory.Exists(cur) ? cur : null;
            if (dir != null) opts.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(dir);
        }
        catch { /* 既定の場所から */ }
        var files = await StorageProvider.OpenFilePickerAsync(opts);
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (path != null) box.Text = path;
    }

    private void Recalc(bool keepLength = false)
    {
        _recalcing = true;
        try
        {
            _set = null;
            _encodingInfo.Text = "";
            bool isXlsx = IsXlsx(LayoutPath);
            _encoding.IsEnabled = !isXlsx;
            if (File.Exists(LayoutPath))
            {
                try
                {
                    if (!isXlsx && CopybookEncoding == SourceEncoding.Auto)
                        _encodingInfo.Text = "判定結果：" + EncodingName(CopybookParser.DetectEncoding(File.ReadAllBytes(LayoutPath)));
                    _set = LoadLayout(LayoutPath, CopybookEncoding);
                    _layoutInfo.Text = $"レイアウト {_set.Layouts.Count} 種類、レコード長 {_set.MaxLength} バイト";
                    _layoutInfo.Foreground = Brushes.DimGray;
                    if (!keepLength) _length.Value = Math.Max(1, _set.MaxLength);
                }
                catch (Exception ex) when (ex is CopybookException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    _layoutInfo.Text = ex.Message;
                    _layoutInfo.Foreground = Brushes.Firebrick;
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
            _recalcing = true;
            _format.SelectedIndex = (int)fmt;
            _recalcing = false;
            _reason.Text = "推定：" + reason;
        }
        catch (Exception ex) { _reason.Text = ex.Message; }
    }

    private static bool IsXlsx(string path) => Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase);

    public static string EncodingName(SourceEncoding e) => e switch
    {
        SourceEncoding.ShiftJis => "Shift-JIS",
        SourceEncoding.Euc => "EUC",
        SourceEncoding.Utf8 => "UTF-8",
        _ => "自動判定",
    };

    public static LayoutSet LoadLayout(string path, SourceEncoding encoding = SourceEncoding.Auto) =>
        IsXlsx(path)
            ? new LayoutSet(new[] { LegacyXlsxLayoutReader.Read(path) })
            : LayoutSet.FromCopybook(CopybookParser.ParseFile(path, encoding));
}
