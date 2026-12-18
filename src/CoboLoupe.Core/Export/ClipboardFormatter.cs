using System.Collections.Generic;
using System.Net;
using System.Text;

namespace CoboLoupe.Core.Export
{
    /// <summary>Excel にそのまま貼れるクリップボードの中身（TSV と CF_HTML）を作る。</summary>
    public static class ClipboardFormatter
    {
        /// <summary>この行数を超えるコピーは確認を出す。</summary>
        public const int ConfirmThresholdRows = 100_000;
        /// <summary>この行数を超えるコピーはしない（CSV 書き出しを案内する）。</summary>
        public const int MaxRows = 1_000_000;

        public static (string Tsv, string CfHtml) Build(IReadOnlyList<string>? headers, IEnumerable<IReadOnlyList<string>> rows)
        {
            var tsv = new StringBuilder();
            var html = new StringBuilder();
            html.Append("<table>");
            if (headers != null)
            {
                AppendTsvRow(tsv, headers);
                AppendHtmlRow(html, headers, "th");
            }
            foreach (var r in rows)
            {
                AppendTsvRow(tsv, r);
                AppendHtmlRow(html, r, "td");
            }
            html.Append("</table>");
            return (tsv.ToString(), WrapCfHtml(html.ToString()));
        }

        private static string CleanTsv(string v) => v.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        private static void AppendTsvRow(StringBuilder sb, IReadOnlyList<string> cells)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                if (i > 0) sb.Append('\t');
                sb.Append(CleanTsv(cells[i] ?? ""));
            }
            sb.Append("\r\n");
        }

        private static void AppendHtmlRow(StringBuilder sb, IReadOnlyList<string> cells, string tag)
        {
            sb.Append("<tr>");
            foreach (var c in cells)
            {
                // 文字列書式に指定して、先頭ゼロや長い数字を Excel に変換させない
                sb.Append('<').Append(tag).Append(" style=\"mso-number-format:'\\@'\">")
                  .Append(WebUtility.HtmlEncode(c ?? ""))
                  .Append("</").Append(tag).Append('>');
            }
            sb.Append("</tr>");
        }

        /// <summary>Windows の "HTML Format" に渡すバイト列（UTF-8、末尾 NUL）。オフセットは UTF-8 のバイト数で計算済み。</summary>
        public static byte[] ToCfHtmlBytes(string cfHtml)
        {
            var b = new byte[Encoding.UTF8.GetByteCount(cfHtml) + 1];
            Encoding.UTF8.GetBytes(cfHtml, 0, cfHtml.Length, b, 0);
            return b;
        }

        private static string WrapCfHtml(string fragment)
        {
            const string headerTemplate = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            const string pre = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
            const string post = "<!--EndFragment--></body></html>";
            int headerLen = Encoding.UTF8.GetByteCount(string.Format(headerTemplate, 0, 0, 0, 0));
            int startHtml = headerLen;
            int startFragment = startHtml + Encoding.UTF8.GetByteCount(pre);
            int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
            int endHtml = endFragment + Encoding.UTF8.GetByteCount(post);
            return string.Format(headerTemplate, startHtml, endHtml, startFragment, endFragment) + pre + fragment + post;
        }
    }
}
