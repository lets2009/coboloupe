using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace CoboLoupe.Desktop.Dialogs;

public enum MessageButtons { Ok, OkCancel, YesNo }

/// <summary>メッセージボックス（OK・OK／キャンセル・はい／いいえ）。</summary>
public sealed class MessageDialog : Window
{
    private bool _result;

    private MessageDialog(string text, string title, MessageButtons buttons)
    {
        Title = title;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = 320;
        MaxWidth = 720;

        var body = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        Button Make(string label, bool value, bool isDefault, bool isCancel)
        {
            var b = new Button { Content = label, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel };
            b.Click += (_, _) => { _result = value; Close(); };
            bar.Children.Add(b);
            return b;
        }
        Button first;
        switch (buttons)
        {
            case MessageButtons.OkCancel: first = Make("OK", true, true, false); Make("キャンセル", false, false, true); break;
            case MessageButtons.YesNo: first = Make("はい", true, true, false); Make("いいえ", false, false, true); break;
            default: first = Make("OK", true, true, true); break;
        }
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(body);
        root.Children.Add(bar);
        Content = root;
        Opened += (_, _) => first.Focus();
    }

    /// <summary>表示して閉じるまで待つ。OK／はい なら true。</summary>
    public static async Task<bool> Show(Window? owner, string text, string title, MessageButtons buttons = MessageButtons.Ok)
    {
        var dlg = new MessageDialog(text, title, buttons);
        if (owner != null && owner.IsVisible) await dlg.ShowDialog(owner);
        else
        {
            var tcs = new TaskCompletionSource();
            dlg.Closed += (_, _) => tcs.TrySetResult();
            dlg.Show();
            await tcs.Task;
        }
        return dlg._result;
    }
}
