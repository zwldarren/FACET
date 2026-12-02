using System;

namespace Facet.Core
{
    /// <summary>
    /// The 3-tile crossing bridge. Occupies an entry tile and an exit tile two cells ahead, jumping over
    /// the middle tile (which may hold any other belt, machine, or terrain). Eats anything delivered into
    /// the entry tile (except from the jumped middle tile), carries it for its definition's interval (0.25 s),
    /// and pushes it out the front of the exit tile onto the belt ahead.
    /// Every shape is accepted and nothing jams; a blocked exit holds the item at the far end.
    /// </summary>
    internal sealed class PipeBehavior : IMachineBehavior
    {
        public void Step(ref MachineState pipe, Int2 cell, in MachineTickContext ctx)
        {
            MachineDef def = ctx.Content.Machine(pipe.Build);

            MachineDelivery.TryJamWrongDelivery(ctx.Belts, cell, pipe.Direction, in def);

            if (pipe.Carried.IsEmpty)
            {
                // Empty pipe: swallow whatever is being delivered into the entry tile from any side
                // except the jumped middle tile (pipe.Direction).
                if (MachineDelivery.TryTakeInput(ctx.Belts, cell, in def, out Shape shape,
                        excludedSide: pipe.Direction))
                {
                    pipe.Carried = shape;
                    pipe.Cooldown = def.Interval;
                }

                MachineClock.Waiting(ref pipe, waiting: false);   // an empty pipe is not holding anything back
                return;
            }

            pipe.Cooldown = MathF.Max(0f, pipe.Cooldown - ctx.Dt);
            if (pipe.Cooldown > 0f)
            {
                MachineClock.Waiting(ref pipe, waiting: false);   // still crossing
                return;
            }

            // Push out the front of the exit tile (cell + 2*dir) onto the belt directly ahead (cell + 3*dir).
            Int2 exitTile = cell + pipe.Direction.Offset() * 2;
            bool landed = MachineDelivery.TryPushOutSide(ctx.Belts, exitTile, pipe.Direction, pipe.Carried);
            if (landed) pipe.Carried = Shape.None;

            MachineClock.Waiting(ref pipe, waiting: !landed && !MachineDelivery.IsOutput(ctx.Belts, exitTile, pipe.Direction));
        }
    }
}
