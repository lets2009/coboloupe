using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Tests;

public static class Docs
{
    public static DataDocument Sample() => Open(Fx.P("sample.dat"), FileFormat.Fixed);
    public static DataDocument Open(string dataPath, FileFormat format, string cpy = "sample.cpy")
    {
        var set = LayoutSet.FromCopybook(CopybookParser.ParseFile(Fx.P(cpy)));
        return new DataDocument(RecordSourceFactory.Open(dataPath, format, set.MaxLength), set);
    }
    public static DataDocument FromText(string dataPath, FileFormat format, string copybook)
    {
        var set = LayoutSet.FromCopybook(CopybookParser.Parse(copybook, "t.cpy", _ => null));
        var doc = new DataDocument(RecordSourceFactory.Open(dataPath, format, set.MaxLength), set);
        doc.WaitForIndex();
        return doc;
    }
    public static ColumnDef Col(this DataDocument d, string name) => d.Layouts.Layouts[0].Find(name)!;
    public static byte[] Rec(this DataDocument d, long row) => d.GetRecordBytes(row);
    public static byte[] Raw(string fixture, long index, int len = 100) =>
        File.ReadAllBytes(Fx.P(fixture)).Skip((int)(index * len)).Take(len).ToArray();
}
