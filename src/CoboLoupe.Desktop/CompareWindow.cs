using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CoboLoupe.Core.Compare;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;
using CoboLoupe.Desktop.Controls;
using CoboLoupe.Desktop.Dialogs;

namespace CoboLoupe.Desktop;

/// <summary>比較の結果（違いのある行だけ）を表で見せる。閉じると比較を止めて相手のファイルを閉じる。</summary>
public sealed class CompareWindow : Window
{
    private readonly CompareResult _result;
    private readonly CompareView _view;
    private readonly DataDocument _a;
    private readonly IRecordSource _b;
    private readonly IReadOnlyList<ColumnDef> _cols;
    private readonly DisplayMode _mode;
    private readonly CancellationTokenSource _cts;
    private readonly VirtualGrid _grid = new() { IsReadOnly = true };
    private readonly TextBlock _summary = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _stop = new() { Content = "中止" };
    private readonly Button _csv = new() { Content = Look.IconText(Look.IconSave, "違いを CSV に書き出す…") };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly CancellationTokenSource _exportCts = new();
    private Task? _export;

    public CompareResult Result => _result;

    public CompareWindow(string aName, string bPath, DataDocument a, IRecordSource b, CompareResult result, CancellationTokenSource cts,
        IReadOnlyList<ColumnView> columns, DisplayMode mode, FontFamily font, double fontPx, Action<long> goToA)
    {
        _a = a; _b = b; _result = result; _cts = cts; _mode = mode;
        _cols = columns.Select(c => c.Column).ToList();
        _view = new CompareView(result, a, b, _cols, mode);
        Title = $"比較：{aName}（A）と {Path.GetFileName(bPath)}（B）";
        Width = 1100; Height = 640;

        _grid.SetFont(font, fontPx);
        _grid.TwoLine = mode == DisplayMode.Both;
        _grid.SetColumns(columns.Select(c => new GridColumn
        {
            Header = c.Header, Tooltip = c.Tooltip, RightAlign = c.RightAlign, Column = c.Column,
            Width = Math.Ceiling(Math.Min(420, Math.Max(_grid.MeasureText(new string('0', c.WidthChars)) + 12, _grid.MeasureText(c.Header) + 16))),
        }).ToList());
        _grid.RowHeaderMinWidth = _grid.MeasureText("変更 A00,000,000 / B00,000,000") + 16;
        _grid.CellProvider = _view.GetCell;
        _grid.RowHeaderProvider = _view.RowHeader;
        _grid.CellTooltipProvider = _view.GetTooltip;
        _grid.RowActivated += (_, i) => { var r = _view.ARowOf(i); if (r != null) goToA(r.Value); };

        var legend = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        legend.Children.Add(Chip("違うセル（B の値。マウスを乗せると A と B）", Look.CellDiff));
        legend.Children.Add(Chip("追加（B だけにある行）", Look.CellAdded));
        legend.Children.Add(Chip("削除（A だけにある行）", Look.CellDeleted));
        legend.Children.Add(new TextBlock { Text = "行をダブルクリックすると A のその行へ移動", Foreground = Look.Sub, VerticalAlignment = VerticalAlignment.Center });

        var bar = new DockPanel { Margin = new Thickness(12, 10, 12, 8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        buttons.Children.Add(_stop); buttons.Children.Add(_csv);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        var info = new StackPanel();
        info.Children.Add(_summary); info.Children.Add(legend);
        bar.Children.Add(info);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        var card = Look.Card(_grid);
        card.Margin = new Thickness(8, 0, 8, 8);
        root.Children.Add(card);
        Background = Look.AppBack;
        Content = root;

        _stop.Click += (_, _) => _cts.Cancel();
        _csv.Click += async (_, _) => await ExportCsv();
        _timer.Tick += (_, _) => Refresh();
        Opened += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => Shutdown();
    }

    private static Control Chip(string text, IBrush color)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        sp.Children.Add(new Border { Width = 14, Height = 14, Background = color, CornerRadius = new CornerRadius(3), BorderBrush = Look.ControlLine, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private void Refresh()
    {
        if (_grid.RowCount != _view.RowCount) _grid.RowCount = _view.RowCount;
        _summary.Text = _view.Summary + (!_view.IsStale && _result.IsFinished && _view.RowCount == 0 && _result.IsComplete ? "　違いはありません" : "");
        _summary.Foreground = _view.IsStale || _result.Error != null || _result.StoppedAtLimit ? Look.Error : Look.Text;
        _stop.IsEnabled = !_result.IsFinished;
        _csv.IsEnabled = _view.RowCount > 0 && !_view.IsStale && _export == null;
        if (_result.IsFinished) { _timer.Stop(); _grid.InvalidateData(); }
    }

    /// <summary>A を編集したときに呼ぶ（行の追加・削除で結果が古くなったら、そう表示する）。</summary>
    public void OnAChanged()
    {
        Refresh();
        _grid.InvalidateData();
    }

    private async Task ExportCsv()
    {
        var opts = new FilePickerSaveOptions
        {
            Title = "違いを CSV に書き出す",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_a.Source.Path) + "_diff.csv",
            DefaultExtension = "csv",
            ShowOverwritePrompt = true,
        };
        try
        {
            var dir = Path.GetDirectoryName(_a.Source.Path);
            if (!string.IsNullOrEmpty(dir)) opts.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(dir);
        }
        catch { /* 既定の場所から */ }
        var file = await StorageProvider.SaveFilePickerAsync(opts);
        var path = file?.TryGetLocalPath();
        if (path == null) return;
        if (Core.Export.RecordWriter.IsSameFile(path, _a.Source.Path) || Core.Export.RecordWriter.IsSameFile(path, _b.Path))
        {
            await MessageDialog.Show(this, "比べているファイルには上書きできません。別の名前を指定してください。", Title!);
            return;
        }
        try
        {
            _csv.IsEnabled = false;
            // 書き出しは別スレッドで、表示用とは別の窓口から読む（表示のキャッシュと競合させない）。
            // 閉じるときは止めてから B を閉じる（Shutdown）
            var view = new CompareView(_result, _a, _b, _cols, DisplayMode.Text);
            var token = _exportCts.Token;
            _export = Task.Run(() =>
            {
                using var w = new StreamWriter(path, false, new UTF8Encoding(true)) { NewLine = "\r\n" };
                view.WriteCsv(w, token);
            });
            await _export;
            await MessageDialog.Show(this, $"{_view.RowCount:N0} 件の違いを書き出しました。\n{path}", Title!);
        }
        catch (OperationCanceledException) { /* 閉じた・A を閉じた */ }
        catch (ObjectDisposedException) { /* A を閉じた */ }
        catch (Exception ex) { if (IsVisible) await MessageDialog.Show(this, "書き出せませんでした。\n" + ex.Message, Title!); }
        finally { _export = null; if (IsVisible) Refresh(); }
    }

    private void Shutdown()
    {
        _timer.Stop();
        _cts.Cancel();
        _exportCts.Cancel();
        // 比較と書き出しが B を読み終わってから閉じる（画面は待たせない）
        var export = _export;
        var result = _result;
        var b = _b;
        Task.Run(() =>
        {
            result.Wait(Timeout.InfiniteTimeSpan);
            try { export?.Wait(); } catch { /* 止めた書き出しの例外は捨てる */ }
            b.Dispose();
        });
    }
}
