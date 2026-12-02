using Facet.Core;
using Facet.Game;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Facet.Tests
{
    /// <summary>Verifies that MachineDemo renders real building textures (not labelled boxes) for every
    /// covered building, respects Cutter's 1x2 proportions, and that Workshop's Cutter blueprint guide is
    /// valid and solvable.</summary>
    public class MachineDemoTests
    {
        [Test]
        public void EveryMachineDemo_RendersARealBuildingSprite_WithCutterTallerThanWide()
        {
            Palette palette = ScriptableObject.CreateInstance<Palette>();
            var icons = new HudIcons(palette);
            var canvasGo = new GameObject("DemoTestCanvas", typeof(RectTransform));
            var demo = new MachineDemo(palette, icons);

            try
            {
                demo.Build((RectTransform)canvasGo.transform);

                foreach (BuildKind kind in BuildCatalog.All)
                {
                    if (!MachineDemo.Covers(kind)) continue;

                    demo.Show(kind, 0f, 0f, 320f, MachineDemo.Height, 1f, kind.ToString());
                    Assert.IsTrue(demo.Shown, kind + " demo should be visible");

                    Transform machineNode = demo.Root.Find("machine");
                    Assert.IsNotNull(machineNode, "machine sprite node exists");
                    RawImage machineImage = machineNode.GetComponent<RawImage>();
                    Assert.IsNotNull(machineImage, "machine is rendered as a RawImage sprite, not a text box");

                    if (kind == BuildKind.Belt)
                    {
                        Assert.IsFalse(machineNode.gameObject.activeSelf, "belt demo has no machine sprite");
                        continue;
                    }

                    Assert.IsTrue(machineNode.gameObject.activeSelf, kind + " shows its building sprite");
                    var tex = machineImage.texture as Texture2D;
                    Assert.IsNotNull(tex, kind + " has a rasterised Texture2D");
                    Assert.Greater(tex.width, 0);
                    Assert.Greater(tex.height, 0);

                    // Real building silhouettes sit on a transparent background (corners are transparent).
                    Color32[] pixels = tex.GetPixels32();
                    Assert.AreEqual(0, pixels[0].a, kind + " sprite corner should be transparent");

                    int opaque = 0;
                    for (int i = 0; i < pixels.Length; i++)
                        if (pixels[i].a > 200) opaque++;
                    Assert.Greater(opaque, pixels.Length / 8, kind + " sprite draws a substantial silhouette");

                    if (kind == BuildKind.Cutter)
                        Assert.Greater(tex.height, tex.width, "Cutter demo sprite uses 1x2 tall proportions");
                    else if (kind == BuildKind.Pipe)
                        Assert.Greater(tex.width, tex.height, "Pipe demo sprite uses 2x1 wide bridge proportions");
                }
            }
            finally
            {
                demo.Dispose();
                icons.Dispose();
                Object.DestroyImmediate(canvasGo);
                Object.DestroyImmediate(palette);
            }
        }

        [Test]
        public void Workshop_OpenEndedTutorial_HasNoForcedGhostsAndAcceptsAnyLayout()
        {
            var asset = AssetDatabase.LoadAssetAtPath<MapAsset>("Assets/Data/Maps/Workshop.asset");
            Assert.IsNotNull(asset);
            CollectionAssert.IsEmpty(asset.Validate());

            MapDefinition map = asset.ToCore();
            Assert.AreEqual(4, map.Tutorial.Count, "Workshop shows intro cards for Cutter, Pipe, Splitter + Wave 1 goal");
            for (int i = 0; i < 3; i++)
                Assert.AreEqual(TutorialStep.Acknowledge, map.Tutorial[i].Step);
            Assert.AreEqual(TutorialStep.AnyTurretHoldsWaveShape, map.Tutorial[3].Step);
            for (int i = 0; i < map.Tutorial.Count; i++)
                Assert.AreEqual(0, map.Tutorial[i].Ghost.Length, "no forced blueprint ghosts on Workshop");

            var world = new SimWorld(map, new SimConfig());
            for (int i = 0; i < 3; i++)
            {
                world.RequestTutorialNext();
                world.Tick(InputCommand.None);
            }
            Assert.AreEqual(TutorialStep.AnyTurretHoldsWaveShape, world.Tutorial.Current.Step);
            Assert.IsTrue(world.Tutorial.CanAcknowledge, "player can also dismiss the goal card manually");

            // Build in an arbitrary valid spot (not a hardcoded blueprint) and verify it clears the tutorial.
            Assert.IsTrue(world.TryPlace(BuildKind.Belt, new Int2(14, 6), Dir.East));
            Assert.IsTrue(world.TryPlace(BuildKind.Belt, new Int2(15, 6), Dir.East));
            Assert.IsTrue(world.TryPlace(BuildKind.Cutter, new Int2(16, 6), Dir.East));
            Assert.IsTrue(world.TryPlace(BuildKind.Belt, new Int2(17, 6), Dir.East));
            Assert.IsTrue(world.TryPlace(BuildKind.Turret, new Int2(18, 6), Dir.East));

            for (int t = 0; t < 360 && !world.Tutorial.Complete; t++)
                world.Tick(InputCommand.None);

            Assert.IsTrue(world.Tutorial.Complete, "any valid Cutter + Turret layout feeding a TOP half completes Workshop setup");
        }
    }
}
