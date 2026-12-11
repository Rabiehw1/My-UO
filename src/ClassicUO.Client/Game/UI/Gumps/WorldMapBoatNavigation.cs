#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Data;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps;

public partial class WorldMapGump
{
    private CancellationTokenSource? _boatSearch;
    private Task<List<Point>?>? _boatPlan;
    private List<Point>? _boatRoute;
    private int _boatStep;
    private int _boatManualVersion;
    private uint _boatSerial;
    private Point _boatPosition;
    private Direction _boatFacing;
    private enum BoatMotion { Stopped, SingleStep, Cruising, Braking }

    private BoatMotion _boatMotion;
    private int _boatCruiseEnd;
    private int _boatBrakeAt;
    private long _boatLastProgress;
    private long _boatLastCommand;

    internal bool IsAboardNavigableBoat => TryGetNavigationBoat(null, out _, out _, out _, out _);

    private bool TryHandleBoatMapNavigation(int facet, Point goal)
    {
        if (facet != World.MapIndex || World.Player is not { IsDead: false } player
            || (!player.IsDrivingBoat && !IsAboardNavigableBoat))
            return false;

        if (!TrySailFromDesktop(facet, goal))
            GameActions.Print(World, Configuration.TazLang.Get("detached_map_boat_unknown"));
        return true;
    }

    private static void SayBoatNavigationCommand(string command)
    {
        Utility.Logging.Log.Trace($"World map boat command: {command}");
        GameActions.Say(command, isBoatNavigation: true);
    }

    private bool TryGetNavigationBoat(uint? serial, out Item multi, out House hull, out Point position, out Direction facing)
    {
        multi = null!;
        hull = null!;
        position = default;
        facing = default;
        if (World.Player is not { IsDead: false } player)
            return false;

        if (player.IsDrivingBoat && World.BoatMovingManager.HelmedBoat is { } helmed
            && (serial == null || serial == helmed.Serial) && helmed.Facet == World.MapIndex
            && helmed.Helm == player.Mount.Serial && World.Items.TryGetValue(helmed.Serial, out var current)
            && !current.IsDestroyed && World.HouseManager.TryGetHouse(helmed.Serial, out var currentHull))
        {
            multi = current;
            hull = currentHull;
            position = helmed.Position;
            facing = helmed.Facing;
            return true;
        }

        foreach (House candidate in World.HouseManager.Houses)
        {
            if ((serial != null && serial != candidate.Serial)
                || !World.Items.TryGetValue(candidate.Serial, out var item) || item.IsDestroyed || !item.IsMulti
                || !BoatNavigationCommands.TryGetClassicFacing(item.Graphic, out var heading))
                continue;

            // Classic boats send ordinary multi updates. Identify the occupied
            // deck tile so a ship alongside a dock cannot be selected from shore.
            int dx = player.X - item.X, dy = player.Y - item.Y;
            if (!candidate.Components.Any(part => !part.IsDestroyed && part.ItemData.IsSurface
                && part.MultiOffsetX == dx && part.MultiOffsetY == dy
                && Math.Abs(player.Z - item.Z - part.MultiOffsetZ - part.ItemData.Height) <= 2))
                continue;

            multi = item;
            hull = candidate;
            position = new Point(item.X, item.Y);
            facing = heading;
            return true;
        }

        return false;
    }

    internal bool TrySailFromDesktop(int facet, Point goal)
    {
        if (facet != World.MapIndex || !IsDesktopTileValid(facet, goal))
            return false;

        if (!TryGetNavigationBoat(null, out var multi, out var hull, out Point position, out Direction facing))
        {
            StopDesktopNavigation();
            FinishNavigation(MapRouteStatus.BoatUnknown);
            return false;
        }

        StopDesktopNavigation();
        // The sailing commands translate the hull without turning it.
        Point[] footprint = hull.Components.Where(part => !part.IsDestroyed)
            .Select(part => new Point(part.MultiOffsetX, part.MultiOffsetY)).Distinct().ToArray();
        if (footprint.Length == 0)
        {
            FinishNavigation(MapRouteStatus.BoatUnknown);
            return false;
        }

        World.Player.Pathfinder.StopAutoWalk();
        SayBoatNavigationCommand("stop");
        _boatSerial = multi.Serial;
        _boatPosition = position;
        _boatFacing = facing;
        _boatLastCommand = Environment.TickCount64;
        _boatManualVersion = World.BoatMovingManager.ManualMoveVersion;
        _navigationFacet = facet;
        _navDest = goal;
        _navigationStatus = MapRouteStatus.Planning;
        _boatSearch = new CancellationTokenSource();
        var cancellation = _boatSearch.Token;
        var files = Client.Game.UO.FileManager;
        _boatPlan = Task.Run(() => BoatRoutePlanner.Find(files.Maps, files.TileData, facet, position,
            goal, footprint, cancellation), cancellation);
        return true;
    }

