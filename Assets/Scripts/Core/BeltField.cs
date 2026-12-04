using System;
using System.Collections.Generic;

namespace Facet.Core
{
    /// <summary>State of one belt cell, read as its <em>head</em>: the oldest item on the tile, the one a machine
    /// or the Core takes and the one that hands on. A merged cell stacks up to as many items as the lines it carries
    /// (<see cref="BeltField.CapacityAt"/>) behind the head, all at the one base speed, so a cell's throughput is
    /// <see cref="SimConfig.BeltSpeed"/> times its lines - and a jam is still a single locatable cell.</summary>
    public struct BeltState
    {
        /// <summary>Which way items leave this cell.</summary>
        public Dir Direction;

        /// <summary>Shape riding this cell, or nothing.</summary>
        public Shape Item;

        /// <summary>0 at the cell's entry edge, 1 at its exit edge. Sits at 1 while queued. The path between
        /// is an L through the cell centre: the first half runs along <see cref="Entry"/>, the second along
        /// <see cref="Direction"/>, so a straight cell (the two equal) is the straight line it always was.</summary>
        public float Progress;

        /// <summary>Which way the item was travelling when it came onto this cell - the side it came in
        /// through is <c>Entry.Opposite()</c>. Set by every way an item arrives: a hand-off from the belt
        /// behind (that belt's <see cref="Direction"/>), a machine's delivery (the side it pushes out of),
        /// or a bare spawn (this cell's own <see cref="Direction"/>, i.e. straight through). Meaningless on
        /// an empty cell.</summary>
        public Dir Entry;

        /// <summary>Where the item was at the end of the previous tick, for view interpolation.</summary>
        public Vec2 PreviousWorldPosition;

        /// <summary>A jammed cell freezes its item and refuses anything from upstream. Only a machine whose
        /// diet refuses an item jams a belt - see <see cref="MachineDef.Diet"/> - so a jam is always the
        /// answer to "what did I feed that thing".</summary>
        public bool Jammed;

        /// <summary>The item on this cell has reached the exit edge and the cell it points at will never
        /// take it: bare ground, or off the map. Nothing is refusing it and nothing is wrong with it - the
        /// line simply ends in the air, which is why the flag is not <see cref="Jammed"/> and why it is
        /// <em>derived</em> rather than latched: laying one more belt, or a sink, is the fix, and the marker
        /// has to go the tick it does.</summary>
        public bool Blocked;

        public bool HasItem => !Item.IsEmpty;
    }

    /// <summary>One item, flattened for the view layer.</summary>
    public struct ItemSnapshot
    {
        public Shape Shape;
        public Vec2 PreviousPosition;
        public Vec2 Position;
    }

    /// <summary>One belt cell, flattened for the view layer.</summary>
    public struct BeltSnapshot
    {
        public Int2 Cell;
        public Dir Direction;
        public bool Jammed;

        /// <summary>Parked at the end of a line that goes nowhere - the bed's other warning colour.</summary>
        public bool Blocked;

        /// <summary>How many lines this cell carries - <see cref="BeltField.LinesAt"/>: 1 on an ordinary run,
        /// more downstream of a merge, and how many items the tile stacks at once.</summary>
        public int Lines;
    }

    /// <summary>The belt layer: one <see cref="BeltState"/> per tile, indexed exactly like
    /// <see cref="TileGrid"/>. Whether a tile <em>is</em> a belt stays <see cref="TileGrid"/>'s business
    /// (<see cref="TileKind.Belt"/>); this stores only what is riding it. Where a belt may be laid is
    /// <see cref="TerrainField.CanLayBelt"/>: ground and ore take transport, so a run can cross a vein
    /// while rock, water and void take nothing.
    ///
    /// Determinism: every field is a fixed-length array walked by linear index, so no update depends on
    /// dictionary order. The one order-sensitive decision - which of two belts feeding a cell gets it -
    /// is settled by a fixed rule (<see cref="ResolveHandoffs"/>).</summary>
    public sealed class BeltField
    {
        /// <summary>Progress is snapped to exactly 1 once it lands this close, so an item can never be
        /// left a few float ulps below the hand-off threshold and queue forever. 1e-4 of a tile is far
        /// below one screen pixel.</summary>
        private const float ProgressEpsilon = 1e-4f;

