using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace CoboLoupe.Desktop.Controls;

/// <summary>選択レコードの 16 進ダンプ。選択セルのバイト範囲を強調する（文字は選んでコピーできる）。</summary>
public sealed class HexPane : DockPanel
{
    private readonly TextBlock _caption = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly SelectableTextBlock _box = new() { Margin = new Thickness(10, 6), TextWrapping = TextWrapping.NoWrap };
    private readonly ScrollViewer _scroll;
    private const int BytesPerLine = 16;
    private const double LineSpacing = 1.4;
    private static readonly IBrush Highlight = Look.HexHighlight;

    public HexPane()
    {
        var head = Look.HeaderStrip(_caption);
        SetDock(head, Dock.Top);
        Children.Add(head);
        _scroll = new ScrollViewer
        {
            Content = _box,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Background = Brushes.White,
        };
        Children.Add(_scroll);
        SetMonoFont(MonoFont.Default, 12);
    }

    public void SetMonoFont(FontFamily family, double size)
    {
        _box.FontFamily = family;
        _box.FontSize = size;
        _box.LineHeight = size * LineSpacing;
    }

    public void Clear(string caption = "")
    {
        _caption.Text = caption;
        _box.Inlines = new InlineCollection();
        _box.Text = "";
    }

    public void Show(ReadOnlySpan<byte> record, int highlightOffset, int highlightLength, string caption)
    {
        _caption.Text = caption;
        int hlEnd = highlightLength > 0 ? highlightOffset + highlightLength : -1;
        bool IsHl(int b) => b >= highlightOffset && b < hlEnd;

        var inlines = new InlineCollection();
        var sb = new StringBuilder();
        bool curHl = false;
        void Put(string s, bool hl)
        {
            if (hl != curHl && sb.Length > 0)
            {
                var run = new Run(sb.ToString());
                if (curHl) run.Background = Highlight;
                inlines.Add(run);
                sb.Clear();
            }
            curHl = hl;
            sb.Append(s);
        }

        int digits = record.Length > 0xFFFF ? 6 : 4;
        var head = new StringBuilder();
        head.Append(new string(' ', digits)).Append("  ");
        for (int i = 0; i < BytesPerLine; i++) head.Append(i.ToString("X2")).Append(' ');
        head.Append(" 文字\n");
        Put(head.ToString(), false);
        for (int off = 0; off < record.Length; off += BytesPerLine)
        {
            Put(off.ToString("X" + digits) + "  ", false);
            int n = Math.Min(BytesPerLine, record.Length - off);
            for (int i = 0; i < BytesPerLine; i++)
            {
                if (i < n)
                {
                    Put(record[off + i].ToString("X2"), IsHl(off + i));
                    Put(" ", false);
                }
                else Put("   ", false);
            }
            Put(" ", false);
            for (int i = 0; i < BytesPerLine; i++)
            {
                if (i < n)
                {
                    byte b = record[off + i];
                    Put((b >= 0x20 && b < 0x7F ? (char)b : '.').ToString(), IsHl(off + i));
                }
                else Put(" ", false);
            }
            Put("\n", false);
        }
        Put("", !curHl); // 残りを出す
        _box.Inlines = inlines;

        if (highlightLength > 0)
        {
            int firstLine = highlightOffset / BytesPerLine + 1; // 見出し行の分
            double lh = _box.FontSize * LineSpacing;
            _scroll.Offset = new Vector(0, Math.Max(0, firstLine * lh - lh * 2));
        }
        else _scroll.Offset = default;
    }
}
