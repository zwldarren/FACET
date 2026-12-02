namespace Facet.Core
{
    /// <summary>
    /// The Core is also the bank. A belt delivering into its footprint is emptied: a <b>complete shape</b>
    /// (<see cref="Shape.IsFull"/>) becomes one spendable unit, anything less is destroyed, so the sink is
    /// the mint and the overflow drain. One full circle and one full square bank the same, which is what
    /// makes the rule a fact about the algebra rather than about which vein the map happens to have.
    /// Delivery uses the same rule every machine uses - the belt's direction must point in - making
    /// "route the money home" a layout problem.
    /// </summary>
    public sealed class CoreSinkSystem
    {
        private readonly TileGrid _grid;
        private readonly BeltField _belts;
        private readonly EconomyState _economy;

        /// <summary>The stream deliveries are reported on, so a view can flash the Core the tick money
        /// actually lands.</summary>
        private readonly SimEventBuffer _events;

        public CoreSinkSystem(TileGrid grid, BeltField belts, EconomyState economy, SimEventBuffer events)
        {
            _grid = grid;
            _belts = belts;
            _economy = economy;
            _events = events;
        }

        /// <summary>Empty every belt delivering into the Core's footprint. Runs once per tick.</summary>
        public void Step(Int2 coreOrigin)
        {
            // The cells a delivery can come from: the ring one tile around the footprint, checked in
            // a fixed perimeter order so which of two ready belts banks first is the map's decision.
            int minX = coreOrigin.X - 1;
            int minY = coreOrigin.Y - 1;
            int maxX = coreOrigin.X + CoreState.Size;
            int maxY = coreOrigin.Y + CoreState.Size;

            for (int x = minX; x <= maxX; x++) TrySink(new Int2(x, minY));   // south row
            for (int x = minX; x <= maxX; x++) TrySink(new Int2(x, maxY));   // north row
            for (int y = coreOrigin.Y; y < coreOrigin.Y + CoreState.Size; y++)
            {
                TrySink(new Int2(minX, y));   // west column
                TrySink(new Int2(maxX, y));   // east column
            }
        }

        /// <summary>True when at least one belt around the Core's perimeter points into the Core.</summary>
        public static bool HasInboundBelt(TileGrid grid, BeltField belts, Int2 coreOrigin)
        {
            int minX = coreOrigin.X - 1;
            int minY = coreOrigin.Y - 1;
            int maxX = coreOrigin.X + CoreState.Size;
            int maxY = coreOrigin.Y + CoreState.Size;

            for (int x = minX; x <= maxX; x++)
            {
                if (PointsIntoCore(grid, belts, new Int2(x, minY))) return true;
                if (PointsIntoCore(grid, belts, new Int2(x, maxY))) return true;
            }
            for (int y = coreOrigin.Y; y < coreOrigin.Y + CoreState.Size; y++)
            {
                if (PointsIntoCore(grid, belts, new Int2(minX, y))) return true;
                if (PointsIntoCore(grid, belts, new Int2(maxX, y))) return true;
            }
            return false;
        }

        private static bool PointsIntoCore(TileGrid grid, BeltField belts, Int2 cell)
            => belts.TryGet(cell, out BeltState belt)
               && grid.Get(cell + belt.Direction.Offset()) == TileKind.Core;

        private void TrySink(Int2 cell)
        {
            if (!_belts.TryGet(cell, out BeltState belt)) return;
            if (belt.Jammed || belt.Item.IsEmpty || belt.Progress < 1f) return;
            if (_grid.Get(cell + belt.Direction.Offset()) != TileKind.Core) return;

            _belts.TryTakeItem(cell, out Shape shape);
            if (shape.IsFull)
            {
                _economy.Bank(1);
                _events.Banked(cell, shape);
            }

            // Anything less than complete is the overflow drain: a stray half is destroyed, no event
            // reported.
        }
    }
}
