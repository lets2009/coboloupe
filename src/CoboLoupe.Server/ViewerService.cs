using System.Text.Json;
using System.Text.Json.Nodes;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;
using CoboLoupe.Core.Session;
using CoboLoupe.Core.Settings;

namespace CoboLoupe.Server;

/// <summary>
/// 1 つのデータを開いて表の中身を返す。要求は {"id","method","params"}、返事は {"id","result"} か {"id","error"}。
/// 見るだけで、データにもコピー句にも書き込まない。
/// </summary>
public sealed class ViewerService : IDisposable
{
    /// <summary>1 回に返す行数の上限（画面に見える分だけを取りに来る前提）。</summary>
    public const int MaxRows = 500;

    private readonly ViewerSession _session = new(new AppSettings());
    private string _reason = "";

    public void Dispose() => _session.Dispose();

    public string Handle(string line)
    {
        JsonNode? id = null;
        try
        {
            var req = JsonNode.Parse(line)!.AsObject();
            id = req["id"]?.DeepClone();
            var p = req["params"] as JsonObject ?? new JsonObject();
            var result = (string?)req["method"] switch
            {
                "open" => Open(p),
                "layout" => ChooseLayout(Int(p, "index")),
                "mode" => SetMode(Int(p, "mode")),
                "rows" => Rows(Long(p, "start"), Int(p, "count")),
                "hex" => Hex(Long(p, "row"), Int(p, "col")),
                "status" => Status(),
                var m => throw new ArgumentException($"知らない要求です: {m}"),
            };
            return new JsonObject { ["id"] = id, ["result"] = result }.ToJsonString();
        }
        catch (Exception ex)
        {
            return new JsonObject { ["id"] = id?.DeepClone(), ["error"] = ex.Message }.ToJsonString();
        }
    }

    private static int Int(JsonObject p, string name) => (int?)p[name] ?? 0;
    private static long Long(JsonObject p, string name) => (long?)p[name] ?? 0;

    private JsonObject Open(JsonObject p)
    {
        var data = (string?)p["data"] ?? throw new ArgumentException("データが指定されていません");
        var copybook = (string?)p["copybook"] ?? throw new ArgumentException("コピー句が指定されていません");
        bool xlsx = Path.GetExtension(copybook).Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
        var set = xlsx
            ? new LayoutSet(new[] { LegacyXlsxLayoutReader.Read(copybook) })
            : LayoutSet.FromCopybook(CopybookParser.ParseFile(copybook));

        int length = (int?)p["recordLength"] ?? Math.Max(1, set.MaxLength);
        FileFormat format;
        if ((int?)p["format"] is { } f) { format = (FileFormat)f; _reason = ""; }
        else
        {
            (format, var reason) = RecordSourceFactory.Detect(data, length, set.Layouts.Any(l => l.HasBinaryFields));
            _reason = reason;
        }
        var mode = _session.Mode;
        _session.Open(data, copybook, set, format, length, SourceEncoding.Auto);
        _session.SetMode(mode);
        return View();
    }

    private JsonObject ChooseLayout(int index)
    {
        if (index < 0 || index >= _session.LayoutChoices.Count) throw new ArgumentException("レイアウトの番号が正しくありません");
        _session.ChooseLayout(index);
        return View();
    }

    private JsonObject SetMode(int mode)
    {
        if (!Enum.IsDefined((DisplayMode)mode)) throw new ArgumentException("表示の種類が正しくありません");
        _session.SetMode((DisplayMode)mode);
        return View();
    }

    private JsonObject View()
    {
        var columns = new JsonArray();
        foreach (var c in _session.Columns)
            columns.Add((JsonNode)new JsonObject
            {
                ["name"] = c.Header,
                ["pic"] = c.Column.Field.Picture.ToString(),
                ["tip"] = c.Tooltip,
                ["right"] = c.RightAlign,
                ["chars"] = c.WidthChars,
            });
        var layouts = new JsonArray();
        foreach (var name in _session.LayoutChoices) layouts.Add((JsonNode?)JsonValue.Create(name));
        return new JsonObject
        {
            ["columns"] = columns,
            ["layouts"] = layouts,
            ["layout"] = _session.LayoutChoice,
            ["mode"] = (int)_session.Mode,
            ["format"] = (int)_session.Pair.Format!.Value,
            ["recordLength"] = _session.Pair.RecordLength,
            ["reason"] = _reason,
            ["status"] = Status(),
        };
    }

    private JsonObject Status()
    {
        _session.Tick();
        return new JsonObject
        {
            ["rows"] = _session.ViewCount,
            ["final"] = _session.Doc?.Source.IsCountFinal ?? true,
            ["text"] = _session.Doc == null ? "" : _session.StatusFile + "　" + _session.StatusCount,
        };
    }

    private JsonObject Rows(long start, int count)
    {
        start = Math.Max(0, start);
        long end = Math.Min(_session.ViewCount, start + Math.Clamp(count, 0, MaxRows));
        int cols = _session.Columns.Count;
        var rows = new JsonArray();
        for (long r = start; r < end; r++)
        {
            var cells = new JsonArray();
            for (int c = 0; c < cols; c++)
            {
                var v = _session.GetCell(r, c);
                // [文字, 16 進の段（なければ null）, 異常なら説明（なければ null）]
                var error = (v.Flags & CellFlags.Error) != 0 ? _session.GetTooltip(r, c) ?? "" : null;
                cells.Add((JsonNode)new JsonArray(JsonValue.Create(v.Text ?? ""), JsonValue.Create(v.Text2), JsonValue.Create(error)));
            }
            rows.Add((JsonNode)new JsonObject { ["no"] = _session.RowHeader(r), ["long"] = _session.IsLongLine(r), ["cells"] = cells });
        }
        return new JsonObject { ["start"] = start, ["rows"] = rows };
    }

    private JsonObject? Hex(long row, int col)
    {
        if (_session.HexFor(row, col) is not { } h) return null;
        return new JsonObject
        {
            ["bytes"] = Convert.ToHexString(h.Rec),
            ["text"] = _session.HexText(h.Rec),
            ["offset"] = h.HlOffset,
            ["length"] = h.HlLength,
            ["caption"] = h.Caption,
        };
    }
}