        private const byte MemoTrue = 1;
        private const byte MemoFalse = 2;

        private readonly TileGrid _grid;

        /// <summary>The ground, for the one thing a removal owes it: handing the tile back exactly as the
        /// map drew it - a belt crossing a vein leaves the vein, one over bare ground leaves bare ground,
        /// without this layer remembering which was which.</summary>
        private readonly TerrainField _terrain;

        /// <summary>The stream jams and fixes are reported on. Derived telemetry: nothing here reads
        /// it back, so the belt layer's determinism does not depend on it.</summary>
        private readonly SimEventBuffer _events;

        private readonly BeltState[] _state;

        /// <summary>How many items one cell can hold at once: as many as the lines it carries, up to this. A merge
        /// stacks its lines on one tile instead of running them through it faster.</summary>
        public const int MaxStack = BeltFlow.MaxLines;

        private const int QueueSlots = MaxStack - 1;

        /// <summary>The items behind a cell's head, oldest first: <see cref="BeltState"/> is the head - the one a
        /// machine or the Core takes, and the one that hands on - and these ride behind it on the same tile.
        /// <see cref="QueueSlots"/> per cell, the first <c>_queued[i]</c> of them in use.</summary>
        private readonly QueuedItem[] _queue;
        private readonly byte[] _queued;

        private struct QueuedItem
        {
            public Shape Item;
            public float Progress;
            public Dir Entry;
            public Vec2 PreviousWorldPosition;
        }

        /// <summary>How many lines each cell carries, as <see cref="BeltFlow"/> last read the layout. 0 - a cell
        /// laid since - reads as 1, so a new belt runs at the base speed until the next tick says otherwise.
        /// Kept beside <see cref="_state"/> rather than in it: it is a fact about the layout, not about what is
        /// riding the cell, and it must survive a jam being cleared.</summary>
        private readonly byte[] _lines;

        private readonly byte[] _memo;
        private readonly bool[] _visiting;

        /// <summary>Commit list for the current tick, in post-order: successors before predecessors.</summary>
        private readonly List<int> _handoffOrder = new List<int>();

        /// <summary>Bumped by every change a renderer would have to redraw. Items moving deliberately do
        /// not bump it - they are drawn every frame, while the belt bed only changes when it is built.</summary>
        public int Revision { get; private set; }

        /// <summary>How many belt cells are blocked right now. Maintained on mutation, because the HUD
        /// reads it every frame and the twist's whole failure mode is "how many segments are red".</summary>
        public int JamCount { get; private set; }

        /// <summary>
        /// How many cells are holding an item that has nowhere to go. Counted beside <see cref="JamCount"/>
        /// and reported with it, because to a player the two are the same news - the line has stopped - and
        /// this is the one the HUD could not see before: a line that ends in the air was silent, so the first
        /// symptom of a lane nobody wants was a machine three tiles back that had quietly stopped.
        /// </summary>
        public int BlockedCount { get; private set; }

        public BeltField(TileGrid grid, TerrainField terrain, SimEventBuffer events)
        {
            _grid = grid ?? throw new ArgumentNullException(nameof(grid));
            _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
            _events = events ?? throw new ArgumentNullException(nameof(events));

            int cells = grid.Width * grid.Height;
            _state = new BeltState[cells];
            _queue = new QueuedItem[cells * QueueSlots];
            _queued = new byte[cells];
            _lines = new byte[cells];
            _memo = new byte[cells];
            _visiting = new bool[cells];
        }

        public bool Has(Int2 cell) => _grid.Get(cell) == TileKind.Belt;

        public bool TryGet(Int2 cell, out BeltState state)
        {
            if (!Has(cell))
            {
                state = default;
                return false;
            }
            state = _state[_grid.Index(cell)];
            return true;
        }

        public bool HasItemAt(Int2 cell) => Has(cell) && _state[_grid.Index(cell)].HasItem;

        public bool IsJammed(Int2 cell) => Has(cell) && _state[_grid.Index(cell)].Jammed;

        /// <summary>Is the item on this cell parked at the end of a line that goes nowhere?</summary>
        public bool IsBlocked(Int2 cell) => Has(cell) && _state[_grid.Index(cell)].Blocked;

