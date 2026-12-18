using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using CoboLoupe.Core.Copybook;
using CoboLoupe.Core.Fields;

namespace CoboLoupe.Core.Layout
{
    /// <summary>
    /// 前身 cobol-viewer のレイアウト定義 Excel（先頭シート：連番 / 項目名 / 開始バイト / バイト長 / PIC / 型注釈 / 備考）を読む。
    /// </summary>
    public static class LegacyXlsxLayoutReader
    {
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

        public static RecordLayout Read(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            var wb = Load(zip, "xl/workbook.xml") ?? throw Fail(path, "ブックの構造を読めません");
            var sheet = wb.Descendants(S + "sheet").FirstOrDefault() ?? throw Fail(path, "シートがありません");
            var sheetName = (string?)sheet.Attribute("name") ?? "レイアウト";
            var rid = (string?)sheet.Attribute(R + "id");
            var rels = Load(zip, "xl/_rels/workbook.xml.rels");
            var target = rels?.Descendants(Pr + "Relationship").FirstOrDefault(r => (string?)r.Attribute("Id") == rid)?.Attribute("Target")?.Value
                         ?? "worksheets/sheet1.xml";
            var sheetPath = target.StartsWith("/") ? target.TrimStart('/') : "xl/" + target;
            var ws = Load(zip, sheetPath) ?? throw Fail(path, "シートを読めません");
            var shared = Load(zip, "xl/sharedStrings.xml")?.Descendants(S + "si")
                             .Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList() ?? new List<string>();

            var rows = new List<Dictionary<int, string>>();
            foreach (var row in ws.Descendants(S + "row"))
            {
                var d = new Dictionary<int, string>();
                foreach (var c in row.Elements(S + "c"))
                {
                    var col = ColumnIndex((string?)c.Attribute("r") ?? "");
                    d[col] = CellText(c, shared);
                }
                rows.Add(d);
            }
            if (rows.Count == 0) throw Fail(path, "表が空です");
            var header = rows[0];
            int Col(string name)
            {
                foreach (var kv in header) if (kv.Value.Trim() == name) return kv.Key;
                throw Fail(path, $"見出し「{name}」がありません");
            }
            int cName = Col("項目名"), cStart = Col("開始バイト"), cLen = Col("バイト長"), cPic = Col("PIC"), cType = Col("型注釈");

            var cols = new List<ColumnDef>();
            int maxEnd = 0;
            for (int i = 1; i < rows.Count; i++)
            {
                var r = rows[i];
                string Get(int c) => r.TryGetValue(c, out var v) ? v.Trim() : "";
                var name = Get(cName);
                if (name.Length == 0) continue;
                if (!int.TryParse(Get(cStart), out var start) || !int.TryParse(Get(cLen), out var len) || start < 1 || len < 1)
                    throw Fail(path, $"{i + 1} 行目: 開始バイトかバイト長が数字ではありません");
                var pic = Get(cPic);
                var type = Get(cType);
                var picCore = pic.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                FieldKind kind;
                switch (type)
                {
                    case "半角": kind = FieldKind.Alphanumeric; break;
                    case "全角": kind = FieldKind.National; break;
                    case "数字": kind = FieldKind.Zoned; break;
                    case "パック10進": kind = FieldKind.Packed; break;
                    case "バイナリ": kind = FieldKind.Binary; break;
                    default: throw Fail(path, $"{i + 1} 行目: 型注釈「{type}」を解釈できません");
                }
                int digits = 0, scale = 0;
                bool signed = false;
                if (kind != FieldKind.Alphanumeric && kind != FieldKind.National)
                {
                    PictureInfo pi;
                    try { pi = PictureInfo.Parse(picCore); }
                    catch (FormatException ex) { throw Fail(path, $"{i + 1} 行目: {ex.Message}"); }
                    digits = pi.Digits; scale = pi.Scale; signed = pi.Signed;
                }
                var f = new FieldDef(name, start - 1, len, kind, digits, scale, signed,
                    signed && kind == FieldKind.Zoned ? SignPosition.TrailingOverpunch : SignPosition.None,
                    pic, Array.Empty<ConditionName>());
                cols.Add(new ColumnDef(f, name, sheetName + "." + name, Array.Empty<(int, int)>(), name.Equals("FILLER", StringComparison.OrdinalIgnoreCase)));
                maxEnd = Math.Max(maxEnd, f.End);
            }
            return new RecordLayout(sheetName, maxEnd, cols, Array.Empty<RedefinesGroup>());
        }

        private static Exception Fail(string path, string msg) => new CopybookException(Path.GetFileName(path), 0, msg);

        private static XDocument? Load(ZipArchive zip, string name)
        {
            var e = zip.GetEntry(name);
            if (e == null) return null;
            using var s = e.Open();
            return XDocument.Load(s);
        }

        private static int ColumnIndex(string cellRef)
        {
            int n = 0;
            foreach (var ch in cellRef)
            {
                if (ch < 'A' || ch > 'Z') break;
                n = n * 26 + (ch - 'A' + 1);
            }
            return n;
        }

        private static string CellText(XElement c, List<string> shared)
        {
            var t = (string?)c.Attribute("t");
            if (t == "inlineStr") return string.Concat(c.Descendants(S + "t").Select(x => x.Value));
            var v = c.Element(S + "v")?.Value ?? "";
            if (t == "s" && int.TryParse(v, out var idx) && idx >= 0 && idx < shared.Count) return shared[idx];
            return v;
        }
    }
}
