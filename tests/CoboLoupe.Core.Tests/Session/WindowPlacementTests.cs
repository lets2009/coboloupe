using CoboLoupe.Core.Session;

namespace CoboLoupe.Core.Tests.Session;

public class WindowPlacementTests
{
    private static readonly (int, int, int, int) Small = (0, 0, 1280, 680); // タスクバーを除いた範囲

    [Fact] public void InsideArea_IsUnchanged() =>
        Assert.Equal((100, 50, 800, 600), WindowPlacement.Fit((100, 50, 800, 600), Small, true));

    [Fact] public void TallerThanArea_ShrinksAndShowsTitleBar() =>
        Assert.Equal((0, 0, 1280, 680), WindowPlacement.Fit((-8, -70, 1296, 859), Small, true));

    [Fact] public void OffTheTop_MovesDown() =>
        Assert.Equal((100, 0, 800, 600), WindowPlacement.Fit((100, -40, 800, 600), Small, true));

    [Fact] public void OffTheRightAndBottom_MovesBack() =>
        Assert.Equal((480, 80, 800, 600), WindowPlacement.Fit((1000, 500, 800, 600), Small, true));

    [Fact] public void SecondScreen_WithNegativeOrigin() =>
        Assert.Equal((-1920, 0, 1920, 1040), WindowPlacement.Fit((-2000, -30, 2000, 1200), (-1920, 0, 1920, 1040), true));

    [Fact] public void FixedSizeWindow_KeepsSize_AndTopLeftStaysVisible() =>
        Assert.Equal((100, 0, 500, 900), WindowPlacement.Fit((100, -110, 500, 900), Small, false));

    [Fact] public void FixedSizeWindow_WiderThanArea_KeepsCloseButtonVisible() =>
        Assert.Equal((-120, 0, 1400, 300), WindowPlacement.Fit((-60, 0, 1400, 300), Small, false));
}