        /// <summary>
        /// How many lines this belt carries: 1 on an ordinary run, 2 downstream of two lines merging, and so on
        /// up to <see cref="BeltFlow.MaxLines"/>. The cell stacks that many items at once at the base speed, so it
        /// carries that many times as much - which is what lets a merge keep up with both of the lines feeding it.
        /// 0 off a belt.
        /// </summary>
        public int LinesAt(Int2 cell) => Has(cell) ? LinesOf(_grid.Index(cell)) : 0;

        /// <summary>How many items this belt cell holds right now: its head and the ones stacked behind it.</summary>
        public int CountAt(Int2 cell) => Has(cell) ? CountOf(_grid.Index(cell)) : 0;

        /// <summary>How many items this belt cell can hold: one per line it carries, up to <see cref="MaxStack"/>.
        /// 0 off a belt.</summary>
        public int CapacityAt(Int2 cell) => Has(cell) ? CapacityOf(_grid.Index(cell)) : 0;

        private int CountOf(int index) => (_state[index].HasItem ? 1 : 0) + _queued[index];

        private int CapacityOf(int index) => Math.Min(MaxStack, LinesOf(index));

        /// <summary>Put an item on a cell: as its head when it has none, otherwise at the back of its stack. The
        /// caller has checked the room.</summary>
        private void Enqueue(int index, Shape item, float progress, Dir entry, Vec2 previous)
        {
            if (!_state[index].HasItem)
            {
                _state[index].Item = item;
                _state[index].Progress = progress;
                _state[index].Entry = entry;
                _state[index].PreviousWorldPosition = previous;
                return;
            }

            int q = index * QueueSlots + _queued[index];
            _queue[q] = new QueuedItem { Item = item, Progress = progress, Entry = entry, PreviousWorldPosition = previous };
            _queued[index]++;
        }

        /// <summary>The head has gone (handed on, taken, or destroyed with a jam): the oldest item behind it steps
        /// up, keeping where it had got to on the tile.</summary>
        private void PromoteQueue(int index)
        {
            _state[index].Item = Shape.None;
            _state[index].Progress = 0f;
            if (_queued[index] == 0) return;

            int baseSlot = index * QueueSlots;
            QueuedItem next = _queue[baseSlot];
            _state[index].Item = next.Item;
            _state[index].Progress = next.Progress;
            _state[index].Entry = next.Entry;
            _state[index].PreviousWorldPosition = next.PreviousWorldPosition;

            for (int k = 1; k < _queued[index]; k++) _queue[baseSlot + k - 1] = _queue[baseSlot + k];
            _queued[index]--;
            _queue[baseSlot + _queued[index]] = default;
        }

        private void ClearQueue(int index)
        {
            for (int k = 0; k < QueueSlots; k++) _queue[index * QueueSlots + k] = default;
            _queued[index] = 0;
        }

        private int LinesOf(int index) => _lines[index] == 0 ? 1 : _lines[index];

        /// <summary>Record what <see cref="BeltFlow"/> read off the layout. A change is a redraw - the chevrons
        /// slide at the new pace - so it bumps <see cref="Revision"/>; the same answer again does not.</summary>
        internal void SetLines(int index, int lines)
        {
            byte value = (byte)lines;
            if (_lines[index] == value) return;

            _lines[index] = value;
            Revision++;
        }

        /// <summary>Lay a new belt. Fails out of bounds, on a tile that already holds something, on
        /// ground that takes no transport, or on an existing belt. Ground and ore both take one
        /// (<see cref="TerrainField.CanLayBelt"/>), so a run can cross a vein.</summary>
        public bool TryPlace(Int2 cell, Dir direction)
        {
            if (!_terrain.CanLayBelt(cell)) return false;

            _grid.Set(cell, TileKind.Belt);
            int i = _grid.Index(cell);
            _state[i] = default;
            _state[i].Direction = direction;
            ClearQueue(i);
            _lines[i] = 0;
            Revision++;
            return true;
        }

        /// <summary>Re-point an existing belt. Used by the drag while it still owns the cell it laid, so
        /// dragging never silently rotates a belt the player placed earlier.</summary>
        public bool TrySetDirection(Int2 cell, Dir direction)
        {
            if (!Has(cell)) return false;
            _state[_grid.Index(cell)].Direction = direction;
            Revision++;
            return true;
        }

