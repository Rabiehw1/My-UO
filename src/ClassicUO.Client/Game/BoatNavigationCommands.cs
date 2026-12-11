// SPDX-License-Identifier: BSD-2-Clause

#nullable enable
using System;
using System.Collections.Generic;
using ClassicUO.Assets;
using ClassicUO.Game.Data;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game;

internal static class BoatNavigationCommands
{
    internal const int PrecisionRange = 10;
    internal const int BrakingTiles = 3;

    internal static bool InPrecisionRange(Point position, Point goal) =>
        Math.Max(Math.Abs(position.X - goal.X), Math.Abs(position.Y - goal.Y)) <= PrecisionRange;

    // Accept in-flight movement along the whole straight leg, but start
    // braking before the first tile in the precision range or before a turn.
    internal static (int End, int BrakeAt) GetCruiseLeg(IReadOnlyList<Point> route, int start, Point position, Point goal)
    {
        if (InPrecisionRange(position, goal))
            return (start, start);

        Point delta = route[start] - position;
        int end = start;
        int precisionStart = -1;
        while (end < route.Count && route[end] - position == delta)
        {
            position = route[end++];
            if (precisionStart < 0 && InPrecisionRange(position, goal))
                precisionStart = end;
        }
        return (end, precisionStart < 0 ? end : precisionStart);
    }

    internal static int FindProgress(IReadOnlyList<Point> route, int next, int end, Point position)
    {
        for (int i = next; i < end; i++)
        {
            if (route[i] == position)
                return i + 1;
        }
        return -1;
    }

    // Center hull tile for each Tokuno multi, in north/east/south/west order.
    // Pre-High Seas data uses the same multi IDs for buildings.
    private static readonly ushort[] TokunoCenterDeck =
    [
        0x9193, 0x921A, 0x9085, 0x910C, // intact
        0x946F, 0x94F6, 0x9361, 0x93E8, // first damage state
        0x96C5, 0x963E, 0x9751, 0x97DD  // second damage state
    ];

    internal static Direction? GetBoatFacing(ushort graphic, IReadOnlyList<MultiInfo> parts)
    {
        var facing = (Direction)((graphic & 3) * 2);
        if (graphic <= 0x17)
            return facing;

        int index = graphic - 0x30;
        if ((uint)index >= TokunoCenterDeck.Length)
            return null;

        foreach (MultiInfo part in parts)
        {
            if (part.X == 0 && part.Y == 0 && part.ID == TokunoCenterDeck[index])
                return facing;
        }
        return null;
    }

    internal static bool IsOnBoatDeck(IReadOnlyList<MultiInfo> parts, StaticTiles[] tiles, int x, int y, int z)
    {
        foreach (MultiInfo part in parts)
        {
            if (part.X != x || part.Y != y || part.ID >= tiles.Length)
                continue;

            // The root deck and hatch can be supplied as separate world items.
            // Their entries in the hull definition still give the occupied tile.
            ref readonly StaticTiles tile = ref tiles[part.ID];
            if (!tile.IsSurface && !tile.IsBridge && part.ID != 0x3EAA) // unflagged stern deck
                continue;

            int top = part.Z + (tile.IsBridge ? tile.Height / 2 : tile.Height);
            if (Math.Abs(z - top) <= 2)
                return true;
        }
        return false;
    }

    internal static string? GetStep(Direction facing, Point delta, bool continuous = false)
    {
        if (facing is not (Direction.North or Direction.East or Direction.South or Direction.West)
            || delta == Point.Zero || Math.Abs(delta.X) > 1 || Math.Abs(delta.Y) > 1)
            return null;

        Direction heading = DirectionHelper.CalculateDirection(0, 0, delta.X, delta.Y);
        return ((heading - facing) & (int)Direction.Mask) switch
        {
            0 => continuous ? "forward" : "one forward",
            1 when continuous => "forward right",
            2 => continuous ? "right" : "one right",
            3 when continuous => "back right",
            4 => continuous ? "back" : "one back",
            5 when continuous => "back left",
            6 => continuous ? "left" : "one left",
            7 when continuous => "forward left",
            _ => null
        };
    }

    internal static bool IsManualCommand(string text) => text.Trim().ToLowerInvariant() switch
    {
        "forward" or "left" or "right" or "back" or "backward" or "backwards"
        or "forward left" or "forward right" or "back left" or "back right"
        or "left forward" or "right forward" or "left back" or "right back"
        or "one forward" or "one left" or "one right" or "one back"
        or "stop" or "furl sail" or "furl" or "drop anchor"
        or "unfurl" or "unfurl sail" or "drift" or "raise anchor"
        or "turn right" or "starboard" or "turn left" or "port" or "come about"
        or "full" or "slow" or "drydock" => true,
        _ => false
    };
}
