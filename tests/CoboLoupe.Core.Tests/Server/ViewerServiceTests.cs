using System.Text;
using System.Text.Json.Nodes;
using CoboLoupe.Server;

namespace CoboLoupe.Core.Tests.Server;

/// <summary>VS Code 拡張の裏で動く部分。JSON の要求と返事を確かめる。</summary>
public class ViewerServiceTests : IDisposable
{
    private readonly ViewerService _service = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("coboloupe-server").FullName;

    public void Dispose()
    {
        _service.Dispose();
        Directory.Delete(_dir, true);
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private JsonObject Send(string method, JsonObject? p = null) =>
        JsonNode.Parse(_service.Handle(new JsonObject { ["id"] = 7, ["method"] = method, ["params"] = p }.ToJsonString()))!.AsObject();

    private JsonNode OpenSample()
    {
        var res = Send("open", new JsonObject { ["data"] = Fixture("sample.dat"), ["copybook"] = Fixture("sample.cpy") });
        Assert.Null(res["error"]);
        return res["result"]!;
    }

    private static string Text(JsonNode rows, int row, int col, int part = 0) => (string)rows["rows"]![row]!["cells"]![col]![part]!;

    [Fact]
    public void Open_ReturnsColumnsAndCount()
    {
        var v = OpenSample();
        Assert.Equal("D-KUBUN", (string)v["columns"]![0]!["name"]!);
        Assert.Equal(100, (int)v["recordLength"]!);
        Assert.Equal(3, (long)v["status"]!["rows"]!);
        Assert.True((bool)v["status"]!["final"]!);
    }

    [Fact]
    public void Rows_DecodeJapaneseAndPacked()
    {
        OpenSample();
        var r = Send("rows", new JsonObject { ["start"] = 1, ["count"] = 50 })["result"]!;
        Assert.Equal(2, r["rows"]!.AsArray().Count);
        Assert.StartsWith("鈴木花子", Text(r, 0, 2));
        Assert.Equal("00000006789", Text(r, 0, 3).Trim());
        Assert.Equal("2", (string)r["rows"]![0]!["no"]!);
    }

    [Fact]
    public void Mode_Both_ReturnsHexLine()
    {
        OpenSample();
        Assert.Equal(2, (int)Send("mode", new JsonObject { ["mode"] = 2 })["result"]!["mode"]!);
        var r = Send("rows", new JsonObject { ["start"] = 0, ["count"] = 1 })["result"]!;
        Assert.Equal("00 00 00 12 34 5C", Text(r, 0, 3, 1));
    }

    [Fact]
    public void Hex_PointsAtTheSelectedField()
    {
        OpenSample();
        var h = Send("hex", new JsonObject { ["row"] = 0, ["col"] = 3 })["result"]!;
        Assert.Equal(200, ((string)h["bytes"]!).Length);
        Assert.Equal("00000012345C", ((string)h["bytes"]!).Substring((int)h["offset"]! * 2, (int)h["length"]! * 2));
    }

    [Fact]
    public void Rows_AreLimited()
    {
        var one = File.ReadAllBytes(Fixture("sample.dat"));
        var data = Path.Combine(_dir, "big.dat");
        using (var fs = File.Create(data)) for (int i = 0; i < 400; i++) fs.Write(one);
        Send("open", new JsonObject { ["data"] = data, ["copybook"] = Fixture("sample.cpy") });
        var r = Send("rows", new JsonObject { ["start"] = -5, ["count"] = 100000 })["result"]!;
        Assert.Equal(ViewerService.MaxRows, r["rows"]!.AsArray().Count);
        Assert.Empty(Send("rows", new JsonObject { ["start"] = 5000, ["count"] = 10 })["result"]!["rows"]!.AsArray());
    }

    [Fact]
    public void ChosenFormat_IsUsedInsteadOfDetection()
    {
        var data = Path.Combine(_dir, "line.txt");
        File.WriteAllText(data, "AB1\nCD2\n", Encoding.ASCII);
        var cpy = Path.Combine(_dir, "a.cpy");
        File.WriteAllText(cpy, "       01  R.\n           05  A PIC X(2).\n           05  B PIC 9(1).\n");
        var auto = Send("open", new JsonObject { ["data"] = data, ["copybook"] = cpy })["result"]!;
        Assert.Equal(2, (long)auto["status"]!["rows"]!);
        var fixedLen = Send("open", new JsonObject { ["data"] = data, ["copybook"] = cpy, ["format"] = 0, ["recordLength"] = 4 })["result"]!;
        Assert.Equal(0, (int)fixedLen["format"]!);
        Assert.Equal(4, (int)fixedLen["recordLength"]!);
    }

    [Fact]
    public void Errors_AreReturned_AndTheOpenDataStays()
    {
        OpenSample();
        Assert.NotNull(Send("open", new JsonObject { ["data"] = Path.Combine(_dir, "none.dat"), ["copybook"] = Fixture("sample.cpy") })["error"]);
        Assert.NotNull(Send("nothing")["error"]);
        Assert.NotNull(Send("layout", new JsonObject { ["index"] = 9 })["error"]);
        Assert.NotNull(JsonNode.Parse(_service.Handle("{broken"))!["error"]);
        Assert.Equal(7, (int)Send("status")["id"]!);
        Assert.Equal(3, (long)Send("status")["result"]!["rows"]!);
    }
}
