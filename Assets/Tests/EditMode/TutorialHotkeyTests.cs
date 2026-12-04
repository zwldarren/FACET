using System.Text.RegularExpressions;
using Facet.Core;
using Facet.Game;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Facet.Tests
{
    /// <summary>The bar numbers its keys by position, so a lesson that wrote a digit down goes stale the moment the
    /// bar changes - "Press 0" for a turret that sits on 2 is a key that does nothing. A line about a building past
    /// the bar's first key says <c>{key}</c>, and the coach fills in the digit the bar uses now.</summary>
    public class TutorialHotkeyTests
    {
        private const string TutorialPath = "Assets/Data/Maps/Tutorial.asset";

        [Test]
        public void TheTutorialsTurretLines_AskForTheTurretsKey_NotADigit()
        {
            var asset = AssetDatabase.LoadAssetAtPath<MapAsset>(TutorialPath);
            Assert.IsNotNull(asset, TutorialPath + " is missing");
            TutorialScript script = asset.ToCore().Tutorial;

            int keyed = 0;
            for (int i = 0; i < script.Count; i++)
            {
                TutorialTask line = script[i];
                Assert.IsFalse(line.Text.Contains("Press 0"),
                    "line " + (i + 1) + " names a digit the bar no longer gives the turret: " + line.Text);

                if (!line.Text.Contains("{key}")) continue;
                keyed++;
                Assert.IsTrue(TutorialScript.TryRequiredBuilding(line.Step, out BuildKind building),
                    "line " + (i + 1) + " says {key}, so its step has to name the building whose key it is");
                Assert.AreEqual(BuildKind.Turret, building, "line " + (i + 1) + " is about the turret");
            }

            Assert.AreEqual(3, keyed, "the three turret lines: the first gun, the second, and the left one");
        }

        // ------------------------------------------------------------------ keys drawn as keys

        private static string BarKey(BuildKind kind)
            => kind == BuildKind.Belt ? "1" : kind == BuildKind.Turret ? "2" : null;

        [Test]
        public void KeyTokens_BecomeKeycaps()
        {
            string shown = LessonKeys.Expand("Press the {key} key", BuildKind.Turret, BarKey, Color.white);
            StringAssert.Contains("<mark=", shown, "drawn as a chip");
            StringAssert.Contains("2", shown, "the line's own building's bar key");
            StringAssert.DoesNotContain("{key", shown);
        }

        [TestCase("Press {key:Belt}", "Press [1]")]
        [TestCase("Press {key:turret}", "Press [2]")]
        [TestCase("Press {key:N} or {key:Q}/{key:E}", "Press [N] or [Q]/[E]")]
        [TestCase("press {key:]}", "press []]")]
        [TestCase("{key:W}{key:A}{key:S}{key:D}", "[W][A][S][D]")]
        [TestCase("Press {key:Stacker}", "Press its key")]
        [TestCase("no tokens here", "no tokens here")]
        [TestCase("{keyboard} is not a token", "{keyboard} is not a token")]
        public void KeyTokens_ReadAsKeys(string line, string expected)
        {
            Assert.AreEqual(expected, LessonKeys.Plain(line, BuildKind.Belt, BarKey));
        }

        [Test]
        public void ALinesLength_IsWhatItShows()
        {
            Assert.AreEqual("Press [0]".Length, LessonKeys.ShownLength("Press {key:Belt}"));
        }

        [TestCase("Assets/Data/Maps/Tutorial.asset")]
        [TestCase("Assets/Data/Maps/Workshop.asset")]
        [TestCase("Assets/Data/Maps/MainMap.asset")]
        public void NoLessonLine_SpellsAKeyAsBareText(string path)
        {
            var asset = AssetDatabase.LoadAssetAtPath<MapAsset>(path);
            Assert.IsNotNull(asset, path);
            var bare = new Regex(@"\b[Pp]ress (\d|[A-Z])\b|\bQ/E\b|\bW A S D\b");

            foreach (MapAsset.TutorialTaskRow row in asset.TutorialTasks)
                foreach (string words in new[] { row.Text, row.Hint, row.Title })
                    Assert.IsFalse(words != null && bare.IsMatch(words),
                        path + ": a key written as text rather than as {key:...} - " + words);

            if (asset.Research == null) return;
            foreach (MapAsset.ResearchRow offer in asset.Research)
                if (offer?.Lesson != null)
                    foreach (MapAsset.TutorialTaskRow row in offer.Lesson)
                        foreach (string words in new[] { row.Text, row.Hint, row.Title })
                            Assert.IsFalse(words != null && bare.IsMatch(words),
                                path + ": a key written as text rather than as {key:...} - " + words);
        }
    }
}
