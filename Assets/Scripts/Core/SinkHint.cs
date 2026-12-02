using System.Collections.Generic;

namespace Facet.Core
{
    /// <summary>
    /// Contextual detector for the Sink tip: fires only when an enemy is on the map, a Cutter has one
    /// exit jammed at its buffer while its other exit drains to a Turret, and that Turret is out of ammo
    /// with nothing left in transit along that line.
    /// </summary>
    public static class SinkHint
    {
        private static readonly Dir[] CardinalDirs = { Dir.North, Dir.East, Dir.South, Dir.West };

        /// <summary>
        /// True when the player has an active combat ammo starvation caused by a Cutter's spare exit
        /// backing up. Returns the stalled Cutter's home cell, facing, and the starved Turret's cell.
        /// </summary>
        public static bool TryFindStarvedCutterTurret(SimWorld world,
            out Int2 cutterCell, out Dir cutterDir, out Int2 turretCell)
        {
            cutterCell = default;
            cutterDir = Dir.East;
            turretCell = default;

            if (world == null || world.Enemies.AliveCount <= 0) return false;

            MachineField machines = world.Machines;
            BeltField belts = world.Belts;
            ContentDatabase content = world.Content;
            IReadOnlyList<int> occupied = machines.Occupied;

            for (int i = 0; i < occupied.Count; i++)
            {
                Int2 home = machines.CellAt(i);
                if (!machines.TryGet(home, out MachineState cutter)) continue;
                if (cutter.Home != home) continue;
                if (content.Machine(cutter.Build).Behavior != BehaviorKind.Cutter) continue;

                bool homeBlocked = cutter.OutputCount >= CutterBehavior.SlotBuffer;
                bool laneBlocked = cutter.OutputCount2 >= CutterBehavior.SlotBuffer;
                if (homeBlocked == laneBlocked) continue;

                // The turret-side exit must itself be drained so we know the stall is on the other side.
                int openCount = homeBlocked ? cutter.OutputCount2 : cutter.OutputCount;
                if (openCount > 0) continue;

                Dir flow = cutter.Direction;
                Int2 lane = home + MachineFootprint.LaneOf(flow).Offset();
                Int2 blockedExit = homeBlocked ? home : lane;
                Int2 openExit = homeBlocked ? lane : home;

                // Only treat the blocked exit as genuinely jammed when it has nowhere to drain
                // (no belt, or a dead-end belt). Backpressure from a second Turret, Sink, or Core is not a jam.
                if (HasDownstreamConsumer(world, blockedExit, flow)) continue;

                if (TryFindStarvedTurretDownstream(machines, belts, content, openExit, flow, out turretCell))
                {
                    cutterCell = home;
                    cutterDir = flow;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when <paramref name="exitTile"/>'s outlet belt leads to a real consumer (a Turret, Sink,
        /// or the Core). Returns false when there is no outlet belt or the belt ends in a dead end.
        /// </summary>
        private static bool HasDownstreamConsumer(SimWorld world, Int2 exitTile, Dir exitDir)
        {
            BeltField belts = world.Belts;
            if (!MachineDelivery.IsOutput(belts, exitTile, exitDir)) return false;

            MachineField machines = world.Machines;
            ContentDatabase content = world.Content;
            TileGrid grid = world.TileGrid;

            var visited = new HashSet<Int2>();
            var queue = new Queue<Int2>();

            Int2 firstBelt = exitTile + exitDir.Offset();
            visited.Add(firstBelt);
            queue.Enqueue(firstBelt);

            while (queue.Count > 0)
            {
                Int2 cell = queue.Dequeue();
                if (!belts.TryGet(cell, out BeltState belt)) continue;

                Int2 next = cell + belt.Direction.Offset();

                if (grid.InBounds(next) && grid.Get(next) == TileKind.Core)
                    return true;

                if (belts.TryGet(next, out BeltState nextBelt))
                {
                    if (nextBelt.Direction != belt.Direction.Opposite() && visited.Add(next))
                        queue.Enqueue(next);
                    continue;
                }

                if (!machines.TryGet(next, out MachineState machine)) continue;

                BehaviorKind behavior = content.Machine(machine.Build).Behavior;
                switch (behavior)
                {
                    case BehaviorKind.Turret:
                    case BehaviorKind.Sink:
                        return true;

                    case BehaviorKind.Pipe:
                        if (next == machine.Home && belt.Direction != machine.Direction.Opposite())
                        {
                            Int2 pipeExit = machine.Home + machine.Direction.Offset() * 2;
                            EnqueueOutlet(belts, pipeExit, machine.Direction, visited, queue);
                        }
                        break;

                    case BehaviorKind.Splitter:
                    case BehaviorKind.Cutter:
                        if (belt.Direction == machine.Direction)
                        {
                            Int2 mHome = machine.Home;
                            Int2 mLane = mHome + MachineFootprint.LaneOf(machine.Direction).Offset();
                            EnqueueOutlet(belts, mHome, machine.Direction, visited, queue);
                            EnqueueOutlet(belts, mLane, machine.Direction, visited, queue);
                        }
                        break;

                    case BehaviorKind.Rotator:
                        if (belt.Direction != machine.Direction.Opposite())
                            EnqueueOutlet(belts, machine.Home, machine.Direction, visited, queue);
                        break;
                }
            }

            return false;
        }

        private static bool TryFindStarvedTurretDownstream(MachineField machines, BeltField belts,
            ContentDatabase content, Int2 exitTile, Dir exitDir, out Int2 turretCell)
        {
            turretCell = default;
            if (!MachineDelivery.IsOutput(belts, exitTile, exitDir)) return false;

            var visited = new HashSet<Int2>();
            var queue = new Queue<Int2>();

            Int2 firstBelt = exitTile + exitDir.Offset();
            visited.Add(firstBelt);
            queue.Enqueue(firstBelt);

            while (queue.Count > 0)
            {
                Int2 cell = queue.Dequeue();
                if (!belts.TryGet(cell, out BeltState belt)) continue;

                // An item still riding this belt means ammo is in transit along this path, not starved yet.
                if (!belt.Item.IsEmpty) continue;

                Int2 next = cell + belt.Direction.Offset();

                if (belts.TryGet(next, out BeltState nextBelt))
                {
                    if (nextBelt.Direction != belt.Direction.Opposite() && visited.Add(next))
                        queue.Enqueue(next);
                    continue;
                }

                if (!machines.TryGet(next, out MachineState machine)) continue;

                BehaviorKind behavior = content.Machine(machine.Build).Behavior;
                switch (behavior)
                {
                    case BehaviorKind.Turret:
                        if (!machine.Armed && !HasIncomingBeltItem(belts, machine.Home))
                        {
                            turretCell = machine.Home;
                            return true;
                        }
                        break;

                    case BehaviorKind.Pipe:
                        if (next == machine.Home
                            && belt.Direction != machine.Direction.Opposite()
                            && machine.Carried.IsEmpty)
                        {
                            Int2 pipeExit = machine.Home + machine.Direction.Offset() * 2;
                            EnqueueOutlet(belts, pipeExit, machine.Direction, visited, queue);
                        }
                        break;

                    case BehaviorKind.Splitter:
                        if (belt.Direction == machine.Direction && machine.Carried.IsEmpty)
                        {
                            Int2 sHome = machine.Home;
                            Int2 sLane = sHome + MachineFootprint.LaneOf(machine.Direction).Offset();
                            EnqueueOutlet(belts, sHome, machine.Direction, visited, queue);
                            EnqueueOutlet(belts, sLane, machine.Direction, visited, queue);
                        }
                        break;

                    case BehaviorKind.Rotator:
                        if (belt.Direction != machine.Direction.Opposite() && machine.Carried.IsEmpty)
                        {
                            EnqueueOutlet(belts, machine.Home, machine.Direction, visited, queue);
                        }
                        break;
                }
            }

            return false;
        }

        private static void EnqueueOutlet(BeltField belts, Int2 machineTile, Dir outDir,
            HashSet<Int2> visited, Queue<Int2> queue)
        {
            if (!MachineDelivery.IsOutput(belts, machineTile, outDir)) return;
            Int2 outBelt = machineTile + outDir.Offset();
            if (visited.Add(outBelt)) queue.Enqueue(outBelt);
        }

        private static bool HasIncomingBeltItem(BeltField belts, Int2 cell)
        {
            for (int i = 0; i < CardinalDirs.Length; i++)
            {
                Dir side = CardinalDirs[i];
                if (belts.TryGet(cell + side.Offset(), out BeltState belt)
                    && belt.Direction == side.Opposite()
                    && !belt.Item.IsEmpty)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
