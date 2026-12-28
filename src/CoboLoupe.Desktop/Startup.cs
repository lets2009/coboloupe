using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Session;
using CoboLoupe.Desktop.Dialogs;

namespace CoboLoupe.Desktop;

/// <summary>
/// 起動時の画面づくりと、開発用の自動操作:
/// CoboLoupe &lt;データ&gt; &lt;コピー句&gt; [--mode text|hex|both] [--filter 項目 演算子 値] [--filter-or 項目 演算子 値] [--sort 項目[:desc]] [--compare 相手 [キー,キー]] [--compare-shot png] [--compare-dialog-shot 相手 png] [--edit 行 項目 値] [--goto 行]
/// [--rule 項目 値 01名[:定義名]] [--layout n] [--redefines g alt] [--copy-to txt] [--xlsx path] [--save path]
/// [--font-check] [--screenshot png] [--open-dialog-shot png]
/// </summary>
internal static class Startup
{
    public static Window CreateMainWindow(IClassicDesktopStyleApplicationLifetime life)
    {
        var args = Program.Args;
        var form = new MainWindow(Program.Store, Program.Settings);
        string? shot = null, dialogShot = null;
        var rest = new List<string>();
        var steps = new List<Func<Task>>();
        var log = new List<string>();
        var sortKeys = new List<(string, bool)>();
        string? compareShot = null;
        Func<Task> Sync(Action a) => () => { a(); return Task.CompletedTask; };
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--screenshot" && i + 1 < args.Length) shot = args[++i];
            else if (a == "--open-dialog-shot" && i + 1 < args.Length) dialogShot = args[++i];
            else if (a == "--mode" && i + 1 < args.Length)
            {
                var m = args[++i] switch { "hex" => DisplayMode.Hex, "both" => DisplayMode.Both, _ => DisplayMode.Text };
                steps.Add(Sync(() => form.DevSetMode(m)));
            }
            else if (a == "--filter" && i + 3 < args.Length)
            {
                string col = args[++i], op = args[++i], val = args[++i];
                var fop = op switch { "!=" => FilterOp.NotEquals, "^" => FilterOp.StartsWith, "~" => FilterOp.Contains, ">=" => FilterOp.GreaterOrEqual, "<=" => FilterOp.LessOrEqual, _ => FilterOp.Equals };
                steps.Add(Sync(() => log.Add("filter: " + (form.DevFilter(col, fop, val) ?? "ok"))));
            }
            else if (a == "--filter-or" && i + 3 < args.Length)
            {
                string col = args[++i], op = args[++i], val = args[++i];
                var fop = op switch { "!=" => FilterOp.NotEquals, "^" => FilterOp.StartsWith, "~" => FilterOp.Contains, ">=" => FilterOp.GreaterOrEqual, "<=" => FilterOp.LessOrEqual, _ => FilterOp.Equals };
                steps.Add(Sync(() => log.Add("filter-or: " + (form.DevFilterOr(col, fop, val) ?? "ok"))));
            }
            else if (a == "--compare" && i + 1 < args.Length)
            {
                string path = args[++i];
                var keys = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i].Split(',').ToList() : new List<string>();
                steps.Add(Sync(() => log.Add("compare: " + (form.DevCompare(path, keys) ?? "ok"))));
            }
            else if (a == "--compare-dialog-shot" && i + 2 < args.Length)
            {
                string other = args[++i], png = args[++i];
                compareShot = png;
                steps.Add(async () =>
                {
                    var dlg = form.DevCompareDialog(other, new[] { "D-KOKYAKU-CD" });
                    await Task.Delay(1200);
                    if (dlg != null) { Save(dlg, png); dlg.Close(); }
                });
            }
            else if (a == "--compare-shot" && i + 1 < args.Length)
            {
                compareShot = args[++i];
                steps.Add(async () =>
                {
                    if (form.DevCompareWindow is not { } w) { log.Add("compare-shot: 比較の画面がありません"); return; }
                    await Task.Delay(1200);
                    Save(w, compareShot);
                });
            }
            else if (a == "--sort" && i + 1 < args.Length)
            {
                var spec = args[++i];
                bool desc = spec.EndsWith(":desc", StringComparison.Ordinal);
                if (sortKeys.Count == 0) steps.Add(Sync(() => log.Add("sort: " + (form.DevSort(sortKeys) ?? "ok"))));
                sortKeys.Add((desc ? spec[..^5] : spec, desc));
            }
            else if (a == "--edit" && i + 3 < args.Length)
            {
                long row = long.Parse(args[++i]) - 1; string col = args[++i], val = args[++i];
                steps.Add(Sync(() => log.Add($"edit {row + 1} {col}: " + (form.DevEdit(row, col, val) ?? "ok"))));
            }
            else if (a == "--goto" && i + 1 < args.Length)
            {
                long n = long.Parse(args[++i]);
                steps.Add(Sync(() => form.DevGoto(n)));
            }
            else if (a == "--rule" && i + 3 < args.Length)
            {
                string f = args[++i], v = args[++i], l = args[++i];
                steps.Add(Sync(() => form.DevRule(f, v, l)));
            }
            else if (a == "--layout" && i + 1 < args.Length)
            {
                int n = int.Parse(args[++i]);
                steps.Add(Sync(() => form.DevLayout(n)));
            }
            else if (a == "--redefines" && i + 2 < args.Length)
            {
                int g = int.Parse(args[++i]), alt = int.Parse(args[++i]);
                steps.Add(Sync(() => form.DevRedefines(g, alt)));
            }
            else if (a == "--copy-to" && i + 1 < args.Length)
            {
                string path = args[++i];
                steps.Add(async () => File.WriteAllText(path, await form.DevCopyAll(true), new UTF8Encoding(true)));
            }
            else if (a == "--xlsx" && i + 1 < args.Length)
            {
                string path = args[++i];
                steps.Add(Sync(() => { form.DevXlsx(path); log.Add("xlsx: " + path); }));
            }
            else if (a == "--font-check") steps.Add(Sync(() => log.AddRange(form.DevFontCheck())));
            else if (a == "--bench")
            {
                steps.Add(async () =>
                {
                    Controls.VirtualGrid.RenderTimes = new List<double>();
                    long n = form.DevRowCount;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int k = 0; k < 300; k++) { form.DevScroll(n * 7 / 10 + k * 3); await Task.Delay(16); }
                    var rt = Controls.VirtualGrid.RenderTimes.OrderBy(x => x).ToList();
                    Controls.VirtualGrid.RenderTimes = null;
                    if (rt.Count > 0) log.Add($"render ms: median={rt[rt.Count / 2]:F2} p95={rt[(int)(rt.Count * 0.95)]:F2} max={rt[^1]:F2} n={rt.Count} ({sw.ElapsedMilliseconds} ms)");
                    GC.Collect();
                    log.Add($"memory MB: working={Environment.WorkingSet / 1048576} managed={GC.GetTotalMemory(true) / 1048576}");
                });
            }
            else if (a == "--save" && i + 1 < args.Length)
            {
                string path = args[++i];
                steps.Add(Sync(() => log.Add("save: " + form.DevSave(path))));
            }
            else rest.Add(a);
        }

        bool started = false;
        form.Opened += async (_, _) =>
        {
            if (started) return;
            started = true;
            if (dialogShot != null)
            {
                // 開発用: 開くダイアログ（データ・コピー句を入れた状態）の画像を撮って終わる
                var dlg = new OpenDialog(rest.ElementAtOrDefault(0) ?? "", rest.ElementAtOrDefault(1) ?? "", null, null);
                _ = dlg.ShowAsync(form);
                await Task.Delay(1000);
                Save(dlg, dialogShot);
                dlg.Close();
                form.ForceClose();
                return;
            }
            var openWatch = System.Diagnostics.Stopwatch.StartNew();
            if (rest.Count >= 2) await form.OpenFromCommandLine(rest[0], rest[1]);
            if (steps.Count > 0) log.Add($"open: {openWatch.ElapsedMilliseconds} ms");
            foreach (var step in steps)
            {
                try { await step(); } catch (Exception ex) { log.Add("error: " + ex); }
            }
            if (steps.Count > 0) log.Add("status: " + form.DevStatus);
            if (log.Count > 0) Console.Error.WriteLine(string.Join(Environment.NewLine, log));
            if (shot != null && log.Count > 0) File.WriteAllLines(Path.ChangeExtension(shot, ".log"), log);
            if (shot == null && compareShot != null) form.ForceClose();
            if (shot != null)
            {
                await Task.Delay(800);
                Save(form, shot);
                form.ForceClose();
            }
        };
        return form;
    }

    /// <summary>ウィンドウの中身を PNG に保存する（開発用）。</summary>
    private static void Save(Window w, string path)
    {
        double scale = 1; // RenderTargetBitmap は 96 dpi で撮る（倍率を付けると一部の文字の位置が二重に拡大される）
        var size = new PixelSize((int)(w.Bounds.Width * scale), (int)(w.Bounds.Height * scale));
        using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bmp.Render(w);
#pragma warning disable CS0618 // 開発用。拡張子どおりの形式で保存できれば十分
        bmp.Save(path);
#pragma warning restore CS0618
    }
}
