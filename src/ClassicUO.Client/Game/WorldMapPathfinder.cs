using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ClassicUO.Assets;
using ClassicUO.Configuration;
using ClassicUO.Game.Managers;
using ClassicUO.Utility.Logging;

namespace ClassicUO.Game
{
    /// <summary>
    /// Long-distance pathfinder designed for WorldMap click-to-walk.
    /// Reads tile walkability directly from the memory-mapped map.mul + statics.mul files;
    /// never loads chunks into game state, so it is safe to run on a background thread
    /// and cannot corrupt the renderer by loading thousands of chunks synchronously.
    ///
    /// A* with a large node budget computes the ENTIRE path upfront — no chunking, no
    /// re-planning mid-walk, no "walk forward then backward" artefacts.
    /// </summary>
    public static class WorldMapPathfinder
    {
        /// <summary>Default hard cap on A* nodes. 1M ≈ 100MB peak; reached only for truly impossible destinations.</summary>
        private const int MAX_NODES = 1_000_000;

        /// <summary>
        /// Default wall-clock cap on a single search. Prevents a hopeless query (unreachable island,
        /// wrong map, etc.) from locking out new clicks.
        /// </summary>
        private const int MAX_SEARCH_MS = 5000;

        // Heuristic weight: 5/4 = 1.25× — biased enough to cut exploration in half,
        // low enough that A* still backtracks out of dead-end rooms.
        private const int HEURISTIC_WEIGHT_NUM = 5;
        private const int HEURISTIC_WEIGHT_DEN = 4;

        /// <summary>
        /// Incremented on every FindPathAsync call so an in-flight search can detect that
        /// a newer request has arrived and bail out promptly.
        /// </summary>
        private static int _searchVersion;

        /// <summary>
        /// Tiles the server/client rejected when the walker tried to step onto them —
        /// lamp posts, rocks, placed doors, and other dynamic items not in statics.mul.
        /// Cleared at the start of each new nav session (new Ctrl+Click).
        /// ConcurrentDictionary used as a thread-safe set: main thread mutates it while
        /// an in-flight background search may read it via ContainsKey.
        /// </summary>
        private static readonly ConcurrentDictionary<long, byte> _dynamicBlocks = new();

        /// <summary>Clears all dynamically-discovered blocked tiles accumulated during the current navigation session.</summary>
        public static void ClearDynamicBlocks() => _dynamicBlocks.Clear();

        /// <summary>Add a tile to the dynamic-block set so the next search routes around it.</summary>
        public static void MarkDynamicBlock(int x, int y) => _dynamicBlocks.TryAdd(PackKey(x, y), 0);

        // Direction layout matching ClassicUO.Game.Data.Direction:
        // 0=N, 1=NE, 2=E, 3=SE, 4=S, 5=SW, 6=W, 7=NW
        private static readonly int[] DX = { 0, 1, 1, 1, 0, -1, -1, -1 };
        private static readonly int[] DY = { -1, -1, 0, 1, 1, 1, 0, -1 };

        private static int _running;

        /// <summary>
        /// A single step in a computed path.
        /// <see cref="X"/> and <see cref="Y"/> are world tile coordinates;
        /// <see cref="Z"/> is elevation; <see cref="Direction"/> is an index into
        /// <c>ClassicUO.Game.Data.Direction</c> (0=N, 1=NE, … 7=NW).
        /// </summary>
        public struct PathPoint
        {
            public int X;
            public int Y;
            public int Z;
            public int Direction;
        }

        /// <summary>
        /// Shallow snapshot of a Multi component taken on the main thread.
        /// Contains only primitive fields — no references to live game objects — so it can
        /// be safely read from the background search thread.
        /// </summary>
        public struct HouseMultiSnapshot
        {
            public int X;
            public int Y;
            public sbyte Z;
            public ushort Graphic;
            public int State;
            public bool IsHousePreview;
            public bool IsDestroyed;
        }

