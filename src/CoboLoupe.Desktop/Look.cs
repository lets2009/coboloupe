using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace CoboLoupe.Desktop;

/// <summary>画面の見た目（色・余白・部品の形）。基調の色はアプリのアイコンと同じ紺。</summary>
internal static class Look
{
    private static IBrush B(string hex) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(hex));

    // ---- 色 ----
    public static readonly Color AccentColor = Color.Parse("#1E50A0");
    public static readonly IBrush Accent = B("#1E50A0");
    public static readonly IBrush AccentHover = B("#2A62BC");
    public static readonly IBrush AccentPressed = B("#173F80");
    public static readonly IBrush AccentSoft = B("#E3ECF9");
    public static readonly IBrush AppBack = B("#EDF0F5");
    public static readonly IBrush PanelBack = B("#FFFFFF");
    public static readonly IBrush HeaderBack = B("#F6F8FB");
    public static readonly IBrush Line = B("#D9DFE8");
    public static readonly IBrush GridLine = B("#E6EAF0");
    public static readonly IBrush Zebra = B("#F8FAFD");
    public static readonly IBrush ControlLine = B("#C3CBD8");
    public static readonly IBrush Text = B("#1D2433");
    public static readonly IBrush Sub = B("#5A6577");
    public static readonly IBrush Disabled = B("#A3ACBA");
    public static readonly IBrush Error = B("#B3261E");
    public static readonly IBrush Warning = B("#A85400");
    // 表のセル
    public static readonly IBrush CellSelected = B("#D3E3FA");
    public static readonly IBrush CellError = B("#FBDCDA");
    public static readonly IBrush CellEdited = B("#FFF3C4");
    public static readonly IBrush CellDiff = B("#FFE58F");
    public static readonly IBrush CellAdded = B("#D8F0DC");
    public static readonly IBrush CellDeleted = B("#F9DAD9");
    public static readonly IBrush RowMark = B("#FFCB80");
    public static readonly IBrush HexHighlight = B("#FFE08A");

    private const string UiFonts = "BIZ UDPGothic, Yu Gothic UI, Meiryo UI, Hiragino Sans, Noto Sans CJK JP, Noto Sans JP";

    /// <summary>標準のテーマに色と形を重ねる。</summary>
    public static void Apply(Application app)
    {
        var fluent = new FluentTheme { DensityStyle = DensityStyle.Compact };
        fluent.Palettes[ThemeVariant.Light] = new ColorPaletteResources { Accent = AccentColor, RegionColor = Colors.White };
        app.Styles.Add(fluent);

        var r = app.Resources;
        void Set(object value, params string[] keys) { foreach (var k in keys) r[k] = value; }
        Set(13.0, "ControlContentThemeFontSize");
        Set(new CornerRadius(5), "ControlCornerRadius");
        Set(new CornerRadius(8), "OverlayCornerRadius");
        // ボタン：白地に細い枠
        Set(PanelBack, "ButtonBackground");
        Set(B("#F1F5FB"), "ButtonBackgroundPointerOver");
        Set(AccentSoft, "ButtonBackgroundPressed");
        Set(B("#F3F5F8"), "ButtonBackgroundDisabled");
        Set(ControlLine, "ButtonBorderBrush", "ComboBoxBorderBrush", "TextControlBorderBrush");
        Set(B("#8FA3C4"), "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed", "TextControlBorderBrushPointerOver");
        Set(Line, "ButtonBorderBrushDisabled", "ComboBoxBorderBrushDisabled", "TextControlBorderBrushDisabled");
        Set(Text, "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed");
        Set(Disabled, "ButtonForegroundDisabled");
        // 主なボタン：基調色
        Set(Accent, "AccentButtonBackground", "AccentButtonBorderBrush");
        Set(AccentHover, "AccentButtonBackgroundPointerOver", "AccentButtonBorderBrushPointerOver");
        Set(AccentPressed, "AccentButtonBackgroundPressed", "AccentButtonBorderBrushPressed");
        Set(B("#C9D2E0"), "AccentButtonBackgroundDisabled", "AccentButtonBorderBrushDisabled");
        Set(Brushes.White, "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed", "AccentButtonForegroundDisabled");
        Set(Accent, "TextControlBorderBrushFocused");
        Set(PanelBack, "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "ComboBoxBackground", "ComboBoxBackgroundPointerOver");

        // 選択中・マウスを乗せた項目：薄い紺に濃い文字
        Set(CellSelected, "TreeViewItemBackgroundSelected", "ComboBoxItemBackgroundSelected", "ComboBoxItemBackgroundSelectedUnfocused");
        Set(AccentSoft, "TreeViewItemBackgroundSelectedPointerOver", "TreeViewItemBackgroundSelectedPressed", "ComboBoxItemBackgroundSelectedPointerOver", "ComboBoxItemBackgroundSelectedPressed");
        Set(Text, "TreeViewItemForegroundSelected", "TreeViewItemForegroundSelectedPointerOver", "TreeViewItemForegroundSelectedPressed",
            "ComboBoxItemForegroundSelected", "ComboBoxItemForegroundSelectedUnfocused", "ComboBoxItemForegroundSelectedPointerOver", "ComboBoxItemForegroundSelectedPressed");
        // スクロールバー：細めの色で、溝は目立たせない
        Set(Brushes.Transparent, "ScrollBarTrackFill", "ScrollBarTrackFillPointerOver", "ScrollBarTrackStroke", "ScrollBarTrackStrokePointerOver", "ScrollBarBackground",
            "ScrollBarBackgroundPointerOver", "ScrollBarButtonBackground");
        Set(B("#C2CAD6"), "ScrollBarPanningThumbBackground", "ScrollBarThumbBackgroundColor", "ScrollBarThumbFill");
        Set(B("#9AA6B8"), "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed");

        void Style(Func<Selector?, Selector> selector, params (AvaloniaProperty Property, object Value)[] setters)
        {
            var s = new Style(selector);
            foreach (var (p, v) in setters) s.Setters.Add(new Setter(p, v));
            app.Styles.Add(s);
        }
        // 文字を出す部品すべての既定。表と 16 進欄は等幅フォントを別に指定している
        Style(x => x.Is<Window>(), (Avalonia.Controls.Primitives.TemplatedControl.FontFamilyProperty, new FontFamily(UiFonts)),
            (Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, 13.0), (Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, Text));
        Style(x => x.OfType<Button>(), (Button.BorderThicknessProperty, new Thickness(1)), (Button.PaddingProperty, new Thickness(12, 5)),
            (Button.MinHeightProperty, 28.0), (Button.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        Style(x => x.OfType<Button>().Class("icon"), (Button.PaddingProperty, new Thickness(0)), (Button.WidthProperty, 28.0),
            (Button.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
        Style(x => x.OfType<ComboBox>(), (ComboBox.MinHeightProperty, 28.0), (ComboBox.PaddingProperty, new Thickness(10, 3, 0, 3)), (ComboBox.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        Style(x => x.OfType<TextBox>(), (TextBox.MinHeightProperty, 28.0), (TextBox.PaddingProperty, new Thickness(9, 4)), (TextBox.SelectionBrushProperty, B("#B5CFF5")), (TextBox.SelectionForegroundBrushProperty, Text), (TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        Style(x => x.OfType<NumericUpDown>(), (NumericUpDown.MinHeightProperty, 28.0), (NumericUpDown.PaddingProperty, new Thickness(9, 4)), (NumericUpDown.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        Style(x => x.OfType<TextBlock>(), (TextBlock.LineHeightProperty, 19.0));
        Style(x => x.OfType<GridSplitter>(), (GridSplitter.BackgroundProperty, Brushes.Transparent));
        Style(x => x.OfType<TextBlock>().Class("sub"), (TextBlock.ForegroundProperty, Sub));
        Style(x => x.OfType<TextBlock>().Class("title"), (TextBlock.FontWeightProperty, FontWeight.SemiBold), (TextBlock.ForegroundProperty, Text),
            (TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));

        // ダイアログの既定のボタン（Enter で押されるもの）を基調色にする
        Button.IsDefaultProperty.Changed.AddClassHandler<Button>((b, _) => b.Classes.Set("accent", b.IsDefault));
    }

    // ---- 部品 ----

    /// <summary>枠と角丸の付いた白い区画。</summary>
    public static Border Card(Control child) => new()
    {
        Child = child, Background = PanelBack, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true,
    };

    /// <summary>区画の見出しの帯。</summary>
    public static Border HeaderStrip(Control child) => new()
    {
        Child = child, Background = HeaderBack, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 5),
    };

    public static Border Separator() => new() { Width = 1, Height = 20, Background = Line, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>アイコンと文字のボタンの中身。アイコンの色は文字の色に合わせる。</summary>
    public static Control IconText(string icon, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(Icon(icon));
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    /// <summary>16×16 の線のアイコン。</summary>
    public static Control Icon(string data)
    {
        var p = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), Width = 16, Height = 16, StrokeThickness = 1.4, Stretch = Stretch.None,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center,
        };
        p.Bind(Shape.StrokeProperty, p.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
        return p;
    }

    public const string IconOpen = "M1.7,12.8 V3.4 H6 L7.6,5.2 H13.3 V7.2 M1.7,12.8 L4,7.2 H15 L12.8,12.8 Z";
    public const string IconSave = "M8,1.8 V10 M4.8,7 L8,10.2 L11.2,7 M2,11 V14 H14 V11";
    public const string IconTable = "M2,2.5 H14 V13.5 H2 Z M2,6.2 H14 M2,9.8 H14 M6.4,2.5 V13.5";
    public const string IconFilter = "M1.8,2.8 H14.2 L9.6,8.4 V13.2 L6.4,11.6 V8.4 Z";
    public const string IconAdd = "M8,3 V13 M3,8 H13";
    public const string IconRemove = "M4,4 L12,12 M12,4 L4,12";
}
