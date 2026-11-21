using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cora.Scenario
{
    /// <summary>
    /// A checked scenario package (real_flood_sim schema 2.x) and read-only lookups over it.
    ///
    /// Nothing here is specific to one event or one map size: the grid, the frames and the
    /// rounds all come from the package, and <see cref="Validate"/> refuses a package whose
    /// parts disagree with each other, so later code can index into it without re-checking.
    ///
    /// Coordinates. The package stores tiles north to south (row 0 = north edge, col 0 = west
    /// edge, index = row * width + col). The game uses x = col and y = height - 1 - row, so y
    /// points north. Every method here takes GAME coordinates (x, y).
    /// </summary>
    public sealed class ScenarioData
    {
        /// <summary>Flood frame characters: the position in this string is the depth in decimetres
        /// ('0' = dry, 'z' = 3.5 m or more).</summary>
        public const string DepthChars = "0123456789abcdefghijklmnopqrstuvwxyz";
        /// <summary>Flood frame character for permanent water (river, lake).</summary>
        public const char PermanentWaterChar = '~';
        /// <summary>The package major version this reader understands.</summary>
        public const int SupportedSchemaMajor = 2;

        public ScenarioPackage Package { get; }
        public string Id => Package.scenarioId;
        public string SchemaVersion => Package.schemaVersion;
        public int Width { get; }
        public int Height { get; }
        public double CellMeters => Package.grid.cellMeters;
        public int FrameCount => Package.flood.frames.Length;
        public int GameDays => Package.time.gameDays;
        public int RoundsPerDay => Package.time.roundsPerDay;
        public int RoundCount => Package.time.rounds.Length;

        readonly Dictionary<string, ScenarioPackageBridges> bridgesById;
        readonly Dictionary<string, ScenarioPackageCommunities> communitiesById;
        readonly Dictionary<string, ScenarioPackageFacilities> facilitiesById;

        ScenarioData(ScenarioPackage p,
                     Dictionary<string, ScenarioPackageBridges> bridges,
                     Dictionary<string, ScenarioPackageCommunities> communities,
                     Dictionary<string, ScenarioPackageFacilities> facilities)
        {
            Package = p;
            Width = p.grid.width;
            Height = p.grid.height;
            bridgesById = bridges;
            communitiesById = communities;
            facilitiesById = facilities;
        }

        // ── Parsing and checks ────────────────────────────────────────────────

        /// <summary>Parses and checks a package. Returns null and sets <paramref name="error"/>
        /// (the first problem found) when the text is not a usable package.</summary>
        public static ScenarioData Parse(string json, out string error)
        {
            if (string.IsNullOrEmpty(json)) { error = "the file is empty"; return null; }

            ScenarioPackage p;
            try { p = JsonUtility.FromJson<ScenarioPackage>(json); }
            catch (Exception ex) { error = "not valid JSON: " + ex.Message; return null; }

            error = Validate(p);
            if (error != null) return null;

            var bridges = new Dictionary<string, ScenarioPackageBridges>();
            var communities = new Dictionary<string, ScenarioPackageCommunities>();
            var facilities = new Dictionary<string, ScenarioPackageFacilities>();
            error = IndexById("bridges", p.bridges, b => b.id, bridges)
                 ?? IndexById("communities", p.communities, c => c.id, communities)
                 ?? IndexById("facilities", p.facilities, f => f.id, facilities);
            if (error != null) return null;

            return new ScenarioData(p, bridges, communities, facilities);
        }

        /// <summary>Checks that the parts of a package agree with each other. Returns null when
        /// the package is usable, else a description of the first problem.</summary>
        public static string Validate(ScenarioPackage p)
        {
            if (p == null) return "not a scenario package";

            // Schema version: "2.1" etc. Only the major number matters to a reader.
            string ver = p.schemaVersion ?? "";
            int dot = ver.IndexOf('.');
            if (!int.TryParse(dot >= 0 ? ver.Substring(0, dot) : ver, out int major) || major != SupportedSchemaMajor)
                return $"schemaVersion '{ver}' is not supported (this game reads {SupportedSchemaMajor}.x)";

            // Grid and tiles.
            if (p.grid == null || p.grid.width <= 0 || p.grid.height <= 0)
                return "grid width and height must be positive";
            int w = p.grid.width, h = p.grid.height;
            if (p.tiles == null || p.tiles.Length != w * h)
                return $"tiles has {(p.tiles == null ? 0 : p.tiles.Length)} records, expected width x height = {w * h}";
            for (int i = 0; i < p.tiles.Length; i++)
            {
                var t = p.tiles[i];
                int row = i / w, col = i % w;
                if (t == null || t.i != i || t.row != row || t.col != col)
                    return $"tiles[{i}] should be row {row}, col {col} (index = row * width + col)";
                if (t.gameX != col || t.gameY != h - 1 - row)
                    return $"tiles[{i}] gameX/gameY should be ({col}, {h - 1 - row})";
            }

            // Time: frames per day and per round must be whole numbers.
            var time = p.time;
            if (time == null || time.stepHours <= 0 || 24 % time.stepHours != 0)
                return "time.stepHours must divide 24";
            int framesPerDay = 24 / time.stepHours;
            if (time.roundsPerDay <= 0 || framesPerDay % time.roundsPerDay != 0)
                return $"time.roundsPerDay ({time.roundsPerDay}) must divide the {framesPerDay} frames of a day";
            int framesPerRound = framesPerDay / time.roundsPerDay;

            // Flood frames: one per step, each a full grid of valid characters, and the stored
            // flooded-tile count must equal what the characters say.
            var frames = p.flood?.frames;
            if (frames == null || frames.Length == 0) return "flood.frames is empty";
            if (time.stepCount != frames.Length)
                return $"time.stepCount is {time.stepCount} but there are {frames.Length} flood frames";
            for (int k = 0; k < frames.Length; k++)
            {
                var f = frames[k];
                if (f == null || f.step != k) return $"flood.frames[{k}] should have step {k}";
                if (f.rows == null || f.rows.Length != h)
                    return $"flood.frames[{k}] has {(f.rows == null ? 0 : f.rows.Length)} rows, expected {h}";
                int flooded = 0;
                for (int r = 0; r < h; r++)
                {
                    string s = f.rows[r];
                    if (s == null || s.Length != w)
                        return $"flood.frames[{k}].rows[{r}] has {(s == null ? 0 : s.Length)} characters, expected {w}";
                    for (int c = 0; c < w; c++)
                    {
                        char ch = s[c];
                        if (ch == PermanentWaterChar || ch == '0') continue;
                        if (DepthChars.IndexOf(ch) < 0)
                            return $"flood.frames[{k}].rows[{r}] has an unknown character '{ch}' at col {c}";
                        flooded++;
                    }
                }
                if (flooded != f.floodedTiles)
                    return $"flood.frames[{k}] floodedTiles is {f.floodedTiles} but its rows hold {flooded} flooded tiles";
            }

            // Rounds: one per (day, round) in order, evenly spaced one round of frames apart.
            var rounds = time.rounds;
            if (time.gameDays <= 0) return "time.gameDays must be positive";
            int expected = time.gameDays * time.roundsPerDay;
            if (rounds == null || rounds.Length != expected)
                return $"time.rounds has {(rounds == null ? 0 : rounds.Length)} entries, expected gameDays x roundsPerDay = {expected}";
            for (int k = 0; k < rounds.Length; k++)
            {
                var rd = rounds[k];
                int day = k / time.roundsPerDay + 1, round = k % time.roundsPerDay + 1;
                if (rd == null || rd.day != day || rd.round != round)
                    return $"time.rounds[{k}] should be day {day}, round {round}";
                if (rd.step != rounds[0].step + k * framesPerRound)
                    return $"time.rounds[{k}] step {rd.step} should be {rounds[0].step + k * framesPerRound} ({framesPerRound} frames per round)";
                if (rd.step < 0 || rd.step >= frames.Length)
                    return $"time.rounds[{k}] step {rd.step} has no flood frame (0-{frames.Length - 1})";
            }

            return null;
        }

        static string IndexById<T>(string what, T[] items, Func<T, string> idOf, Dictionary<string, T> into)
        {
            if (items == null) return null;
            for (int i = 0; i < items.Length; i++)
            {
                string id = items[i] == null ? null : idOf(items[i]);
                if (string.IsNullOrEmpty(id)) return $"{what}[{i}] has no id";
                if (into.ContainsKey(id)) return $"{what} has a duplicate id '{id}'";
                into[id] = items[i];
            }
            return null;
        }

        // ── Grid ──────────────────────────────────────────────────────────────

        public bool InBounds(int x, int y) => x >= 0 && x < Width && y >= 0 && y < Height;

        /// <summary>Package row of game row y.</summary>
        public int RowOf(int y) => Height - 1 - y;

        /// <summary>Game y of package row.</summary>
        public int GameYOf(int row) => Height - 1 - row;

        /// <summary>The static record of the tile at game (x, y).</summary>
        public ScenarioPackageTiles Tile(int x, int y)
        {
            CheckBounds(x, y);
            return Package.tiles[RowOf(y) * Width + x];
        }

        // ── Time and flood ────────────────────────────────────────────────────

        /// <summary>The flood frame shown during a round (day and round count from 1), or -1
        /// when that round is outside the package's game window.</summary>
        public int StepForRound(int day, int round)
        {
            if (day < 1 || day > GameDays || round < 1 || round > RoundsPerDay) return -1;
            return Package.time.rounds[(day - 1) * RoundsPerDay + (round - 1)].step;
        }

        /// <summary>Flood depth in metres at game (x, y) in frame <paramref name="step"/>.
        /// Permanent water reports depth 0 with <paramref name="permanentWater"/> set.</summary>
        public float DepthAtStep(int step, int x, int y, out bool permanentWater)
        {
            CheckBounds(x, y);
            if (step < 0 || step >= FrameCount)
                throw new ArgumentOutOfRangeException(nameof(step), $"step {step} is outside 0-{FrameCount - 1}");
            return DecodeDepth(Package.flood.frames[step].rows[RowOf(y)][x], out permanentWater);
        }

        /// <summary>Flood depth in metres at game (x, y) during a round (day and round from 1).</summary>
        public float DepthAtRound(int day, int round, int x, int y, out bool permanentWater)
        {
            int step = StepForRound(day, round);
            if (step < 0)
                throw new ArgumentOutOfRangeException(nameof(day), $"day {day}, round {round} is outside the game window");
            return DepthAtStep(step, x, y, out permanentWater);
        }

        /// <summary>Depth in metres of one frame character.</summary>
        public static float DecodeDepth(char c, out bool permanentWater)
        {
            permanentWater = c == PermanentWaterChar;
            if (permanentWater) return 0f;
            int d = DepthChars.IndexOf(c);
            if (d < 0) throw new ArgumentException($"'{c}' is not a flood frame character", nameof(c));
            return d / 10f;
        }

        // ── Objects by id ─────────────────────────────────────────────────────

        public bool TryGetBridge(string id, out ScenarioPackageBridges bridge) =>
            bridgesById.TryGetValue(id ?? "", out bridge);

        public bool TryGetCommunity(string id, out ScenarioPackageCommunities community) =>
            communitiesById.TryGetValue(id ?? "", out community);

        public bool TryGetFacility(string id, out ScenarioPackageFacilities facility) =>
            facilitiesById.TryGetValue(id ?? "", out facility);

        void CheckBounds(int x, int y)
        {
            if (!InBounds(x, y))
                throw new ArgumentOutOfRangeException(nameof(x), $"({x}, {y}) is outside the {Width} x {Height} map");
        }
    }
}
