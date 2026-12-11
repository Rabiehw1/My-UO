#nullable enable

using System.Linq;
using System.Threading;
using ClassicUO.Assets;
using ClassicUO.Game;
using ClassicUO.Game.Data;
using Microsoft.Xna.Framework;
using Xunit;

namespace ClassicUO.UnitTests.Game.UI;

public class BoatNavigationCommandsTests
{
    [Theory]
    [InlineData(Direction.North, 0, -1, "one forward")]
    [InlineData(Direction.North, 1, 0, "one right")]
    [InlineData(Direction.North, 0, 1, "one back")]
    [InlineData(Direction.North, -1, 0, "one left")]
    [InlineData(Direction.East, 0, -1, "one left")]
    [InlineData(Direction.South, 0, -1, "one back")]
    [InlineData(Direction.West, 0, -1, "one right")]
    [InlineData(Direction.North, 0, 0, null)]
    [InlineData(Direction.North, 1, 1, null)]
    [InlineData(Direction.North, 2, 0, null)]
    [InlineData(Direction.Right, 0, -1, null)]
    public void ConvertsOneTileToACommandRelativeToTheBow(Direction facing, int x, int y, string? expected)
        => Assert.Equal(expected, BoatNavigationCommands.GetStep(facing, new Point(x, y)));

    [Theory]
    [InlineData(Direction.North, 0, -1, "forward")]
    [InlineData(Direction.North, -1, -1, "forward left")]
    [InlineData(Direction.North, -1, 1, "back left")]
    [InlineData(Direction.North, 1, 1, "back right")]
    [InlineData(Direction.East, 1, -1, "forward left")]
    [InlineData(Direction.South, 1, 1, "forward left")]
    [InlineData(Direction.West, 1, 1, "back left")]
    public void CruisesWithCardinalAndDiagonalCommands(Direction facing, int x, int y, string expected)
        => Assert.Equal(expected, BoatNavigationCommands.GetStep(facing, new Point(x, y), continuous: true));

    [Fact]
    public void CruiseBrakesAtTheTenTileBoundaryAndAcceptsInFlightUpdates()
    {
        var route = Enumerable.Range(1, 30).Select(x => new Point(x, 0)).ToArray();
        Assert.Equal((30, 20), BoatNavigationCommands.GetCruiseLeg(route, 0, Point.Zero, route[^1]));
        Assert.Equal((20, 20), BoatNavigationCommands.GetCruiseLeg(route, 20, route[19], route[^1]));
        Assert.Equal(21, BoatNavigationCommands.FindProgress(route, 18, 30, new Point(21, 0)));
    }

    [Fact]
    public void CruiseCannotSkipAroundACorner()
    {
        Point[] route = [new(1, 1), new(2, 2), new(3, 3), new(4, 4), new(5, 4)];
        Assert.Equal((4, 4), BoatNavigationCommands.GetCruiseLeg(route, 0, Point.Zero, new Point(30, 30)));
        Assert.Equal(3, BoatNavigationCommands.FindProgress(route, 0, 4, new Point(3, 3)));
        Assert.Equal(-1, BoatNavigationCommands.FindProgress(route, 0, 4, new Point(5, 4)));
    }

    [Fact]
    public void OpenWaterRouteUsesDiagonalsOutsideThePrecisionRange()
    {
        var goal = new Point(24, 24);
        var route = BoatRoutePlanner.FindRoute(Point.Zero, goal, _ => true, CancellationToken.None);
        Assert.NotNull(route);
        Assert.Equal(new Point(1, 1), route[0]);
        Assert.Equal(goal, route[^1]);

        Point previous = Point.Zero;
        foreach (Point step in route)
        {
            if (BoatNavigationCommands.InPrecisionRange(step, goal))
                Assert.True(step.X == previous.X || step.Y == previous.Y);
            previous = step;
        }
    }

