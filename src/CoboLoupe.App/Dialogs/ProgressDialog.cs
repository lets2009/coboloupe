namespace CoboLoupe.App.Dialogs;

/// <summary>時間のかかる処理の進み具合を出し、中止できるダイアログ。</summary>
public sealed class ProgressDialog : Form
{
    private readonly ProgressBar _bar = new() { Width = 420, Maximum = 1000 };
    private readonly Label _label = new() { AutoSize = false, Width = 420, Height = 24 };
    private readonly Button _cancel = new() { Text = "中止", AutoSize = true };
    private readonly CancellationTokenSource _cts = new();

    private ProgressDialog(string title)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        p.Controls.AddRange(new Control[] { _label, _bar, _cancel });
        Controls.Add(p);
        _cancel.Click += (_, _) => { _cancel.Enabled = false; _label.Text = "中止しています…"; _cts.Cancel(); };
    }

    /// <summary>work を実行し、終わるまで待つ。中止されたら OperationCanceledException、失敗したら元の例外を投げる。</summary>
    public static T Run<T>(IWin32Window owner, string title, long total, Func<IProgress<long>, CancellationToken, Task<T>> work)
    {
        using var dlg = new ProgressDialog(title);
        T result = default!;
        Exception? error = null;
        var progress = new Progress<long>(v =>
        {
            dlg._bar.Value = total <= 0 ? 0 : (int)Math.Min(1000, v * 1000 / total);
            dlg._label.Text = $"{v:N0} / {total:N0} 件";
        });
        dlg.Shown += async (_, _) =>
        {
            try { result = await work(progress, dlg._cts.Token); }
            catch (Exception ex) { error = ex; }
            dlg.Close();
        };
        dlg._label.Text = "準備しています…";
        dlg.ShowDialog(owner);
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
}
