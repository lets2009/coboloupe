using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace CoboLoupe.Desktop.Dialogs;

/// <summary>時間のかかる処理の進み具合を出し、中止できるダイアログ。</summary>
public sealed class ProgressDialog : Window
{
    private readonly ProgressBar _bar = new() { Width = 420, Minimum = 0, Maximum = 1000 };
    private readonly TextBlock _label = new() { Width = 420 };
    private readonly Button _cancel = new() { Content = "中止", HorizontalAlignment = HorizontalAlignment.Right };
    private readonly CancellationTokenSource _cts = new();
    private bool _done;

    private ProgressDialog(string title)
    {
        Title = title;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var p = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        p.Children.Add(_label); p.Children.Add(_bar); p.Children.Add(_cancel);
        Content = p;
        _cancel.Click += (_, _) => RequestCancel();
        Closing += (_, e) =>
        {
            if (_done) return;
            e.Cancel = true; // 閉じるボタンは「中止」と同じ扱い。終わるまで待つ
            RequestCancel();
        };
    }

    private void RequestCancel()
    {
        _cancel.IsEnabled = false;
        _label.Text = "中止しています…";
        _cts.Cancel();
    }

    /// <summary>work を実行し、終わるまで待つ。中止されたら OperationCanceledException、失敗したら元の例外を投げる。</summary>
    public static async Task<T> Run<T>(Window owner, string title, long total, Func<IProgress<long>, CancellationToken, Task<T>> work)
    {
        var dlg = new ProgressDialog(title);
        T result = default!;
        Exception? error = null;
        var progress = new Progress<long>(v =>
        {
            if (dlg._cts.IsCancellationRequested) return;
            dlg._bar.Value = total <= 0 ? 0 : Math.Min(1000, v * 1000.0 / total);
            dlg._label.Text = $"{v:N0} / {total:N0} 件";
        });
        dlg.Opened += async (_, _) =>
        {
            try { result = await work(progress, dlg._cts.Token); }
            catch (Exception ex) { error = ex; }
            dlg._done = true;
            dlg.Close();
        };
        dlg._label.Text = "準備しています…";
        await dlg.ShowDialog(owner);
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
}