        /// <summary>Remove a belt and destroy whatever it carried. The ground comes back: a belt crossing
        /// a vein leaves the vein, not a hole.</summary>
        public bool TryRemove(Int2 cell)
        {
            if (!Has(cell)) return false;

            int i = _grid.Index(cell);
            if (_state[i].Jammed) JamCount--;
            if (_state[i].Blocked) BlockedCount--;
            _state[i] = default;
            ClearQueue(i);
            _lines[i] = 0;
            _terrain.Release(cell);
            Revision++;
            return true;
        }

        /// <summary>Block a cell. The item on it freezes where it stands rather than snapping to a
        /// canonical position, so a jam reads as "stuck here", and everything upstream backs up behind
        /// it.</summary>
        public bool TryJam(Int2 cell)
        {
            if (!Has(cell)) return false;

            int i = _grid.Index(cell);
            if (_state[i].Jammed) return true;
            _state[i].Jammed = true;
            JamCount++;
            Revision++;

            // The item that caused the jam, reported with it: a sound or a log line wants to say
            // *what* arrived wrong, not just that something did.
            _events.Jammed(cell, _state[i].Item);
            return true;
        }

        /// <summary>Clear a jam and destroy the item that caused it. Destroying the item is not
        /// optional: leave it in place and the very next tick re-jams the same cell.</summary>
        public bool TryClearJam(Int2 cell)
        {
            if (!Has(cell)) return false;

            int i = _grid.Index(cell);
            if (_state[i].Jammed) JamCount--;
            _state[i].Jammed = false;
            PromoteQueue(i);
            Revision++;
            _events.JamCleared(cell);
            return true;
        }

        /// <summary>Take the item off a cell and keep the belt - how a turret eats and an operator takes
        /// its delivery: the machine consumes the delivery and the line carries on. The caller decides
        /// whether the shape was right; this only moves it.
        ///
        /// A jammed cell is eaten from like any other, and the jam goes with the item: a jam is "something
        /// is stuck here and it will not move on its own", and a machine that destroys what it takes is
        /// exactly the thing that moves it on. Left set, the flag would outlive the item and redden a cell
        /// with nothing on it. A machine whose diet made the jam never reaches this - its own intake refuses
        /// the shape - so the offending item still waits for the right-click that clears it.</summary>
        public bool TryTakeItem(Int2 cell, out Shape shape)
        {
            shape = Shape.None;
            if (!Has(cell)) return false;

            int i = _grid.Index(cell);
            if (!_state[i].HasItem) return false;

            shape = _state[i].Item;
            PromoteQueue(i);

            if (_state[i].Jammed)
            {
                _state[i].Jammed = false;
                JamCount--;
                _events.JamCleared(cell);
            }

            return true;
        }

        /// <summary>Drop an item onto an empty, unjammed belt cell, entering straight along the cell's own
        /// direction. The tests use this, which is why it is not gated behind anything; a machine that
        /// knows which side it delivers from uses the overload that says so.</summary>
        public bool TrySpawnItem(Int2 cell, Shape shape)
            => Has(cell) && TrySpawnItem(cell, shape, _state[_grid.Index(cell)].Direction);

        /// <summary>Put a freshly mined piece on a belt that stands on ore: it starts at the cell's centre - where
        /// the vein's figure is drawn - and rides out to the exit, so it is seen leaving the ore rather than
        /// coming in from the tile behind it. Same refusals as <see cref="TrySpawnItem(Int2, Shape)"/>.</summary>
        public bool TrySpawnMined(Int2 cell, Shape shape)
        {
            if (!TrySpawnItem(cell, shape)) return false;

            int i = _grid.Index(cell);
            if (_queued[i] == 0)
            {
                _state[i].Progress = 0.5f;
                _state[i].PreviousWorldPosition = WorldPositionOf(cell, 0.5f, _state[i].Entry, _state[i].Direction);
            }
            else
            {
                int q = i * QueueSlots + _queued[i] - 1;
                _queue[q].Progress = 0.5f;
                _queue[q].PreviousWorldPosition = SlotPosition(i, _queued[i], 0.5f, _queue[q].Entry);
            }
            return true;
        }

