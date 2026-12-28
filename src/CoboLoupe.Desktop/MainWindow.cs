using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Export;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;
using CoboLoupe.Core.Settings;
using CoboLoupe.Desktop.Controls;
using CoboLoupe.Desktop.Dialogs;

namespace CoboLoupe.Desktop;

public sealed class MainWindow : Window
{
    public const string AppTitle = "コボルーペ – COBOLデータビューア";

    // ---- 画面部品 ----
    private readonly VirtualGrid _grid = new();
    private readonly FieldTreePanel _tree = new();
    private readonly HexPane _hex = new();
    private readonly FilterPanel _filter = new();
    private readonly ComboBox _layoutBox = new() { Width = 220 };
    private readonly ComboBox _modeBox = new() { Width = 140, ItemsSource = new[] { "文字", "16進", "文字＋16進" }, SelectedIndex = 0 };
    private readonly TextBox _gotoBox = new() { Width = 120, PlaceholderText = "行番号" };
    private readonly TextBlock _stFile = new(), _stCount = new(), _stEdits = new(), _stView = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly ContextMenu _cellMenu = new();
    private MenuItem _miUndo = null!, _miRedo = null!, _miEditedOnly = null!, _miShowFiller = null!, _miExtract = null!, _miSave = null!,
                     _miCsv = null!, _miXlsx = null!, _miCompare = null!, _miRules = null!, _miReopen = null!, _recentMenu = null!, _miCopyHeader = null!;
    private readonly KeyModifiers _cmd;

    // ---- 状態 ----
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly ViewerSession _s;
    private bool _suppressLayoutEvent;
    private bool _forceClose;
    private readonly FontFamily _monoFamily = MonoFont.Default;
    private double _fontPx;

    public MainWindow() : this(new SettingsStore(AppContext.BaseDirectory, Path.GetTempPath()), new AppSettings()) { }

