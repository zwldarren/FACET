using System;
using Facet.Core;
using NUnit.Framework;

namespace Facet.Tests
{
    /// <summary>
    /// EditMode tests for the splitter: the one-tile balancer whose ports are just the belts around it -
    /// a belt pointing in is an input, one pointing away an output - so merging, splitting and balancing
    /// are the same building on different streets. Worlds use the 20x12 test map with the hub at (4,5),
    /// lines kept clear of the Core so the sink cannot eat the items under test.
    /// </summary>
    public class SplitterTests
    {
        private static readonly Int2 Hub = new Int2(4, 5);

        /// <summary>How many items sit in a region - the count that says where a hub dealt them.</summary>
        private static int CountWhere(SimWorld world, Predicate<Vec2> inRegion)
        {
            int count = 0;
            foreach (ItemSnapshot item in Sim.ItemsIn(world))
                if (inRegion(item.Position)) count++;
            return count;
        }

        /// <summary>The left lane column north of (4,5).</summary>
        private static int LeftOut(SimWorld world) => CountWhere(world, p => p.X >= 4f && p.X < 5f && p.Y > 5.5f);

        /// <summary>The right lane column north of (5,5).</summary>
        private static int RightOut(SimWorld world) => CountWhere(world, p => p.X >= 5f && p.X < 6f && p.Y > 5.5f);

        [Test]
        public void OneIn_TwoOut_Alternates()
        {
            // 1x2 balancer facing North at (4,5) & (5,5): one input at (4,4), two outputs at (4,6) & (5,6).
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(4, 4), Dir.North, 1);
            Sim.Place(world, BuildKind.Splitter, Hub, Dir.North);
            Sim.LayRun(world, new Int2(4, 6), Dir.North, 3);
            Sim.LayRun(world, new Int2(5, 6), Dir.North, 3);

            for (int i = 0; i < 4; i++)
            {
                Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 4), Sim.Circle));
                Sim.Tick(world, 45);
            }
            Sim.Tick(world, 120);

            Assert.AreEqual(2, LeftOut(world), "two went out the left lane");
            Assert.AreEqual(2, RightOut(world), "two went out the right lane");
            Assert.AreEqual(4, Sim.ItemCount(world), "a splitter moves items, it never eats them");
            Assert.AreEqual(Shape.None, Sim.MachineAt(world, Hub).Carried, "and the balancer empties");
        }

        [Test]
        public void TwoIn_OneOut_Merges()
        {
            // 2-to-1 merge: two back inputs at (4,4) and (5,4), one front output at (4,6).
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(4, 4), Dir.North, 1);
            Sim.LayRun(world, new Int2(5, 4), Dir.North, 1);
            Sim.Place(world, BuildKind.Splitter, Hub, Dir.North);
            Sim.LayRun(world, new Int2(4, 6), Dir.North, 4);

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 4), Sim.Circle));
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(5, 4), Sim.TopHalfCircle));
            Sim.Tick(world, 60);
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 4), Sim.TopHalfCircle));
            Sim.Tick(world, 180);

            Assert.AreEqual(3, LeftOut(world), "all three merged out the single front output");
            Assert.AreEqual(3, Sim.ItemCount(world));
        }

        [Test]
        public void TwoIn_TwoOut_Balances()
        {
            // 2-to-2 balancer: two back feeds, two front outputs, dealing 2 and 2 out of 4.
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(4, 4), Dir.North, 1);
            Sim.LayRun(world, new Int2(5, 4), Dir.North, 1);
            Sim.Place(world, BuildKind.Splitter, Hub, Dir.North);
            Sim.LayRun(world, new Int2(4, 6), Dir.North, 3);
            Sim.LayRun(world, new Int2(5, 6), Dir.North, 3);

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 4), Sim.Circle));
            Sim.Tick(world, 45);
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(5, 4), Sim.Circle));
            Sim.Tick(world, 45);
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 4), Sim.Circle));
            Sim.Tick(world, 45);
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(5, 4), Sim.Circle));
            Sim.Tick(world, 180);

            Assert.AreEqual(2, LeftOut(world), "two went out the left lane");
            Assert.AreEqual(2, RightOut(world), "two went out the right lane");
            Assert.AreEqual(4, Sim.ItemCount(world));
        }

        [Test]
        public void ABlockedOutput_IsSkipped_NotStuckBehind()
        {
            // One front output jammed solid: the balancer deals around it to the free lane.
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(4, 4), Dir.North, 1);
            Sim.Place(world, BuildKind.Splitter, Hub, Dir.North);
            Sim.LayRun(world, new Int2(4, 6), Dir.North, 3);
            Sim.LayRun(world, new Int2(5, 6), Dir.North, 3);

            Assert.IsTrue(world.Belts.TryJam(new Int2(5, 6)), "the right output is jammed");

            for (int i = 0; i < 2; i++)
            {
                Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 4), Sim.Circle));
                Sim.Tick(world, 60);
            }

            Assert.AreEqual(2, LeftOut(world), "both went out the free left lane instead");
            Assert.IsFalse(world.Belts.HasItemAt(new Int2(5, 6)), "and none touched the jammed belt");
        }

        [Test]
        public void AFullOutput_Backpressures()
        {
            // Nowhere to go at all: the balancer holds its one item and stops taking, so the input backs up.
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(4, 3), Dir.North, 2);   // back in: (4,3) (4,4)
            Sim.Place(world, BuildKind.Splitter, Hub, Dir.North);
            Sim.LayRun(world, new Int2(4, 6), Dir.North, 1);   // the only output, one cell, full

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 6), Sim.TopHalfCircle));
            Sim.Tick(world, 60);

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 3), Sim.Circle));
            Sim.Tick(world, 90);
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 3), Sim.Circle), "a second follows it");
            Sim.Tick(world, 120);

            Assert.AreEqual(Sim.Circle, Sim.MachineAt(world, Hub).Carried,
                "the balancer holds the one it took");
            Assert.AreEqual(Sim.TopHalfCircle, Sim.ShapeAt(world, new Int2(4, 6)),
                "the full output is untouched");
            Assert.AreEqual(2, Sim.ItemCount(world),
                "two items on belts plus the one held: none lost");
        }

        [Test]
        public void ABeltRunningPast_IsNotAPort()
        {
            // A belt running alongside the 1x2 balancer (on x=6, beside the second tile at (5,5)) is ignored.
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(4, 4), Dir.North, 1);
            Sim.Place(world, BuildKind.Splitter, Hub, Dir.North);
            Sim.LayRun(world, new Int2(4, 6), Dir.North, 2);
            Sim.LayRun(world, new Int2(6, 4), Dir.North, 3);   // passing line: (6,4)..(6,6)

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(4, 4), Sim.Circle));
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(6, 4), Sim.TopHalfCircle));
            Sim.Tick(world, 150);

            Assert.AreEqual(Sim.Circle, Sim.ShapeAt(world, new Int2(4, 7)), "the circle went north");
            Assert.AreEqual(Sim.TopHalfCircle, Sim.ShapeAt(world, new Int2(6, 6)),
                "and the passing belt kept its own item");
            Assert.AreEqual(2, Sim.ItemCount(world));
        }
    }
}
