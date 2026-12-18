using System.Text;
using CoboLoupe.Core.Text;

namespace CoboLoupe.App.Controls;

/// <summary>選択レコードの 16 進ダンプ。選択セルのバイト範囲を強調する。</summary>
public sealed class HexPane : UserControl
{
    private readonly Label _caption = new() { Dock = DockStyle.Top, AutoSize = false, Height = 22, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) };
    private readonly RichTextBox _box = new() { Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, BorderStyle = BorderStyle.None, BackColor = SystemColors.Window, DetectUrls = false };
    private const int BytesPerLine = 16;

    public HexPane()
    {
        Controls.Add(_box);
        Controls.Add(_caption);
        SetMonoFont(new Font("BIZ UDGothic", 9f));
    }

    public void SetMonoFont(Font f)
    {
        _box.Font = f;
    }

    public void Clear(string caption = "")
    {
        _caption.Text = caption;
        _box.Clear();
    }

    public void Show(ReadOnlySpan<byte> record, int highlightOffset, int highlightLength, string caption)
    {
        _caption.Text = caption;
        var sb = new StringBuilder();
        int digits = record.Length > 0xFFFF ? 6 : 4;
        sb.Append(new string(' ', digits)).Append("  ");
        for (int i = 0; i < BytesPerLine; i++) sb.Append(i.ToString("X2")).Append(' ');
        sb.Append(' ').Append("文字").Append('\n');
        int headerLen = sb.Length;
        int lineLen = digits + 2 + BytesPerLine * 3 + 1 + BytesPerLine + 1;
        for (int off = 0; off < record.Length; off += BytesPerLine)
        {
            sb.Append(off.ToString("X" + digits)).Append("  ");
            int n = Math.Min(BytesPerLine, record.Length - off);
            for (int i = 0; i < BytesPerLine; i++)
                sb.Append(i < n ? record[off + i].ToString("X2") + " " : "   ");
            sb.Append(' ');
            for (int i = 0; i < BytesPerLine; i++)
            {
                if (i < n)
                {
                    byte b = record[off + i];
                    sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
                }
                else sb.Append(' ');
            }
            sb.Append('\n');
        }
        _box.SuspendLayout();
        _box.Text = sb.ToString();
        _box.SelectAll();
        _box.SelectionBackColor = _box.BackColor;
        if (highlightLength > 0)
        {
            var hl = Color.FromArgb(255, 225, 140);
            for (int b = highlightOffset; b < highlightOffset + highlightLength && b < record.Length; b++)
            {
                int line = b / BytesPerLine, col = b % BytesPerLine;
                int lineStart = headerLen + line * lineLen;
                _box.Select(lineStart + digits + 2 + col * 3, 2);
                _box.SelectionBackColor = hl;
                _box.Select(lineStart + digits + 2 + BytesPerLine * 3 + 1 + col, 1);
                _box.SelectionBackColor = hl;
            }
            int firstLine = highlightOffset / BytesPerLine;
            _box.Select(headerLen + firstLine * lineLen, 0);
            _box.ScrollToCaret();
        }
        else _box.Select(0, 0);
        _box.ResumeLayout();
    }
}
