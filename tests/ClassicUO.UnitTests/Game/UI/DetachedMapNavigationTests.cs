using ClassicUO.Game;
using ClassicUO.Game.UI.MyraWindows;
using ClassicUO.Input;
using Xunit;
using static SDL3.SDL;

namespace ClassicUO.UnitTests.Game.UI;

public class DetachedMapNavigationTests
{
    [Theory]
    [InlineData(0, 0, 2, 2, true)] // ordinary step
    [InlineData(0, 0, 2, 6, true)] // bridge or stair with a low entry
    [InlineData(6, 10, 12, 12, true)] // next step from the upper edge of a stair
    [InlineData(0, 0, 12, 12, false)] // upper floor with no stair
    [InlineData(24, 24, 0, 0, false)] // drop beyond a full floor
    public void MapRoutesRespectSurfaceEntryAndExitHeights(int from, int exit, int entry, int surface, bool expected)
    {
        Assert.Equal(expected, WorldMapPathfinder.CanChangeElevation(from, exit, entry, surface));
    }

    [Fact]
    public void ClickButtonRemainsUsableOnItsReleaseEvent()
        => Assert.True(DetachedWorldMapWindow.IsMapMouseBindingHeld(MouseButtonType.Left, (byte)MouseButtonType.Left, 0));

    [Fact]
    public void OtherMouseButtonsNeedToBeHeld()
    {
        const byte click = (byte)MouseButtonType.Left;
        Assert.True(DetachedWorldMapWindow.IsMapMouseBindingHeld(MouseButtonType.XButton1, click, SDL_MouseButtonFlags.SDL_BUTTON_X1MASK));
        Assert.False(DetachedWorldMapWindow.IsMapMouseBindingHeld(MouseButtonType.XButton1, click, SDL_MouseButtonFlags.SDL_BUTTON_X2MASK));
    }

    [Fact]
    public void PendingRouteCannotStartAfterTheWalkerIsStopped()
    {
        var pathfinder = new Pathfinder(null);
        int version = pathfinder.AutoWalkVersion;

        Assert.True(pathfinder.CanApplyComputedPath(version, append: false, stillAtStart: true));
        Assert.False(pathfinder.CanApplyComputedPath(version, append: false, stillAtStart: false));
        Assert.False(pathfinder.CanApplyComputedPath(version, append: true, stillAtStart: true));

        pathfinder.StopAutoWalk();

        Assert.False(pathfinder.CanApplyComputedPath(version, append: false, stillAtStart: true));
        Assert.False(pathfinder.CanApplyComputedPath(version, append: true, stillAtStart: true));
    }
}
