using System.Text;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Settings;

namespace CoboLoupe.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show($"予期しないエラーが起きました。\n{e.Exception.Message}\n\n{e.Exception.GetType().Name}", MainForm.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);

        var exeDir = AppContext.BaseDirectory;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var store = new SettingsStore(exeDir, appData);
        var settings = store.Load();
        var form = new MainForm(store, settings);

        // 開発用: CoboLoupe.exe <データ> <コピー句> [--mode text|hex|both] [--filter 項目 = 値]
        //         [--edit 行 項目 値] [--copy-to <txt>] [--save <出力>] [--screenshot <png>]
        string? shot = null, dialogShot = null;
        var rest = new List<string>();
        var steps = new List<Action>();
        var log = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--screenshot" && i + 1 < args.Length) shot = args[++i];
            else if (a == "--open-dialog-shot" && i + 1 < args.Length) dialogShot = args[++i];
            else if (a == "--mode" && i + 1 < args.Length)
            {
                var m = args[++i] switch { "hex" => DisplayMode.Hex, "both" => DisplayMode.Both, _ => DisplayMode.Text };
                steps.Add(() => form.DevSetMode(m));
            }
            else if (a == "--filter" && i + 3 < args.Length)
            {
                string col = args[++i], op = args[++i], val = args[++i];
                var fop = op switch { "!=" => FilterOp.NotEquals, "^" => FilterOp.StartsWith, "~" => FilterOp.Contains, ">=" => FilterOp.GreaterOrEqual, "<=" => FilterOp.LessOrEqual, _ => FilterOp.Equals };
                steps.Add(() => log.Add("filter: " + (form.DevFilter(col, fop, val) ?? "ok")));
            }
            else if (a == "--edit" && i + 3 < args.Length)
            {
                long row = long.Parse(args[++i]) - 1; string col = args[++i], val = args[++i];
                steps.Add(() => log.Add($"edit {row + 1} {col}: " + (form.DevEdit(row, col, val) ?? "ok")));
            }
            else if (a == "--goto" && i + 1 < args.Length)
            {
                long n = long.Parse(args[++i]);
                steps.Add(() => form.DevGoto(n));
            }
            else if (a == "--rule" && i + 3 < args.Length)
            {
                string f = args[++i], v = args[++i], l = args[++i];
                steps.Add(() => form.DevRule(f, v, l));
            }
            else if (a == "--layout" && i + 1 < args.Length)
            {
                int n = int.Parse(args[++i]);
                steps.Add(() => form.DevLayout(n));
            }
            else if (a == "--redefines" && i + 2 < args.Length)
            {
                int g = int.Parse(args[++i]), alt = int.Parse(args[++i]);
                steps.Add(() => form.DevRedefines(g, alt));
            }
            else if (a == "--copy-to" && i + 1 < args.Length)
            {
                string path = args[++i];
                steps.Add(() => File.WriteAllText(path, form.DevCopyAll(true), new UTF8Encoding(true)));
            }
            else if (a == "--xlsx" && i + 1 < args.Length)
            {
                string path = args[++i];
                steps.Add(() => { form.DevXlsx(path); log.Add("xlsx: " + path); });
            }
            else if (a == "--save" && i + 1 < args.Length)
            {
                string path = args[++i];
                steps.Add(() => log.Add("save: " + form.DevSave(path)));
            }
            else rest.Add(a);
        }
        form.Shown += (_, _) =>
        {
            if (dialogShot != null)
            {
                // 開発用: 開くダイアログ（データ・コピー句を入れた状態）の画像を撮って終わる
                var dlg = new Dialogs.OpenDialog(rest.ElementAtOrDefault(0) ?? "", rest.ElementAtOrDefault(1) ?? "", null, null);
                dlg.Show(form);
                var dt = new System.Windows.Forms.Timer { Interval = 800 };
                dt.Tick += (_, _) =>
                {
                    dt.Stop();
                    using var bmp = new Bitmap(dlg.Width, dlg.Height);
                    dlg.DrawToBitmap(bmp, new Rectangle(0, 0, dlg.Width, dlg.Height));
                    bmp.Save(dialogShot, System.Drawing.Imaging.ImageFormat.Png);
                    dlg.Close();
                    form.ForceClose();
                };
                dt.Start();
                return;
            }
            var openWatch = System.Diagnostics.Stopwatch.StartNew();
            if (rest.Count >= 2) form.OpenFromCommandLine(rest[0], rest[1]);
            if (steps.Count > 0) log.Add($"open: {openWatch.ElapsedMilliseconds} ms");
            foreach (var step in steps)
            {
                try { step(); } catch (Exception ex) { log.Add("error: " + ex); }
            }
            if (steps.Count > 0) log.Add("status: " + form.DevStatus);
            if (log.Count > 0) Console.Error.WriteLine(string.Join(Environment.NewLine, log));
            if (shot != null && log.Count > 0) File.WriteAllLines(Path.ChangeExtension(shot, ".log"), log);
            if (shot != null)
            {
                var t = new System.Windows.Forms.Timer { Interval = 800 };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    using var bmp = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(shot, System.Drawing.Imaging.ImageFormat.Png);
                    form.ForceClose();
                };
                t.Start();
            }
        };
        Application.Run(form);
        return 0;
    }
}
