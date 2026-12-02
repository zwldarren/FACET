using Facet.Core;
using Facet.Game;
using NUnit.Framework;
using UnityEditor;

namespace Facet.Tests
{
    /// <summary>Covers the Priority 1 improvements from PLAYTEST_REVIEW.md: turret reach checks,
    /// live ammo-vs-weakness mismatch reading, layout-preserving wave retry, and analytics continuity.</summary>
    public class PlaytestImprovementsTests
    {
        [Test]
        public void TurretReachesEnemies_TrueNearRoad_FalseFarAway_TrueWithoutSpawns()
        {
            SimWorld empty = Sim.NewWorld(20, 12);
            Assert.IsTrue(empty.TurretReachesEnemies(new Int2(1, 1), BuildKind.Turret),
                "maps without spawn routes never raise false out-of-reach warnings");

            SimWorld rig = Sim.Rig();
            Assert.IsTrue(rig.TurretReachesEnemies(new Int2(8, 12), BuildKind.Turret),
                "turret within range 7 of the corridor reaches enemies");
            Assert.IsFalse(rig.TurretReachesEnemies(new Int2(15, 2), BuildKind.Turret),
                "turret tucked into the far corner cannot reach the enemy route");
        }

        [Test]
        public void TurretMatch_DetectsMismatchedAndMatched_AndUpdatesLiveNote()
        {
            SimWorld rig = Sim.Rig();
            var nearRoad = new Int2(8, 12);
            var farCorner = new Int2(15, 2);
            Sim.Place(rig, BuildKind.Turret, nearRoad, Dir.East);
            Sim.Place(rig, BuildKind.Turret, farCorner, Dir.East);

            Assert.IsTrue(rig.Machines.TryGetSnapshot(nearRoad, out MachineSnapshot starved));
            Assert.AreEqual(TurretAmmoMatch.Unarmed, MachineReading.TurretMatch(rig, in starved));
            ReadingNote starvedNote = MachineReading.LiveNote(rig, nearRoad, in starved);
            Assert.AreEqual(NoteSeverity.Warn, starvedNote.Severity);
            StringAssert.Contains("starved", starvedNote.Text);

            rig.Machines.RefAt(nearRoad).Carried = Sim.Circle;
            rig.Tick(InputCommand.None);
            Assert.IsTrue(rig.Machines.TryGetSnapshot(nearRoad, out MachineSnapshot wrongAmmo));
            Assert.AreEqual(TurretAmmoMatch.Mismatched, MachineReading.TurretMatch(rig, in wrongAmmo));
            ReadingNote mismatchNote = MachineReading.LiveNote(rig, nearRoad, in wrongAmmo);
            Assert.AreEqual(NoteSeverity.Warn, mismatchNote.Severity);
            StringAssert.Contains("wrong shape", mismatchNote.Text);
            StringAssert.Contains("50%", mismatchNote.Text);
            StringAssert.Contains("wave wants", mismatchNote.Text);

            rig.Machines.RefAt(nearRoad).Carried = Sim.TopHalfCircle;
            rig.Tick(InputCommand.None);
            Assert.IsTrue(rig.Machines.TryGetSnapshot(nearRoad, out MachineSnapshot rightAmmo));
            Assert.AreEqual(TurretAmmoMatch.Matched, MachineReading.TurretMatch(rig, in rightAmmo));
            ReadingNote matchNote = MachineReading.LiveNote(rig, nearRoad, in rightAmmo);
            Assert.AreEqual(NoteSeverity.Good, matchNote.Severity);

            rig.Machines.RefAt(farCorner).Carried = Sim.TopHalfCircle;
            rig.Tick(InputCommand.None);
            Assert.IsTrue(rig.Machines.TryGetSnapshot(farCorner, out MachineSnapshot outOfReach));
            ReadingNote reachNote = MachineReading.LiveNote(rig, farCorner, in outOfReach);
            Assert.AreEqual(NoteSeverity.Warn, reachNote.Severity);
            StringAssert.Contains("out of reach", reachNote.Text);
        }

