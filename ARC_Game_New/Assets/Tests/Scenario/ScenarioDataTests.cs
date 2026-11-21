using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace Cora.Scenario.Tests
{
    /// <summary>Checks, lookups and decoding on a tiny made-up package, plus the real Cedar
    /// Rapids package when it is present locally.</summary>
    public class ScenarioDataTests
    {
        /// <summary>
        /// A 3 x 2 map with a frame every 6 hours for 2 days (8 frames), 4 rounds a day, and a
        /// game window covering both days, so round k shows frame k.
        ///   package row 0 (north) "~0z": river, dry, 3.5 m
        ///   package row 1 (south) "05a": dry, 0.5 m, 1.0 m
        /// The last frame (Day 2, Round 4) is dry apart from the river.
        /// </summary>
        internal static ScenarioPackage Tiny()
        {
            const int w = 3, h = 2, frameCount = 8, roundsPerDay = 4;
            var tiles = new ScenarioPackageTiles[w * h];
            for (int i = 0; i < tiles.Length; i++)
                tiles[i] = new ScenarioPackageTiles
                {
                    i = i, row = i / w, col = i % w, gameX = i % w, gameY = h - 1 - i / w, elevationM = 100 + i,
                };

            var frames = new ScenarioPackageFloodFrames[frameCount];
            for (int k = 0; k < frameCount; k++)
            {
                bool last = k == frameCount - 1;
                frames[k] = new ScenarioPackageFloodFrames
                {
                    step = k,
                    rows = last ? new[] { "~00", "000" } : new[] { "~0z", "05a" },
                    floodedTiles = last ? 0 : 3,
                };
            }

            var rounds = new ScenarioPackageTimeRounds[2 * roundsPerDay];
            for (int k = 0; k < rounds.Length; k++)
                rounds[k] = new ScenarioPackageTimeRounds { day = k / roundsPerDay + 1, round = k % roundsPerDay + 1, step = k };

            return new ScenarioPackage
            {
                schemaVersion = "2.1",
                scenarioId = "tiny-test",
                grid = new ScenarioPackageGrid { width = w, height = h, cellMeters = 100 },
                time = new ScenarioPackageTime
                {
                    stepHours = 6, stepCount = frameCount, gameDays = 2, roundsPerDay = roundsPerDay, rounds = rounds,
                },
                tiles = tiles,
                flood = new ScenarioPackageFlood { frames = frames },
                bridges = new[] { new ScenarioPackageBridges { id = "bridge-1" } },
                communities = new[] { new ScenarioPackageCommunities { id = "community-1" } },
                facilities = new[] { new ScenarioPackageFacilities { id = "site-a" }, new ScenarioPackageFacilities { id = "site-b" } },
            };
        }

        static ScenarioData ParseTiny(Action<ScenarioPackage> change, out string error)
        {
            var p = Tiny();
            change?.Invoke(p);
            return ScenarioData.Parse(JsonUtility.ToJson(p), out error);
        }

        static void AssertRejected(Action<ScenarioPackage> breakIt, string expectedInError)
        {
            var data = ParseTiny(breakIt, out string error);
            Assert.IsNull(data, "a broken package was accepted");
            StringAssert.Contains(expectedInError, error);
        }

        // ── A valid package ───────────────────────────────────────────────────

        [Test]
        public void ValidPackageLoads()
        {
            var data = ParseTiny(null, out string error);
            Assert.IsNull(error);
            Assert.AreEqual("tiny-test", data.Id);
            Assert.AreEqual("2.1", data.SchemaVersion);
            Assert.AreEqual(3, data.Width);
            Assert.AreEqual(2, data.Height);
            Assert.AreEqual(100.0, data.CellMeters);
            Assert.AreEqual(8, data.FrameCount);
            Assert.AreEqual(8, data.RoundCount);
        }

        [Test]
        public void TilesUseGameCoordinatesWithYPointingNorth()
        {
            var data = ParseTiny(null, out _);
            Assert.AreEqual(0, data.Tile(0, 1).i, "game (0, 1) is the north-west tile, package row 0");
            Assert.AreEqual(3, data.Tile(0, 0).i, "game (0, 0) is the south-west tile, package row 1");
            Assert.AreEqual(5, data.Tile(2, 0).i);
            Assert.AreEqual(105.0, data.Tile(2, 0).elevationM);
            Assert.AreEqual(1, data.RowOf(0));
            Assert.AreEqual(0, data.GameYOf(1));
            Assert.IsFalse(data.InBounds(3, 0));
            Assert.IsFalse(data.InBounds(0, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => data.Tile(-1, 0));
        }

        [Test]
        public void DepthCharactersDecodeToMetres()
        {
            Assert.AreEqual(0f, ScenarioData.DecodeDepth('0', out bool perm)); Assert.IsFalse(perm);
            Assert.AreEqual(0.5f, ScenarioData.DecodeDepth('5', out perm), 1e-6f); Assert.IsFalse(perm);
            Assert.AreEqual(1.0f, ScenarioData.DecodeDepth('a', out perm), 1e-6f);
            Assert.AreEqual(3.5f, ScenarioData.DecodeDepth('z', out perm), 1e-6f);
            Assert.AreEqual(0f, ScenarioData.DecodeDepth('~', out perm)); Assert.IsTrue(perm);
            Assert.Throws<ArgumentException>(() => ScenarioData.DecodeDepth('#', out _));
        }

        [Test]
        public void DepthFollowsTheRoundsFrame()
        {
            var data = ParseTiny(null, out _);
            Assert.AreEqual(3.5f, data.DepthAtRound(1, 1, 2, 1, out bool perm), 1e-6f); Assert.IsFalse(perm);
            Assert.AreEqual(0f, data.DepthAtRound(1, 1, 0, 1, out perm)); Assert.IsTrue(perm, "river tile");
            Assert.AreEqual(0.5f, data.DepthAtRound(1, 1, 1, 0, out perm), 1e-6f);
            Assert.AreEqual(1.0f, data.DepthAtRound(1, 1, 2, 0, out perm), 1e-6f);
            Assert.AreEqual(0f, data.DepthAtRound(2, 4, 2, 1, out perm), "the last round is dry");
            Assert.AreEqual(0f, data.DepthAtStep(7, 2, 0, out perm));
            Assert.Throws<ArgumentOutOfRangeException>(() => data.DepthAtStep(8, 0, 0, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => data.DepthAtRound(3, 1, 0, 0, out _));
        }

        [Test]
        public void RoundsMapToFrameSteps()
        {
            var data = ParseTiny(null, out _);
            Assert.AreEqual(0, data.StepForRound(1, 1));
            Assert.AreEqual(5, data.StepForRound(2, 2));
            Assert.AreEqual(7, data.StepForRound(2, 4));
            Assert.AreEqual(-1, data.StepForRound(3, 1), "after the window");
            Assert.AreEqual(-1, data.StepForRound(1, 5), "no such round");
            Assert.AreEqual(-1, data.StepForRound(0, 1));
        }

        [Test]
        public void ObjectsAreFoundById()
        {
            var data = ParseTiny(null, out _);
            Assert.IsTrue(data.TryGetFacility("site-b", out var site)); Assert.AreEqual("site-b", site.id);
            Assert.IsTrue(data.TryGetBridge("bridge-1", out _));
            Assert.IsTrue(data.TryGetCommunity("community-1", out _));
            Assert.IsFalse(data.TryGetFacility("missing", out _));
            Assert.IsFalse(data.TryGetFacility(null, out _));
        }

        // ── Broken packages are refused with a reason ─────────────────────────

        [Test] public void RejectsOtherSchemaMajor() => AssertRejected(p => p.schemaVersion = "3.0", "schemaVersion");
        [Test] public void RejectsMissingSchemaVersion() => AssertRejected(p => p.schemaVersion = "", "schemaVersion");
        [Test] public void RejectsWrongTileCount() => AssertRejected(p => Array.Resize(ref p.tiles, 5), "tiles has 5 records");
        [Test] public void RejectsTileOutOfOrder() => AssertRejected(p => p.tiles[4].col = 0, "tiles[4] should be row 1, col 1");
        // tiles[4] is package row 1 (the south row), so its game y must be 0.
        [Test] public void RejectsWrongGameAxes() => AssertRejected(p => p.tiles[4].gameY = 1, "tiles[4] gameX/gameY should be (1, 0)");
        [Test] public void RejectsFrameWithMissingRow() => AssertRejected(p => p.flood.frames[2].rows = new[] { "~0z" }, "has 1 rows, expected 2");
        [Test] public void RejectsShortRow() => AssertRejected(p => p.flood.frames[2].rows[1] = "05", "has 2 characters, expected 3");
        [Test] public void RejectsUnknownCharacter() => AssertRejected(p => p.flood.frames[2].rows[1] = "05#", "unknown character '#'");
        [Test] public void RejectsWrongFloodedCount() => AssertRejected(p => p.flood.frames[2].floodedTiles = 2, "floodedTiles is 2");
        [Test] public void RejectsFrameStepGap() => AssertRejected(p => p.flood.frames[2].step = 3, "flood.frames[2] should have step 2");
        [Test] public void RejectsStepCountMismatch() => AssertRejected(p => p.time.stepCount = 9, "stepCount");
        [Test] public void RejectsNoFrames() => AssertRejected(p => p.flood.frames = new ScenarioPackageFloodFrames[0], "flood.frames is empty");
        [Test] public void RejectsStepHoursNotDividingADay() => AssertRejected(p => p.time.stepHours = 5, "stepHours");
        [Test] public void RejectsRoundsNotDividingADay() => AssertRejected(p => p.time.roundsPerDay = 3, "roundsPerDay");
        [Test] public void RejectsWrongRoundCount() => AssertRejected(p => Array.Resize(ref p.time.rounds, 7), "time.rounds has 7 entries");
        [Test] public void RejectsRoundsOutOfOrder() => AssertRejected(p => p.time.rounds[3].round = 1, "time.rounds[3] should be day 1, round 4");
        [Test] public void RejectsUnevenRoundSpacing() => AssertRejected(p => p.time.rounds[3].step = 4, "time.rounds[3] step 4 should be 3");
        [Test] public void RejectsDuplicateId() => AssertRejected(p => p.facilities[1].id = "site-a", "duplicate id 'site-a'");
        [Test] public void RejectsMissingId() => AssertRejected(p => p.bridges[0].id = "", "bridges[0] has no id");

        [Test]
        public void RejectsTextThatIsNotAPackage()
        {
            Assert.IsNull(ScenarioData.Parse("", out string error)); StringAssert.Contains("empty", error);
            Assert.IsNull(ScenarioData.Parse("{not json", out error)); Assert.IsNotNull(error);
            Assert.IsNull(ScenarioData.Parse("{}", out error)); StringAssert.Contains("schemaVersion", error);
        }

        // ── The real Cedar Rapids package (local only, never committed) ───────

        internal const string CedarRelativePath = "Scenarios/cedar-rapids-2008.scenario.json";

        internal static string CedarPath() =>
            Path.Combine(Application.streamingAssetsPath, "Scenarios", "cedar-rapids-2008.scenario.json");

        internal static void IgnoreUnlessCedarPresent()
        {
            if (!File.Exists(CedarPath()))
                Assert.Ignore("Copy cedar-rapids-2008.scenario.json from real_flood_sim into "
                    + "Assets/StreamingAssets/Scenarios/ (git-ignored) to run this test.");
        }

        [Test]
        public void CedarRapidsPackageMatchesThePipeline()
        {
            IgnoreUnlessCedarPresent();
            string json = File.ReadAllText(CedarPath());
            var clock = Stopwatch.StartNew();
            var data = ScenarioData.Parse(json, out string error);
            Debug.Log($"[ScenarioDataTests] Cedar Rapids: parse and check {clock.ElapsedMilliseconds} ms in the editor");
            Assert.IsNull(error);
            Assert.AreEqual("cedar-rapids-2008", data.Id);
            Assert.AreEqual(69, data.Width);
            Assert.AreEqual(59, data.Height);
            Assert.AreEqual(336, data.FrameCount);
            Assert.AreEqual(32, data.RoundCount);

            // Flooded tiles at the start, the crest and the end of the default window, as the
            // pipeline and the visualizer report them.
            Assert.AreEqual(31, FloodedTiles(data, 1, 1));
            Assert.AreEqual(348, FloodedTiles(data, 5, 3));
            Assert.AreEqual(142, FloodedTiles(data, 8, 4));
        }

        static int FloodedTiles(ScenarioData data, int day, int round)
        {
            int n = 0;
            for (int y = 0; y < data.Height; y++)
                for (int x = 0; x < data.Width; x++)
                    if (data.DepthAtRound(day, round, x, y, out _) > 0f) n++;
            return n;
        }
    }

    /// <summary>The download, hash, status and strict-mode behaviour of ScenarioLoader.</summary>
    public class ScenarioLoaderTests
    {
        string tempDir;

        [SetUp]
        public void CreateTempDir()
        {
            tempDir = Path.Combine(Path.GetTempPath(), "cora-scenario-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
        }

        [TearDown]
        public void DeleteTempDir()
        {
            try { Directory.Delete(tempDir, true); } catch (Exception) { }
        }

        string WriteTemp(string name, string text)
        {
            string path = Path.Combine(tempDir, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        static string FileUrl(string path) => new Uri(path).AbsoluteUri;

        static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var sb = new StringBuilder();
                foreach (byte b in sha.ComputeHash(bytes)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>Runs a coroutine inside an edit-mode test.</summary>
        static IEnumerator Run(IEnumerator routine)
        {
            while (routine.MoveNext()) yield return routine.Current;
        }

        [UnityTest]
        public IEnumerator LoadsAPackageAndRecordsItsHash()
        {
            string path = WriteTemp("tiny.scenario.json", JsonUtility.ToJson(ScenarioDataTests.Tiny()));
            yield return Run(ScenarioLoader.Load(FileUrl(path), 10, strict: true));

            Assert.AreEqual(ScenarioLoader.StatusLoaded, ScenarioLoader.Status, ScenarioLoader.Error);
            Assert.IsTrue(ScenarioLoader.IsDone);
            Assert.AreEqual("tiny-test", ScenarioLoader.Id);
            Assert.AreEqual(Sha256Hex(File.ReadAllBytes(path)), ScenarioLoader.Hash);
            Assert.AreEqual(FileUrl(path), ScenarioLoader.Url);
            Assert.AreEqual("", ScenarioLoader.Error);
            Assert.IsFalse(ScenarioLoader.Fatal);
            Assert.AreEqual(3, ScenarioLoader.Data.Width);
        }

        [UnityTest]
        public IEnumerator InvalidPackageIsReportedAndContinues()
        {
            var p = ScenarioDataTests.Tiny();
            p.schemaVersion = "3.0";
            string path = WriteTemp("bad.scenario.json", JsonUtility.ToJson(p));
            yield return Run(ScenarioLoader.Load(FileUrl(path), 10, strict: false));

            Assert.AreEqual(ScenarioLoader.StatusInvalid, ScenarioLoader.Status);
            StringAssert.Contains("schemaVersion", ScenarioLoader.Error);
            Assert.IsFalse(ScenarioLoader.Fatal);
            Assert.IsNull(ScenarioLoader.Data);
            Assert.AreNotEqual("", ScenarioLoader.Hash, "the hash still identifies the file that was refused");
        }

        [UnityTest]
        public IEnumerator FailedLoadUnderStrictMapIsFatal()
        {
            LogAssert.Expect(LogType.Error, new Regex(@"\[Scenario\] STRICT"));
            yield return Run(ScenarioLoader.Load(FileUrl(Path.Combine(tempDir, "missing.scenario.json")), 10, strict: true));

            Assert.AreEqual(ScenarioLoader.StatusUnreachable, ScenarioLoader.Status);
            Assert.IsTrue(ScenarioLoader.Fatal);
            Assert.IsNull(ScenarioLoader.Data);
        }

        [UnityTest]
        public IEnumerator MissingFileIsUnreachable()
        {
            yield return Run(ScenarioLoader.Load(FileUrl(Path.Combine(tempDir, "missing.scenario.json")), 10, strict: false));

            Assert.AreEqual(ScenarioLoader.StatusUnreachable, ScenarioLoader.Status);
            Assert.IsFalse(ScenarioLoader.Fatal);
        }

        [UnityTest]
        public IEnumerator ReadsARelativePathFromStreamingAssets()
        {
            ScenarioDataTests.IgnoreUnlessCedarPresent();
            yield return Run(ScenarioLoader.Load(ScenarioDataTests.CedarRelativePath, 60, strict: false));

            Assert.AreEqual(ScenarioLoader.StatusLoaded, ScenarioLoader.Status, ScenarioLoader.Error);
            Assert.AreEqual("cedar-rapids-2008", ScenarioLoader.Id);
            Assert.AreEqual(Sha256Hex(File.ReadAllBytes(ScenarioDataTests.CedarPath())), ScenarioLoader.Hash);
        }
    }
}
