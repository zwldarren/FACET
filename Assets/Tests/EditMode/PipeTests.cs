using Facet.Core;
using NUnit.Framework;

namespace Facet.Tests
{
    /// <summary>
    /// EditMode tests for the 3-tile bridge pipe: occupies entry (cell) and exit (cell + 2*dir),
    /// jumps over the middle tile (which may hold any belt, machine, or terrain), and delivers
    /// out the front of the exit tile onto the belt ahead (cell + 3*dir).
    /// </summary>
    public class PipeTests
    {
        /// <summary>A north-facing 3-tile pipe: belt (5,3) feeds entry (5,4), bridge jumps (5,5),
        /// exit stands at (5,6), and pushes onto the belt at (5,7)-(5,8). Core sits at (8,4)-(11,7).</summary>
        private static SimWorld PipeWorld()
        {
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(5, 3), Dir.North, 1);
            Sim.Place(world, BuildKind.Pipe, new Int2(5, 4), Dir.North);
            Sim.LayRun(world, new Int2(5, 7), Dir.North, 2);
            return world;
        }

        [Test]
        public void Pipe_CarriesAnItem_OverOneTile()
        {
            SimWorld world = PipeWorld();

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(5, 3), Sim.Circle));
            Sim.Tick(world, 120);

            Assert.IsFalse(world.Belts.HasItemAt(new Int2(5, 4)), "the pipe swallows the delivery");
            Assert.IsTrue(world.Belts.HasItemAt(new Int2(5, 8)),
                "the item crossed the 3-tile bridge and rode on to the end of the line");
            Assert.AreEqual(1, Sim.ItemCount(world), "nothing lost, nothing duplicated");
            Assert.AreEqual(0, world.Belts.JamCount, "a pipe is transport: it never jams");
        }

        [Test]
        public void Pipe_LetsTwoBeltsCross()
        {
            // A vertical 3-tile bridge whose middle tile (5,2) is a horizontal belt:
            // entry (5,1), jumped middle (5,2), exit (5,3), landing belt (5,4)-(5,5).
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(5, 0), Dir.North, 1);
            Sim.LayRun(world, new Int2(3, 2), Dir.East, 5);     // (3,2) .. (7,2), through (5,2)
            Sim.Place(world, BuildKind.Pipe, new Int2(5, 1), Dir.North);
            Sim.LayRun(world, new Int2(5, 4), Dir.North, 2);    // (5,4) (5,5)

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(5, 0), Sim.Circle));
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(3, 2), Sim.TopHalfCircle));
            Sim.Tick(world, 180);

            Assert.AreEqual(Sim.Circle, Sim.ShapeAt(world, new Int2(5, 5)),
                "the vertical item crossed over the horizontal belt");
            Assert.AreEqual(Sim.TopHalfCircle, Sim.ShapeAt(world, new Int2(7, 2)),
                "and the horizontal belt never noticed");
            Assert.AreEqual(2, Sim.ItemCount(world));
        }

        [Test]
        public void Pipe_HoldsItsItem_WhenTheLandingIsBlocked()
        {
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(5, 3), Dir.North, 1);
            Sim.Place(world, BuildKind.Pipe, new Int2(5, 4), Dir.North);
            Sim.LayRun(world, new Int2(5, 7), Dir.North, 1);   // the landing ahead of exit (5,6), with nowhere beyond

            // Park a blocker on the landing cell, then feed the pipe.
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(5, 7), Sim.TopHalfCircle));
            Sim.Tick(world, 60);
            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(5, 3), Sim.Circle));
            Sim.Tick(world, 90);

            MachineState pipe = Sim.MachineAt(world, new Int2(5, 4));
            Assert.AreEqual(Sim.Circle, pipe.Carried,
                "no room at the landing: the item waits inside the pipe instead of vanishing");
            Assert.AreEqual(Sim.TopHalfCircle, Sim.ShapeAt(world, new Int2(5, 7)));

            // Make room and the pipe lets go.
            Assert.IsTrue(world.Belts.TryRemove(new Int2(5, 7)));
            Sim.LayRun(world, new Int2(5, 7), Dir.North, 2);
            Sim.Tick(world, 120);

            Assert.AreEqual(Shape.None, Sim.MachineAt(world, new Int2(5, 4)).Carried);
            Assert.AreEqual(Sim.Circle, Sim.ShapeAt(world, new Int2(5, 8)));
            Assert.AreEqual(1, Sim.ItemCount(world), "the blocker was deleted with its belt; only the circle remains");
        }

        [Test]
        public void Pipe_EatsFromAnyEntrySide_AndCarriesAnyShape()
        {
            // Fed from the east side of the entry tile (5,4): transport takes any shape and delivers out (5,6) -> (5,7).
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(7, 4), Dir.West, 2);    // (7,4) (6,4), pointing into entry (5,4)
            Sim.Place(world, BuildKind.Pipe, new Int2(5, 4), Dir.North);
            Sim.LayRun(world, new Int2(5, 7), Dir.North, 2);

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(7, 4), Sim.Circle));
            Sim.Tick(world, 150);
            Assert.AreEqual(Sim.Circle, Sim.ShapeAt(world, new Int2(5, 8)), "the circle crossed");

            Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(7, 4), Sim.TopHalfCircle));
            Sim.Tick(world, 150);
            Assert.AreEqual(Sim.TopHalfCircle, Sim.ShapeAt(world, new Int2(5, 7)),
                "and so did the half - a pipe has no diet");
            Assert.AreEqual(2, Sim.ItemCount(world));
            Assert.AreEqual(0, world.Belts.JamCount);
        }

        [Test]
        public void Pipe_CannotSitOnAPatch_OrInsideTheCore()
        {
            SimWorld world = Sim.NewWorld(20, 12);
            world.Terrain.SetOre(new Int2(2, 2), Quad.Circle);

            Assert.IsFalse(world.TryPlace(BuildKind.Pipe, new Int2(2, 2), Dir.North), "entry cannot sit on ore");
            Assert.IsFalse(world.TryPlace(BuildKind.Pipe, new Int2(2, 0), Dir.North), "exit cannot sit on ore");
            Assert.IsFalse(world.TryPlace(BuildKind.Pipe, world.Core.Cell, Dir.North));
            Assert.IsTrue(world.TryPlace(BuildKind.Pipe, new Int2(5, 5), Dir.North));
        }

        [Test]
        public void Pipe_JumpsOverAnyMachineOrObstacle_AndRemovesBothEnds()
        {
            SimWorld world = Sim.NewWorld(20, 12);
            // Put a machine right in the middle tile (5,5); the Pipe at (5,4) facing North jumps right over it.
            Sim.Place(world, BuildKind.Turret, new Int2(5, 5), Dir.East);
            Assert.IsTrue(world.TryPlace(BuildKind.Pipe, new Int2(5, 4), Dir.North),
                "pipe can jump over another machine in the middle tile");
            Assert.IsTrue(world.Machines.Has(new Int2(5, 4)), "entry tile is occupied");
            Assert.IsTrue(world.Machines.Has(new Int2(5, 6)), "exit tile is occupied");
            Assert.AreEqual(1, world.Machines.CountOf(BuildKind.Pipe), "both ends belong to one pipe");

            // Removing the exit tile removes the entire pipe, leaving the middle machine untouched.
            Assert.IsTrue(world.TryRemoveBuilding(new Int2(5, 6)));
            Assert.IsFalse(world.Machines.Has(new Int2(5, 4)));
            Assert.IsFalse(world.Machines.Has(new Int2(5, 6)));
            Assert.IsTrue(world.Machines.Has(new Int2(5, 5)), "middle machine stays intact");
        }
    }
}