    public MainWindow(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
        _s = new ViewerSession(settings);
        _cmd = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Title = AppTitle;
        Width = 1280; Height = 820;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://CoboLoupe/coboloupe.ico"))); } catch { /* アイコンなしで続ける */ }

        ApplyFonts(settings.FontName, settings.FontSize);

        var root = new DockPanel();
        var menu = BuildMenu();
        DockPanel.SetDock(menu, Dock.Top);
        root.Children.Add(menu);
        var tools = BuildToolbar();
        DockPanel.SetDock(tools, Dock.Top);
        root.Children.Add(tools);
        var status = BuildStatus();
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        root.Children.Add(BuildBody());
        Content = root;

        _grid.CellProvider = _s.GetCell;
        _grid.RowHeaderProvider = _s.RowHeader;
        _grid.RowMarkProvider = _s.IsLongLine;
        _grid.CellTooltipProvider = _s.GetTooltip;
        _grid.SelectionChanged += (_, _) => ShowHex();
        _grid.CellEditCommitting += (_, e) => e.Error = _s.CommitEdit(e.Row, e.Column, e.Text);
        _grid.ColumnWidthChanged += (_, c) =>
        {
            var col = _grid.Columns[c].Column;
            if (col != null) _s.SetColumnWidth(col.DisplayName, (int)Math.Round(_grid.Columns[c].Width));
        };
        _grid.CellContextMenuRequested += (_, _) => _cellMenu.Open(_grid);
        _grid.ColumnHeaderClicked += (_, c) => ToggleSort(c);
        _tree.HiddenChanged += (_, hidden) => { _s.SetHidden(hidden); RefreshColumns(); };
        _tree.RedefinesChosen += (_, r) => { _s.ChooseRedefines(r.GroupId, r.Alternative); RefreshColumns(); };
        _tree.ColumnActivated += (_, name) =>
        {
            int i = _s.VisibleColumns.ToList().FindIndex(c => c.DisplayName == name);
            if (i >= 0) _grid.SelectCell(_grid.FocusRow, i);
        };
        _filter.RunRequested += (_, _) => RunFilter();
        _filter.ClearRequested += (_, _) => ClearView();
        _filter.CancelRequested += (_, _) => { _s.CancelFilter(); _s.CancelSort(); SyncFilterStatus(); };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        BuildCellMenu();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Bubble);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closing += OnClosing;
        UpdateUi();
        RestoreBounds();
    }

    // ================= フォント =================

    private void ApplyFonts(string? name, float sizePt)
    {
        _fontPx = FontDialog.PtToPx(sizePt <= 0 ? 9f : sizePt);
        var installed = FontManager.Current.SystemFonts.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var family = !string.IsNullOrEmpty(name) && installed.Contains(name!) ? new FontFamily(name! + ", " + _monoFamily) : _monoFamily;
        _grid.SetFont(family, _fontPx);
        _hex.SetMonoFont(_monoFamily, _fontPx);
    }

    // ================= 画面の組み立て =================

    private MenuItem Item(string header, Action action, Key? key = null, KeyModifiers mods = KeyModifiers.None, string? gestureText = null)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        if (key != null) mi.InputGesture = new KeyGesture(key.Value, mods);
        else if (gestureText != null) ToolTip.SetTip(mi, gestureText);
        return mi;
    }

    private Menu BuildMenu()
    {
        var file = new MenuItem { Header = "ファイル(_F)" };
        _miReopen = Item("コピー句・形式を指定し直す…", () => _ = OpenWithDialog(reopen: true));
        _recentMenu = new MenuItem { Header = "最近使ったファイル" };
        _miSave = Item("名前を付けて書き出す(_S)…", () => _ = SaveAs(), Key.S, _cmd);
        _miExtract = Item("絞り込み結果を書き出す（元の形式）…", () => _ = SaveExtract());
        _miCsv = Item("CSV / TSV に書き出す…", () => _ = ExportCsv());
        _miXlsx = Item("Excel に書き出す(_L)…", () => _ = ExportXlsx(), Key.E, _cmd | KeyModifiers.Shift);
        _miCompare = Item("別のファイルと比較…", () => _ = ChooseCompare());
        file.ItemsSource = null;
        file.Items.Add(Item("データを開く(_O)…", () => _ = OpenWithDialog(), Key.O, _cmd));
        file.Items.Add(_miReopen);
        file.Items.Add(_recentMenu);
        file.Items.Add(new Separator());
        file.Items.Add(_miSave); file.Items.Add(_miExtract); file.Items.Add(_miCsv); file.Items.Add(_miXlsx);
        file.Items.Add(new Separator());
        file.Items.Add(_miCompare);
        file.Items.Add(new Separator());
        file.Items.Add(Item(OperatingSystem.IsMacOS() ? "終了" : "終了(_X)", Close, OperatingSystem.IsMacOS() ? Key.Q : null, _cmd));
        file.SubmenuOpened += (_, _) => RebuildRecentMenu();

        var edit = new MenuItem { Header = "編集(_E)" };
        _miUndo = Item("元に戻す(_U)", () => UndoRedo(true), Key.Z, _cmd);
        _miRedo = Item("やり直し(_R)", () => UndoRedo(false), Key.Y, _cmd);
        _miCopyHeader = new MenuItem { Header = "コピーに見出しを付ける", ToggleType = MenuItemToggleType.CheckBox, IsChecked = _settings.CopyWithHeader };
        _miCopyHeader.Click += (_, _) => { _settings.CopyWithHeader = !_settings.CopyWithHeader; _miCopyHeader.IsChecked = _settings.CopyWithHeader; };
        _miEditedOnly = new MenuItem { Header = "編集した行だけ表示", ToggleType = MenuItemToggleType.CheckBox };
        _miEditedOnly.Click += (_, _) => ToggleEditedOnly();
        foreach (var x in new object[]
                 {
                     _miUndo, _miRedo, new Separator(),
                     Item("コピー(_C)", () => _ = CopySelection(_settings.CopyWithHeader), Key.C, _cmd),
                     Item("コピー（見出しなし）", () => _ = CopySelection(false), Key.C, _cmd | KeyModifiers.Shift),
                     _miCopyHeader,
                     Item("すべて選択(_A)", () => _grid.SelectAll(), Key.A, _cmd),
                     new Separator(),
                     Item("セルを編集(_E)", () => _grid.BeginEdit(null), Key.F2),
                     Item("行を複製(_D)", DuplicateRow, Key.D, _cmd),
                     Item("行を削除（行を選んで Delete）", () => _ = DeleteRows()),
                     new Separator(),
                     _miEditedOnly,
                 })
            edit.Items.Add(x);

        var view = new MenuItem { Header = "表示(_V)" };
        foreach (var (label, mode) in new[] { ("文字", DisplayMode.Text), ("16進", DisplayMode.Hex), ("文字＋16進", DisplayMode.Both) })
            view.Items.Add(Item(label, () => SetMode(mode)));
        view.Items.Add(new Separator());
        _miShowFiller = new MenuItem { Header = "FILLER を表示", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
        _miShowFiller.Click += (_, _) => { if (_s.Doc == null) return; _s.SetShowFiller(!_s.Pair.ShowFiller); RefreshColumns(); };
        view.Items.Add(_miShowFiller);
        view.Items.Add(Item("列幅を自動調整", () => { for (int i = 0; i < _grid.Columns.Count; i++) _grid.AutoFitColumn(i); }));
        view.Items.Add(Item("行へ移動…", () => { _gotoBox.Focus(); _gotoBox.SelectAll(); }, Key.G, _cmd));
        view.Items.Add(Item("フォント…", () => _ = ChooseFont()));

        var filter = new MenuItem { Header = "絞り込み(_R)" };
        filter.Items.Add(Item("この項目で絞り込む", () => _filter.FocusValue(FocusedColumn()), Key.F, _cmd));
        filter.Items.Add(Item("絞り込みを実行", RunFilter, Key.F5));
        filter.Items.Add(Item("絞り込みを解除", ClearView, Key.F5, KeyModifiers.Shift));
        filter.Items.Add(new Separator());
        filter.Items.Add(Item("並べ替え…", () => _ = ChooseSort()));
        filter.Items.Add(Item("並べ替えを解除", ClearSort));
        filter.Items.Add(new Separator());
        _miRules = Item("レイアウトの切り替え規則…", () => _ = EditRules());
        filter.Items.Add(_miRules);

        var help = new MenuItem { Header = "ヘルプ(_H)" };
        help.Items.Add(Item("設定ファイルの場所を開く", OpenSettingsFolder));
        help.Items.Add(Item("バージョン情報", () => _ = ShowAbout()));

        var menu = new Menu();
        menu.Items.Add(file); menu.Items.Add(edit); menu.Items.Add(view); menu.Items.Add(filter); menu.Items.Add(help);
        return menu;
    }

    private Control BuildToolbar()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 4) };
        Button B(string text, Action a, string? tip = null)
        {
            var b = new Button { Content = text };
            b.Click += (_, _) => a();
            if (tip != null) ToolTip.SetTip(b, tip);
            bar.Children.Add(b);
            return b;
        }
        TextBlock L(string text) { var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) }; bar.Children.Add(t); return t; }
        B("データを開く", () => _ = OpenWithDialog());
        B("書き出す", () => _ = SaveAs());
        B("Excel へ", () => _ = ExportXlsx(), "表示中の列と行を Excel（.xlsx）に書き出す");
        L("レイアウト:"); bar.Children.Add(_layoutBox);
        L("表示:"); bar.Children.Add(_modeBox);
        L("行へ移動:"); bar.Children.Add(_gotoBox);
        ToolTip.SetTip(_gotoBox, "行番号を入れて Enter");
        _layoutBox.SelectionChanged += (_, _) => OnLayoutChosen();
        _modeBox.SelectionChanged += (_, _) => { if (_modeBox.SelectedIndex >= 0) SetMode((DisplayMode)_modeBox.SelectedIndex); };
        _gotoBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (long.TryParse((_gotoBox.Text ?? "").Replace(",", "").Trim(), out var n)) GoToRow(n - 1);
        };
        return bar;
    }

    private Control BuildStatus()
    {
        var bar = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(210, 210, 215)), BorderThickness = new Thickness(0, 1, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(246, 246, 248)), Padding = new Thickness(8, 3),
        };
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        foreach (var t in new[] { _stFile, _stCount, _stEdits, _stView }) { t.VerticalAlignment = VerticalAlignment.Center; p.Children.Add(t); }
        bar.Child = p;
        return bar;
    }

    private Control BuildBody()
    {
        var left = new Grid { ColumnDefinitions = new ColumnDefinitions("300,4,*") };
        var right = new Grid { RowDefinitions = new RowDefinitions("*,4,300") };
        var bottom = new Grid { RowDefinitions = new RowDefinitions("110,4,*") };
        var sp1 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = new SolidColorBrush(Color.FromRgb(225, 225, 230)) };
        var sp2 = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = new SolidColorBrush(Color.FromRgb(225, 225, 230)) };
        var sp3 = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Background = new SolidColorBrush(Color.FromRgb(225, 225, 230)) };
        Grid.SetColumn(_tree, 0); Grid.SetColumn(sp1, 1); Grid.SetColumn(right, 2);
        left.Children.Add(_tree); left.Children.Add(sp1); left.Children.Add(right);
        Grid.SetRow(_grid, 0); Grid.SetRow(sp2, 1); Grid.SetRow(bottom, 2);
        right.Children.Add(_grid); right.Children.Add(sp2); right.Children.Add(bottom);
        Grid.SetRow(_filter, 0); Grid.SetRow(sp3, 1); Grid.SetRow(_hex, 2);
        bottom.Children.Add(_filter); bottom.Children.Add(sp3); bottom.Children.Add(_hex);
        return left;
    }

    private void BuildCellMenu()
    {
        foreach (var x in new object[]
                 {
                     Item("コピー（見出し付き）", () => _ = CopySelection(true)),
                     Item("コピー（見出しなし）", () => _ = CopySelection(false)),
                     new Separator(),
                     Item("この値で絞り込む", FilterByFocusedValue),
                     Item("この項目で絞り込む…", () => _filter.FocusValue(FocusedColumn())),
                     new Separator(),
                     Item("セルを編集", () => _grid.BeginEdit(null)),
                     Item("行を複製", DuplicateRow),
                     Item("行を削除", () => _ = DeleteRows()),
                     new Separator(),
                     Item("このレコードを 16 進で表示", () => _ = ShowRecordHexDialog()),
                 })
            _cellMenu.Items.Add(x);
    }

    // ================= ファイルを開く =================

    public async Task OpenFromCommandLine(string data, string layout)
    {
        data = Path.GetFullPath(data);
        layout = Path.GetFullPath(layout);
        var pair = _settings.GetPair(data, layout);
        var set = await TryLoadLayout(layout, pair.CopybookEncoding);
        if (set == null) return;
        var fmt = pair.Format;
        int len = pair.RecordLength ?? set.MaxLength;
        if (fmt == null)
        {
            try { fmt = RecordSourceFactory.Detect(data, len, set.Layouts.Any(l => l.HasBinaryFields)).Format; }
            catch (Exception ex) { await Msg($"データファイルを開けません。\n{ex.Message}"); return; }
        }
        await OpenDocument(data, layout, set, fmt.Value, len, pair.CopybookEncoding);
    }

    private async Task OpenWithDialog(bool reopen = false)
    {
        if (!await ConfirmDiscard()) return;
        string data = reopen ? _s.DataPath : (_settings.Recent.FirstOrDefault()?.DataPath ?? "");
        string layout = reopen ? _s.LayoutPath : (_settings.Recent.FirstOrDefault()?.LayoutPath ?? "");
        PairSettings? p = reopen && _s.DataPath != "" ? _s.Pair : null;
        var dlg = new OpenDialog(data, layout, p?.Format, p?.RecordLength,
            data != "" && layout != "" ? _settings.GetPair(data, layout).CopybookEncoding : SourceEncoding.Auto);
        await OpenFromDialog(dlg);
    }

    private async Task OpenFromDialog(OpenDialog dlg)
    {
        if (!await dlg.ShowAsync(this)) return;
        var set = await TryLoadLayout(dlg.LayoutPath, dlg.CopybookEncoding);
        if (set == null) return;
        await OpenDocument(dlg.DataPath, dlg.LayoutPath, set, dlg.Format, dlg.RecordLength, dlg.CopybookEncoding);
    }

    private async Task<LayoutSet?> TryLoadLayout(string path, SourceEncoding encoding)
    {
        try { return OpenDialog.LoadLayout(path, encoding); }
        catch (Exception ex) { await MessageDialog.Show(this, ex.Message, "コピー句を読めません"); }
        return null;
    }

    private async Task OpenDocument(string data, string layout, LayoutSet set, FileFormat format, int recordLength, SourceEncoding encoding)
    {
        CloseCompare(); // 比較中の A を閉じる前に、比較の画面を閉じる
        try { _s.Open(data, layout, set, format, recordLength, encoding); }
        catch (Exception ex)
        {
            await Msg($"データファイルを開けません。\n{ex.Message}");
            return;
        }
        var doc = _s.Doc!;
        doc.Edits.Changed += (_, _) => Dispatcher.UIThread.Post(OnEditsChanged);
        FillLayoutBox();
        RefreshColumns();
        _grid.RowCount = _s.ViewCount;
        _grid.ScrollToRow(0);
        _grid.SelectCell(0, 0);
        _grid.FocusGrid();
        Title = $"{AppTitle} – {Path.GetFileName(data)}";
        SyncFilterStatus();
        UpdateUi();
        _store.Save(_settings);
        if (_s.RuleWarning != null) await Msg(_s.RuleWarning);
        if (format == FileFormat.Fixed && doc.Source.TrailingBytes > 0)
            await Msg($"ファイルの大きさがレコード長 {recordLength} バイトで割り切れません。\n末尾の {doc.Source.TrailingBytes} バイトは端数として扱います（書き出し時もそのまま残します）。\nレコード長が違う場合は「コピー句・形式を指定し直す」で直してください。");
    }

    private void FillLayoutBox()
    {
        _suppressLayoutEvent = true;
        _layoutBox.ItemsSource = _s.LayoutChoices.ToList();
        _layoutBox.SelectedIndex = _s.Doc == null ? -1 : _s.LayoutChoice;
        _suppressLayoutEvent = false;
    }

    private void OnLayoutChosen()
    {
        if (_suppressLayoutEvent || _s.Doc == null || _layoutBox.SelectedIndex < 0) return;
        bool started = _s.ChooseLayout(_layoutBox.SelectedIndex);
        RefreshColumns();
        AfterViewChanged(scrollTop: started);
    }

    /// <summary>ViewerSession の列を表に反映する（項目一覧・絞り込みの項目も）。</summary>
    private void RefreshColumns()
    {
        var layout = _s.CurrentLayout;
        _miShowFiller.IsChecked = _s.Pair.ShowFiller;
        var hidden = new HashSet<string>(_s.Pair.HiddenColumns, StringComparer.OrdinalIgnoreCase);
        _tree.SetLayout(layout, hidden, _s.Redefines);
        _grid.TwoLine = _s.Mode == DisplayMode.Both;
        var cols = new List<GridColumn>();
        foreach (var c in _s.Columns)
        {
            double width = c.SavedWidth ?? DefaultWidth(c);
            cols.Add(new GridColumn { Header = c.Header, Tooltip = c.Tooltip, Width = width, RightAlign = c.RightAlign, Column = c.Column });
        }
        _grid.SetColumns(cols);
        UpdateSortMarks();
        _filter.SetColumns(layout?.Columns(_s.Redefines).ToList() ?? new List<ColumnDef>());
        ShowHex();
    }

    private double DefaultWidth(ColumnView c)
    {
        double byChars = _grid.MeasureText(new string('0', c.WidthChars)) + 12;
        double byHeader = _grid.MeasureText(c.Header) + 16;
        return Math.Ceiling(Math.Min(420, Math.Max(byChars, byHeader)));
    }

    // ================= 表示 =================

    private ColumnDef? FocusedColumn() => _s.ColumnAt(_grid.FocusCol);

    private void ShowHex()
    {
        if (_s.Doc == null || _s.ViewCount == 0) { _hex.Clear(_s.Doc == null ? "" : "（レコードがありません）"); return; }
        var h = _s.HexFor(_grid.FocusRow, _grid.FocusCol);
        if (h is { } v) _hex.Show(v.Rec, v.HlOffset, v.HlLength, v.Caption);
    }

    private async Task ShowRecordHexDialog()
    {
        if (_s.Doc == null || _s.ViewCount == 0) return;
        long docRow = _s.MapRow(_grid.FocusRow);
        var rec = _s.Doc.GetRecordBytes(docRow);
        var col = FocusedColumn();
        await new RecordHexWindow(docRow, rec, col?.Field.Offset ?? 0, col?.Field.Length ?? 0, _monoFamily, _fontPx).ShowDialog(this);
    }

    private void SetMode(DisplayMode mode)
    {
        if (_modeBox.SelectedIndex != (int)mode) _modeBox.SelectedIndex = (int)mode; // SelectionChanged から戻ってくる
        if (_s.Mode == mode && _grid.TwoLine == (mode == DisplayMode.Both) && _s.Columns.Count == _grid.Columns.Count) return;
        _s.SetMode(mode);
        RefreshColumns();
    }

    private void GoToRow(long docRow)
    {
        if (_s.Doc == null || _s.ViewCount == 0) return;
        long target = _s.GoToTarget(docRow);
        if (target < 0) { _filter.SetStatus("並べ替えた表示の中にその行はありません", true); return; }
        _grid.SelectCell(target, _grid.FocusCol);
        _grid.ScrollToRow(Math.Max(0, target - 3));
        _grid.FocusGrid();
    }

    // ================= 絞り込み =================

    private void RunFilter()
    {
        if (_s.Doc == null || !_grid.CommitPendingEdit()) return;
        _s.RunFilter(_filter.GetConditions(), _filter.TrimTrailingSpaces);
        AfterViewChanged(scrollTop: true);
    }

    private void FilterByFocusedValue()
    {
        if (_s.Doc == null || _s.ViewCount == 0 || !_grid.CommitPendingEdit()) return;
        _s.FilterByValue(_grid.FocusRow, _grid.FocusCol);
        AfterViewChanged(scrollTop: true);
    }

    private void ClearView()
    {
        if (!_grid.CommitPendingEdit()) return;
        bool hadTypeView = _s.LayoutChoice != 0;
        _s.ClearView();
        if (hadTypeView) { FillLayoutBox(); RefreshColumns(); }
        AfterViewChanged(scrollTop: false);
    }

    private void ToggleEditedOnly()
    {
        if (!_grid.CommitPendingEdit()) return;
        _s.ToggleEditedOnly();
        AfterViewChanged(scrollTop: true);
    }

    /// <summary>絞り込みの開始・解除のあとに、表の行数・状態表示を合わせる。</summary>
    private void AfterViewChanged(bool scrollTop)
    {
        _grid.RowCount = _s.ViewCount;
        _grid.InvalidateData();
        if (scrollTop) _grid.ScrollToRow(0);
        SyncFilterStatus();
        ShowHex();
        UpdateUi();
    }

    private void SyncFilterStatus()
    {
        var (text, isError) = _s.FilterStatus;
        _filter.SetStatus(text, isError);
        _filter.SetRunning(_s.FilterRunning || _s.Sorting);
    }

    // ================= 比較 =================

    private CompareWindow? _compare;

    private async Task ChooseCompare()
    {
        if (_s.Doc == null || !_grid.CommitPendingEdit()) return;
        var doc = _s.Doc;
        var dlg = new CompareDialog(_s.DataPath, doc.Source.Format, doc.Source.RecordLength, _s.VisibleColumns,
            doc.Layouts.Layouts.Any(l => l.HasBinaryFields));
        if (!await dlg.ShowAsync(this)) return;
        var err = StartCompare(dlg.OtherPath, dlg.Format, dlg.RecordLength, dlg.Keys);
        if (err != null) await Msg(err);
    }

    /// <summary>比較を始めて結果の画面を出す。開けなければ理由を返す。</summary>
    private string? StartCompare(string path, FileFormat format, int recordLength, IReadOnlyList<CoboLoupe.Core.Sorting.SortKey> keys)
    {
        if (_s.Doc == null) return null;
        if (RecordWriter.IsSameFile(path, _s.DataPath) && !_s.HasUnsavedEdits) return "同じファイルどうしです。別のファイルを選んでください。";
        IRecordSource b;
        try { b = RecordSourceFactory.Open(path, format, recordLength); }
        catch (Exception ex) { return $"相手のファイルを開けません。\n{ex.Message}"; }
        CloseCompare();
        var cts = new CancellationTokenSource();
        var result = CoboLoupe.Core.Compare.DataComparer.Start(_s.Doc, b, keys, cts.Token);
        _compare = new CompareWindow(Path.GetFileName(_s.DataPath), path, _s.Doc, b, result, cts, _s.Columns, _s.Mode,
            _grid.GridFontFamily, _grid.GridFontSize, GoToFromCompare);
        _compare.Closed += (w, _) => { if (ReferenceEquals(_compare, w)) _compare = null; };
        _compare.Show(this);
        return null;
    }

    /// <summary>比較の画面から A の行へ。今の表示（絞り込み・並べ替え）に無い行なら、表示を解除してから移動する。</summary>
    private void GoToFromCompare(long docRow)
    {
        Activate();
        if (_s.Doc == null) return;
        if (_s.FindInView(docRow) < 0) { ClearView(); _filter.SetStatus("比較の画面から移動するため、絞り込み・並べ替えを解除しました"); }
        GoToRow(docRow);
    }

    private void CloseCompare()
    {
        _compare?.Close();
        _compare = null;
    }

    // ================= 並べ替え =================

    private void ToggleSort(int col)
    {
        if (_s.Doc == null || !_grid.CommitPendingEdit()) return;
        AfterSortRequested(_s.ToggleSort(col));
    }

    private async Task ChooseSort()
    {
        if (_s.Doc == null || !_grid.CommitPendingEdit()) return;
        var dlg = new SortDialog(_s.VisibleColumns, _s.SortKeys);
        if (!await dlg.ShowAsync(this)) return;
        AfterSortRequested(_s.Sort(dlg.Keys));
    }

    private void ClearSort()
    {
        if (_s.Doc == null || !_grid.CommitPendingEdit()) return;
        _s.ClearSort();
        AfterSortRequested(null);
    }

    private void AfterSortRequested(string? error)
    {
        _grid.RowCount = _s.ViewCount;
        _grid.InvalidateData();
        UpdateSortMarks();
        SyncFilterStatus();
        if (error != null) _filter.SetStatus(error, true);
        ShowHex();
        UpdateUi();
    }

    /// <summary>列見出しの ▲▼ を今の並べ替えに合わせる。</summary>
    private void UpdateSortMarks()
    {
        var keys = _s.SortKeys;
        for (int i = 0; i < _grid.Columns.Count; i++)
        {
            var c = _grid.Columns[i].Column;
            var k = c == null ? null : keys.FirstOrDefault(x => x.Column.DisplayName == c.DisplayName && x.Column.Field == c.Field);
            _grid.Columns[i].SortMark = k == null ? "" : k.Descending ? "▼" : "▲";
        }
        _grid.InvalidateData();
    }

    // ================= 定期更新 =================

    private void OnTick()
    {
        var keysBefore = _s.SortKeys;
        var ch = _s.Tick();
        if (ch == SessionChange.None) return;
        if ((ch & SessionChange.Data) != 0)
        {
            _grid.InvalidateData();
            if (!ReferenceEquals(keysBefore, _s.SortKeys)) { UpdateSortMarks(); _grid.ScrollToRow(0); ShowHex(); }
        }
        if ((ch & SessionChange.RowCount) != 0)
        {
            bool wasEmpty = _grid.RowCount == 0;
            _grid.RowCount = _s.ViewCount;
            if (wasEmpty) ShowHex();
        }
        SyncFilterStatus();
        UpdateUi();
    }

    // ================= 編集 =================

    private void OnEditsChanged()
    {
        var ch = _s.OnEditsChanged();
        if ((ch & SessionChange.Columns) != 0) { FillLayoutBox(); RefreshColumns(); }
        UpdateSortMarks();
        _compare?.OnAChanged();
        _grid.RowCount = _s.ViewCount;
        _grid.InvalidateData();
        SyncFilterStatus();
        ShowHex();
        UpdateUi();
    }

    private void UndoRedo(bool undo)
    {
        if (_s.Doc == null || _grid.IsEditing) return;
        if (undo) _s.Doc.Edits.Undo(); else _s.Doc.Edits.Redo();
    }

    private async Task DeleteRows()
    {
        if (_s.Doc == null || _s.ViewCount == 0) return;
        var (r0, r1) = _grid.SelectedRowRange();
        long n = r1 - r0 + 1;
        if (n > 1_000_000) { await Msg("一度に削除できるのは 100 万行までです。"); return; }
        if (!await MessageDialog.Show(this, $"{n:N0} 行を削除しますか？（元に戻すで取り消せます。元のファイルは変わりません）", AppTitle, MessageButtons.OkCancel)) return;
        _s.Doc.DeleteRows(_s.DocRows(r0, r1));
    }

    private void DuplicateRow()
    {
        if (_s.Doc == null || _s.ViewCount == 0 || !_grid.CommitPendingEdit()) return;
        long docRow = _s.MapRow(_grid.FocusRow);
        bool filtered = _s.View != null;
        _s.Doc.DuplicateRow(docRow);
        if (!filtered) Dispatcher.UIThread.Post(() => _grid.SelectCell(docRow + 1, _grid.FocusCol), DispatcherPriority.Background);
    }

    // ================= キー操作 =================

    private bool IsCmd(KeyEventArgs e, Key key, bool shift = false) =>
        e.Key == key && (e.KeyModifiers & ~KeyModifiers.Shift) == _cmd && e.KeyModifiers.HasFlag(KeyModifiers.Shift) == shift;

    /// <summary>
    /// メニューのショートカット。テキスト入力（セル編集・絞り込みの値など）が処理したキーはここへ来ない
    /// （⌘C・⌘Z などはテキストのコピー・元に戻すになる）。
    /// </summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        bool inText = FocusManager?.GetFocusedElement() is TextBox;
        bool deleteKey = e.Key == Key.Delete || (OperatingSystem.IsMacOS() && e.Key == Key.Back); // Mac の Delete キーは Back で届く
        if (deleteKey && e.KeyModifiers == KeyModifiers.None && !inText && _grid.HasKeyboardFocus && _grid.SelectionMode == GridSelectionMode.Rows)
        { e.Handled = true; _ = DeleteRows(); return; }
        Action? a = null;
        if (IsCmd(e, Key.O)) a = () => _ = OpenWithDialog();
        else if (IsCmd(e, Key.S)) a = () => _ = SaveAs();
        else if (IsCmd(e, Key.E, shift: true)) a = () => _ = ExportXlsx();
        else if (OperatingSystem.IsMacOS() && IsCmd(e, Key.Q)) a = Close;
        else if (!inText && IsCmd(e, Key.Z)) a = () => UndoRedo(true);
        else if (!inText && (IsCmd(e, Key.Y) || IsCmd(e, Key.Z, shift: true))) a = () => UndoRedo(false);
        else if (!inText && IsCmd(e, Key.C)) a = () => _ = CopySelection(_settings.CopyWithHeader);
        else if (!inText && IsCmd(e, Key.C, shift: true)) a = () => _ = CopySelection(false);
        else if (!inText && IsCmd(e, Key.A)) a = () => _grid.SelectAll();
        else if (IsCmd(e, Key.D)) a = DuplicateRow;
        else if (IsCmd(e, Key.G)) a = () => { _gotoBox.Focus(); _gotoBox.SelectAll(); };
        else if (IsCmd(e, Key.F)) a = () => _filter.FocusValue(FocusedColumn());
        else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None) a = RunFilter;
        else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.Shift) a = ClearView;
        if (a == null) return;
        e.Handled = true;
        a();
    }

    // ================= コピー =================

    private IClipboard? Clipboard_ => TopLevel.GetTopLevel(this)?.Clipboard;

    private async Task CopySelection(bool withHeader)
    {
        if (FocusManager?.GetFocusedElement() is TextBox tb && !_grid.EditorHasFocus) { tb.Copy(); return; }
        if (_s.Doc == null || _s.ViewCount == 0 || _grid.IsEditing) return;
        var (r0, r1) = _grid.SelectedRowRange();
        var (c0, c1) = _grid.SelectedColumnRange();
        long rows = r1 - r0 + 1;
        if (rows <= 0 || c1 < c0) return;
        if (rows > ClipboardFormatter.MaxRows)
        {
            await Msg($"{rows:N0} 行は多すぎてコピーできません。「CSV / TSV に書き出す」を使ってください。");
            return;
        }
        if (rows > ClipboardFormatter.ConfirmThresholdRows &&
            !await MessageDialog.Show(this, $"{rows:N0} 行をコピーします。時間とメモリがかかります。続けますか？", AppTitle, MessageButtons.OkCancel))
            return;
        Cursor = new Cursor(StandardCursorType.Wait);
        try
        {
            var built = _s.BuildCopy(r0, r1, c0, c1, withHeader);
            if (built is not { } b) return;
            await SetClipboard(b.Tsv, b.Html);
            _stView.Text = $"{b.Rows:N0} 行 × {b.Cols} 列をコピーしました";
        }
        finally { Cursor = null; }
    }

    /// <summary>文字列（タブ区切り）と HTML を同時にクリップボードへ。Excel はどちらでも貼れる。</summary>
    private async Task SetClipboard(string tsv, string cfHtml)
    {
        var clip = Clipboard_;
        if (clip == null) return;
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, tsv);
        try
        {
            if (OperatingSystem.IsWindows()) item.Set(DataFormat.CreateBytesPlatformFormat("HTML Format"), ClipboardFormatter.ToCfHtmlBytes(cfHtml));
            else
            {
                int i = cfHtml.IndexOf("<html", StringComparison.Ordinal);
                var html = i >= 0 ? cfHtml.Substring(i) : cfHtml;
                item.Set(DataFormat.CreateStringPlatformFormat(OperatingSystem.IsMacOS() ? "public.html" : "text/html"), html);
            }
        }
        catch { /* HTML が使えない環境では文字列だけ */ }
        var dt = new DataTransfer();
        dt.Add(item);
        await clip.SetDataAsync(dt);
        try { await clip.FlushAsync(); } catch { /* 終了後も残すため。失敗しても貼り付けはできる */ }
    }

    // ================= 書き出し =================

    private async Task<string?> AskSavePath(string title, string suggested, IReadOnlyList<FilePickerFileType>? types = null, string? defaultExt = null)
    {
        while (true)
        {
            var opts = new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = Path.GetFileName(suggested),
                ShowOverwritePrompt = true,
                FileTypeChoices = types,
                DefaultExtension = defaultExt,
            };
            try
            {
                var dir = Path.GetDirectoryName(suggested);
                if (!string.IsNullOrEmpty(dir)) opts.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(dir);
            }
            catch { /* 既定の場所から */ }
            var res = await StorageProvider.SaveFilePickerWithResultAsync(opts);
            var path = res.File?.TryGetLocalPath();
            _lastSaveType = res.SelectedFileType;
            if (path == null) return null;
            if (RecordWriter.IsSameFile(path, _s.DataPath))
            {
                await Msg("元のファイルには上書きできません。別の名前を指定してください。");
                continue;
            }
            return path;
        }
    }

    private FilePickerFileType? _lastSaveType;

    private async Task SaveAs()
    {
        var doc = _s.Doc;
        if (doc == null || !_grid.CommitPendingEdit()) return;
        var path = await AskSavePath("名前を付けて書き出す（元と同じ形式）", _s.SuggestName("_edited"));
        if (path == null) return;
        try
        {
            var s = await ProgressDialog.Run(this, "書き出し中", doc.RowCount, (p, ct) => RecordWriter.WriteAsync(doc, path, null, doc.RowCount, p, ct));
            await Msg($"書き出しました。\n{path}\n\n{s.Written:N0} 件（変更 {s.Changed:N0} 件・削除 {s.Deleted:N0} 件・追加 {s.Inserted:N0} 件）");
        }
        catch (OperationCanceledException) { await Msg("書き出しを中止しました。ファイルは作られていません。"); }
        catch (Exception ex) { await Msg("書き出しに失敗しました。\n" + ex.Message); }
    }

    private async Task SaveExtract()
    {
        if (!_grid.CommitPendingEdit()) return;
        var doc = _s.Doc; var view = _s.View;
        if (doc == null || view == null || _s.EditedOnly) return;
        if (!view.IsComplete) { await Msg("絞り込みが終わってから書き出してください。"); return; }
        var path = await AskSavePath("絞り込み結果を書き出す（元と同じ形式）", _s.SuggestName("_extract"));
        if (path == null) return;
        try
        {
            var s = await ProgressDialog.Run(this, "書き出し中", view.Count, (p, ct) => RecordWriter.WriteAsync(doc, path, i => view.GetRow(i), view.Count, p, ct));
            await Msg($"書き出しました。\n{path}\n\n{s.Written:N0} 件（うち変更 {s.Changed:N0} 件・追加 {s.Inserted:N0} 件）");
        }
        catch (OperationCanceledException) { await Msg("書き出しを中止しました。ファイルは作られていません。"); }
        catch (Exception ex) { await Msg("書き出しに失敗しました。\n" + ex.Message); }
    }

    private static readonly FilePickerFileType[] CsvTypes =
    {
        new("CSV（UTF-8, BOM 付き）") { Patterns = new[] { "*.csv" } },
        new("CSV（Shift-JIS）") { Patterns = new[] { "*.csv" } },
        new("TSV（UTF-8, BOM 付き）") { Patterns = new[] { "*.tsv" } },
        new("TSV（Shift-JIS）") { Patterns = new[] { "*.tsv" } },
    };

    private async Task ExportCsv()
    {
        if (!_grid.CommitPendingEdit()) return;
        var doc = _s.Doc; var view = _s.View;
        if (doc == null) return;
        if (view != null && !view.IsComplete) { await Msg("絞り込みが終わってから書き出してください。"); return; }
        var path = await AskSavePath("CSV / TSV に書き出す（表示中の列と行）", _s.SuggestName("", ".csv"), CsvTypes, "csv");
        if (path == null) return;
        int idx = _lastSaveType == null ? -1 : Array.FindIndex(CsvTypes, t => t.Name == _lastSaveType.Name);
        if (idx < 0) idx = Path.GetExtension(path).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? 2 : 0; // 選んだ種類が分からなければ拡張子で
        char delim = idx <= 1 ? ',' : '\t';
        var enc = idx % 2 == 0 ? CsvEncoding.Utf8Bom : CsvEncoding.ShiftJis;
        long count = view?.Count ?? doc.RowCount;
        var cols = _s.VisibleColumns.ToList();
        try
        {
            await ProgressDialog.Run(this, "書き出し中", count, async (p, ct) =>
            {
                await CsvExporter.WriteAsync(doc, cols, view == null ? null : i => view.GetRow(i), count, path, delim, enc, p, ct);
                return true;
            });
            await Msg($"{view?.Count ?? doc.RowCount:N0} 行を書き出しました。\n{path}");
        }
        catch (OperationCanceledException) { await Msg("書き出しを中止しました。"); }
        catch (Exception ex) { await Msg("書き出しに失敗しました。\n" + ex.Message); }
    }

    private async Task ExportXlsx()
    {
        if (!_grid.CommitPendingEdit()) return;
        var doc = _s.Doc; var view = _s.View;
        if (doc == null) return;
        if (view != null && !view.IsComplete) { await Msg("絞り込みが終わってから書き出してください。"); return; }
        long count = view?.Count ?? doc.RowCount;
        if (count > XlsxExporter.ExcelMaxDataRows)
        {
            long sheets = (count + XlsxExporter.ExcelMaxDataRows - 1) / XlsxExporter.ExcelMaxDataRows;
            if (!await MessageDialog.Show(this,
                    $"{count:N0} 行あり、Excel の 1 シートの上限（{XlsxExporter.ExcelMaxDataRows:N0} 行）を超えます。\n{sheets} シートに分けて書き出します。よろしいですか？\n\n（絞り込んでから書き出すと 1 シートに収まります）",
                    AppTitle, MessageButtons.OkCancel)) return;
        }
        var path = await AskSavePath("Excel に書き出す（表示中の列と行）", _s.SuggestName("", ".xlsx"),
            new[] { new FilePickerFileType("Excel ブック") { Patterns = new[] { "*.xlsx" }, AppleUniformTypeIdentifiers = new[] { "org.openxmlformats.spreadsheetml.sheet" } } }, "xlsx");
        if (path == null) return;
        var cols = _s.VisibleColumns.ToList();
        try
        {
            await ProgressDialog.Run(this, "Excel に書き出し中", count, async (p, ct) =>
            {
                await XlsxExporter.WriteAsync(doc, cols, view == null ? null : i => view.GetRow(i), count, path, p, ct);
                return true;
            });
        }
        catch (OperationCanceledException) { await Msg("書き出しを中止しました。ファイルは作られていません。"); return; }
        catch (IOException ex) { await Msg("書き出しに失敗しました。Excel で開いたままなら閉じてから、もう一度お試しください。\n" + ex.Message); return; }
        catch (Exception ex) { await Msg("書き出しに失敗しました。\n" + ex.Message); return; }
        if (view == null) count = doc.RowCount; // 行順ファイルは数え上げ完了後の件数
        if (await MessageDialog.Show(this, $"{count:N0} 行を書き出しました。\n{path}\n\nいま開きますか？", AppTitle, MessageButtons.YesNo))
        {
            try { OpenWithShell(path); }
            catch (Exception ex) { await Msg("開けませんでした。\n" + ex.Message); }
        }
    }

    /// <summary>OS の既定のアプリで開く。</summary>
    private static void OpenWithShell(string path)
    {
        if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { path });
        else Process.Start("xdg-open", new[] { path });
    }

    // ================= その他 =================

    private async Task EditRules()
    {
        if (_s.Doc == null) return;
        var dlg = new LayoutRulesDialog(_s.Doc.Layouts, _s.Pair.Rules);
        if (!await dlg.ShowAsync(this)) return;
        var err = _s.ApplyRules(dlg.Rules);
        FillLayoutBox();
        RefreshColumns();
        AfterViewChanged(scrollTop: false);
        _store.Save(_settings);
        if (err != null) await Msg(err);
    }

    private async Task ChooseFont()
    {
        var dlg = new FontDialog(_settings.FontName, _settings.FontSize);
        if (!await dlg.ShowAsync(this)) return;
        _settings.FontName = dlg.FontName;
        _settings.FontSize = dlg.FontSizePt;
        ApplyFonts(dlg.FontName, dlg.FontSizePt);
        RefreshColumns();
    }

    private void RebuildRecentMenu()
    {
        _recentMenu.Items.Clear();
        foreach (var r in _settings.Recent)
        {
            var entry = r;
            var item = new MenuItem { Header = $"{Path.GetFileName(r.DataPath)}  ＋  {Path.GetFileName(r.LayoutPath)}" };
            ToolTip.SetTip(item, $"{r.DataPath}\n{r.LayoutPath}");
            item.Click += async (_, _) =>
            {
                if (!await ConfirmDiscard()) return;
                if (!File.Exists(entry.DataPath) || !File.Exists(entry.LayoutPath)) { await Msg("ファイルが見つかりません。"); return; }
                await OpenFromCommandLine(entry.DataPath, entry.LayoutPath);
            };
            _recentMenu.Items.Add(item);
        }
        _recentMenu.IsEnabled = _recentMenu.Items.Count > 0;
    }

    private void OpenSettingsFolder()
    {
        _store.Save(_settings);
        var path = _store.ActivePath;
        var dir = Path.GetDirectoryName(path);
        if (dir == null || !Directory.Exists(dir)) return;
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (OperatingSystem.IsMacOS()) Process.Start("open", File.Exists(path) ? new[] { "-R", path } : new[] { dir });
            else Process.Start("xdg-open", new[] { dir });
        }
        catch (Exception ex) { _ = Msg("フォルダを開けませんでした。\n" + dir + "\n" + ex.Message); }
    }

    private async Task ShowAbout()
    {
        var v = typeof(MainWindow).Assembly.GetName().Version;
        await MessageDialog.Show(this,
            $"コボルーペ（CoboLoupe） 版 {v?.ToString(3)}\n\n日立 COBOL のコピー句でデータファイルを展開して、見る・絞り込む・直す・書き出すための道具です。\n\n・元のファイルは書き換えません（編集は別ファイルに書き出します）\n・ネットワークには接続しません\n\n設定ファイル: {_store.ActivePath}",
            "バージョン情報");
    }

    private Task Msg(string text) => MessageDialog.Show(this, text, AppTitle);

    private async Task<bool> ConfirmDiscard()
    {
        if (!_grid.CommitPendingEdit()) return false; // 入力中の値も「未書き出し」として確認に含める
        if (!_s.HasUnsavedEdits) return true;
        return await MessageDialog.Show(this, "書き出していない編集があります。破棄して続けますか？", AppTitle, MessageButtons.OkCancel);
    }

    private void UpdateUi()
    {
        bool has = _s.Doc != null;
        _miSave.IsEnabled = _miCsv.IsEnabled = _miXlsx.IsEnabled = _miRules.IsEnabled = _miReopen.IsEnabled = has;
        _miExtract.IsEnabled = has && _s.View != null && !_s.EditedOnly;
        _miCompare.IsEnabled = has;
        _miUndo.IsEnabled = has && _s.Doc!.Edits.CanUndo;
        _miRedo.IsEnabled = has && _s.Doc!.Edits.CanRedo;
        _miEditedOnly.IsChecked = _s.EditedOnly;
        _stFile.Text = _s.StatusFile;
        _stCount.Text = _s.StatusCount;
        _stEdits.Text = _s.StatusEdits;
        _stEdits.Foreground = _s.HasUnsavedEdits ? Brushes.DarkOrange : Brushes.Black;
        _stView.Text = _s.StatusView;
    }

    // ================= ドラッグ＆ドロップ =================

    private static bool IsLayoutFile(string p)
    {
        var ext = Path.GetExtension(p).ToLowerInvariant();
        return ext is ".cpy" or ".cbl" or ".cob" or ".xlsx" or ".copy";
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).Select(p => p!).ToList();
        if (files == null || files.Count == 0) return;
        var layout = files.FirstOrDefault(IsLayoutFile);
        var data = files.FirstOrDefault(f => !IsLayoutFile(f));
        if (!await ConfirmDiscard()) return;
        if (data != null && layout != null) { await OpenFromCommandLine(data, layout); return; }
        if (layout != null && _s.DataPath != "") { await OpenFromCommandLine(_s.DataPath, layout); return; }
        if (data != null)
        {
            var last = _settings.Recent.FirstOrDefault(r => string.Equals(r.DataPath, data, StringComparison.OrdinalIgnoreCase))?.LayoutPath
                       ?? (_s.LayoutPath != "" ? _s.LayoutPath : null);
            await OpenFromDialog(new OpenDialog(data, last ?? "", null, null, last != null ? _settings.GetPair(data, last).CopybookEncoding : SourceEncoding.Auto));
        }
        else if (layout != null) await OpenFromDialog(new OpenDialog("", layout, null, null));
    }

    // ================= ウィンドウの位置・終了 =================

    private void RestoreBounds()
    {
        if (_settings.WindowBounds is not { Length: 4 } wb || wb[2] <= 200 || wb[3] <= 200) return;
        Opened += (_, _) =>
        {
            var rect = new PixelRect(wb[0], wb[1], wb[2], wb[3]);
            if (Screens.All.Any(s => s.WorkingArea.Intersects(rect)))
            {
                Position = new PixelPoint(wb[0], wb[1]);
                double scale = RenderScaling <= 0 ? 1 : RenderScaling;
                Width = wb[2] / scale;
                Height = wb[3] / scale;
            }
        };
    }

    /// <summary>確認なしで閉じる（開発用スクリーンショット）。</summary>
    public void ForceClose() { _forceClose = true; Close(); }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_forceClose && (!_grid.CommitPendingEdit() || _s.HasUnsavedEdits))
        {
            e.Cancel = true;
            if (await ConfirmDiscard()) { _forceClose = true; Close(); }
            return;
        }
        _timer.Stop();
        if (WindowState == WindowState.Normal)
        {
            double scale = RenderScaling <= 0 ? 1 : RenderScaling;
            _settings.WindowBounds = new[] { Position.X, Position.Y, (int)(Width * scale), (int)(Height * scale) };
        }
        _store.Save(_settings);
        _s.Close();
    }

    // ---- 開発用の自動操作（Startup の --filter / --edit 等から呼ぶ） ----
    internal void DevSetMode(DisplayMode m) => SetMode(m);
    internal void DevGoto(long row1) => GoToRow(row1 - 1);
    internal void DevScroll(long top) => _grid.ScrollToRow(top);
    internal long DevRowCount => _s.ViewCount;
    /// <summary>表と 16 進欄のフォントで、同じ桁数の文字列の幅がそろうかを測る（開発用）。</summary>
    internal IEnumerable<string> DevFontCheck()
    {
        foreach (var (what, family) in new[] { ("grid", _grid.GridFontFamily), ("hex", _monoFamily) })
        {
            double W(string t) => MonoFont.Measure(family, t, 100);
            yield return $"font {what}: iiiiiiiiii={W("iiiiiiiiii"):F1} WWWWWWWWWW={W("WWWWWWWWWW"):F1} 1111111111={W("1111111111"):F1} 半角カナ10={W("ｱｲｳｴｵｶｷｸｹｺ"):F1} 全角5={W("山田太郎様"):F1}";
        }
    }

    internal string DevStatus => $"{_stFile.Text} | {_stCount.Text} | {_stEdits.Text} | {_stView.Text}";
    internal string? DevFilter(string column, FilterOp op, string value)
    {
        if (!_filter.SetCondition(column, op, value)) return $"項目 {column} がありません";
        RunFilter();
        _s.View?.Wait(TimeSpan.FromMinutes(5));
        OnTick();
        return null;
    }
    internal string? DevFilterOr(string column, FilterOp op, string value)
    {
        if (!_filter.AddCondition(column, op, value, FilterConnector.Or)) return $"項目 {column} がありません";
        RunFilter();
        _s.View?.Wait(TimeSpan.FromMinutes(5));
        OnTick();
        return null;
    }
    internal string? DevCompare(string path, IReadOnlyList<string> keyNames)
    {
        if (_s.Doc == null) return "データが開いていません";
        var keys = new List<CoboLoupe.Core.Sorting.SortKey>();
        foreach (var n in keyNames)
        {
            var c = _s.VisibleColumns.FirstOrDefault(x => x.DisplayName == n);
            if (c == null) return $"項目 {n} がありません";
            keys.Add(new CoboLoupe.Core.Sorting.SortKey(c));
        }
        var err = StartCompare(path, _s.Doc.Source.Format, _s.Doc.Source.RecordLength, keys);
        if (err != null) return err;
        _compare!.Result.Wait(TimeSpan.FromMinutes(5));
        return null;
    }
    internal Window? DevCompareWindow => _compare;
    internal CompareDialog? DevCompareDialog(string path, IReadOnlyList<string> keys)
    {
        if (_s.Doc == null) return null;
        var dlg = new CompareDialog(_s.DataPath, _s.Doc.Source.Format, _s.Doc.Source.RecordLength, _s.VisibleColumns, _s.Doc.Layouts.Layouts.Any(l => l.HasBinaryFields));
        dlg.Preset(path, keys);
        _ = dlg.ShowAsync(this);
        return dlg;
    }
    internal string? DevSort(IReadOnlyList<(string Column, bool Desc)> keys)
    {
        var list = new List<CoboLoupe.Core.Sorting.SortKey>();
        foreach (var (name, desc) in keys)
        {
            var c = _s.VisibleColumns.FirstOrDefault(x => x.DisplayName == name);
            if (c == null) return $"項目 {name} がありません";
            list.Add(new CoboLoupe.Core.Sorting.SortKey(c, desc));
        }
        var err = _s.Sort(list);
        AfterSortRequested(err);
        if (err != null) return err;
        while (_s.Sorting) { Thread.Sleep(10); OnTick(); }
        return null;
    }
    internal string? DevEdit(long viewRow, string column, string text)
    {
        int c = _s.VisibleColumns.ToList().FindIndex(x => x.DisplayName == column);
        if (c < 0) return $"項目 {column} がありません";
        var err = _s.CommitEdit(viewRow, c, text);
        OnEditsChanged();
        return err;
    }
    internal void DevRule(string field, string value, string layoutName)
    {
        // "01名:定義名" で REDEFINES の定義も指定できる
        var parts = layoutName.Split(':', 2);
        var rules = _s.Pair.Rules.ToList();
        rules.Add(new LayoutRule(field, value, parts[0], parts.Length > 1 ? parts[1] : null));
        var err = _s.ApplyRules(rules);
        if (err != null) throw new InvalidOperationException(err);
        FillLayoutBox();
        RefreshColumns();
        AfterViewChanged(scrollTop: false);
    }
    internal void DevLayout(int comboIndex)
    {
        _layoutBox.SelectedIndex = comboIndex;
        _s.View?.Wait(TimeSpan.FromMinutes(5));
        OnTick();
    }
    internal void DevRedefines(int groupId, int alternative)
    {
        _s.ChooseRedefines(groupId, alternative);
        RefreshColumns();
    }
    internal async Task<string> DevCopyAll(bool header)
    {
        _grid.SelectAll();
        await CopySelection(header);
        var clip = Clipboard_;
        if (clip == null) return "";
        var formats = await clip.GetDataFormatsAsync();
        Console.Error.WriteLine("clipboard formats: " + string.Join(", ", formats.Select(f => f.Identifier)));
        return await clip.TryGetTextAsync() ?? "";
    }
    internal void DevXlsx(string path)
    {
        var view = _s.View;
        view?.Wait(TimeSpan.FromMinutes(5));
        XlsxExporter.WriteAsync(_s.Doc!, _s.VisibleColumns.ToList(), view == null ? null : i => view.GetRow(i), view?.Count ?? _s.Doc!.RowCount, path, null, CancellationToken.None).GetAwaiter().GetResult();
    }
    internal WriteSummary DevSave(string path) =>
        RecordWriter.WriteAsync(_s.Doc!, path, null, _s.Doc!.RowCount, null, CancellationToken.None).GetAwaiter().GetResult();
}