        /// <summary>Drop an item onto an empty, unjammed belt cell as if it had arrived travelling
        /// <paramref name="entry"/>: it starts on the edge it came in through and rides through the centre
        /// to the cell's exit, so a machine beside a belt that turns delivers into the turn rather than
        /// onto the far edge. Operators and pipes deliver through this.</summary>
        public bool TrySpawnItem(Int2 cell, Shape shape, Dir entry)
        {
            if (shape.IsEmpty || !Has(cell)) return false;

            int i = _grid.Index(cell);
            if (_state[i].Jammed || CountOf(i) >= CapacityOf(i)) return false;

            int slot = CountOf(i);
            Enqueue(i, shape, 0f, entry, SlotPosition(i, slot, 0f, entry));
            return true;
        }

        /// <summary>Advance every item by one fixed step. Call once per simulation tick.</summary>
        public void Step(float dt, float beltSpeed)
        {
            SnapshotPreviousPositions();
            AdvanceProgress(dt, beltSpeed);
            ResolveHandoffs();
            UpdateBlocked();
        }

        /// <summary>
        /// Re-decide, for every cell, whether the item on it has anywhere to go. Live rather than latched,
        /// unlike a jam: a jam is a refusal and stays until the player clears it, while a dead end is
        /// geometry - one more belt, or a sink, is the cure, and the marker has to go the tick it does.
        ///
        /// Only the head of a line shows. A cell pointing at a belt whose own item is stuck is a queue
        /// rather than a dead end, and marking the whole queue would say "eleven problems" about one.
        /// </summary>
        private void UpdateBlocked()
        {
            for (int i = 0; i < _state.Length; i++)
            {
                BeltState s = _state[i];
                bool blocked = s.HasItem && !s.Jammed && s.Progress >= 1f
                    && !Takes(_grid.CellOf(i) + s.Direction.Offset());

                if (blocked == s.Blocked) continue;

                _state[i].Blocked = blocked;
                if (blocked) BlockedCount++;
                else BlockedCount--;
                Revision++;
            }
        }

        /// <summary>Will something take an item off this cell? A belt hands it on and a machine or the Core
        /// eats it (<see cref="TileKindExtensions.Takes"/>); bare ground takes nothing, and neither does a
        /// wall, however solid it is. This is the whole of "the line ends in the air".</summary>
        private bool Takes(Int2 cell) => _grid.InBounds(cell) && _grid.Get(cell).Takes();

        /// <summary>Remember where every item is now, so the view can interpolate from here next frame.</summary>
        private void SnapshotPreviousPositions()
        {
            for (int i = 0; i < _state.Length; i++)
            {
                if (!_state[i].HasItem) continue;
                _state[i].PreviousWorldPosition = PositionOf(i);
                for (int k = 0; k < _queued[i]; k++)
                {
                    int q = i * QueueSlots + k;
                    _queue[q].PreviousWorldPosition = SlotPosition(i, k + 1, _queue[q].Progress, _queue[q].Entry);
                }
            }
        }

        /// <summary>Pass 1. An item advances to the end of its own cell and no further - it need not know
        /// whether the next cell is free, because progress 1 <em>is</em> the boundary it queues on. Each cell
        /// moves its items at <paramref name="beltSpeed"/>, merged or not; a merged run keeps up with its feeders by
        /// stacking them, not by moving faster.</summary>
        private void AdvanceProgress(float dt, float beltSpeed)
        {
            // One speed for every belt: a merge stacks its lines on the tile (see MaxStack) rather than running them
            // through it faster, so what the player sees moving is always the same pace.
            float step = beltSpeed * dt;

            for (int i = 0; i < _state.Length; i++)
            {
                if (!_state[i].HasItem || _state[i].Jammed) continue;

                if (_state[i].Progress < 1f)
                {
                    float p = _state[i].Progress + step;
                    _state[i].Progress = p >= 1f - ProgressEpsilon ? 1f : p;
                }

                for (int k = 0; k < _queued[i]; k++)
                {
                    int q = i * QueueSlots + k;
                    if (_queue[q].Progress >= 1f) continue;
                    float p = _queue[q].Progress + step;
                    _queue[q].Progress = p >= 1f - ProgressEpsilon ? 1f : p;
                }
            }
        }

