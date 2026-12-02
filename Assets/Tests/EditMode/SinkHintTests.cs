using Facet.Core;
using NUnit.Framework;

namespace Facet.Tests
{
    /// <summary>
    /// EditMode tests for <see cref="SinkHint"/>: the Sink tip should only appear when enemies are on
    /// the map, one Cutter exit is blocked, the other exit feeds a Turret, and that Turret has run out
    /// of ammo because of the blocked exit.
    /// </summary>
    public class SinkHintTests
    {
        private static readonly Int2 CutterCell = new Int2(4, 5);
        private static readonly Int2 TurretCell = new Int2(7, 5);

        /// <summary>Builds a Cutter facing East at (4,5)+(4,4) with an input belt at (3,5) and a 2-tile
        /// belt from (5,5)-(6,5) into a Turret at (7,5), leaving the spare exit (4,4) unconnected.</summary>
        private static SimWorld BuildCutterToTurret(bool addTurret = true, bool addSink = false)
        {
            SimWorld world = Sim.NewWorld(20, 12);
            Sim.LayRun(world, new Int2(3, 5), Dir.East, 1);
            Sim.Place(world, BuildKind.Cutter, CutterCell, Dir.East);
            Sim.LayRun(world, new Int2(5, 5), Dir.East, 2);
            if (addTurret) Sim.Place(world, BuildKind.Turret, TurretCell, Dir.East);
            if (addSink)
            {
                Sim.LayRun(world, new Int2(5, 4), Dir.East, 1);
                Sim.Place(world, BuildKind.Sink, new Int2(6, 4), Dir.East);
            }
            return world;
        }

        private static void FeedCircles(SimWorld world, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Assert.IsTrue(world.Belts.TrySpawnItem(new Int2(3, 5), Sim.Circle));
                Sim.Tick(world, 95);
            }
            Sim.Tick(world, 120);
        }

        [Test]
        public void DoesNotFire_WhenNoEnemiesPresent()
        {
            SimWorld world = BuildCutterToTurret();
            FeedCircles(world, 4);

            // Even if the Turret is somehow empty, no enemies on the map means no Sink tip.
            Assert.IsFalse(SinkHint.TryFindStarvedCutterTurret(world, out _, out _, out _));
        }

        [Test]
        public void DoesNotFire_WhenTurretStillHasAmmo()
        {
            SimWorld world = BuildCutterToTurret();
            FeedCircles(world, 4);

            // Spawn an enemy far out of range so the Turret keeps its loaded round.
            Assert.Greater(world.Enemies.Spawn(EnemyKind.Tank, new Vec2(18.5f, 10.5f), Sim.Circle), 0);
            Sim.Tick(world, 5);

            Assert.IsTrue(Sim.MachineAt(world, TurretCell).Armed, "turret still holds a round");
            Assert.IsFalse(SinkHint.TryFindStarvedCutterTurret(world, out _, out _, out _));
        }

        [Test]
        public void DoesNotFire_WhenOtherExitHasNoTurret()
        {
            SimWorld world = BuildCutterToTurret(addTurret: false);
            FeedCircles(world, 4);

            Assert.Greater(world.Enemies.Spawn(EnemyKind.Tank, new Vec2(18.5f, 10.5f), Sim.Circle), 0);
            Sim.Tick(world, 5);

            Assert.IsFalse(SinkHint.TryFindStarvedCutterTurret(world, out _, out _, out _));
        }

        [Test]
        public void Fires_WhenEnemyPresent_SpareExitJammed_AndTurretRunsDry()
        {
            SimWorld world = BuildCutterToTurret();
            FeedCircles(world, 4);

            // Spawn a Tank within Turret range (resistance mismatch keeps it alive past 4 shots).
            Assert.Greater(world.Enemies.Spawn(EnemyKind.Tank, new Vec2(10.5f, 5.5f), Sim.BottomHalfCircle), 0);

            // Tick until the Turret fires all 4 halves that made it through before the spare exit jammed.
            bool triggered = false;
            Int2 foundCutter = default;
            Dir foundDir = default;
            Int2 foundTurret = default;

            for (int step = 0; step < 30; step++)
            {
                Sim.Tick(world, 20);
                if (SinkHint.TryFindStarvedCutterTurret(world, out foundCutter, out foundDir, out foundTurret))
                {
                    triggered = true;
                    break;
                }
            }

            Assert.IsTrue(triggered, "Sink tip should trigger once the turret runs dry due to the jammed spare exit");
            Assert.AreEqual(CutterCell, foundCutter);
            Assert.AreEqual(Dir.East, foundDir);
            Assert.AreEqual(TurretCell, foundTurret);
            Assert.IsFalse(Sim.MachineAt(world, TurretCell).Armed, "turret must be out of ammo when tip fires");
        }

        [Test]
        public void DoesNotFire_WhenSpareExitHasSink()
        {
            SimWorld world = BuildCutterToTurret(addTurret: true, addSink: true);
            FeedCircles(world, 4);

            Assert.Greater(world.Enemies.Spawn(EnemyKind.Tank, new Vec2(10.5f, 5.5f), Sim.BottomHalfCircle), 0);

            for (int step = 0; step < 20; step++)
            {
                Sim.Tick(world, 20);
                Assert.IsFalse(SinkHint.TryFindStarvedCutterTurret(world, out _, out _, out _),
                    "spare exit is drained by a Sink, so the Cutter is not blocked");
            }
        }

        [Test]
        public void DoesNotFire_WhenBothExitsFeedTurrets()
        {
            // Both Cutter exits feed Turrets: even if one Turret fires faster and empties while the
            // other Turret is full (backpressuring its exit), neither exit is a dead end.
            SimWorld world = BuildCutterToTurret(addTurret: true, addSink: false);
            Sim.LayRun(world, new Int2(5, 4), Dir.East, 2);
            Sim.Place(world, BuildKind.Turret, new Int2(7, 4), Dir.East);
            FeedCircles(world, 6);

            Assert.Greater(world.Enemies.Spawn(EnemyKind.Tank, new Vec2(10.5f, 5.5f), Sim.BottomHalfCircle), 0);

            for (int step = 0; step < 30; step++)
            {
                Sim.Tick(world, 20);
                Assert.IsFalse(SinkHint.TryFindStarvedCutterTurret(world, out _, out _, out _),
                    "both exits connect to Turrets, so the Sink tip must not fire");
            }
        }
    }
}
