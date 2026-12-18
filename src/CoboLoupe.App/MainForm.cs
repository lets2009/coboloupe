using System.Text;
using CoboLoupe.App.Controls;
using CoboLoupe.App.Dialogs;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Settings;

namespace CoboLoupe.App;

public enum DisplayMode { Text, Hex, Both }

public sealed class MainForm : Form
{
    public const string AppTitle = "コボルーペ – COBOLデータビューア";

    // ---- 画面部品 ----
    private readonly MenuStrip _menu = new();
    private readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden };
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _stFile = new() { Spring = false };
    private readonly ToolStripStatusLabel _stCount = new();
    private readonly ToolStripStatusLabel _stEdits = new();
    private readonly ToolStripStatusLabel _stView = new() { TextAlign = ContentAlignment.MiddleLeft };
    private readonly VirtualGrid _grid = new() { Dock = DockStyle.Fill };
    private readonly FieldTreePanel _tree = new() { Dock = DockStyle.Fill };
    private readonly HexPane _hex = new() { Dock = DockStyle.Fill };
    private readonly FilterPanel _filter = new() { Dock = DockStyle.Fill };
    private readonly ToolStripComboBox _layoutBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 200 };
    private readonly ToolStripComboBox _modeBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 140 };
    private readonly ToolStripTextBox _gotoBox = new() { AutoSize = false, Width = 110, ToolTipText = "行番号を入れて Enter" };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 300 };
    private readonly ContextMenuStrip _cellMenu = new();
    private ToolStripMenuItem _miUndo = null!, _miRedo = null!, _miEditedOnly = null!, _miShowFiller = null!, _miExtract = null!, _miSave = null!, _miCsv = null!, _miXlsx = null!, _miRules = null!, _miReopen = null!;
    private ToolStripMenuItem _recentMenu = null!;

    // ---- 状態 ----
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private DataDocument? _doc;
    private string _dataPath = "", _layoutPath = "";
    private PairSettings _pair = new();
    private int _layoutIndex;
    private bool _allTypes;
    private int _viewIndex = -1; // 切り替え規則の種別（Selector.Views の添字）。-1 は全種別
    private Dictionary<int, int> _redefines = new();
    private List<ColumnDef> _visibleCols = new();
    private FilterResult? _view;
    private string _viewLabel = "";
    private CancellationTokenSource? _filterCts;
    private DisplayMode _mode = DisplayMode.Text;
    private readonly Dictionary<long, (byte[] Rec, CellValue[] Cells)> _cache = new();
    private long _lastRowCount = -1;
    private Font _gridFont;
    private Font _monoFont;

    public MainForm(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
        Text = AppTitle;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Size = new Size(1280, 820);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AllowDrop = true;
        _gridFont = MakeFont(settings.FontName, settings.FontSize, "BIZ UDPGothic", "Meiryo UI", "Yu Gothic UI");
        _monoFont = MakeFont(null, settings.FontSize, "BIZ UDGothic", "MS Gothic", "Consolas");
        _grid.Font = _gridFont;
        _hex.SetMonoFont(_monoFont);

        BuildMenu();
        BuildToolbar();
        BuildLayout();
        foreach (var l in new[] { _stFile, _stCount, _stEdits }) { l.BorderSides = ToolStripStatusLabelBorderSides.Right; l.BorderStyle = Border3DStyle.Etched; }
        _status.Items.AddRange(new ToolStripItem[] { _stFile, _stCount, _stEdits, _stView });
        Controls.Add(_status);

        _grid.CellProvider = ProvideCell;
        _grid.RowHeaderProvider = r => (MapRow(r) + 1).ToString("N0");
        _grid.RowMarkProvider = r => _doc != null && _doc.Source.Format == FileFormat.LineSequential && SafeIsLongLine(r);
        _grid.CellTooltipProvider = ProvideTooltip;
        _grid.SelectionChanged += (_, _) => ShowHex();
        _grid.CellEditCommitting += OnCellEdit;
        _grid.ColumnWidthChanged += (_, c) => { var col = _grid.Columns[c].Column; if (col != null) _pair.ColumnWidths[col.DisplayName] = _grid.Columns[c].Width; };
        _grid.CellContextMenuRequested += (_, e) => _cellMenu.Show(_grid, e.Location);
        _tree.HiddenChanged += (_, hidden) => { _pair.HiddenColumns = hidden.ToList(); RebuildColumns(); };
        _tree.RedefinesChosen += (_, r) => { _redefines[r.GroupId] = r.Alternative; SaveRedefines(); RebuildColumns(); };
        _tree.ColumnActivated += (_, name) => { int i = _visibleCols.FindIndex(c => c.DisplayName == name); if (i >= 0) _grid.SelectCell(_grid.FocusRow, i); };
        _filter.RunRequested += (_, _) => RunFilter();
        _filter.ClearRequested += (_, _) => ClearView();
        _filter.CancelRequested += (_, _) => _filterCts?.Cancel();
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        BuildCellMenu();
        UpdateUi();

        if (settings.WindowBounds is { Length: 4 } wb && wb[2] > 200 && wb[3] > 200)
        {
            var rect = new Rectangle(wb[0], wb[1], wb[2], wb[3]);
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(rect))) { StartPosition = FormStartPosition.Manual; Bounds = rect; }
        }
    }

    private static Font MakeFont(string? preferred, float size, params string[] fallbacks)
    {
        var installed = new HashSet<string>(FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var n in new[] { preferred }.Concat(fallbacks))
            if (!string.IsNullOrEmpty(n) && installed.Contains(n!)) return new Font(n!, size);
        return new Font(FontFamily.GenericSansSerif, size);
    }

    // ================= 画面の組み立て =================

    private void BuildMenu()
    {
        var file = new ToolStripMenuItem("ファイル(&F)");
        file.DropDownItems.Add(new ToolStripMenuItem("データを開く(&O)…", null, (_, _) => OpenWithDialog(), Keys.Control | Keys.O));
        _miReopen = new ToolStripMenuItem("コピー句・形式を指定し直す…", null, (_, _) => OpenWithDialog(reopen: true));
        file.DropDownItems.Add(_miReopen);
        _recentMenu = new ToolStripMenuItem("最近使ったファイル");
        file.DropDownItems.Add(_recentMenu);
        file.DropDownItems.Add(new ToolStripSeparator());
        _miSave = new ToolStripMenuItem("名前を付けて書き出す(&S)…", null, (_, _) => SaveAs(), Keys.Control | Keys.S);
        _miExtract = new ToolStripMenuItem("絞り込み結果を書き出す（元の形式）…", null, (_, _) => SaveExtract());
        _miCsv = new ToolStripMenuItem("CSV / TSV に書き出す…", null, (_, _) => ExportCsv());
        _miXlsx = new ToolStripMenuItem("Excel に書き出す(&L)…", null, (_, _) => ExportXlsx(), Keys.Control | Keys.Shift | Keys.E);
        file.DropDownItems.AddRange(new ToolStripItem[] { _miSave, _miExtract, _miCsv, _miXlsx, new ToolStripSeparator() });
        file.DropDownItems.Add(new ToolStripMenuItem("終了(&X)", null, (_, _) => Close()));
        file.DropDownOpening += (_, _) => RebuildRecentMenu();

        var edit = new ToolStripMenuItem("編集(&E)");
        _miUndo = new ToolStripMenuItem("元に戻す(&U)", null, (_, _) => UndoRedo(true), Keys.Control | Keys.Z);
        _miRedo = new ToolStripMenuItem("やり直し(&R)", null, (_, _) => UndoRedo(false), Keys.Control | Keys.Y);
        edit.DropDownItems.AddRange(new ToolStripItem[]
        {
            _miUndo, _miRedo, new ToolStripSeparator(),
            new ToolStripMenuItem("コピー(&C)", null, (_, _) => CopySelection(_settings.CopyWithHeader), Keys.Control | Keys.C),
            new ToolStripMenuItem("コピー（見出しなし）", null, (_, _) => CopySelection(false), Keys.Control | Keys.Shift | Keys.C),
            CopyHeaderToggle(),
            new ToolStripMenuItem("すべて選択(&A)", null, (_, _) => _grid.SelectAll()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("セルを編集(&E)", null, (_, _) => _grid.BeginEdit(null)) { ShortcutKeyDisplayString = "F2" },
            new ToolStripMenuItem("行を複製(&D)", null, (_, _) => DuplicateRow(), Keys.Control | Keys.D),
            new ToolStripMenuItem("行を削除", null, (_, _) => DeleteRows()) { ShortcutKeyDisplayString = "Delete（行選択時）" },
            new ToolStripSeparator(),
        });
        _miEditedOnly = new ToolStripMenuItem("編集した行だけ表示", null, (_, _) => ToggleEditedOnly()) { CheckOnClick = false };
        edit.DropDownItems.Add(_miEditedOnly);

        var view = new ToolStripMenuItem("表示(&V)");
        foreach (var (label, mode) in new[] { ("文字", DisplayMode.Text), ("16進", DisplayMode.Hex), ("文字＋16進", DisplayMode.Both) })
            view.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) => SetMode(mode)));
        view.DropDownItems.Add(new ToolStripSeparator());
        _miShowFiller = new ToolStripMenuItem("FILLER を表示", null, (_, _) => { _pair.ShowFiller = !_pair.ShowFiller; RebuildColumns(); }) { Checked = true };
        view.DropDownItems.Add(_miShowFiller);
        view.DropDownItems.Add(new ToolStripMenuItem("列幅を自動調整", null, (_, _) => { for (int i = 0; i < _grid.Columns.Count; i++) _grid.AutoFitColumn(i); }));
        view.DropDownItems.Add(new ToolStripMenuItem("行へ移動…", null, (_, _) => _gotoBox.Focus(), Keys.Control | Keys.G));
        view.DropDownItems.Add(new ToolStripMenuItem("フォント…", null, (_, _) => ChooseFont()));

        var filter = new ToolStripMenuItem("絞り込み(&R)");
        filter.DropDownItems.Add(new ToolStripMenuItem("この項目で絞り込む", null, (_, _) => _filter.FocusValue(FocusedColumn()), Keys.Control | Keys.F));
        filter.DropDownItems.Add(new ToolStripMenuItem("絞り込みを実行", null, (_, _) => RunFilter(), Keys.F5));
        filter.DropDownItems.Add(new ToolStripMenuItem("絞り込みを解除", null, (_, _) => ClearView(), Keys.Shift | Keys.F5));
        filter.DropDownItems.Add(new ToolStripSeparator());
        _miRules = new ToolStripMenuItem("レイアウトの切り替え規則…", null, (_, _) => EditRules());
        filter.DropDownItems.Add(_miRules);

        var help = new ToolStripMenuItem("ヘルプ(&H)");
        help.DropDownItems.Add(new ToolStripMenuItem("設定ファイルの場所を開く", null, (_, _) => OpenSettingsFolder()));
        help.DropDownItems.Add(new ToolStripMenuItem("バージョン情報", null, (_, _) => ShowAbout()));

        _menu.Items.AddRange(new ToolStripItem[] { file, edit, view, filter, help });
        MainMenuStrip = _menu;
    }

    private ToolStripMenuItem CopyHeaderToggle()
    {
        var mi = new ToolStripMenuItem("コピーに見出しを付ける") { Checked = _settings.CopyWithHeader };
        mi.Click += (_, _) => { _settings.CopyWithHeader = !_settings.CopyWithHeader; mi.Checked = _settings.CopyWithHeader; };
        return mi;
    }

    private void BuildToolbar()
    {
        _tools.Items.Add(new ToolStripButton("データを開く", null, (_, _) => OpenWithDialog()) { DisplayStyle = ToolStripItemDisplayStyle.Text });
        _tools.Items.Add(new ToolStripButton("書き出す", null, (_, _) => SaveAs()) { DisplayStyle = ToolStripItemDisplayStyle.Text });
        _tools.Items.Add(new ToolStripButton("Excel へ", null, (_, _) => ExportXlsx()) { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "表示中の列と行を Excel（.xlsx）に書き出す" });
        _tools.Items.Add(new ToolStripSeparator());
        _tools.Items.Add(new ToolStripLabel("レイアウト:"));
        _tools.Items.Add(_layoutBox);
        _tools.Items.Add(new ToolStripLabel("表示:"));
        _modeBox.Items.AddRange(new object[] { "文字", "16進", "文字＋16進" });
        _modeBox.SelectedIndex = 0;
        _tools.Items.Add(_modeBox);
        _tools.Items.Add(new ToolStripSeparator());
        _tools.Items.Add(new ToolStripLabel("行へ移動:"));
        _tools.Items.Add(_gotoBox);
        _layoutBox.SelectedIndexChanged += (_, _) => OnLayoutChosen();
        _modeBox.SelectedIndexChanged += (_, _) => SetMode((DisplayMode)_modeBox.SelectedIndex);
        _gotoBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (long.TryParse(_gotoBox.Text.Replace(",", ""), out var n)) GoToRow(n - 1);
        };
    }

    private void BuildLayout()
    {
        var left = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        var bottom = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel1 };
        left.Panel1.Controls.Add(_tree);
        left.Panel2.Controls.Add(right);
        right.Panel1.Controls.Add(_grid);
        right.Panel2.Controls.Add(bottom);
        bottom.Panel1.Controls.Add(_filter);
        bottom.Panel2.Controls.Add(_hex);
        Controls.Add(left);
        Controls.Add(_tools);
        Controls.Add(_menu);
        Load += (_, _) =>
        {
            left.SplitterDistance = 300;
            right.SplitterDistance = Math.Max(200, right.Height - 300);
            bottom.SplitterDistance = 100;
        };
    }

    private void BuildCellMenu()
    {
        _cellMenu.Items.AddRange(new ToolStripItem[]
        {
            new ToolStripMenuItem("コピー（見出し付き）", null, (_, _) => CopySelection(true)),
            new ToolStripMenuItem("コピー（見出しなし）", null, (_, _) => CopySelection(false)),
            new ToolStripSeparator(),
            new ToolStripMenuItem("この値で絞り込む", null, (_, _) => FilterByFocusedValue()),
            new ToolStripMenuItem("この項目で絞り込む…", null, (_, _) => _filter.FocusValue(FocusedColumn())),
            new ToolStripSeparator(),
            new ToolStripMenuItem("セルを編集", null, (_, _) => _grid.BeginEdit(null)),
            new ToolStripMenuItem("行を複製", null, (_, _) => DuplicateRow()),
            new ToolStripMenuItem("行を削除", null, (_, _) => DeleteRows()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("このレコードを 16 進で表示", null, (_, _) => ShowRecordHexDialog()),
        });
    }

    // ================= ファイルを開く =================

    public void OpenFromCommandLine(string data, string layout)
    {
        data = Path.GetFullPath(data);
        layout = Path.GetFullPath(layout);
        var pair = _settings.GetPair(data, layout);
        var set = TryLoadLayout(layout, pair.CopybookEncoding);
        if (set == null) return;
        var fmt = pair.Format;
        int len = pair.RecordLength ?? set.MaxLength;
        if (fmt == null) fmt = RecordSourceFactory.Detect(data, len, set.Layouts.Any(l => l.HasBinaryFields)).Format;
        OpenDocument(data, layout, set, fmt.Value, len, pair.CopybookEncoding);
    }

    private void OpenWithDialog(bool reopen = false)
    {
        if (!ConfirmDiscard()) return;
        string data = reopen ? _dataPath : (_settings.Recent.FirstOrDefault()?.DataPath ?? "");
        string layout = reopen ? _layoutPath : (_settings.Recent.FirstOrDefault()?.LayoutPath ?? "");
        PairSettings? p = reopen && _dataPath != "" ? _pair : null;
        using var dlg = new OpenDialog(data, layout, p?.Format, p?.RecordLength,
            data != "" && layout != "" ? _settings.GetPair(data, layout).CopybookEncoding : SourceEncoding.Auto);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var set = TryLoadLayout(dlg.LayoutPath, dlg.CopybookEncoding);
        if (set == null) return;
        OpenDocument(dlg.DataPath, dlg.LayoutPath, set, dlg.Format, dlg.RecordLength, dlg.CopybookEncoding);
    }

    private LayoutSet? TryLoadLayout(string path, SourceEncoding encoding)
    {
        try { return OpenDialog.LoadLayout(path, encoding); }
        catch (CopybookException ex) { MessageBox.Show(this, ex.Message, "コピー句を読めません", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "コピー句を読めません", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        return null;
    }

    private void OpenDocument(string data, string layout, LayoutSet set, FileFormat format, int recordLength, SourceEncoding encoding)
    {
        IRecordSource source;
        try { source = RecordSourceFactory.Open(data, format, recordLength); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"データファイルを開けません。\n{ex.Message}", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        CloseDocument();
        _doc = new DataDocument(source, set);
        _doc.Edits.Changed += (_, _) => BeginInvoke(OnEditsChanged);
        _lastStructureVersion = _doc.Edits.StructureVersion;
        _dataPath = data;
        _layoutPath = layout;
        _pair = _settings.GetPair(data, layout);
        _pair.Format = format;
        _pair.RecordLength = recordLength;
        _pair.CopybookEncoding = encoding;
        _settings.PushRecent(data, layout);
        ApplySelector();
        _layoutIndex = 0;
        _allTypes = _doc.Selector != null;
        _viewIndex = -1;
        FillLayoutBox();
        LoadRedefines();
        RebuildColumns();
        _grid.RowCount = _doc.RowCount;
        _lastRowCount = _doc.RowCount;
        _grid.ScrollToRow(0);
        _grid.SelectCell(0, 0);
        Text = $"{AppTitle} – {Path.GetFileName(data)}";
        if (format == FileFormat.Fixed && source.TrailingBytes > 0)
            MessageBox.Show(this, $"ファイルの大きさがレコード長 {recordLength} バイトで割り切れません。\n末尾の {source.TrailingBytes} バイトは端数として扱います（書き出し時もそのまま残します）。\nレコード長が違う場合は「コピー句・形式を指定し直す」で直してください。",
                AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        UpdateUi();
        _store.Save(_settings);
    }

    private void CloseDocument()
    {
        _filterCts?.Cancel();
        _view = null;
        _viewLabel = "";
        _cache.Clear();
        _doc?.Dispose();
        _doc = null;
    }

    private void ApplySelector()
    {
        if (_doc == null) return;
        try { _doc.Selector = _pair.Rules.Count > 0 ? new LayoutSelector(_doc.Layouts, _pair.Rules) : null; }
        catch (ArgumentException ex)
        {
            _doc.Selector = null;
            MessageBox.Show(this, $"切り替え規則が今のコピー句に合いません。規則を使わずに開きます。\n{ex.Message}", AppTitle);
        }
    }

    private void FillLayoutBox()
    {
        _layoutBox.Items.Clear();
        if (_doc == null) return;
        if (_doc.Selector != null)
        {
            _layoutBox.Items.Add("全種別（先頭の解釈で表示）");
            foreach (var v in _doc.Selector.Views) _layoutBox.Items.Add(v.Label);
        }
        else foreach (var l in _doc.Layouts.Layouts) _layoutBox.Items.Add(l.Name);
        _suppressLayoutEvent = true;
        _layoutBox.SelectedIndex = 0;
        _suppressLayoutEvent = false;
    }

    private bool _suppressLayoutEvent;

    private void OnLayoutChosen()
    {
        if (_suppressLayoutEvent || _doc == null) return;
        int idx = _layoutBox.SelectedIndex;
        if (_doc.Selector != null)
        {
            _allTypes = idx <= 0;
            _viewIndex = _allTypes ? -1 : idx - 1;
            _layoutIndex = _allTypes ? 0 : _doc.Selector.Views[_viewIndex].LayoutIndex;
        }
        else { _allTypes = false; _viewIndex = -1; _layoutIndex = Math.Max(0, idx); }
        LoadRedefines();
        RebuildColumns();
        if (_doc.Selector != null)
        {
            if (_allTypes && _view != null && _viewLabel.StartsWith("種別")) ClearView();
            else if (!_allTypes) RunFilter();
        }
    }

    /// <summary>選んでいる種別が強制する REDEFINES の選択（なければ空）。</summary>
    private IReadOnlyDictionary<int, int> ForcedRedefines =>
        _doc?.Selector != null && !_allTypes && _viewIndex >= 0 && _viewIndex < _doc.Selector.Views.Count
            ? _doc.Selector.Views[_viewIndex].Redefines : new Dictionary<int, int>();

    private RecordLayout? CurrentLayout => _doc?.Layouts.Layouts.Count > 0 ? _doc.Layouts.Layouts[Math.Min(_layoutIndex, _doc.Layouts.Layouts.Count - 1)] : null;

    private void LoadRedefines()
    {
        _redefines = new Dictionary<int, int>();
        foreach (var kv in _pair.RedefinesSelection)
            if (kv.Key / 1000 == _layoutIndex) _redefines[kv.Key % 1000] = kv.Value;
        // 種別の規則で REDEFINES の定義が決まっていれば、それを優先する
        foreach (var kv in ForcedRedefines) _redefines[kv.Key] = kv.Value;
    }

    private void SaveRedefines()
    {
        foreach (var k in _pair.RedefinesSelection.Keys.Where(k => k / 1000 == _layoutIndex).ToList()) _pair.RedefinesSelection.Remove(k);
        var forced = ForcedRedefines;
        foreach (var kv in _redefines)
            if (!forced.ContainsKey(kv.Key)) _pair.RedefinesSelection[_layoutIndex * 1000 + kv.Key] = kv.Value; // 規則で決まる分は保存しない
    }

    private void RebuildColumns()
    {
        var layout = CurrentLayout;
        _cache.Clear();
        _miShowFiller.Checked = _pair.ShowFiller;
        var hidden = new HashSet<string>(_pair.HiddenColumns, StringComparer.OrdinalIgnoreCase);
        _tree.SetLayout(layout, hidden, _redefines);
        if (layout == null) { _visibleCols = new(); _grid.SetColumns(new()); return; }
        _visibleCols = layout.Columns(_redefines).Where(c => !hidden.Contains(c.DisplayName) && (_pair.ShowFiller || !c.IsFiller)).ToList();
        var cols = new List<GridColumn>();
        foreach (var c in _visibleCols)
        {
            var f = c.Field;
            var tip = new StringBuilder();
            tip.AppendLine(c.DisplayName);
            tip.AppendLine($"PIC {f.Picture}");
            tip.AppendLine($"位置 {f.Offset + 1}〜{f.End}（{f.Length} バイト）");
            tip.Append("型 ").Append(KindLabel(f));
            foreach (var cn in f.Conditions) tip.AppendLine().Append($"88 {cn.Name} = {cn.ValueText}");
            int width = _pair.ColumnWidths.TryGetValue(c.DisplayName, out var w) ? w : DefaultWidth(c);
            cols.Add(new GridColumn { Header = c.DisplayName, Tooltip = tip.ToString(), Width = width, RightAlign = f.IsNumeric && _mode != DisplayMode.Hex, Column = c });
        }
        _grid.SetColumns(cols);
        _filter.SetColumns(layout.Columns(_redefines).ToList());
        ShowHex();
    }

    private static string KindLabel(FieldDef f) => f.Kind switch
    {
        FieldKind.Alphanumeric => "英数字（半角）",
        FieldKind.National => "日本語（全角 EUC）",
        FieldKind.Zoned => f.Signed ? "数字（符号付き）" : "数字",
        FieldKind.Packed => "パック10進",
        FieldKind.Binary => "2進",
        FieldKind.NativeBinary => "2進（COMP-5）",
        _ => f.Kind.ToString(),
    };

    private int DefaultWidth(ColumnDef c)
    {
        int chars = c.Field.Kind switch
        {
            FieldKind.National => c.Field.Length,
            FieldKind.Packed or FieldKind.Binary or FieldKind.NativeBinary => c.Field.Digits + 3,
            _ => c.Field.Length + 1,
        };
        if (_mode == DisplayMode.Hex || _mode == DisplayMode.Both) chars = Math.Max(chars, c.Field.Length * 3);
        int byChars = TextRenderer.MeasureText(new string('0', Math.Min(60, Math.Max(3, chars))), _gridFont).Width + 12;
        int byHeader = TextRenderer.MeasureText(c.DisplayName, _gridFont).Width + 16;
        return Math.Min(420, Math.Max(byChars, byHeader));
    }

    // ================= セルの表示 =================

    private long ViewCount => _view?.Count ?? _doc?.RowCount ?? 0;

    private long MapRow(long viewRow) => _view != null ? _view.GetRow(viewRow) : viewRow;

    private (byte[] Rec, CellValue[] Cells) RowData(long docRow)
    {
        if (_cache.TryGetValue(docRow, out var hit)) return hit;
        if (_cache.Count > 4096) _cache.Clear();
        var rec = _doc!.ReadRow(docRow).ToArray();
        var cells = new CellValue[_visibleCols.Count];
        for (int i = 0; i < cells.Length; i++) cells[i] = FieldCodec.Decode(_visibleCols[i].Field, rec);
        var v = (rec, cells);
        _cache[docRow] = v;
        return v;
    }

    private static string Hex(ReadOnlySpan<byte> rec, FieldDef f)
    {
        var sb = new StringBuilder(f.Length * 3);
        for (int i = f.Offset; i < f.End; i++)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(i < rec.Length ? rec[i].ToString("X2") : "··");
        }
        return sb.ToString();
    }

    private GridCell ProvideCell(long viewRow, int col)
    {
        if (_doc == null || col >= _visibleCols.Count) return default;
        try
        {
            long docRow = MapRow(viewRow);
            var (rec, cells) = RowData(docRow);
            var cv = cells[col];
            var f = _visibleCols[col].Field;
            var flags = GridCellFlags.None;
            if (cv.Status != CellStatus.Ok && !(f.IsNumeric && cv.Text.Length == 0)) flags |= GridCellFlags.Error;
            if (_doc.Edits.IsFieldEdited(docRow, f)) flags |= GridCellFlags.Edited;
            return _mode switch
            {
                DisplayMode.Hex => new GridCell(Hex(rec, f), null, flags),
                DisplayMode.Both => new GridCell(cv.Text, Hex(rec, f), flags),
                _ => new GridCell(cv.Text, null, flags),
            };
        }
        catch (ArgumentOutOfRangeException) { return default; }
    }

    private string? ProvideTooltip(long viewRow, int col)
    {
        if (_doc == null || col >= _visibleCols.Count) return null;
        try
        {
            long docRow = MapRow(viewRow);
            var (rec, cells) = RowData(docRow);
            var cv = cells[col];
            var f = _visibleCols[col].Field;
            if (cv.Status == CellStatus.Ok && _mode == DisplayMode.Text) return null;
            var sb = new StringBuilder();
            if ((cv.Status & CellStatus.Unconvertible) != 0) sb.AppendLine("文字に変換できないバイトがあります（· や 〓 で表示）");
            if ((cv.Status & CellStatus.InvalidNumber) != 0) sb.AppendLine(cv.Text.Length == 0 ? "数値項目が空白です" : "数値として正しくないデータです");
            sb.Append("16進: ").Append(Hex(rec, f));
            if (_mode != DisplayMode.Text) sb.AppendLine().Append("値: ").Append(cv.Text);
            return sb.ToString();
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private bool SafeIsLongLine(long viewRow)
    {
        try
        {
            var r = _doc!.Edits.Resolve(MapRow(viewRow));
            return !r.IsInserted && _doc.Source.IsLongLine(r.SourceIndex);
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private ColumnDef? FocusedColumn() => _grid.FocusCol < _visibleCols.Count ? _visibleCols[_grid.FocusCol] : null;

    private void ShowHex()
    {
        if (_doc == null || ViewCount == 0) { _hex.Clear(_doc == null ? "" : "（レコードがありません）"); return; }
        try
        {
            long docRow = MapRow(Math.Min(_grid.FocusRow, ViewCount - 1));
            var rec = _doc.GetRecordBytes(docRow);
            var col = FocusedColumn();
            string caption = $"レコード {docRow + 1:N0}（{rec.Length} バイト）";
            if (col != null)
            {
                var cv = FieldCodec.Decode(col.Field, rec);
                caption += $"   選択セル {col.DisplayName}（位置 {col.Field.Offset + 1}, {col.Field.Length} バイト, {col.Field.Picture}）= {cv.Text}";
            }
            if (_doc.Selector != null)
            {
                int vi = _doc.Selector.SelectView(rec);
                caption += vi >= 0 ? $"   種別: {_doc.Selector.Views[vi].Label}" : "   種別: 規則に当てはまらない";
            }
            _hex.Show(rec, col?.Field.Offset ?? 0, col?.Field.Length ?? 0, caption);
        }
        catch (ArgumentOutOfRangeException) { }
    }

    private void ShowRecordHexDialog()
    {
        if (_doc == null || ViewCount == 0) return;
        long docRow = MapRow(_grid.FocusRow);
        var rec = _doc.GetRecordBytes(docRow);
        using var f = new Form { Text = $"レコード {docRow + 1:N0} の 16 進表示", Size = new Size(820, 520), StartPosition = FormStartPosition.CenterParent };
        var pane = new HexPane { Dock = DockStyle.Fill };
        pane.SetMonoFont(_monoFont);
        f.Controls.Add(pane);
        var col = FocusedColumn();
        f.Shown += (_, _) => pane.Show(rec, col?.Field.Offset ?? 0, col?.Field.Length ?? 0, $"{rec.Length} バイト");
        f.ShowDialog(this);
    }

    private void SetMode(DisplayMode mode)
    {
        _mode = mode;
        if (_modeBox.SelectedIndex != (int)mode) _modeBox.SelectedIndex = (int)mode;
        _grid.TwoLine = mode == DisplayMode.Both;
        RebuildColumns();
    }

    private void GoToRow(long docRow)
    {
        if (_doc == null || ViewCount == 0) return;
        long target = docRow;
        if (_view != null)
        {
            // 絞り込み中は、その行番号以降で最初に一致した行へ
            long lo = 0, hi = _view.Count - 1, found = _view.Count - 1;
            while (lo <= hi) { long mid = (lo + hi) / 2; if (_view.GetRow(mid) >= docRow) { found = mid; hi = mid - 1; } else lo = mid + 1; }
            target = found;
        }
        target = Math.Max(0, Math.Min(ViewCount - 1, target));
        _grid.SelectCell(target, _grid.FocusCol);
        _grid.ScrollToRow(Math.Max(0, target - 3));
        _grid.Focus();
    }

    // ================= 絞り込み =================

    private void RunFilter()
    {
        if (_doc == null) return;
        var conds = _filter.GetConditions();
        int? viewIndex = CurrentViewFilter;
        if (conds.Count == 0 && viewIndex == null) { ClearView(); return; }
        if (!FilterPredicate.TryCompile(conds, new FilterOptions(_filter.TrimTrailingSpaces, ViewIndex: viewIndex), _doc, out var pred, out var err))
        {
            _filter.SetStatus(err ?? "条件を確認してください", true);
            return;
        }
        _filterCts?.Cancel();
        _filterCts = new CancellationTokenSource();
        _view = FilterRunner.Start(_doc, pred!, _filterCts.Token);
        _viewLabel = conds.Count == 0 ? $"種別 {_doc.Selector!.Views[_viewIndex].Label} のみ" : "絞り込み結果";
        _filter.SetRunning(true);
        _grid.RowCount = 0;
        UpdateUi();
        _grid.ScrollToRow(0);
        UpdateViewStatus();
    }

    private int? CurrentViewFilter => _doc?.Selector != null && !_allTypes && _viewIndex >= 0 ? _viewIndex : null;

    private void FilterByFocusedValue()
    {
        var col = FocusedColumn();
        if (_doc == null || col == null || ViewCount == 0) return;
        var text = _doc.GetCell(MapRow(_grid.FocusRow), col).Text;
        var conds = new List<FilterCondition> { new(col, text.Length == 0 ? FilterOp.IsBlank : FilterOp.Equals, text) };
        if (!FilterPredicate.TryCompile(conds, new FilterOptions(true, ViewIndex: CurrentViewFilter), _doc, out var pred, out var err))
        { _filter.SetStatus(err ?? "", true); return; }
        _filterCts?.Cancel();
        _filterCts = new CancellationTokenSource();
        _view = FilterRunner.Start(_doc, pred!, _filterCts.Token);
        _viewLabel = $"{col.DisplayName} ＝ 「{text}」";
        _filter.SetRunning(true);
        _grid.RowCount = 0;
        UpdateUi();
        UpdateViewStatus();
    }

    private void ClearView()
    {
        _filterCts?.Cancel();
        _view = null;
        _viewLabel = "";
        _miEditedOnly.Checked = false;
        _filter.SetRunning(false);
        _filter.SetStatus("");
        if (_doc != null && _doc.Selector != null && !_allTypes)
        {
            // 種別を選んでいる場合は、種別での絞り込みに戻す
            _suppressLayoutEvent = true;
            _layoutBox.SelectedIndex = 0;
            _suppressLayoutEvent = false;
            _allTypes = true;
            _viewIndex = -1;
            _layoutIndex = 0;
            LoadRedefines();
            RebuildColumns();
        }
        _grid.RowCount = _doc?.RowCount ?? 0;
        _grid.InvalidateData();
        UpdateUi();
    }

    private void ToggleEditedOnly()
    {
        if (_doc == null) return;
        if (_miEditedOnly.Checked) { ClearView(); return; }
        _filterCts?.Cancel();
        _view = FilterResult.FromRows(_doc.Edits.EditedRowNumbers(), _doc.RowCount);
        _viewLabel = "編集した行だけ";
        _miEditedOnly.Checked = true;
        _grid.RowCount = _view.Count;
        _grid.ScrollToRow(0);
        UpdateUi();
    }

    private void UpdateViewStatus()
    {
        if (_view == null) { _filter.SetStatus(""); return; }
        long scanned = _view.ScannedRows, total = Math.Max(1, _view.TotalRows);
        if (_view.Error != null) _filter.SetStatus("エラー: " + _view.Error.Message, true);
        else if (_view.IsCancelled) _filter.SetStatus($"中止しました（一致 {_view.Count:N0} 件 / 走査 {scanned:N0} 件）");
        else if (_view.IsComplete) _filter.SetStatus($"一致 {_view.Count:N0} 件 / 全 {_view.TotalRows:N0} 件");
        else _filter.SetStatus($"一致 {_view.Count:N0} 件 / 走査 {scanned * 100 / total}%…");
        if (_view.IsComplete || _view.IsCancelled || _view.Error != null) _filter.SetRunning(false);
    }

    // ================= 定期更新 =================

    private void OnTick()
    {
        if (_doc == null) return;
        if (_view != null)
        {
            if (_grid.RowCount != _view.Count)
            {
                bool wasEmpty = _grid.RowCount == 0;
                _grid.RowCount = _view.Count;
                if (wasEmpty) ShowHex();
            }
            UpdateViewStatus();
        }
        else if (_doc.RowCount != _lastRowCount)
        {
            _grid.RowCount = _doc.RowCount;
        }
        if (_doc.RowCount != _lastRowCount) { _lastRowCount = _doc.RowCount; UpdateUi(); }
        else if (!_doc.Source.IsCountFinal) UpdateUi();
    }

    // ================= 編集 =================

    private void OnCellEdit(object? sender, CellEditEventArgs e)
    {
        if (_doc == null || e.Column >= _visibleCols.Count) return;
        if (_mode == DisplayMode.Hex) { e.Error = "16進表示では編集できません。表示を「文字」にしてください。"; return; }
        long docRow = MapRow(e.Row);
        if (!_doc.TrySetCell(docRow, _visibleCols[e.Column], e.Text, out var err)) e.Error = err;
        _cache.Remove(docRow);
    }

    private void OnEditsChanged()
    {
        _cache.Clear();
        if (_doc == null) return;
        bool structural = _doc.Edits.StructureVersion != _lastStructureVersion;
        _lastStructureVersion = _doc.Edits.StructureVersion;
        if (_miEditedOnly.Checked)
        {
            // 「編集した行だけ」は編集のたびに作り直す（行の追加・削除で行番号がずれても追従する）
            _view = FilterResult.FromRows(_doc.Edits.EditedRowNumbers(), _doc.RowCount);
            _grid.RowCount = _view.Count;
        }
        else if (structural && _view != null)
        {
            // 行の追加・削除で行番号がずれたので、絞り込みを解除する
            ClearView();
            _filter.SetStatus("行の追加・削除をしたので、絞り込みを解除しました");
        }
        if (_view == null) _grid.RowCount = _doc.RowCount;
        _grid.InvalidateData();
        ShowHex();
        UpdateUi();
    }

    private int _lastStructureVersion;

    private void UndoRedo(bool undo)
    {
        if (_doc == null || _grid.IsEditing) return;
        if (undo) _doc.Edits.Undo(); else _doc.Edits.Redo();
    }

    private List<long> SelectedDocRows()
    {
        var (r0, r1) = _grid.SelectedRowRange();
        var list = new List<long>();
        for (long r = r0; r <= r1 && r < ViewCount; r++) list.Add(MapRow(r));
        return list;
    }

    private void DeleteRows()
    {
        if (_doc == null || ViewCount == 0) return;
        var (r0, r1) = _grid.SelectedRowRange();
        long n = r1 - r0 + 1;
        if (n > 1_000_000) { MessageBox.Show(this, "一度に削除できるのは 100 万行までです。", AppTitle); return; }
        if (MessageBox.Show(this, $"{n:N0} 行を削除しますか？（元に戻すで取り消せます。元のファイルは変わりません）", AppTitle,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _doc.DeleteRows(SelectedDocRows());
    }

    private void DuplicateRow()
    {
        if (_doc == null || ViewCount == 0) return;
        long docRow = MapRow(_grid.FocusRow);
        _doc.DuplicateRow(docRow);
        if (_view == null) _grid.SelectCell(docRow + 1, _grid.FocusCol);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Delete && _grid.Focused && _grid.SelectionMode == GridSelectionMode.Rows) { DeleteRows(); return true; }
        if (_grid.IsEditing && (keyData == (Keys.Control | Keys.C) || keyData == (Keys.Control | Keys.Z) || keyData == (Keys.Control | Keys.Y)))
            return base.ProcessCmdKey(ref msg, keyData); // 編集中のテキストボックスに任せる
        if (!_grid.Focused && (keyData == (Keys.Control | Keys.C) || keyData == (Keys.Control | Keys.Shift | Keys.C)) && !_grid.ContainsFocus)
        {
            // グリッド以外（絞り込みの値など）ではふつうのコピー
            if (ActiveControl is TextBoxBase || (ActiveControl as ContainerControl)?.ActiveControl is TextBoxBase) return false;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ================= コピー =================

    private void CopySelection(bool withHeader)
    {
        if (_doc == null || ViewCount == 0) return;
        if (!_grid.Focused && !_grid.ContainsFocus)
        {
            if (ActiveControl is TextBoxBase tb) { tb.Copy(); return; }
        }
        var (r0, r1) = _grid.SelectedRowRange();
        var (c0, c1) = _grid.SelectedColumnRange();
        long rows = r1 - r0 + 1;
        if (rows <= 0 || c1 < c0) return;
        if (rows > ClipboardFormatter.MaxRows)
        {
            MessageBox.Show(this, $"{rows:N0} 行は多すぎてコピーできません。「CSV / TSV に書き出す」を使ってください。", AppTitle);
            return;
        }
        if (rows > ClipboardFormatter.ConfirmThresholdRows &&
            MessageBox.Show(this, $"{rows:N0} 行をコピーします。時間とメモリがかかります。続けますか？", AppTitle, MessageBoxButtons.OKCancel) != DialogResult.OK)
            return;
        Cursor = Cursors.WaitCursor;
        try
        {
            var headers = withHeader ? Enumerable.Range(c0, c1 - c0 + 1).Select(c => _grid.Columns[c].Header).ToList() : null;
            var data = new List<IReadOnlyList<string>>((int)rows);
            for (long r = r0; r <= r1; r++)
            {
                var row = new string[c1 - c0 + 1];
                for (int c = c0; c <= c1; c++) row[c - c0] = ProvideCell(r, c).Text;
                data.Add(row);
                if (_cache.Count > 4096) _cache.Clear();
            }
            var (tsv, html) = ClipboardFormatter.Build(headers, data);
            var obj = new DataObject();
            obj.SetData(DataFormats.UnicodeText, tsv);
            obj.SetData(DataFormats.Html, html);
            Clipboard.SetDataObject(obj, true);
            _stView.Text = $"{rows:N0} 行 × {c1 - c0 + 1} 列をコピーしました";
        }
        finally { Cursor = Cursors.Default; }
    }

    // ================= 書き出し =================

    private string SuggestName(string suffix, string? ext = null)
    {
        var dir = Path.GetDirectoryName(_dataPath) ?? "";
        var name = Path.GetFileNameWithoutExtension(_dataPath) + suffix + (ext ?? Path.GetExtension(_dataPath));
        return Path.Combine(dir, name);
    }

    private string? AskSavePath(string title, string suggested, string filter)
    {
        using var dlg = new SaveFileDialog { Title = title, FileName = Path.GetFileName(suggested), InitialDirectory = Path.GetDirectoryName(suggested), Filter = filter, OverwritePrompt = true };
        while (dlg.ShowDialog(this) == DialogResult.OK)
        {
            if (RecordWriter.IsSameFile(dlg.FileName, _dataPath))
            {
                MessageBox.Show(this, "元のファイルには上書きできません。別の名前を指定してください。", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                continue;
            }
            return dlg.FileName;
        }
        return null;
    }

    private void SaveAs()
    {
        if (_doc == null) return;
        var path = AskSavePath("名前を付けて書き出す（元と同じ形式）", SuggestName("_edited"), "すべてのファイル|*.*");
        if (path == null) return;
        try
        {
            var s = ProgressDialog.Run(this, "書き出し中", _doc.RowCount, (p, ct) => RecordWriter.WriteAsync(_doc, path, null, _doc.RowCount, p, ct));
            MessageBox.Show(this, $"書き出しました。\n{path}\n\n{s.Written:N0} 件（変更 {s.Changed:N0} 件・削除 {s.Deleted:N0} 件・追加 {s.Inserted:N0} 件）", AppTitle);
        }
        catch (OperationCanceledException) { MessageBox.Show(this, "書き出しを中止しました。ファイルは作られていません。", AppTitle); }
        catch (Exception ex) { MessageBox.Show(this, "書き出しに失敗しました。\n" + ex.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void SaveExtract()
    {
        if (_doc == null || _view == null) return;
        if (!_view.IsComplete) { MessageBox.Show(this, "絞り込みが終わってから書き出してください。", AppTitle); return; }
        var path = AskSavePath("絞り込み結果を書き出す（元と同じ形式）", SuggestName("_extract"), "すべてのファイル|*.*");
        if (path == null) return;
        var view = _view;
        try
        {
            var s = ProgressDialog.Run(this, "書き出し中", view.Count, (p, ct) => RecordWriter.WriteAsync(_doc, path, i => view.GetRow(i), view.Count, p, ct));
            MessageBox.Show(this, $"書き出しました。\n{path}\n\n{s.Written:N0} 件（うち変更 {s.Changed:N0} 件・追加 {s.Inserted:N0} 件）", AppTitle);
        }
        catch (OperationCanceledException) { MessageBox.Show(this, "書き出しを中止しました。ファイルは作られていません。", AppTitle); }
        catch (Exception ex) { MessageBox.Show(this, "書き出しに失敗しました。\n" + ex.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void ExportCsv()
    {
        if (_doc != null && _view != null && !_view.IsComplete)
        {
            MessageBox.Show(this, "絞り込みが終わってから書き出してください。", AppTitle);
            return;
        }
        if (_doc == null) return;
        using var dlg = new SaveFileDialog
        {
            Title = "CSV / TSV に書き出す（表示中の列と行）",
            Filter = "CSV（UTF-8, BOM 付き）|*.csv|CSV（Shift-JIS）|*.csv|TSV（UTF-8, BOM 付き）|*.tsv|TSV（Shift-JIS）|*.tsv",
            FileName = Path.GetFileNameWithoutExtension(_dataPath) + ".csv",
            InitialDirectory = Path.GetDirectoryName(_dataPath),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        char delim = dlg.FilterIndex <= 2 ? ',' : '\t';
        var enc = dlg.FilterIndex % 2 == 1 ? CsvEncoding.Utf8Bom : CsvEncoding.ShiftJis;
        var view = _view;
        long count = view?.Count ?? _doc.RowCount;
        var cols = _visibleCols.ToList();
        try
        {
            ProgressDialog.Run(this, "書き出し中", count, async (p, ct) =>
            {
                await CsvExporter.WriteAsync(_doc, cols, view == null ? null : i => view.GetRow(i), count, dlg.FileName, delim, enc, p, ct);
                return true;
            });
            MessageBox.Show(this, $"{view?.Count ?? _doc.RowCount:N0} 行を書き出しました。\n{dlg.FileName}", AppTitle);
        }
        catch (OperationCanceledException) { MessageBox.Show(this, "書き出しを中止しました。", AppTitle); }
        catch (Exception ex) { MessageBox.Show(this, "書き出しに失敗しました。\n" + ex.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void ExportXlsx()
    {
        if (_doc == null) return;
        if (_view != null && !_view.IsComplete)
        {
            MessageBox.Show(this, "絞り込みが終わってから書き出してください。", AppTitle);
            return;
        }
        var view = _view;
        long count = view?.Count ?? _doc.RowCount;
        if (count > XlsxExporter.ExcelMaxDataRows)
        {
            long sheets = (count + XlsxExporter.ExcelMaxDataRows - 1) / XlsxExporter.ExcelMaxDataRows;
            if (MessageBox.Show(this,
                    $"{count:N0} 行あり、Excel の 1 シートの上限（{XlsxExporter.ExcelMaxDataRows:N0} 行）を超えます。\n{sheets} シートに分けて書き出します。よろしいですか？\n\n（絞り込んでから書き出すと 1 シートに収まります）",
                    AppTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        }
        using var dlg = new SaveFileDialog
        {
            Title = "Excel に書き出す（表示中の列と行）",
            Filter = "Excel ブック|*.xlsx",
            FileName = Path.GetFileNameWithoutExtension(_dataPath) + ".xlsx",
            InitialDirectory = Path.GetDirectoryName(_dataPath),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            ProgressDialog.Run(this, "Excel に書き出し中", count, async (p, ct) =>
            {
                await XlsxExporter.WriteAsync(_doc, _visibleCols.ToList(), view == null ? null : i => view.GetRow(i), count, dlg.FileName, p, ct);
                return true;
            });
        }
        catch (OperationCanceledException) { MessageBox.Show(this, "書き出しを中止しました。ファイルは作られていません。", AppTitle); return; }
        catch (IOException ex) { MessageBox.Show(this, "書き出しに失敗しました。Excel で開いたままなら閉じてから、もう一度お試しください。\n" + ex.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        catch (Exception ex) { MessageBox.Show(this, "書き出しに失敗しました。\n" + ex.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
        if (view == null) count = _doc.RowCount; // 行順ファイルは数え上げ完了後の件数
        if (MessageBox.Show(this, $"{count:N0} 行を書き出しました。\n{dlg.FileName}\n\nいま開きますか？", AppTitle,
                MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, "開けませんでした。\n" + ex.Message, AppTitle); }
        }
    }

    // ================= その他 =================

    private void EditRules()
    {
        if (_doc == null) return;
        using var dlg = new LayoutRulesDialog(_doc.Layouts, _pair.Rules);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _pair.Rules = dlg.Rules;
        ApplySelector();
        _allTypes = true;
        _viewIndex = -1;
        _layoutIndex = 0;
        ClearView();
        FillLayoutBox();
        LoadRedefines();
        RebuildColumns();
        _store.Save(_settings);
    }

    private void ChooseFont()
    {
        using var dlg = new FontDialog { Font = _gridFont, ShowEffects = false };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _gridFont = dlg.Font;
        _monoFont = new Font(_monoFont.FontFamily, dlg.Font.Size);
        _settings.FontName = dlg.Font.Name;
        _settings.FontSize = dlg.Font.Size;
        _grid.Font = _gridFont;
        _hex.SetMonoFont(_monoFont);
        RebuildColumns();
    }

    private void RebuildRecentMenu()
    {
        _recentMenu.DropDownItems.Clear();
        foreach (var r in _settings.Recent)
        {
            var item = new ToolStripMenuItem($"{Path.GetFileName(r.DataPath)}  ＋  {Path.GetFileName(r.LayoutPath)}") { ToolTipText = $"{r.DataPath}\n{r.LayoutPath}" };
            var entry = r;
            item.Click += (_, _) =>
            {
                if (!ConfirmDiscard()) return;
                if (!File.Exists(entry.DataPath) || !File.Exists(entry.LayoutPath)) { MessageBox.Show(this, "ファイルが見つかりません。", AppTitle); return; }
                OpenFromCommandLine(entry.DataPath, entry.LayoutPath);
            };
            _recentMenu.DropDownItems.Add(item);
        }
        _recentMenu.Enabled = _recentMenu.DropDownItems.Count > 0;
    }

    private void OpenSettingsFolder()
    {
        _store.Save(_settings);
        var dir = Path.GetDirectoryName(_store.ActivePath);
        if (dir != null && Directory.Exists(dir)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_store.ActivePath}\"");
    }

    private void ShowAbout()
    {
        var v = typeof(MainForm).Assembly.GetName().Version;
        MessageBox.Show(this,
            $"コボルーペ（CoboLoupe） 版 {v?.ToString(3)}\n\n日立 COBOL のコピー句でデータファイルを展開して、見る・絞り込む・直す・書き出すための道具です。\n\n・元のファイルは書き換えません（編集は別ファイルに書き出します）\n・ネットワークには接続しません\n\n設定ファイル: {_store.ActivePath}",
            "バージョン情報", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private bool ConfirmDiscard()
    {
        if (_doc == null || !_doc.Edits.HasChanges) return true;
        var r = MessageBox.Show(this, "書き出していない編集があります。破棄して続けますか？", AppTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        return r == DialogResult.OK;
    }

    private void UpdateUi()
    {
        bool has = _doc != null;
        _miSave.Enabled = _miCsv.Enabled = _miXlsx.Enabled = _miRules.Enabled = _miReopen.Enabled = has;
        _miExtract.Enabled = has && _view != null && !_miEditedOnly.Checked;
        _miUndo.Enabled = has && _doc!.Edits.CanUndo;
        _miRedo.Enabled = has && _doc!.Edits.CanRedo;
        if (_doc == null)
        {
            _stFile.Text = "データを開いてください（ファイル → データを開く、またはデータとコピー句をドラッグ＆ドロップ）";
            _stCount.Text = _stEdits.Text = _stView.Text = "";
            return;
        }
        var src = _doc.Source;
        string fmt = src.Format switch { FileFormat.Fixed => "固定長", FileFormat.FixedWithNewline => "固定長＋改行", _ => "行順" };
        _stFile.Text = $"{fmt} {src.RecordLength} バイト";
        _stCount.Text = src.IsCountFinal ? $"{_doc.RowCount:N0} 件" : $"走査中 {_doc.RowCount:N0} 件〜";
        if (src.TrailingBytes > 0) _stCount.Text += $"（端数 {src.TrailingBytes} バイト）";
        var e = _doc.Edits;
        _stEdits.Text = e.HasChanges ? $"編集 {e.ChangedRecordCount:N0} 件・削除 {e.DeletedCount:N0}・追加 {e.InsertedCount:N0}（未書き出し）" : "編集なし";
        _stEdits.ForeColor = e.HasChanges ? Color.DarkOrange : SystemColors.ControlText;
        _stView.Text = _view == null ? "" : $"表示中: {_viewLabel}";
    }

    // ================= ドラッグ＆ドロップ・終了 =================

    private static bool IsLayoutFile(string p)
    {
        var ext = Path.GetExtension(p).ToLowerInvariant();
        return ext is ".cpy" or ".cbl" or ".cob" or ".xlsx" or ".copy";
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var layout = files.FirstOrDefault(IsLayoutFile);
        var data = files.FirstOrDefault(f => !IsLayoutFile(f));
        if (!ConfirmDiscard()) return;
        if (data != null && layout != null) { OpenFromCommandLine(data, layout); return; }
        if (layout != null && _dataPath != "") { OpenFromCommandLine(_dataPath, layout); return; }
        if (data != null)
        {
            var last = _settings.Recent.FirstOrDefault(r => string.Equals(r.DataPath, data, StringComparison.OrdinalIgnoreCase))?.LayoutPath
                       ?? (_layoutPath != "" ? _layoutPath : null);
            using var dlg = new OpenDialog(data, last ?? "", null, null, last != null ? _settings.GetPair(data, last).CopybookEncoding : SourceEncoding.Auto);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var set = TryLoadLayout(dlg.LayoutPath, dlg.CopybookEncoding);
            if (set != null) OpenDocument(dlg.DataPath, dlg.LayoutPath, set, dlg.Format, dlg.RecordLength, dlg.CopybookEncoding);
        }
        else if (layout != null)
        {
            using var dlg = new OpenDialog("", layout, null, null);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var set = TryLoadLayout(dlg.LayoutPath, dlg.CopybookEncoding);
            if (set != null) OpenDocument(dlg.DataPath, dlg.LayoutPath, set, dlg.Format, dlg.RecordLength, dlg.CopybookEncoding);
        }
    }

    // ---- 開発用の自動操作（Program の --filter / --edit 等から呼ぶ） ----
    internal void DevSetMode(DisplayMode m) => SetMode(m);
    internal void DevGoto(long row1) => GoToRow(row1 - 1);
    internal string DevStatus => $"{_stFile.Text} | {_stCount.Text} | {_stEdits.Text} | {_stView.Text} (w={_stView.Width}, placement={_stView.Placement})";
    internal string? DevFilter(string column, FilterOp op, string value)
    {
        if (!_filter.SetCondition(column, op, value)) return $"項目 {column} がありません";
        RunFilter();
        _view?.Wait(TimeSpan.FromMinutes(5));
        OnTick();
        return null;
    }
    internal string? DevEdit(long viewRow, string column, string text)
    {
        int c = _visibleCols.FindIndex(x => x.DisplayName == column);
        if (c < 0) return $"項目 {column} がありません";
        var e = new CellEditEventArgs { Row = viewRow, Column = c, Text = text };
        OnCellEdit(this, e);
        Application.DoEvents();
        return e.Error;
    }
    internal void DevRule(string field, string value, string layoutName)
    {
        // "01名:定義名" で REDEFINES の定義も指定できる
        var parts = layoutName.Split(':', 2);
        _pair.Rules.Add(new LayoutRule(field, value, parts[0], parts.Length > 1 ? parts[1] : null));
        ApplySelector();
        _allTypes = true;
        _viewIndex = -1;
        _layoutIndex = 0;
        FillLayoutBox();
        LoadRedefines();
        RebuildColumns();
    }
    internal void DevLayout(int comboIndex)
    {
        _layoutBox.SelectedIndex = comboIndex;
        _view?.Wait(TimeSpan.FromMinutes(5));
        OnTick();
    }
    internal void DevRedefines(int groupId, int alternative)
    {
        _redefines[groupId] = alternative;
        SaveRedefines();
        RebuildColumns();
    }
    internal string DevCopyAll(bool header)
    {
        _grid.SelectAll();
        CopySelection(header);
        return Clipboard.GetText(TextDataFormat.UnicodeText);
    }
    internal void DevXlsx(string path)
    {
        var view = _view;
        view?.Wait(TimeSpan.FromMinutes(5));
        XlsxExporter.WriteAsync(_doc!, _visibleCols.ToList(), view == null ? null : i => view.GetRow(i), view?.Count ?? _doc!.RowCount, path, null, CancellationToken.None).GetAwaiter().GetResult();
    }
    internal WriteSummary DevSave(string path) =>
        RecordWriter.WriteAsync(_doc!, path, null, _doc!.RowCount, null, CancellationToken.None).GetAwaiter().GetResult();

    private bool _forceClose;

    /// <summary>確認なしで閉じる（開発用スクリーンショット）。</summary>
    public void ForceClose() { _forceClose = true; Close(); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_forceClose && !ConfirmDiscard()) { e.Cancel = true; return; }
        base.OnFormClosing(e);
        _timer.Stop();
        if (WindowState == FormWindowState.Normal) _settings.WindowBounds = new[] { Left, Top, Width, Height };
        _store.Save(_settings);
        CloseDocument();
    }
}
