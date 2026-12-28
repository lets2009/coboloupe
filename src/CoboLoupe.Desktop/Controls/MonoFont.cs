using System.Globalization;
using Avalonia.Media;

namespace CoboLoupe.Desktop.Controls;

/// <summary>
/// 等幅フォントの選択。桁位置を見るための道具なので、表と 16 進欄の既定は必ず等幅にする。
/// フォント名の有無ではなく実際の文字幅で確かめる（ない名前は別のフォントに黙って置き換わり、
/// 日本語 Windows では同じフォントが日本語名で登録されていることもあるため）。
/// </summary>
public static class MonoFont
{
    // 上から順に試す。前半は半角と全角の幅がちょうど 1:2 になる日本語の等幅フォント。
    private static readonly string[] Candidates =
    {
        "BIZ UDGothic", "BIZ UDゴシック", "MS Gothic", "ＭＳ ゴシック",
        "Osaka-Mono", "Noto Sans Mono CJK JP", "IPAGothic", "TakaoGothic", "VL Gothic",
        "Menlo", "Consolas", "DejaVu Sans Mono", "Liberation Mono", "Courier New",
    };

    // 欧文だけの等幅フォントになったときに、日本語を補うフォント
    private const string JapaneseFallback = "Hiragino Sans, Hiragino Kaku Gothic ProN, Yu Gothic, Noto Sans CJK JP, Noto Sans JP";

    private static FontFamily? _default;

    /// <summary>この環境で使う等幅フォント。</summary>
    public static FontFamily Default => _default ??= Find();

    private static FontFamily Find()
    {
        var mono = Candidates.Where(n => IsMonospaced(new FontFamily(n))).ToList();
        var best = mono.FirstOrDefault(n => IsHalfFull(new FontFamily(n))) ?? mono.FirstOrDefault();
        return new FontFamily(best != null ? best + ", " + JapaneseFallback : string.Join(", ", Candidates));
    }

    /// <summary>英数字と記号の幅がすべて同じか。</summary>
    public static bool IsMonospaced(FontFamily family)
    {
        double w = Measure(family, "0000000000", 100);
        return new[] { "iiiiiiiiii", "WWWWWWWWWW", "1111111111", "..........", "          " }.All(s => Same(Measure(family, s, 100), w));
    }

    /// <summary>全角 1 文字が半角 2 文字と同じ幅か（漢字・かな・半角カナ）。</summary>
    private static bool IsHalfFull(FontFamily family)
    {
        double w = Measure(family, "0000000000", 100);
        return new[] { "山田太郎様", "あいうえお", "ｱｲｳｴｵｶｷｸｹｺ" }.All(s => Same(Measure(family, s, 100), w));
    }

    private static bool Same(double a, double b) => Math.Abs(a - b) < 1;

    public static double Measure(FontFamily family, string text, double size) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family), size, Brushes.Black)
            .WidthIncludingTrailingWhitespace;
}