        /// <summary>
        /// Shallow-copies Multi component fields from every loaded player house into a flat
        /// list of plain structs. Must be called on the main thread, where live World data is
        /// safe to iterate; the result can then be passed to <see cref="FindPathAsync"/>.
        /// </summary>
        public static List<HouseMultiSnapshot> CaptureHouseMultis(HouseManager houseManager)
        {
            if (houseManager == null)
                return null;

            var list = new List<HouseMultiSnapshot>(256);

            foreach (var house in houseManager.Houses)
            {
                foreach (var multi in house.Components)
                {
                    list.Add(new HouseMultiSnapshot
                    {
                        X = multi.X,
                        Y = multi.Y,
                        Z = multi.Z,
                        Graphic = multi.Graphic,
                        State = (int)multi.State,
                        IsHousePreview = multi.IsHousePreview,
                        IsDestroyed = multi.IsDestroyed,
                    });
                }
            }

            return list;
        }

        /// <summary>Cancels any in-flight background search without starting a new one.</summary>
        public static void Cancel() => Interlocked.Increment(ref _searchVersion);

        /// <summary>Returns <c>true</c> when a background pathfinding search is currently active.</summary>
        public static bool IsRunning => Volatile.Read(ref _running) != 0;

        /// <summary>
        /// Computes a path from (startX,startY,startZ) to (destX,destY) on the given map,
        /// asynchronously on a background thread.
        /// If the clicked tile is impassable the pathfinder snaps to the nearest walkable
        /// tile within <paramref name="snapRadius"/>.
        /// <paramref name="onComplete"/> fires on the main thread (may be an empty list on failure).
        /// Only one search runs at a time; concurrent calls return immediately with an empty list.
        /// </summary>
        public static void FindPathAsync(int mapIndex, int startX, int startY, sbyte startZ,
                                         int destX, int destY, int snapRadius,
                                         Action<List<PathPoint>> onComplete,
                                         List<HouseMultiSnapshot> houseMultis = null, bool openDoors = false)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                onComplete?.Invoke(new List<PathPoint>());
                return;
            }

            int myVersion = Interlocked.Increment(ref _searchVersion);

            // Read user-configurable limits on the main thread (the background worker must not
            // touch ProfileManager). Fall back to the defaults when no profile is loaded.
            var profile = ProfileManager.CurrentProfile;
            int maxNodes = profile?.WorldMapPathfindingMaxNodes > 0 ? profile.WorldMapPathfindingMaxNodes : MAX_NODES;
            int maxSearchMs = profile?.WorldMapPathfindingTimeout > 0 ? profile.WorldMapPathfindingTimeout : MAX_SEARCH_MS;

