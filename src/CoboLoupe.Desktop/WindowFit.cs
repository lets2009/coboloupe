using Avalonia;
using Avalonia.Controls;
using CoboLoupe.Core.Session;

namespace CoboLoupe.Desktop;

/// <summary>開いたウィンドウを画面の中に収める。</summary>
internal static class WindowFit
{
    /// <summary>今の位置と大きさのまま、はみ出した分だけ直す。</summary>
    public static void KeepOnScreen(Window w)
    {
        double scale = w.RenderScaling <= 0 ? 1 : w.RenderScaling;
        Place(w, new PixelRect(w.Position, PixelSize.FromSize(w.ClientSize, scale)));
    }

    /// <summary>指定した位置と大きさ（中身の大きさ。ピクセル）に置く。画面からはみ出すなら収める。</summary>
    public static void Place(Window w, PixelRect rect)
    {
        static long Overlap(PixelRect a, PixelRect b) { var i = a.Intersect(b); return i.Width <= 0 || i.Height <= 0 ? 0 : (long)i.Width * i.Height; }
        var screen = w.Screens.All.Where(s => Overlap(s.WorkingArea, rect) > 0).MaxBy(s => Overlap(s.WorkingArea, rect)) ?? w.Screens.Primary;
        if (screen == null || w.WindowState != WindowState.Normal) return;

        double scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        // 枠とタイトルバーの分。まだ分からない環境ではタイトルバーの高さを見込む
        var frame = w.FrameSize is { } f && f.Height > w.ClientSize.Height
            ? new Size(Math.Max(0, f.Width - w.ClientSize.Width), f.Height - w.ClientSize.Height)
            : new Size(0, 32);
        int fw = (int)Math.Ceiling(frame.Width * scale), fh = (int)Math.Ceiling(frame.Height * scale);

        var a = screen.WorkingArea;
        bool canShrink = w.CanResize && w.SizeToContent == SizeToContent.Manual;
        var (x, y, width, height) = WindowPlacement.Fit((rect.X, rect.Y, rect.Width + fw, rect.Height + fh), (a.X, a.Y, a.Width, a.Height), canShrink);

        if (w.Position != new PixelPoint(x, y)) w.Position = new PixelPoint(x, y);
        if (!canShrink) return;
        w.Width = (width - fw) / scale;
        w.Height = (height - fh) / scale;
    }
}