    private void UpdateBoatNavigation()
    {
        if (_boatPlan == null && _boatRoute == null)
            return;

        long now = Environment.TickCount64;
        bool manual = World.BoatMovingManager.ManualMoveVersion != _boatManualVersion;
        if (manual || World.MapIndex != _navigationFacet || World.Player is not { IsDead: false })
        {
            StopBoatNavigation(MapRouteStatus.Idle, sendStop: !manual);
            return;
        }

        if (!TryGetNavigationBoat(_boatSerial, out _, out _, out Point position, out Direction facing))
        {
            // A classic boat and its passengers can arrive in different packets.
            if (_boatMotion == BoatMotion.Stopped || now - _boatLastProgress >= 4000)
                StopBoatNavigation(MapRouteStatus.Idle, sendStop: false);
            return;
        }

        if (facing != _boatFacing)
        {
            StopBoatNavigation(MapRouteStatus.Idle);
            return;
        }

        if (_boatPlan is { IsCompleted: true } plan)
        {
            _boatPlan = null;
            _boatSearch?.Dispose();
            _boatSearch = null;
            if (!plan.IsCompletedSuccessfully || plan.Result == null)
            {
                if (plan.IsFaulted)
                    Utility.Logging.Log.Error($"Boat route search failed: {plan.Exception}");
                StopBoatNavigation(MapRouteStatus.NoBoatRoute);
                return;
            }
            if (position != _boatPosition)
            {
                StopBoatNavigation(MapRouteStatus.BoatBlocked);
                return;
            }
            _boatRoute = plan.Result;
            _navPath = [_boatPosition, .. _boatRoute];
            _navigationStatus = MapRouteStatus.Sailing;
        }

        if (_boatRoute == null)
            return;

        if (position != _boatPosition)
        {
            int end = _boatMotion switch
            {
                BoatMotion.Cruising or BoatMotion.Braking => _boatCruiseEnd,
                BoatMotion.SingleStep => _boatStep + 1,
                _ => _boatStep
            };
            int next = BoatNavigationCommands.FindProgress(_boatRoute, _boatStep, end, position);
            if (next < 0)
            {
                StopBoatNavigation(MapRouteStatus.BoatBlocked);
                return;
            }

            _boatStep = next;
            _boatPosition = position;
            _boatLastProgress = now;
            if (_boatMotion == BoatMotion.SingleStep)
                _boatMotion = BoatMotion.Stopped;
        }

        if (_boatMotion == BoatMotion.Cruising)
        {
            if (now - _boatLastProgress >= 4000)
                StopBoatNavigation(MapRouteStatus.BoatBlocked);
            else if (_boatBrakeAt - _boatStep <= BoatNavigationCommands.BrakingTiles)
            {
                SayBoatNavigationCommand("stop");
                _boatMotion = BoatMotion.Braking;
                _boatLastCommand = now;
            }
            return;
        }

        if (_boatMotion == BoatMotion.Braking)
        {
            // Let the server apply the stop and deliver movement already in flight.
            if (now - Math.Max(_boatLastCommand, _boatLastProgress) < 1000)
                return;
            _boatMotion = BoatMotion.Stopped;
        }

        if (_boatStep == _boatRoute.Count)
        {
            StopBoatNavigation(MapRouteStatus.Arrived);
            return;
        }

        if (_boatMotion == BoatMotion.SingleStep)
        {
            if (now - _boatLastProgress >= 4000)
                StopBoatNavigation(MapRouteStatus.BoatBlocked);
            return;
        }

        if (now - _boatLastCommand < 500)
            return;

        Point delta = _boatRoute[_boatStep] - position;
        (_boatCruiseEnd, _boatBrakeAt) = BoatNavigationCommands.GetCruiseLeg(_boatRoute, _boatStep, position, _boatRoute[^1]);
        bool cruise = _boatBrakeAt - _boatStep > BoatNavigationCommands.BrakingTiles;
        if (!cruise && Math.Abs(delta.X) == 1 && Math.Abs(delta.Y) == 1)
        {
            // The planner checked both flanks of this diagonal. Split it at
            // a corner rather than relying on shard-specific one-tile diagonals.
            delta = new Point(delta.X, 0);
            _boatRoute.Insert(_boatStep, position + delta);
        }

        string? command = BoatNavigationCommands.GetStep(facing, delta, cruise);
        if (command == null)
        {
            StopBoatNavigation(MapRouteStatus.BoatBlocked);
            return;
        }

        SayBoatNavigationCommand(command);
        _boatMotion = cruise ? BoatMotion.Cruising : BoatMotion.SingleStep;
        _boatLastProgress = _boatLastCommand = now;
    }

    private void StopBoatNavigation(MapRouteStatus status, bool sendStop = true)
    {
        if (_boatMotion is (BoatMotion.Cruising or BoatMotion.SingleStep) && sendStop
            && World.InGame && World.MapIndex == _navigationFacet
            && World.BoatMovingManager.ManualMoveVersion == _boatManualVersion
            && TryGetNavigationBoat(_boatSerial, out _, out _, out _, out _))
            SayBoatNavigationCommand("stop");

        _boatSearch?.Cancel();
        _boatSearch?.Dispose();
        _boatSearch = null;
        _boatPlan = null;
        _boatRoute = null;
        _boatMotion = BoatMotion.Stopped;
        _boatStep = 0;
        FinishNavigation(status);

        if (!IsDetached && World.InGame)
        {
            string? message = status switch
            {
                MapRouteStatus.NoBoatRoute => Configuration.TazLang.Get("detached_map_no_boat_route"),
                MapRouteStatus.BoatBlocked => Configuration.TazLang.Get("detached_map_boat_blocked"),
                _ => null
            };
            if (message != null)
                GameActions.Print(World, message);
        }
    }
}
