using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CoboLoupe.Desktop.Controls;

namespace CoboLoupe.Desktop.Dialogs;

/// <summary>表のフォント（名前と大きさ）を選ぶ。大きさはポイント（v1 の設定ファイルと同じ単位）。</summary>
public sealed class FontDialog : Window
{
    private readonly ComboBox _name = new() { Width = 300 };
    private readonly NumericUpDown _size = new() { Minimum = 6, Maximum = 36, Increment = 0.5m, Width = 130, FormatString = "0.#" };
    private readonly TextBlock _preview = new() { Text = "コボルーペ ｺﾎﾞﾙｰﾍﾟ 0123456789 ABCabc", Margin = new Thickness(0, 8), MinHeight = 40 };
    private bool _ok;

    private const string DefaultItem = "（既定の等幅フォント）";

    /// <summary>選んだフォント。null なら既定の等幅フォント。</summary>
    public string? FontName => _name.SelectedItem is string s && s != DefaultItem ? s : null;
    public float FontSizePt => (float)(_size.Value ?? 9);

    public FontDialog(string? current, float sizePt)
    {
        Title = "フォント";
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var names = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().OrderBy(n => n, StringComparer.CurrentCulture).Prepend(DefaultItem).ToList();
        _name.ItemsSource = names;
        _name.SelectedItem = current != null && names.Contains(current) ? current : DefaultItem;
        _size.Value = (decimal)Math.Max(6, Math.Min(36, sizePt));

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), RowSpacing = 6, ColumnSpacing = 8, Margin = new Thickness(16) };
        void Put(Control c, int col, int row) { Grid.SetColumn(c, col); Grid.SetRow(c, row); g.Children.Add(c); }
        Put(new TextBlock { Text = "フォント", VerticalAlignment = VerticalAlignment.Center }, 0, 0); Put(_name, 1, 0);
        Put(new TextBlock { Text = "大きさ（pt）", VerticalAlignment = VerticalAlignment.Center }, 0, 1); Put(_size, 1, 1);
        Put(_preview, 1, 2);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        Put(buttons, 1, 3);
        Content = g;

        void Preview()
        {
            _preview.FontFamily = FontName is { } name ? new FontFamily(name) : MonoFont.Default;
            _preview.FontSize = PtToPx(FontSizePt);
        }
        _name.SelectionChanged += (_, _) => Preview();
        _size.ValueChanged += (_, _) => Preview();
        Preview();
        ok.Click += (_, _) => { _ok = true; Close(); };
        cancel.Click += (_, _) => Close();
    }

    public static double PtToPx(float pt) => pt * 96.0 / 72.0;

    public async Task<bool> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        return _ok;
    }
}