    [Fact]
    public void DiagonalDoesNotCutAcrossAnObstructedFlank()
    {
        Point blocked = new(1, 0);
        var route = BoatRoutePlanner.FindRoute(Point.Zero, new Point(24, 24),
            p => p != blocked, CancellationToken.None);
        Assert.NotNull(route);
        Assert.Equal(new Point(0, 1), route[0]);
    }

    [Theory]
    [InlineData(0x00, Direction.North)]
    [InlineData(0x05, Direction.East)]
    [InlineData(0x16, Direction.South)]
    [InlineData(0x17, Direction.West)]
    public void ReadsTheFacingOfAClassicBoat(ushort graphic, Direction expected)
    {
        Direction? facing = BoatNavigationCommands.GetBoatFacing(graphic, []);
        Assert.Equal(expected, facing);
    }

    [Fact]
    public void RecognizesClassicDeckPositionsOmittedFromRenderedSurfaces()
    {
        // Hull 0x10 (large ship, north) from the classic multi and tiledata files.
        MultiInfo[] parts =
        [
            new() { ID = 0x3EAC, X = 0, Y = 0, IsVisible = false },  // deck drawn by the root item
            new() { ID = 0x3EAE, X = 0, Y = -5, IsVisible = false }, // hatch drawn separately
            new() { ID = 0x3EAA, X = 0, Y = 5, IsVisible = true },   // stern deck lacks Surface
            new() { ID = 0x3EAC, X = 1, Y = 1, IsVisible = true },
            new() { ID = 0x3EDD, X = 0, Y = -1, IsVisible = true }  // mast
        ];
        var tiles = new StaticTiles[0x3EDE];
        tiles[0x3EAC] = tiles[0x3EAE] = new StaticTiles { Flags = TileFlag.Surface, Height = 3 };
        tiles[0x3EAA].Height = 3;

        Assert.True(BoatNavigationCommands.IsOnBoatDeck(parts, tiles, 0, 0, 3));
        Assert.True(BoatNavigationCommands.IsOnBoatDeck(parts, tiles, 0, -5, 3));
        Assert.True(BoatNavigationCommands.IsOnBoatDeck(parts, tiles, 0, 5, 3));
        Assert.True(BoatNavigationCommands.IsOnBoatDeck(parts, tiles, 1, 1, 3));
        Assert.False(BoatNavigationCommands.IsOnBoatDeck(parts, tiles, 0, -1, 3));
        Assert.False(BoatNavigationCommands.IsOnBoatDeck(parts, tiles, 1, -5, 3));
        Assert.False(BoatNavigationCommands.IsOnBoatDeck(parts, tiles, 0, 0, 12));
    }

    [Theory]
    [InlineData(0x30, 0x9193, Direction.North)]
    [InlineData(0x31, 0x921A, Direction.East)]
    [InlineData(0x36, 0x9361, Direction.South)]
    [InlineData(0x3B, 0x97DD, Direction.West)]
    public void IdentifiesTokunoByItsCenterHullTile(ushort multi, ushort art, Direction expected)
    {
        MultiInfo[] parts = [new() { ID = art }];
        Assert.Equal(expected, BoatNavigationCommands.GetBoatFacing(multi, parts));

        parts[0].X = 1;
        Assert.Null(BoatNavigationCommands.GetBoatFacing(multi, parts));
    }

    [Theory]
    [InlineData(0x30, 0x0500)] // a building in older client data
    [InlineData(0x30, 0x921A)] // wrong facing
    [InlineData(0x64, 0x9193)] // unrelated multi
    public void RejectsMismatchedMultiAndHullArt(ushort multi, ushort art)
        => Assert.Null(BoatNavigationCommands.GetBoatFacing(multi, [new() { ID = art }]));

    [Theory]
    [InlineData("  One LEFT ", true)]
    [InlineData("starboard", true)]
    [InlineData("stop", true)]
    [InlineData("please stop here", false)]
    public void RecognizesManualSailingSpeech(string text, bool expected)
        => Assert.Equal(expected, BoatNavigationCommands.IsManualCommand(text));
}
