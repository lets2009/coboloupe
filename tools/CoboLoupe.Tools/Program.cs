using System.Diagnostics;
using System.Text;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Filtering;
using CoboLoupe.Core.Layout;

// 性能確認ツール（開発者用）
//   gen   <cpy> <out> <件数> [--format fixed|line]   … コピー句のレイアウトで値を変えたレコードを作る
//   bench <data> <cpy> [--format fixed|line] [--field 項目] [--gt 値]   … 開く・末尾・絞り込みの時間を測る
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if (args.Length < 3) { Usage(); return 2; }
string? Opt(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
bool line = Opt("--format") == "line";
switch (args[0])
{
    case "gen": return Gen(args[1], args[2], long.Parse(args[3]), line);
    case "bench": return Bench(args[1], args[2], line, Opt("--field") ?? "D-KINGAKU", Opt("--gt") ?? "50000");
    default: Usage(); return 2;
}

static void Usage() => Console.Error.WriteLine("使い方: gen <cpy> <out> <件数> [--format fixed|line] / bench <data> <cpy> [--format fixed|line] [--field 項目] [--gt 値]");

static int Gen(string cpy, string outPath, long count, bool line)
{
    var layout = LayoutSet.FromCopybook(CopybookParser.ParseFile(cpy)).Layouts[0];
    int len = layout.Length;
    int stride = len + (line ? 2 : 0);
    var names = new[] { "山田太郎", "鈴木花子", "佐藤次郎", "髙橋一郎", "田中美咲", "伊藤健" };
    var cols = layout.Columns(new Dictionary<int, int>()).ToList();
    const int batch = 8192;
    var buf = new byte[stride * batch];
    var sw = Stopwatch.StartNew();
    using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
    for (long done = 0; done < count;)
    {
        int n = (int)Math.Min(batch, count - done);
        for (int k = 0; k < n; k++)
        {
            long i = done + k;
            var rec = new Span<byte>(buf, k * stride, len);
            rec.Fill(0x20);
            foreach (var c in cols)
            {
                var f = c.Field;
                string text = f.Kind switch
                {
                    FieldKind.National => names[i % names.Length],
                    FieldKind.Alphanumeric => c.IsFiller ? "" : $"K{i:D9}",
                    _ when f.IsNumeric => f.Digits <= 1 ? ((i % 3) + 1).ToString() : ((i * 7919) % 100000 - (i % 10 == 0 ? 100000 : 0)).ToString(),
                    _ => "",
                };
                if (FieldCodec.TryEncode(f, text, out var bytes, out _))
                    bytes.AsSpan().CopyTo(rec.Slice(f.Offset, f.Length));
            }
            if (line) { buf[k * stride + len] = 0x0D; buf[k * stride + len + 1] = 0x0A; }
        }
        fs.Write(buf, 0, n * stride);
        done += n;
        if (done % (batch * 1024) == 0) Console.Error.Write($"\r{done:N0} / {count:N0}");
    }
    Console.Error.WriteLine();
    Console.WriteLine($"作成: {outPath}  {count:N0} 件 × {stride} バイト = {(double)count * stride / 1e9:F2} GB  {sw.Elapsed.TotalSeconds:F1} 秒");
    return 0;
}

static int Bench(string data, string cpy, bool line, string field, string gt)
{
    var set = LayoutSet.FromCopybook(CopybookParser.ParseFile(cpy));
    var sw = Stopwatch.StartNew();
    var src = RecordSourceFactory.Open(data, line ? FileFormat.LineSequential : FileFormat.Fixed, set.MaxLength);
    using var doc = new DataDocument(src, set);
    var col = set.Layouts[0].Columns(new Dictionary<int, int>()).First(c => c.DisplayName == field);
    var first = doc.GetCell(0, col).Text;
    double openMs = sw.Elapsed.TotalMilliseconds;
    Console.WriteLine($"開く（先頭 1 件の表示まで）: {openMs:F0} ms  件数 {(src.IsCountFinal ? doc.RowCount.ToString("N0") : "走査中")}");

    if (!src.IsCountFinal)
    {
        sw.Restart();
        doc.WaitForIndex();
        Console.WriteLine($"行の索引: {sw.Elapsed.TotalSeconds:F1} 秒  {doc.RowCount:N0} 件");
    }
    sw.Restart();
    var last = doc.GetCell(doc.RowCount - 1, col).Text;
    Console.WriteLine($"末尾 1 件の読み出し: {sw.Elapsed.TotalMilliseconds:F2} ms  （{field} = {last}）");

    if (!FilterPredicate.TryCompile(new[] { new FilterCondition(col, FilterOp.Greater, gt) }, new FilterOptions(), doc, out var pred, out var err))
    { Console.Error.WriteLine(err); return 1; }
    sw.Restart();
    var res = FilterRunner.Start(doc, pred!, CancellationToken.None);
    long peak = 0, peakPriv = 0;
    void Sample() { var p = Process.GetCurrentProcess(); peak = Math.Max(peak, p.WorkingSet64); peakPriv = Math.Max(peakPriv, p.PrivateMemorySize64); }
    while (!res.Wait(TimeSpan.FromMilliseconds(200))) Sample();
    double sec = sw.Elapsed.TotalSeconds;
    long bytes = new FileInfo(data).Length;
    Sample();
    Console.WriteLine($"絞り込み {field} > {gt}: {sec:F1} 秒  {bytes / 1e6 / sec:F0} MB/s  一致 {res.Count:N0} 件");
    Console.WriteLine($"専用メモリ（最大）: {peakPriv / 1e6:F0} MB  ※タスクマネージャーのメモリ欄に相当");
    Console.WriteLine($"ワーキングセット（最大）: {peak / 1e6:F0} MB  ※マップしたファイルのキャッシュ（共有・解放可能）を含む");
    return 0;
}
