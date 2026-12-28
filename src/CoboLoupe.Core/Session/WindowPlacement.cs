using System;

namespace CoboLoupe.Core.Session
{
    /// <summary>ウィンドウを画面に収める計算（タイトルバーの × が画面の外に出ると閉じられなくなるため）。</summary>
    public static class WindowPlacement
    {
        /// <summary>枠を含むウィンドウの範囲を、作業領域（タスクバーを除いた画面）に収める。</summary>
        /// <param name="canShrink">false なら大きさは変えず、右上（×）が見える位置に置く。</param>
        public static (int X, int Y, int Width, int Height) Fit(
            (int X, int Y, int Width, int Height) window, (int X, int Y, int Width, int Height) area, bool canShrink)
        {
            int w = canShrink ? Math.Min(window.Width, area.Width) : window.Width;
            int h = canShrink ? Math.Min(window.Height, area.Height) : window.Height;
            int x = Math.Min(Math.Max(window.X, area.X), area.X + area.Width - w);
            int y = Math.Max(Math.Min(window.Y, area.Y + area.Height - h), area.Y);
            return (x, y, w, h);
        }
    }
}
