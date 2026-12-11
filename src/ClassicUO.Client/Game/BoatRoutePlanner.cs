#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using ClassicUO.Assets;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game;

internal static class BoatRoutePlanner
{
    private static readonly Point[] Steps =
    [
        new(0, -1), new(1, -1), new(1, 0), new(1, 1),
        new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1)
    ];

    internal static List<Point>? Find(MapLoader maps, TileDataLoader tiles, int facet, Point start, Point goal,
        Point[] footprint, CancellationToken cancellation)
    {
        var blocks = new Dictionary<Point, ulong>();
        return FindRoute(start, goal, CanSail, cancellation);

        bool CanSail(Point anchor)
        {
            foreach (Point offset in footprint)
            {
                Point tile = anchor + offset;
                if (tile.X < 0 || tile.Y < 0 || tile.X >= maps.MapsDefaultSize[facet, 0]
                    || tile.Y >= maps.MapsDefaultSize[facet, 1])
                    return false;

                var block = new Point(tile.X >> 3, tile.Y >> 3);
                if (!blocks.TryGetValue(block, out ulong water))
                    blocks[block] = water = ReadWaterBlock(maps, tiles, facet, block);
                if ((water & (1UL << ((tile.Y & 7) * 8 + (tile.X & 7)))) == 0)
                    return false;
            }
            return true;
        }
    }

    internal static List<Point>? FindRoute(Point start, Point goal, Func<Point, bool> canSail,
        CancellationToken cancellation)
    {
        var open = new PriorityQueue<(Point Tile, int Cost, int Turns), (int Estimate, int Turns)>();
        var routes = new Dictionary<Point, (Point Previous, int Cost, int Turns)> { [start] = (start, 0, 0) };
        if (!canSail(goal))
            return null;

        open.Enqueue((start, 0, 0), (Priority(start, 0), 0));
        int expanded = 0;
        long deadline = Environment.TickCount64 + 5000;
        while (open.TryDequeue(out var node, out _) && ++expanded <= 250_000
            && Environment.TickCount64 < deadline && !cancellation.IsCancellationRequested)
        {
            var current = routes[node.Tile];
            if (node.Cost != current.Cost || node.Turns != current.Turns)
                continue;
            if (node.Tile == goal)
            {
                var path = new List<Point>();
                for (Point tile = goal; tile != start; tile = routes[tile].Previous)
                    path.Add(tile);
                path.Reverse();
                return path;
            }

            int cost = node.Cost + 1;
            bool nearDestination = BoatNavigationCommands.InPrecisionRange(node.Tile, goal);
            foreach (Point step in Steps)
            {
                Point next = node.Tile + step;
                int turns = node.Turns + (node.Cost != 0 && node.Tile - current.Previous != step ? 1 : 0);
                if (routes.TryGetValue(next, out var existing)
                    && (existing.Cost < cost || existing.Cost == cost && existing.Turns <= turns))
                    continue;

                // Reserve diagonal moves for cruising. Checking both flanks
                // also makes either cardinal step safe if a leg must brake.
                if (step.X != 0 && step.Y != 0
                    && (nearDestination || BoatNavigationCommands.InPrecisionRange(next, goal)
                        || !canSail(new Point(next.X, node.Tile.Y)) || !canSail(new Point(node.Tile.X, next.Y))))
                    continue;
                if (!canSail(next))
                    continue;

                routes[next] = (node.Tile, cost, turns);
                open.Enqueue((next, cost, turns), (Priority(next, cost), turns));
            }
        }
        return null;

        // Bias toward the destination and favor fewer turns at equal priority.
        int Priority(Point tile, int cost) =>
            cost * 4 + Math.Max(Math.Abs(goal.X - tile.X), Math.Abs(goal.Y - tile.Y)) * 5;
    }

    private static ulong ReadWaterBlock(MapLoader maps, TileDataLoader tiles, int facet, Point block)
    {
        ref IndexMap index = ref maps.GetIndex(facet, block.X, block.Y);
        if (!index.IsValid())
            return 0;

        var cells = index.MapFile.ReadAt<MapBlock>((long)index.MapAddress).Cells;
        Span<sbyte> waterZ = stackalloc sbyte[64];
        ulong water = 0;
        for (int i = 0; i < 64; i++)
        {
            int id = cells[i].TileID & 0x3FFF;
            if ((id < tiles.LandData.Length && tiles.LandData[id].IsWet)
                || id is >= 0x00A8 and <= 0x00AB or >= 0x0136 and <= 0x0137)
            {
                water |= 1UL << i;
                waterZ[i] = cells[i].Z;
            }
        }

        if (index.StaticCount == 0)
            return water;

        var buffer = ArrayPool<StaticsBlock>.Shared.Rent((int)index.StaticCount);
        try
        {
            var statics = buffer.AsSpan(0, (int)index.StaticCount);
            index.StaticFile.ReadAt((long)index.StaticAddress, MemoryMarshal.AsBytes(statics));
            foreach (var tile in statics)
            {
                if (tile.X >= 8 || tile.Y >= 8 || tile.Color >= tiles.StaticData.Length
                    || !tiles.StaticData[tile.Color].IsWet)
                    continue;

                int local = tile.Y * 8 + tile.X;
                ulong bit = 1UL << local;
                if ((water & bit) == 0 || tile.Z > waterZ[local])
                    waterZ[local] = tile.Z;
                water |= bit;
            }

            ulong blocked = 0;
            foreach (var tile in statics)
            {
                if (tile.X >= 8 || tile.Y >= 8 || tile.Color >= tiles.StaticData.Length)
                    continue;

                int local = tile.Y * 8 + tile.X;
                ulong bit = 1UL << local;
                if ((water & bit) == 0)
                    continue;

                var data = tiles.StaticData[tile.Color];
                if (!data.IsWet && (data.IsImpassable || data.IsSurface)
                    && tile.Z >= waterZ[local] - 2 && tile.Z <= waterZ[local] + 20)
                    blocked |= bit;
            }
            return water & ~blocked;
        }
        finally
        {
            ArrayPool<StaticsBlock>.Shared.Return(buffer);
        }
    }
}
