using System;

namespace Facet.Core
{
    /// <summary>
    /// The orientation fix. It eats any shape from any incoming belt, waits out its interval (0.75 s) and
    /// turns the item a quarter clockwise, then pushes it out through any wired outlet belt. There is
    /// exactly one direction of turn, on purpose: counter-clockwise is three of these in series, which is
    /// a logistics puzzle in itself rather than a second machine's worth of content.
    ///
    /// Its second job is repair. The briefing asks for a top half-circle and the line is running bottom
    /// halves - one turn fixes it, and two turns would be the piece the briefing did not ask for, because
    /// a half turn is not the identity here.
    ///
    /// <b>The order of the two steps is the whole machine.</b> An item is turned <em>first</em> and offered
    /// to the outlet only afterwards, because the other way round - push, then turn - hands the outlet the
    /// item exactly as it arrived and leaves the turn to happen only while the outlet is blocked. Which of
    /// the two states the held item is in is carried by the cooldown's sign and by nothing else, so the two
    /// cannot drift apart: above zero it is still turning, at zero it is turned and waiting for room. That
    /// is also why the cooldown is not reset after a turn - a blocked outlet retries the push every tick
    /// instead of spinning the item a quarter turn per tick.
    /// </summary>
    internal sealed class RotatorBehavior : IMachineBehavior
    {
        public void Step(ref MachineState rotator, Int2 cell, in MachineTickContext ctx)
        {
            MachineDef def = ctx.Content.Machine(rotator.Build);

            MachineDelivery.TryJamWrongDelivery(ctx.Belts, cell, rotator.Direction, in def);

            if (!rotator.Carried.IsEmpty)
            {
                if (rotator.Cooldown > 0f)
                {
                    rotator.Cooldown = MathF.Max(0f, rotator.Cooldown - ctx.Dt);
                    if (rotator.Cooldown > 0f)
                    {
                        MachineClock.Waiting(ref rotator, waiting: false);    // still turning
                        return;
                    }

                    rotator.Carried = rotator.Carried.RotatedCW();
                }

                // Turned, and waiting only for room. It leaves on the tick its turn completes when any
                // wired outlet is free; when none is free, this is where the machine waits, and the item
                // is not turned again. A full outlet is backpressure and not a stoppage; having no outlet
                // belt on any side is the one wait that will never end by itself, and it is what gets
                // counted.
                bool pushed = MachineDelivery.TryPushOut(ctx.Belts, ref rotator, cell, rotator.Carried);
                if (pushed) rotator.Carried = Shape.None;

                MachineClock.Waiting(ref rotator,
                    !pushed && !MachineDelivery.HasOutlet(ctx.Belts, cell, DirMask.All));
                return;
            }

            MachineClock.Waiting(ref rotator, waiting: false);

            if (!MachineDelivery.TryFindDietDelivery(ctx.Belts, cell, rotator.Direction, in def,
                    out Int2 delivery, out _)) return;

            // Nothing enters the machine unless it really left the belt: the scan answers "something is
            // being delivered", the take answers "and it is mine now", and a refused take - a jammed
            // segment - leaves the item where it was rather than copying it in.
            if (!ctx.Belts.TryTakeItem(delivery, out Shape taken)) return;

            rotator.Carried = taken;

            // At least one tick, so "still turning" can never be skipped: the interval is data, and data does
            // not get to turn the rotator into a pass-through by asking for zero.
            rotator.Cooldown = MathF.Max(def.Interval, SimConfig.TickDt);
        }
    }
}
