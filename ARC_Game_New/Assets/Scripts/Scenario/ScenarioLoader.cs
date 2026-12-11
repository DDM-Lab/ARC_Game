using System;
using System.Collections;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using Debug = UnityEngine.Debug;

namespace Cora.Scenario
{
    /// <summary>
    /// Downloads, checks and holds the scenario package named by <c>scenarioUrl</c> in
    /// StreamingAssets/config.json. GameConfigLoader starts <see cref="Load"/> when that setting
    /// is present; with no setting nothing runs and <see cref="Status"/> stays "none".
    ///
    /// The state is static, like GameConfigLoader's map provenance, so it outlives scene changes
    /// and any system can read it. Loading a package changes nothing in play by itself.
    /// </summary>
    public static class ScenarioLoader
    {
        public const string StatusNone = "none";               // no scenarioUrl configured
        public const string StatusLoading = "loading";         // download or checks in progress
        public const string StatusLoaded = "loaded";           // Data is ready
        public const string StatusUnreachable = "unreachable"; // the download failed
        public const string StatusInvalid = "invalid";         // downloaded but not a usable package

        public static string Status { get; private set; } = StatusNone;
        /// <summary>The URL as configured (before resolving against StreamingAssets).</summary>
        public static string Url { get; private set; } = "";
        public static string Id { get; private set; } = "";
        /// <summary>SHA-256 of the downloaded bytes, lower-case hex: the same value
        /// <c>sha256sum</c> prints for the file on disk.</summary>
        public static string Hash { get; private set; } = "";
        /// <summary>Why the package could not be used ("" when loaded or not configured).</summary>
        public static string Error { get; private set; } = "";
        /// <summary>Set when strictMap is on in config.json and a configured package could not
        /// be loaded: a study run must not quietly continue without its scenario.</summary>
        public static bool Fatal { get; private set; }
        public static ScenarioData Data { get; private set; }

        /// <summary>False only while a load is in progress.</summary>
        public static bool IsDone => Status != StatusLoading;

        /// <summary>
        /// Loads the package at <paramref name="configuredUrl"/>. A value containing "://" is used
        /// as is (http, https or file); anything else is a path inside StreamingAssets, for
        /// example "Scenarios/cedar-rapids-2008.scenario.json".
        /// </summary>
        public static IEnumerator Load(string configuredUrl, int timeoutSeconds, bool strict)
        {
            Status = StatusLoading;
            Url = configuredUrl ?? "";
            Id = Hash = Error = "";
            Fatal = false;
            Data = null;

            if (string.IsNullOrEmpty(Url))
            {
                Status = StatusNone;
                yield break;
            }

            string url = Resolve(Url);
            var clock = Stopwatch.StartNew();
            byte[] bytes = null;
            string text = null;
            string downloadError = null;

            using (UnityWebRequest req = UnityWebRequest.Get(url))
            {
                req.timeout = timeoutSeconds;
                // Polled rather than yielded so the same code runs in play mode and in edit-mode tests.
                var op = req.SendWebRequest();
                while (!op.isDone) yield return null;

                if (req.result == UnityWebRequest.Result.Success)
                {
                    bytes = req.downloadHandler.data;
                    text = req.downloadHandler.text;
                }
                else
                {
                    downloadError = string.IsNullOrEmpty(req.error) ? req.result.ToString() : req.error;
                }
            }
            long downloadMs = clock.ElapsedMilliseconds;

            if (downloadError != null)
            {
                Finish(StatusUnreachable, $"could not download {url}: {downloadError}", strict);
                yield break;
            }

            Hash = Sha256Hex(bytes);
            long heapBefore = GC.GetTotalMemory(false);
            clock.Restart();
            ScenarioData data = ScenarioData.Parse(text, out string parseError);
            long parseMs = clock.ElapsedMilliseconds;
            long heapAfter = GC.GetTotalMemory(false);

            if (data == null)
            {
                Finish(StatusInvalid, $"{url} is not a usable scenario package: {parseError}", strict);
                yield break;
            }

            Data = data;
            Id = data.Id ?? "";
            Status = StatusLoaded;
            // One line with everything needed to judge load cost in a browser build.
            Debug.Log($"[Scenario] Loaded '{Id}' (schema {data.SchemaVersion}, {data.Width} x {data.Height} tiles, "
                + $"{data.FrameCount} frames, {data.RoundCount} rounds) from {url}: {bytes.Length:N0} bytes, "
                + $"download {downloadMs} ms, parse and check {parseMs} ms, "
                + $"managed heap {(heapAfter - heapBefore) / (1024.0 * 1024.0):+0.0;-0.0} MB, sha256 {Hash}");
        }

        static void Finish(string status, string error, bool strict)
        {
            Status = status;
            Error = error;
            Fatal = strict;
            if (strict)
                Debug.LogError($"[Scenario] STRICT: {error}. strictMap is set, so this run will not "
                    + "connect to the router. Fix scenarioUrl or the package, or unset strictMap in config.json.");
            else
                Debug.LogWarning($"[Scenario] {error}. Continuing without a scenario.");
        }

        /// <summary>A configured URL as it is downloaded: a path relative to StreamingAssets, or a
        /// full URL (http and https ones skip the browser cache).</summary>
        public static string Resolve(string configured)
        {
            if (configured.Contains("://"))
            {
                // A server copy can change between deployments, so skip any browser cache;
                // file:// URLs (tests, local runs) cannot take a query string.
                bool http = configured.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                         || configured.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (!http) return configured;
                return configured + (configured.Contains("?") ? "&" : "?") + "t=" + DateTime.Now.Ticks;
            }
            return Application.streamingAssetsPath + "/" + configured.TrimStart('/');
        }

        static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(bytes ?? Array.Empty<byte>());
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