        /// <summary>Passes 2 and 3. Decide who may move, then commit.
        ///
        /// This split is the whole reason the file exists. When a belt is packed, every item reaches
        /// progress 1 on the same tick and every successor is "occupied", so moving in place during one
        /// sweep collapses throughput and testing the raw snapshot deadlocks outright. Resolving "may I
        /// hand off" as a fixpoint first (a successor vacating this tick counts as free) makes a packed
        /// belt shift one cell as a train, at zero world-space motion.</summary>
        private void ResolveHandoffs()
        {
            // Pass 2: evaluate against one frozen snapshot and record the commit order.
            Array.Clear(_memo, 0, _memo.Length);
            Array.Clear(_visiting, 0, _visiting.Length);
            _handoffOrder.Clear();
            for (int i = 0; i < _memo.Length; i++) CanHandoff(i);

            // Pass 3: commit in post-order, so a cell vacating this tick is emptied before the cell
            // behind it fills it. Writing in plain index order would overwrite the item of a cell that
            // had not moved yet and then move the wrong item.
            for (int k = 0; k < _handoffOrder.Count; k++)
            {
                int i = _handoffOrder[k];

                int n = _grid.Index(_grid.CellOf(i) + _state[i].Direction.Offset());

                // Room is read now, after every cell ahead has committed: a full cell whose head left this tick
                // has room again, and a merge's claimants fill the stack in commit order until it is full.
                if (CountOf(n) >= CapacityOf(n)) continue;

                // It came in travelling the way the cell behind points, whichever way this cell points - so it
                // starts on the shared edge, where the cell behind left it, and turns at the centre.
                Enqueue(n, _state[i].Item, 0f, _state[i].Direction, _state[i].PreviousWorldPosition);
                PromoteQueue(i);
            }
        }

        /// <summary>May the item on <paramref name="index"/> move on this tick? Memoised, and appended to
        /// <see cref="_handoffOrder"/> on the way out so predecessors are committed after successors. A
        /// cycle - a full loop of belts - is the one shape that genuinely deadlocks, so it evaluates
        /// false.</summary>
        private bool CanHandoff(int index)
        {
            byte memo = _memo[index];
            if (memo == MemoTrue) return true;
            if (memo == MemoFalse) return false;
            if (_visiting[index]) return false;

            _visiting[index] = true;
            bool result = ComputeCanHandoff(index);
            _visiting[index] = false;

            _memo[index] = result ? MemoTrue : MemoFalse;
            if (result) _handoffOrder.Add(index);
            return result;
        }

        private bool ComputeCanHandoff(int index)
        {
            BeltState s = _state[index];
            if (!s.HasItem || s.Jammed || s.Progress < 1f) return false;

            Int2 next = _grid.CellOf(index) + s.Direction.Offset();
            if (!_grid.InBounds(next) || _grid.Get(next) != TileKind.Belt) return false;  // end of the line

            int n = _grid.Index(next);
            if (_state[n].Jammed) return false;
            if (CountOf(n) < CapacityOf(n)) return true;

            // Full: room opens only if its head moves on this tick.
            return _state[n].Progress >= 1f && CanHandoff(n);
        }

        /// <summary>Wipe every cell. Only used by a restart, which clears the tile grid itself first.</summary>
        public void Clear()
        {
            Array.Clear(_state, 0, _state.Length);
            Array.Clear(_queue, 0, _queue.Length);
            Array.Clear(_queued, 0, _queued.Length);
            Array.Clear(_lines, 0, _lines.Length);
            JamCount = 0;
            BlockedCount = 0;
            Revision++;
        }

        /// <summary>Every belt cell, in stable linear-index order.</summary>
        public void GetBelts(List<BeltSnapshot> into)
        {
            into.Clear();
            for (int i = 0; i < _state.Length; i++)
            {
                Int2 cell = _grid.CellOf(i);
                if (_grid.Get(cell) != TileKind.Belt) continue;

                into.Add(new BeltSnapshot
                {
                    Cell = cell,
                    Direction = _state[i].Direction,
                    Jammed = _state[i].Jammed,
                    Blocked = _state[i].Blocked,
                    Lines = LinesOf(i),
                });
            }
        }

