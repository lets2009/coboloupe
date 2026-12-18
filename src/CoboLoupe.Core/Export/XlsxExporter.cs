using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using CoboLoupe.Core.Editing;
using CoboLoupe.Core.Fields;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Export
{
    /// <summary>
    /// 表示中の列・行を Excel（.xlsx）に書き出す。値は画面の表示どおり。数値項目は数値セルで、表示形式で PIC の桁数どおりに
    /// 先頭の 0 を出す（有効 15 桁を超えるものと
    /// 数値として読めないものは表示どおりの文字列）、文字項目は書式「文字列」のセルに入れる。
    /// Excel の行数上限を超える分はシートを分ける。外部ライブラリは使わず、行を順に書くのでメモリは件数によらない。
    /// </summary>
    public static class XlsxExporter
    {
        /// <summary>Excel の 1 シートの最大行数（1,048,576）から見出し 1 行を引いた数。</summary>
        public const int ExcelMaxDataRows = 1_048_575;

        private const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        public static Task WriteAsync(DataDocument doc, IReadOnlyList<ColumnDef> columns, Func<long, long>? rowSelector, long rowCount,
            string destPath, IProgress<long>? progress, CancellationToken ct, int maxRowsPerSheet = ExcelMaxDataRows) =>
            Task.Run(() => { using (doc.AcquireReader()) Write(doc, columns, rowSelector, rowCount, destPath, progress, ct, maxRowsPerSheet); }, ct);

        private static void Write(DataDocument doc, IReadOnlyList<ColumnDef> columns, Func<long, long>? rowSelector, long rowCount,
            string destPath, IProgress<long>? progress, CancellationToken ct, int maxRowsPerSheet)
        {
            if (RecordWriter.IsSameFile(destPath, doc.Source.Path)) throw new InvalidOperationException("元のファイルには上書きできません。別の名前を指定してください。");
            if (maxRowsPerSheet < 1) throw new ArgumentOutOfRangeException(nameof(maxRowsPerSheet));
            if (rowSelector == null)
            {
                doc.WaitForIndex();
                rowCount = doc.RowCount;
            }
            int sheetCount = (int)Math.Max(1, (rowCount + maxRowsPerSheet - 1) / maxRowsPerSheet);
            var tmp = destPath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    WriteText(zip, "[Content_Types].xml", ContentTypes(sheetCount));
                    WriteText(zip, "_rels/.rels",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                        "</Relationships>");
                    WriteText(zip, "xl/workbook.xml", Workbook(sheetCount));
                    WriteText(zip, "xl/_rels/workbook.xml.rels", WorkbookRels(sheetCount));
                    var (styles, numberStyle) = BuildStyles(columns);
                    WriteText(zip, "xl/styles.xml", styles);

                    var widths = ColumnWidths(columns);
                    long done = 0;
                    for (int s = 0; s < sheetCount; s++)
                    {
                        long n = Math.Min(maxRowsPerSheet, rowCount - done);
                        var entry = zip.CreateEntry($"xl/worksheets/sheet{s + 1}.xml", CompressionLevel.Fastest);
                        using (var es = entry.Open())
                        using (var w = XmlWriter.Create(es, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CheckCharacters = false }))
                        {
                            WriteSheet(w, doc, columns, widths, numberStyle, rowSelector, done, n, progress, ct);
                        }
                        done += n;
                    }
                }
                if (File.Exists(destPath)) File.Replace(tmp, destPath, null);
                else File.Move(tmp, destPath);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
            progress?.Report(rowCount);
        }

        private static void WriteSheet(XmlWriter w, DataDocument doc, IReadOnlyList<ColumnDef> columns, double[] widths, int[] numberStyle,
            Func<long, long>? rowSelector, long start, long count, IProgress<long>? progress, CancellationToken ct)
        {
            w.WriteStartDocument(true);
            w.WriteStartElement("worksheet", NsMain);
            // 見出し行を固定
            w.WriteStartElement("sheetViews", NsMain);
            w.WriteStartElement("sheetView", NsMain);
            w.WriteAttributeString("workbookViewId", "0");
            w.WriteStartElement("pane", NsMain);
            w.WriteAttributeString("ySplit", "1");
            w.WriteAttributeString("topLeftCell", "A2");
            w.WriteAttributeString("activePane", "bottomLeft");
            w.WriteAttributeString("state", "frozen");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
            if (columns.Count > 0)
            {
                w.WriteStartElement("cols", NsMain);
                for (int c = 0; c < columns.Count; c++)
                {
                    w.WriteStartElement("col", NsMain);
                    w.WriteAttributeString("min", (c + 1).ToString());
                    w.WriteAttributeString("max", (c + 1).ToString());
                    w.WriteAttributeString("width", widths[c].ToString(System.Globalization.CultureInfo.InvariantCulture));
                    w.WriteAttributeString("customWidth", "1");
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteStartElement("sheetData", NsMain);

            WriteRowStart(w, 1);
            for (int c = 0; c < columns.Count; c++) WriteCell(w, c, 1, columns[c].DisplayName, header: true);
            w.WriteEndElement();

            for (long i = 0; i < count; i++)
            {
                long idx = start + i;
                if ((idx & 4095) == 0) { ct.ThrowIfCancellationRequested(); if ((idx & 65535) == 0) progress?.Report(idx); }
                long row = rowSelector == null ? idx : rowSelector(idx);
                var span = doc.ReadRow(row).Span;
                long excelRow = i + 2;
                WriteRowStart(w, excelRow);
                for (int c = 0; c < columns.Count; c++)
                {
                    var v = FieldCodec.Decode(columns[c].Field, span);
                    if (v.IsOk && v.Number is NumericValue num && FitsExcel(num)) WriteNumberCell(w, c, excelRow, num.ToString(), numberStyle[c]);
                    else WriteCell(w, c, excelRow, v.Text, header: false);
                }
                w.WriteEndElement();
            }
            w.WriteEndElement(); // sheetData

            // 文字項目に数字だけが入っているときの「数値が文字列として保存されています」の緑の三角を出さない
            if (columns.Count > 0)
            {
                w.WriteStartElement("ignoredErrors", NsMain);
                w.WriteStartElement("ignoredError", NsMain);
                w.WriteAttributeString("sqref", "A1:" + ColumnName(columns.Count - 1) + (count + 1));
                w.WriteAttributeString("numberStoredAsText", "1");
                w.WriteEndElement();
                w.WriteEndElement();
            }
            w.WriteEndElement(); // worksheet
            w.WriteEndDocument();
        }

        private static void WriteRowStart(XmlWriter w, long row)
        {
            w.WriteStartElement("row", NsMain);
            w.WriteAttributeString("r", row.ToString());
        }

        /// <summary>Excel の数値は有効 15 桁まで。それを超える値は丸まるので文字列で書く。</summary>
        private static bool FitsExcel(NumericValue n) => System.Numerics.BigInteger.Abs(n.Unscaled).ToString().Length <= 15;

        private static void WriteNumberCell(XmlWriter w, int col, long row, string value, int style)
        {
            w.WriteStartElement("c", NsMain);
            w.WriteAttributeString("r", ColumnName(col) + row);
            w.WriteAttributeString("s", style.ToString());
            w.WriteElementString("v", NsMain, value);
            w.WriteEndElement();
        }

        private static void WriteCell(XmlWriter w, int col, long row, string text, bool header)
        {
            w.WriteStartElement("c", NsMain);
            w.WriteAttributeString("r", ColumnName(col) + row);
            w.WriteAttributeString("s", header ? "1" : "0");
            w.WriteAttributeString("t", "inlineStr");
            w.WriteStartElement("is", NsMain);
            w.WriteStartElement("t", NsMain);
            w.WriteAttributeString("xml", "space", null, "preserve");
            w.WriteString(Sanitize(text));
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndElement();
        }

        /// <summary>XML に入れられない制御文字・孤立サロゲートを「?」にする（長さは変えない）。</summary>
        internal static string Sanitize(string s)
        {
            int i = 0;
            for (; i < s.Length; i++) if (!IsXmlChar(s, i)) break;
            if (i == s.Length) return s;
            var sb = new StringBuilder(s);
            for (; i < sb.Length; i++)
            {
                char c = sb[i];
                if (char.IsHighSurrogate(c) && i + 1 < sb.Length && char.IsLowSurrogate(sb[i + 1])) { i++; continue; }
                if (!IsPlainXmlChar(c)) sb[i] = '?';
            }
            return sb.ToString();
        }

        private static bool IsXmlChar(string s, int i)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c)) return i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]);
            if (char.IsLowSurrogate(c)) return i > 0 && char.IsHighSurrogate(s[i - 1]);
            return IsPlainXmlChar(c);
        }

        private static bool IsPlainXmlChar(char c) =>
            c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD);

        internal static string ColumnName(int index)
        {
            var sb = new StringBuilder();
            for (int n = index + 1; n > 0; n = (n - 1) / 26) sb.Insert(0, (char)('A' + (n - 1) % 26));
            return sb.ToString();
        }

        /// <summary>列幅（文字数）：見出しと項目のバイト長の大きい方。日本語は 2 桁と数える。</summary>
        private static double[] ColumnWidths(IReadOnlyList<ColumnDef> columns)
        {
            var r = new double[columns.Count];
            for (int c = 0; c < columns.Count; c++)
            {
                int head = 0;
                foreach (var ch in columns[c].DisplayName) head += ch < 0x80 || (ch >= 0xFF61 && ch <= 0xFF9F) ? 1 : 2;
                int body = columns[c].Field.IsNumeric ? columns[c].Field.Digits + 2 : columns[c].Field.Length;
                r[c] = Math.Min(80, Math.Max(6, Math.Max(head, body)) + 2);
            }
            return r;
        }

        private static string SheetName(int index) => index == 0 ? "データ" : $"データ({index + 1})";

        private static string ContentTypes(int sheets)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= sheets; i++)
                sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            sb.Append("</Types>");
            return sb.ToString();
        }

        private static string Workbook(int sheets)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append($"<workbook xmlns=\"{NsMain}\" xmlns:r=\"{NsRel}\"><sheets>");
            for (int i = 0; i < sheets; i++)
                sb.Append($"<sheet name=\"{SheetName(i)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
            sb.Append("</sheets></workbook>");
            return sb.ToString();
        }

        private static string WorkbookRels(int sheets)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 0; i < sheets; i++)
                sb.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
            sb.Append($"<Relationship Id=\"rId{sheets + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        /// <summary>
        /// 数値項目の表示形式：PIC の桁数どおりに 0 を出す（9(5) →「00000」、9(5)V99 →「00000.00」）。
        /// 値は数値のままなので、計算や並べ替えはそのままできる。
        /// </summary>
        internal static string NumberFormat(FieldDef f)
        {
            int intDigits = Math.Max(1, f.Digits - f.Scale);
            var code = new string('0', intDigits);
            if (f.Scale > 0) code += "." + new string('0', f.Scale);
            return code;
        }

        /// <summary>styles.xml と、列ごとの数値セルの書式番号を作る。
        /// 書式 0：文字（「文字列」）、1：見出し（太字・灰色の背景）、2 以降：数値の表示形式ごと。</summary>
        private static (string Xml, int[] NumberStyle) BuildStyles(IReadOnlyList<ColumnDef> columns)
        {
            var formats = new List<string>();
            var numberStyle = new int[columns.Count];
            for (int c = 0; c < columns.Count; c++)
            {
                if (!columns[c].Field.IsNumeric) continue;
                var code = NumberFormat(columns[c].Field);
                int i = formats.IndexOf(code);
                if (i < 0) { i = formats.Count; formats.Add(code); }
                numberStyle[c] = 2 + i;
            }
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<styleSheet xmlns=\"" + NsMain + "\">");
            if (formats.Count > 0)
            {
                sb.Append($"<numFmts count=\"{formats.Count}\">");
                for (int i = 0; i < formats.Count; i++) sb.Append($"<numFmt numFmtId=\"{164 + i}\" formatCode=\"{formats[i]}\"/>");
                sb.Append("</numFmts>");
            }
            sb.Append("<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Meiryo UI\"/><family val=\"3\"/><charset val=\"128\"/></font>");
            sb.Append("<font><b/><sz val=\"11\"/><name val=\"Meiryo UI\"/><family val=\"3\"/><charset val=\"128\"/></font></fonts>");
            sb.Append("<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>");
            sb.Append("<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE7E6E6\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>");
            sb.Append("<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>");
            sb.Append("<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>");
            sb.Append($"<cellXfs count=\"{2 + formats.Count}\">");
            sb.Append("<xf numFmtId=\"49\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>");
            sb.Append("<xf numFmtId=\"49\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\"/>");
            for (int i = 0; i < formats.Count; i++)
                sb.Append($"<xf numFmtId=\"{164 + i}\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>");
            sb.Append("</cellXfs>");
            sb.Append("<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>");
            sb.Append("</styleSheet>");
            return (sb.ToString(), numberStyle);
        }

        private static void WriteText(ZipArchive zip, string name, string content)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Fastest);
            using var s = e.Open();
            var b = new UTF8Encoding(false).GetBytes(content);
            s.Write(b, 0, b.Length);
        }
    }
}