        [Test]
        public void RetryWave_PreservesFactoryLayout_RestoresHealth_AndAllowsImmediateRestartOfWave()
        {
            SimWorld rig = Sim.Rig();
            Sim.BuildRigEconomy(rig);
            var turretCell = new Int2(8, 12);
            Sim.Place(rig, BuildKind.Turret, turretCell, Dir.East);
            rig.Machines.RefAt(turretCell).Carried = Sim.TopHalfCircle;
            rig.Machines.RefAt(turretCell).Hp = 10f;

            rig.Waves.StartNextWave();
            rig.Tick(InputCommand.None);
            Assert.AreEqual(1, rig.Waves.CurrentWave);

            rig.Core.Hp = 0f;
            rig.Tick(InputCommand.None);
            Assert.AreEqual(GameStatus.Lost, rig.Status);
            Assert.IsTrue(rig.CanRetryWave);

            rig.RequestRetryWave();
            rig.Tick(InputCommand.None);

            Assert.AreEqual(GameStatus.Playing, rig.Status);
            Assert.AreEqual(rig.Core.MaxHp, rig.Core.Hp, 1e-4f);
            Assert.AreEqual(0, rig.Enemies.AliveCount);
            Assert.IsTrue(rig.Machines.Has(turretCell), "turret survives retry");
            Assert.IsTrue(rig.Belts.Has(new Int2(11, 6)), "belts survive retry");
            Assert.AreEqual(rig.Content.Machine(BuildKind.Turret).MaxHp,
                rig.Machines.RefAt(turretCell).Hp, 1e-4f, "damaged machine is repaired");
            Assert.AreEqual(WavePhase.Intermission, rig.Waves.Phase);
            Assert.AreEqual(1, rig.Waves.NextWave);
            Assert.IsTrue(rig.Waves.HasWaveToStart);

            rig.Tick(new InputCommand(startWavePressed: true));
            Assert.AreEqual(WavePhase.Running, rig.Waves.Phase);
            Assert.AreEqual(1, rig.Waves.CurrentWave);
        }

        [Test]
        public void RetryWave_WorksOnHoldEveryWaitTutorialMap()
        {
            var tutorial = AssetDatabase.LoadAssetAtPath<MapAsset>("Assets/Data/Maps/Tutorial.asset");
            Assert.IsNotNull(tutorial);
            var world = new SimWorld(tutorial.ToCore(), new SimConfig());

            // Advance until Wave 1 starts.
            for (int i = 0; i < 20 && !world.Tutorial.WaitsForWaveCall; i++)
            {
                if (world.Tutorial.CanAcknowledge)
                {
                    world.RequestTutorialNext();
                    world.Tick(InputCommand.None);
                }
                else if (world.Tutorial.Current.Step == TutorialStep.SelectBelt)
                {
                    world.Tick(Gesture.Select(BuildKind.Belt));
                }
                else if (world.Tutorial.Current.Step == TutorialStep.BankShape)
                {
                    Sim.Drag(world, new Int2(14, 11), new Int2(14, 8));
                    Sim.Tick(world, 400);
                }
                else if (world.Tutorial.Current.Step == TutorialStep.SelectTurret)
                {
                    world.Tick(Gesture.Select(BuildKind.Turret));
                }
                else if (world.Tutorial.Current.Step == TutorialStep.PlaceTurretAtTarget)
                {
                    Sim.Place(world, BuildKind.Turret, new Int2(22, 3), Dir.East);
                    world.Tick(InputCommand.None);
                }
                else if (world.Tutorial.Current.Step == TutorialStep.ArmTurret)
                {
                    Sim.Drag(world, new Int2(20, 3), new Int2(22, 3));
                    Sim.Tick(world, 400);
                }
            }

            Assert.IsTrue(world.Tutorial.WaitsForWaveCall);
            world.Tick(new InputCommand(startWavePressed: true));
            Assert.AreEqual(1, world.Waves.CurrentWave);

            world.Core.Hp = 0f;
            world.Tick(InputCommand.None);
            Assert.AreEqual(GameStatus.Lost, world.Status);
            Assert.IsTrue(world.RetryWave());
            Assert.AreEqual(GameStatus.Playing, world.Status);
            Assert.AreEqual(WavePhase.Intermission, world.Waves.Phase);
            Assert.IsTrue(world.Waves.HasWaveToStart, "player can press N after retrying on a coached map");
        }

        [Test]
        public void RetryWave_EmitsLostThenFreshAttemptInTrackers()
        {
            SimWorld rig = Sim.Rig();
            var matchTracker = new MatchRateTracker();
            var stopTracker = new StoppageTracker();

            rig.Waves.StartNextWave();
            rig.Tick(InputCommand.None);
            Assert.IsFalse(matchTracker.Poll(rig, out _));
            Assert.IsFalse(stopTracker.Poll(rig, out _));

            rig.Core.Hp = 0f;
            rig.Tick(InputCommand.None);
            Assert.IsTrue(matchTracker.Poll(rig, out WaveMatchRow lostMatch));
            Assert.AreEqual("lost", lostMatch.Outcome);
            Assert.IsTrue(stopTracker.Poll(rig, out WaveStoppageRow lostStop));
            Assert.AreEqual("lost", lostStop.Outcome);

            Assert.IsTrue(rig.RetryWave());
            rig.Tick(InputCommand.None);
            Assert.IsFalse(matchTracker.Poll(rig, out _));
            Assert.IsFalse(stopTracker.Poll(rig, out _));

            rig.Tick(new InputCommand(startWavePressed: true));
            Assert.IsFalse(matchTracker.Poll(rig, out _));
            Assert.AreEqual(1, matchTracker.OpenWave);
        }
    }
}
