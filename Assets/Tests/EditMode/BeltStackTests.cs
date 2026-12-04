using System.Collections.Generic;
using Facet.Core;
using NUnit.Framework;

namespace Facet.Tests
{
    /// <summary>
    /// A merge stacks instead of speeding up: a belt cell holds as many items as the lines it carries (up to
    /// <see cref="BeltField.MaxStack"/>), and every item on every belt moves at the one base speed. The merge still
    /// carries all of its feeds - the stack is how - so what changes is what the player sees, not the throughput.
    /// </summary>
    public class BeltStackTests
    {
        /// <summary>Two back feeds into a 1x2 east-facing splitter at (4,9) &amp; (4,8); its outlet runs east along
        /// row 9 and carries two lines.</summary>
        private static SimWorld TwoIntoOne()
        {
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(3, 9), Dir.East, 1);
            Sim.LayRun(world, new Int2(3, 8), Dir.East, 1);
            Sim.Place(world, BuildKind.Splitter, new Int2(4, 9), Dir.East);
            Sim.LayRun(world, new Int2(5, 9), Dir.East, 15);
            Sim.Tick(world, 1);
            return world;
        }

        [Test]
        public void AnOrdinaryRun_HoldsOneItemPerTile()
        {
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(2, 9), Dir.East, 4);
            Sim.Tick(world, 1);

            Assert.AreEqual(1, world.Belts.CapacityAt(new Int2(3, 9)));
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(3, 9), Sim.Circle));
            Assert.IsFalse(world.Belts.TrySpawnItem(new Int2(3, 9), Sim.Square), "one line, one item");
            Assert.AreEqual(1, world.Belts.CountAt(new Int2(3, 9)));
        }

        [Test]
        public void AMergedRun_StacksAsManyAsItsLines()
        {
            SimWorld world = TwoIntoOne();
            var cell = new Int2(8, 9);

            Assert.AreEqual(2, world.Belts.LinesAt(cell));
            Assert.AreEqual(2, world.Belts.CapacityAt(cell), "two lines, room for two");
            Assert.IsTrue(world.Belts.TrySpawnItem(cell, Sim.Circle));
            Assert.IsTrue(world.Belts.TrySpawnItem(cell, Sim.Square), "the second stacks behind the first");
            Assert.IsFalse(world.Belts.TrySpawnItem(cell, Sim.Circle), "and a third does not fit");
            Assert.AreEqual(2, world.Belts.CountAt(cell));
        }

        [Test]
        public void EveryBelt_MovesAtTheSamePace_MergedOrNot()
        {
            SimWorld world = TwoIntoOne();
            var plain = new Int2(3, 9);
            var merged = new Int2(8, 9);
            world.Belts.TrySpawnItem(plain, Sim.Circle);
            world.Belts.TrySpawnItem(merged, Sim.Circle);

            Sim.Tick(world, 5);

            world.Belts.TryGet(plain, out BeltState a);
            world.Belts.TryGet(merged, out BeltState b);
            Assert.AreEqual(a.Progress, b.Progress, 1e-4f, "a merge no longer runs its items faster");
        }

        [Test]
        public void TheHeadLeaves_AndTheOneBehindStepsUp()
        {
            SimWorld world = TwoIntoOne();
            var cell = new Int2(8, 9);
            world.Belts.TrySpawnItem(cell, Sim.Circle);
            world.Belts.TrySpawnItem(cell, Sim.Square);

            Assert.IsTrue(world.Belts.TryTakeItem(cell, out Shape first));
            Assert.AreEqual(Sim.Circle, first, "the head is the oldest");
            Assert.AreEqual(1, world.Belts.CountAt(cell));
            Assert.IsTrue(world.Belts.TryGet(cell, out BeltState now));
            Assert.AreEqual(Sim.Square, now.Item, "and the one behind is the head now");
        }

        [Test]
        public void AStack_IsDrawnAsAStack()
        {
            SimWorld world = TwoIntoOne();
            var cell = new Int2(8, 9);
            world.Belts.TrySpawnItem(cell, Sim.Circle);
            world.Belts.TrySpawnItem(cell, Sim.Square);

            var items = new List<ItemSnapshot>();
            world.Belts.GetItems(items);
            ItemSnapshot circle = items.Find(i => i.Shape == Sim.Circle);
            ItemSnapshot square = items.Find(i => i.Shape == Sim.Square);

            Assert.AreNotEqual(circle.Position, square.Position, "the two are told apart on screen");
            Assert.Less(Vec2.Distance(circle.Position, square.Position), 0.3f, "but sit together on one tile");
        }

        [Test]
        public void TwoFeeds_StillArriveAtTwoASecond()
        {
            SimWorld world = TwoIntoOne();
            for (int t = 0; t < 30 * 12; t++)
            {
                world.Belts.TrySpawnItem(new Int2(3, 9), Sim.Circle);
                world.Belts.TrySpawnItem(new Int2(3, 8), Sim.Square);
                Sim.Tick(world, 1);
            }

            int onOutlet = 0;
            for (int x = 5; x < 20; x++) onOutlet += world.Belts.CountAt(new Int2(x, 9));
            Assert.Greater(onOutlet, 20, "a stacked merge carries both feeds - more than one line's fifteen tiles");
        }
    }
}
