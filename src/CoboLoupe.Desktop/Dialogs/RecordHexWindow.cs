using Avalonia.Controls;
using Avalonia.Media;
using CoboLoupe.Desktop.Controls;

namespace CoboLoupe.Desktop.Dialogs;

/// <summary>1 レコード全体の 16 進表示（右クリック「このレコードを 16 進で表示」）。</summary>
public sealed class RecordHexWindow : Window
{
    public RecordHexWindow(long docRow, byte[] record, string text, int hlOffset, int hlLength, FontFamily mono, double size)
    {
        Title = $"レコード {docRow + 1:N0} の 16 進表示";
        Width = 820; Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var pane = new HexPane();
        pane.SetMonoFont(mono, size);
        Content = pane;
        Opened += (_, _) => pane.Show(record, text, hlOffset, hlLength, $"{record.Length} バイト");
    }
}