        /// <summary>Every jammed cell, in the same stable linear-index order as <see cref="GetBelts"/>.
        /// <see cref="JamCount"/> answers "how many"; this answers "which ones", which a player needs the
        /// moment the segment to right-click is off the screen. A dedicated walk rather than a filtered
        /// <see cref="GetBelts"/>: a jam is the one state a view has to go and find.</summary>
        public void GetJammed(List<Int2> into)
        {
            into.Clear();
            if (JamCount == 0) return;

            for (int i = 0; i < _state.Length; i++)
            {
                if (!_state[i].Jammed) continue;
                into.Add(_grid.CellOf(i));
            }
        }

        /// <summary>Every blocked cell, in the same stable order and for the same reason as
        /// <see cref="GetJammed"/>: <see cref="BlockedCount"/> answers "how many", and the moment a line's
        /// dead end is off the screen the player needs "which ones" - the marker on the radar is the only
        /// thing that says where the missing belt goes.</summary>
        public void GetBlocked(List<Int2> into)
        {
            into.Clear();
            if (BlockedCount == 0) return;

            for (int i = 0; i < _state.Length; i++)
            {
                if (!_state[i].Blocked) continue;
                into.Add(_grid.CellOf(i));
            }
        }

        /// <summary>Every item, with the world positions the view interpolates between.</summary>
        public void GetItems(List<ItemSnapshot> into)
        {
            into.Clear();
            for (int i = 0; i < _state.Length; i++)
            {
                ref readonly BeltState s = ref _state[i];
                if (!s.HasItem) continue;

                Int2 cell = _grid.CellOf(i);
                into.Add(new ItemSnapshot
                {
                    Shape = s.Item,
                    PreviousPosition = s.PreviousWorldPosition,
                    Position = WorldPositionOf(cell, s.Progress, s.Entry, s.Direction),
                });

                for (int k = 0; k < _queued[i]; k++)
                {
                    QueuedItem q = _queue[i * QueueSlots + k];
                    into.Add(new ItemSnapshot
                    {
                        Shape = q.Item,
                        PreviousPosition = q.PreviousWorldPosition,
                        Position = SlotPosition(i, k + 1, q.Progress, q.Entry),
                    });
                }
            }
        }

        /// <summary>Where the item on cell <paramref name="index"/> is now.</summary>
        /// <summary>How far each item stacked behind the head is drawn off it, in tiles: up and to the left, so a
        /// stack reads as a pile of the same pieces rather than as one.</summary>
        public const float StackOffset = 0.11f;

        /// <summary>Where the item in stack slot <paramref name="slot"/> (0 is the head) is drawn.</summary>
        private Vec2 SlotPosition(int index, int slot, float progress, Dir entry)
        {
            Vec2 at = WorldPositionOf(_grid.CellOf(index), progress, entry, _state[index].Direction);
            return slot == 0 ? at : at + new Vec2(-StackOffset * slot, StackOffset * slot);
        }

        private Vec2 PositionOf(int index)
        {
            ref readonly BeltState s = ref _state[index];
            return WorldPositionOf(_grid.CellOf(index), s.Progress, s.Entry, s.Direction);
        }

        /// <summary>
        /// World position of an item at a given progress along its cell's L. Progress 0 sits on the edge it
        /// came in through (half a tile behind the centre along <paramref name="entry"/>), 0.5 on the centre,
        /// and 1 on the exit edge (half a tile past the centre along <paramref name="exit"/>). Progress 1 of
        /// one cell and progress 0 of its successor are therefore the same point whichever way either cell
        /// turns - a hand-off never visibly jumps - and the path is one tile long either way, so a turn costs
        /// no throughput. With <paramref name="entry"/> equal to <paramref name="exit"/> this is the straight
        /// line a belt has always drawn.
        ///
        /// Public so a view (or a test) that wants "where would an item be" asks the one statement the tick
        /// uses rather than re-deriving it.
        /// </summary>
        public Vec2 WorldPositionOf(Int2 cell, float progress, Dir entry, Dir exit)
        {
            Vec2 centre = _grid.CellCenter(cell);
            return progress < 0.5f
                ? centre + entry.ToVec() * (progress - 0.5f)
                : centre + exit.ToVec() * (progress - 0.5f);
        }
    }
}
