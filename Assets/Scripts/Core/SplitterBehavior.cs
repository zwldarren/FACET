namespace Facet.Core
{
    /// <summary>
    /// Classic 1x2 across-the-flow balancer (Factorio / Shapez style): stands on two parallel lanes,
    /// takes from the back of either lane (alternating fairly so 2-to-1 merges never starve a lane),
    /// and deals round-robin out the front of both lanes (skipping a blocked or unwired lane).
    /// Handles 1-to-2 splitting, 2-to-1 merging, and 2-to-2 balancing with one intuitive directional body.
    /// </summary>
    internal sealed class SplitterBehavior : IMachineBehavior
    {
        public void Step(ref MachineState splitter, Int2 cell, in MachineTickContext ctx)
        {
            MachineDef def = ctx.Content.Machine(splitter.Build);
            Dir front = splitter.Direction;
            Dir back = front.Opposite();
            Int2 laneCell = cell + MachineFootprint.LaneOf(front).Offset();

            // Jam any diet-refused delivery arriving on either back input.
            JamWrongOnBack(ctx.Belts, cell, back, in def);
            JamWrongOnBack(ctx.Belts, laneCell, back, in def);

            // Push first, so a balancer that empties can take again in the same tick.
            // Bit 0 of Rotation tracks the next output lane (0 = home, 1 = laneCell).
            if (!splitter.Carried.IsEmpty &&
                TryPushBalanced(ctx.Belts, ref splitter, cell, laneCell, front))
                splitter.Carried = Shape.None;

            if (!splitter.Carried.IsEmpty)
            {
                bool hasOutlet = MachineDelivery.IsOutput(ctx.Belts, cell, front)
                              || MachineDelivery.IsOutput(ctx.Belts, laneCell, front);
                MachineClock.Waiting(ref splitter, waiting: !hasOutlet);
                return;
            }

            MachineClock.Waiting(ref splitter, waiting: false);

            // Take fairly from the back of either lane. Bit 1 of Rotation tracks the next input lane.
            if (TryTakeBalanced(ctx.Belts, ref splitter, cell, laneCell, back, in def, out Shape shape))
                splitter.Carried = shape;
        }

        private static bool TryPushBalanced(BeltField belts, ref MachineState splitter,
            Int2 home, Int2 laneCell, Dir front)
        {
            int first = splitter.Rotation & 1;
            int inBit = splitter.Rotation & 2;

            for (int k = 0; k < 2; k++)
            {
                int lane = (first + k) & 1;
                Int2 tile = lane == 0 ? home : laneCell;
                if (!MachineDelivery.TryPushOutSide(belts, tile, front, splitter.Carried)) continue;

                splitter.Rotation = inBit | ((lane ^ 1) & 1);
                return true;
            }

            return false;
        }

        private static bool TryTakeBalanced(BeltField belts, ref MachineState splitter,
            Int2 home, Int2 laneCell, Dir back, in MachineDef def, out Shape shape)
        {
            shape = Shape.None;
            int first = (splitter.Rotation >> 1) & 1;
            int outBit = splitter.Rotation & 1;

            for (int k = 0; k < 2; k++)
            {
                int lane = (first + k) & 1;
                Int2 tile = lane == 0 ? home : laneCell;
                if (!MachineDelivery.TryReadyAt(belts, tile, back, rejectJammed: true,
                        out Int2 neighbour, out BeltState state)) continue;
                if (!MachineDelivery.Eats(in def, state.Item)) continue;

                belts.TryTakeItem(neighbour, out shape);
                splitter.Rotation = (((lane ^ 1) & 1) << 1) | outBit;
                return true;
            }

            return false;
        }

        private static void JamWrongOnBack(BeltField belts, Int2 tile, Dir back, in MachineDef def)
        {
            if (MachineDelivery.TryReadyAt(belts, tile, back, rejectJammed: false,
                    out Int2 neighbour, out BeltState state) && !MachineDelivery.Eats(in def, state.Item))
                belts.TryJam(neighbour);
        }
    }
}