            Task.Run(() =>
            {
                var result = new List<PathPoint>();
                try
                {
                    var chunkCache = new WalkCache(IndexHouseTiles(houseMultis), openDoors);

                    int targetX = destX;
                    int targetY = destY;
                    bool canSearch = true;

                    if (!CanStandAt(mapIndex, destX, destY, chunkCache))
                    {
                        if (!SnapToNearestWalkable(mapIndex, destX, destY, snapRadius, chunkCache,
                                                    out targetX, out targetY))
                        {
                            canSearch = false;
                        }
                    }

                    if (canSearch)
                    {
                        // Environment.TickCount64 is a monotonic clock safe to read from any thread.
                        // Time.Ticks is a uint game-loop counter — not volatile and wraps at ~49 days.
                        long deadline = Environment.TickCount64 + maxSearchMs;
                        result = FindPath(mapIndex, startX, startY, startZ, targetX, targetY, chunkCache, myVersion, deadline, maxNodes);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"WorldMapPathfinder: {ex.Message}");
                }
                finally
                {
                    Volatile.Write(ref _running, 0);
                }

                MainThreadQueue.EnqueueAction(() => onComplete?.Invoke(result));
            });
        }

        private static Dictionary<long, List<HouseMultiSnapshot>> IndexHouseTiles(List<HouseMultiSnapshot> multis)
        {
            var chunks = new Dictionary<long, List<HouseMultiSnapshot>>();
            if (multis == null)
                return chunks;

            foreach (HouseMultiSnapshot multi in multis)
            {
                if (multi.IsDestroyed || multi.IsHousePreview || (multi.State & 0x40) != 0)
                    continue;

                long key = PackKey(multi.X >> 3, multi.Y >> 3);
                if (!chunks.TryGetValue(key, out var tiles))
                    chunks[key] = tiles = new List<HouseMultiSnapshot>();

                tiles.Add(multi);
            }

            return chunks;
        }

        /// <summary>
        /// Finds the nearest walkable tile to (cx, cy) within <paramref name="radius"/>,
        /// searching in expanding Chebyshev rings.
        /// </summary>
        private static bool SnapToNearestWalkable(int mapIndex, int cx, int cy, int radius,
                                                   WalkCache cache, out int outX, out int outY)
        {
            for (int r = 1; r <= radius; r++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    if (CanStandAt(mapIndex, cx + dx, cy - r, cache))
                    {
                        outX = cx + dx; outY = cy - r; return true;
                    }
                    if (CanStandAt(mapIndex, cx + dx, cy + r, cache))
                    {
                        outX = cx + dx; outY = cy + r; return true;
                    }
                }
                for (int dy = -r + 1; dy <= r - 1; dy++)
                {
                    if (CanStandAt(mapIndex, cx - r, cy + dy, cache))
                    {
                        outX = cx - r; outY = cy + dy; return true;
                    }
                    if (CanStandAt(mapIndex, cx + r, cy + dy, cache))
                    {
                        outX = cx + r; outY = cy + dy; return true;
                    }
                }
            }
            outX = cx; outY = cy;
            return false;
        }

        // -----------------------------------------------------------------
        // A*
        // -----------------------------------------------------------------

        private sealed class Node
        {
            public int X;
            public int Y;
            public sbyte Z;
            public int G;
            public int F;
            public Node Parent;
            public byte Direction;
        }

        // Octile distance × 1.25 heuristic weight.
        // D_cardinal=10, D_diagonal=14. Formula: 10*(dx+dy) + (14-20)*min(dx,dy)
        // = 10*max + 4*min, which is the standard octile formula.
        private static int Heuristic(int x1, int y1, int x2, int y2)
        {
            int dx = Math.Abs(x1 - x2);
            int dy = Math.Abs(y1 - y2);
            int octile = 10 * (dx + dy) + (14 - 20) * Math.Min(dx, dy);
            return octile * HEURISTIC_WEIGHT_NUM / HEURISTIC_WEIGHT_DEN;
        }

        private static List<PathPoint> FindPath(int mapIndex, int startX, int startY, sbyte startZ,
                                                 int destX, int destY, WalkCache chunkCache,
                                                 int myVersion, long deadlineTicks, int maxNodes)
        {
            var result = new List<PathPoint>();
            var openQueue = new System.Collections.Generic.PriorityQueue<Node, int>();
            var bestG = new Dictionary<long, int>(8192);
            int nodeCount = 0;

            var startNode = new Node
            {
                X = startX, Y = startY, Z = startZ,
                G = 0, F = Heuristic(startX, startY, destX, destY),
                Parent = null, Direction = 0
            };
            openQueue.Enqueue(startNode, startNode.F);
            bestG[PackNode(startX, startY, startZ)] = 0;

            Node goal = null;

            while (openQueue.Count > 0 && nodeCount < maxNodes)
            {
                Node current = openQueue.Dequeue();
                long key = PackNode(current.X, current.Y, current.Z);

                // Stale entry: PriorityQueue has no decrease-key so we push duplicates.
                if (bestG.TryGetValue(key, out int knownG) && knownG < current.G)
                    continue;

                if (current.X == destX && current.Y == destY)
                {
                    goal = current;
                    break;
                }

                nodeCount++;

                // Check cancellation / timeout every 4096 real expansions (not stale-node drains).
                if ((nodeCount & 0xFFF) == 0)
                {
                    if (Volatile.Read(ref _searchVersion) != myVersion) return result;
                    if (Environment.TickCount64 >= deadlineTicks) return result;
                }

                bool hasSource = TryGetTile(mapIndex, current.X, current.Y, chunkCache, out var source, out int sourceCell);
                int ExitHeight(int direction) => hasSource ? source.ExitHeight(sourceCell, current.Z, direction) : current.Z;

                for (int d = 0; d < 8; d++)
                {
                    int nx = current.X + DX[d];
                    int ny = current.Y + DY[d];

                    if (nx < 0 || ny < 0) continue;

                    if (!TryGetTile(mapIndex, nx, ny, chunkCache, out var tile, out int cell))
                        continue;

                    bool diagonal = (d & 1) != 0;
                    if (diagonal &&
                        (!CanStepTo(mapIndex, nx, current.Y, current.Z, chunkCache,
                            allowDoors: false, exitZ: ExitHeight(DX[d] > 0 ? 2 : 6)) ||
                         !CanStepTo(mapIndex, current.X, ny, current.Z, chunkCache,
                            allowDoors: false, exitZ: ExitHeight(DY[d] > 0 ? 4 : 0))))
                        continue;

                    int climbFrom = ExitHeight(d);

                    for (int i = -1, count = tile.Surfaces[cell]?.Count ?? 0; i < count; i++)
                    {
                        if (!tile.TrySurface(cell, i, out Surface surface) ||
                            !CanChangeElevation(current.Z, climbFrom, surface.EntryZ, surface.Z) ||
                            !tile.HasClearance(cell, surface.Z, chunkCache.OpenDoors, out bool door) ||
                            (diagonal && door))
                            continue;

                        int stepCost = (diagonal ? 14 : 10) + Math.Abs(surface.Z - current.Z) + (door ? 15 : 0);
                        int tentativeG = current.G + stepCost;
                        long nKey = PackNode(nx, ny, surface.Z);

                        if (bestG.TryGetValue(nKey, out int existingG) && existingG <= tentativeG)
                            continue;

                        bestG[nKey] = tentativeG;
                        var neighbor = new Node
                        {
                            X = nx, Y = ny, Z = surface.Z,
                            G = tentativeG,
                            F = tentativeG + Heuristic(nx, ny, destX, destY),
                            Parent = current,
                            Direction = (byte)d
                        };
                        openQueue.Enqueue(neighbor, neighbor.F);
                    }
                }
            }

            if (goal == null)
                return result;

            // Reconstruct path in order (goal → start via Parent, then reverse).
            var stack = new Stack<PathPoint>();
            for (Node n = goal; n != null && n.Parent != null; n = n.Parent)
            {
                stack.Push(new PathPoint { X = n.X, Y = n.Y, Z = n.Z, Direction = n.Direction });
            }
            while (stack.Count > 0)
                result.Add(stack.Pop());

            return result;
        }

        private static long PackNode(int x, int y, sbyte z) => ((long)x << 40) | ((long)(uint)y << 8) | (byte)z;

        private static long PackKey(int x, int y) => ((long)(uint)x << 32) | (uint)y;

        /// <summary>
        /// Returns the flat index (0–63) into an 8×8 chunk's cell array for world
        /// coordinates <paramref name="x"/> and <paramref name="y"/>.
        /// Within-chunk offsets are <c>x &amp; 7</c> / <c>y &amp; 7</c>; the row stride is 8
        /// (implemented as a left-shift by 3 bits).
        /// </summary>
        private static int ChunkCellIndex(int x, int y) => ((y & 7) << 3) + (x & 7);

        // -----------------------------------------------------------------
        // Raw-file walkability
        // -----------------------------------------------------------------

        private readonly record struct Surface(sbyte Z, int EntryZ, int ExitZ);
        private readonly record struct Obstacle(int Bottom, int Top, bool Door);

        private sealed class WalkCache(Dictionary<long, List<HouseMultiSnapshot>> houses, bool openDoors)
        {
            internal readonly Dictionary<long, ChunkWalkData> Chunks = new(1024);
            internal readonly Dictionary<long, List<HouseMultiSnapshot>> Houses = houses;
            internal readonly bool OpenDoors = openDoors;
        }

        private sealed class ChunkWalkData
        {
            public readonly bool[] LandWalkable = new bool[64];
            public readonly Surface[] Land = new Surface[64];
            public readonly (sbyte Top, sbyte Right, sbyte Left, sbyte Bottom)[] Corners = new (sbyte, sbyte, sbyte, sbyte)[64];
            public readonly List<Surface>[] Surfaces = new List<Surface>[64];
            public readonly List<Obstacle>[] Obstacles = new List<Obstacle>[64];
            public bool Invalid;

            public bool TrySurface(int cell, int index, out Surface surface)
            {
                if (index >= 0)
                {
                    surface = Surfaces[cell][index];
                    return true;
                }

                surface = Land[cell];
                return LandWalkable[cell];
            }

            public bool HasClearance(int cell, int z, bool openDoors, out bool door)
            {
                door = false;
                if (Obstacles[cell] is not { } obstacles)
                    return true;

                foreach (Obstacle obstacle in obstacles)
                {
                    if (obstacle.Top <= z || obstacle.Bottom >= z + Constants.DEFAULT_BLOCK_HEIGHT)
                        continue;
                    if (!obstacle.Door || !openDoors)
                        return false;
                    door = true;
                }
                return true;
            }

            public int ExitHeight(int cell, sbyte z, int direction)
            {
                int height = z;
                if (LandWalkable[cell] && Land[cell].Z == z)
                {
                    var (top, right, left, bottom) = Corners[cell];
                    int edge = direction switch
                    {
                        0 => (top + right) >> 1, 1 => right, 2 => (right + bottom) >> 1,
                        3 => bottom, 4 => (bottom + left) >> 1, 5 => left,
                        6 => (left + top) >> 1, _ => top
                    };
                    height = Math.Max(height, edge);
                }

                if (Surfaces[cell] is { } surfaces)
                    foreach (Surface surface in surfaces)
                        if (surface.Z == z)
                            height = Math.Max(height, surface.ExitZ);

                return height;
            }

            public void AddStatic(int cell, int z, StaticTiles tile)
            {
                int top = z + tile.Height;
                if (tile.IsDoor)
                {
                    (Obstacles[cell] ??= new List<Obstacle>()).Add(new Obstacle(z, Math.Max(z + 1, top), true));
                    return;
                }

                bool platform = tile.IsSurface || tile.IsBridge;
                if (platform && !tile.IsImpassable && !tile.IsWall && !tile.IsRoof)
                {
                    int stand = tile.IsBridge ? z + tile.Height / 2 : top;
                    if (stand is >= sbyte.MinValue and <= sbyte.MaxValue)
                        (Surfaces[cell] ??= new List<Surface>()).Add(new Surface((sbyte)stand, tile.IsBridge ? z : stand, top));
                    top = stand;
                }

                if (tile.IsImpassable || tile.IsWall || platform || tile.IsRoof)
                    (Obstacles[cell] ??= new List<Obstacle>()).Add(new Obstacle(z, top, false));
            }
        }

        internal static bool CanChangeElevation(int fromZ, int exitZ, int entryZ, int surfaceZ) =>
            entryZ <= exitZ + 2 && surfaceZ >= fromZ - Constants.DEFAULT_BLOCK_HEIGHT;

        private static bool CanStandAt(int mapIndex, int x, int y, WalkCache cache) =>
            CanStepTo(mapIndex, x, y, null, cache, cache.OpenDoors);

        private static bool CanStepTo(int mapIndex, int x, int y, int? fromZ, WalkCache cache, bool allowDoors, int? exitZ = null)
        {
            if (!TryGetTile(mapIndex, x, y, cache, out var tile, out int cell))
                return false;

            for (int i = -1, count = tile.Surfaces[cell]?.Count ?? 0; i < count; i++)
                if (tile.TrySurface(cell, i, out Surface surface) &&
                    (fromZ == null || CanChangeElevation(fromZ.Value, exitZ ?? fromZ.Value, surface.EntryZ, surface.Z)) &&
                    tile.HasClearance(cell, surface.Z, allowDoors, out _))
                    return true;

            return false;
        }

        private static bool TryGetTile(int mapIndex, int x, int y, WalkCache cache, out ChunkWalkData data, out int cell)
        {
            cell = ChunkCellIndex(x, y);
            if (_dynamicBlocks.ContainsKey(PackKey(x, y)))
            {
                data = null;
                return false;
            }

            int cx = x >> 3, cy = y >> 3;
            long key = PackKey(cx, cy);
            if (!cache.Chunks.TryGetValue(key, out data))
            {
                cache.Houses.TryGetValue(key, out var houses);
                cache.Chunks[key] = data = LoadChunk(mapIndex, cx, cy, houses);
            }

            return !data.Invalid;
        }

        private static ChunkWalkData LoadChunk(int mapIndex, int cx, int cy, List<HouseMultiSnapshot> houses)
        {
            try
            {
                var maps = Client.Game.UO.FileManager.Maps;
                if (cx < 0 || cy < 0 || cx >= maps.MapBlocksSize[mapIndex, 0] || cy >= maps.MapBlocksSize[mapIndex, 1])
                    return new ChunkWalkData { Invalid = true };

                ref IndexMap im = ref maps.GetIndex(mapIndex, cx, cy);
                if (!im.IsValid())
                    return new ChunkWalkData { Invalid = true };

                var data = new ChunkWalkData();
                var tileData = Client.Game.UO.FileManager.TileData;

                MapCellsArray cells = im.MapFile.ReadAt<MapBlock>((long)im.MapAddress).Cells;
                MapCellsArray east = Adjacent(cx + 1, cy), south = Adjacent(cx, cy + 1), southeast = Adjacent(cx + 1, cy + 1);
                for (int i = 0; i < 64; i++)
                {
                    int x = i & 7, y = i >> 3;
                    ref readonly MapCells c = ref cells[i];
                    ushort landId = (ushort)(c.TileID & 0x3FFF);
                    data.LandWalkable[i] = landId < tileData.LandData.Length && landId != 2 &&
                        (landId < 0x01AE || (landId > 0x01B5 && landId != 0x01DB)) &&
                        !tileData.LandData[landId].IsImpassable;
                    sbyte top = c.Z, right = top, left = top, bottom = top;
                    if (data.LandWalkable[i] && tileData.LandData[landId].TexID != 0)
                    {
                        right = x < 7 ? cells[i + 1].Z : east[y << 3].Z;
                        left = y < 7 ? cells[i + 8].Z : south[x].Z;
                        bottom = x < 7 && y < 7 ? cells[i + 9].Z :
                            x < 7 ? south[x + 1].Z : y < 7 ? east[(y + 1) << 3].Z : southeast[0].Z;
                    }
                    sbyte average = (sbyte)(Math.Abs(top - bottom) <= Math.Abs(left - right)
                        ? (top + bottom) >> 1 : (left + right) >> 1);
                    data.Land[i] = new Surface(average, Math.Min(Math.Min(top, bottom), Math.Min(left, right)), average);
                    data.Corners[i] = (top, right, left, bottom);
                }

                if (im.StaticCount > 0)
                {
                    var buf = ArrayPool<StaticsBlock>.Shared.Rent((int)im.StaticCount);
                    try
                    {
                        Span<StaticsBlock> span = buf.AsSpan(0, (int)im.StaticCount);
                        im.StaticFile.ReadAt((long)im.StaticAddress, MemoryMarshal.AsBytes(span));
                        foreach (ref StaticsBlock block in span)
                            if (block.X < 8 && block.Y < 8 && block.Color < tileData.StaticData.Length)
                                data.AddStatic(ChunkCellIndex(block.X, block.Y), block.Z, tileData.StaticData[block.Color]);
                    }
                    finally
                    {
                        ArrayPool<StaticsBlock>.Shared.Return(buf);
                    }
                }

                if (houses != null)
                    foreach (HouseMultiSnapshot tile in houses)
                        if (tile.Graphic < tileData.StaticData.Length)
                            data.AddStatic(ChunkCellIndex(tile.X, tile.Y), tile.Z, tileData.StaticData[tile.Graphic]);

                MapCellsArray Adjacent(int x, int y)
                {
                    if (x >= maps.MapBlocksSize[mapIndex, 0] || y >= maps.MapBlocksSize[mapIndex, 1])
                        return cells;

                    ref IndexMap adjacent = ref maps.GetIndex(mapIndex, x, y);
                    return adjacent.IsValid() ? adjacent.MapFile.ReadAt<MapBlock>((long)adjacent.MapAddress).Cells : cells;
                }

                return data;
            }
            catch (Exception ex)
            {
                Log.Error($"WorldMapPathfinder.LoadChunk({cx},{cy}): {ex.Message}");
                return new ChunkWalkData { Invalid = true };
            }
        }
    }
}
