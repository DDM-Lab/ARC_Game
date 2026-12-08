using UnityEngine;
using UnityEngine.Networking;
using System;
using System.Collections;
using NativeWebSocket; // Install from: https://github.com/endel/NativeWebSocket
using GameActions;

[System.Serializable]
public class AppConfig
{
    public string wsUrl;
    public string mapConfigUrl;
    public string logServerUrl;
    /// <summary>Post-game Qualtrics survey link, with {uid} standing in for the participant id
    /// (read by EndOfGamePanel). Overrides the link set in the scene, so it can be changed on the
    /// server without rebuilding. Empty/absent/invalid = use the scene's link.</summary>
    public string followUpSurveyUrl;
    /// <summary>Study mode: if a mapConfigUrl is set but the map cannot be applied, refuse to
    /// run instead of silently falling back to the default scene layout (which would quietly
    /// change the experimental condition). Off by default for casual/dev play.</summary>
    public bool strictMap;
    /// <summary>Show the pre-game "Connect to ARC Server" panel (API key + config picker).
    /// FALSE (the default, and what an absent field means) starts the game offline with no
    /// LLM/agent features — the plain human-play build. TRUE is the agent/benchmark build:
    /// the player enters an API key, picks an officer config, and the game connects to the
    /// router. Deployment-level switch; ?launcher=1 / ?launcher=0 overrides it per session.</summary>
    public bool showLauncher;
    /// <summary>Overrides the scene-serialized googleSheetsCsvUrl — the parameter sheet.
    /// ABSENT: keep whatever the scene baked in. A URL: fetch that sheet. "/sheet.csv": use
    /// the deployment's same-origin mirror. PRESENT BUT EMPTY (""): ignore the sheet entirely
    /// and fall through to StreamingAssets/game_param_config.csv. Absent and empty differ, so
    /// GameConfigLoader tests for the key in the raw JSON, not just this value.</summary>
    public string sheetUrl;
    /// <summary>Human-testing lockdown for participant-facing deployments. TRUE: the page URL
    /// cannot change the session (?launcher, ?quickstart, ?seed and ?parity are ignored), the
    /// checkpoint save/load hotkeys are off and the "Save JSON Checkpoint" button is hidden.
    /// FALSE/absent: the developer and LLM conveniences stay available. See RuntimeConfig.</summary>
    public bool testMode;
    /// <summary>A link with no ?uid= gets a generated participant id ("9" + 5 random digits, so it
    /// never looks like a Qualtrics-issued study id) instead of the manual name-entry panel.
    /// FALSE/absent: the panel, as in the study build. See PlayerSession.</summary>
    public bool autoParticipantId;
    /// <summary>Shows CoraSaveLoad's on-screen Save/Load buttons and enables its hotkeys
    /// (Ctrl/Cmd+S, Ctrl/Cmd+O, F9, F10). FALSE BY DEFAULT — including when config.json is
    /// missing, unreachable, or simply omits this key — so the buttons stay hidden unless a
    /// deployment opts in explicitly. Letting a human-testing participant save/reload an
    /// arbitrary snapshot mid-session would undermine the study, so "fails safe" here matters
    /// more than defaulting to on the way most other config.json flags do.</summary>
    public bool enableSaveLoadButtons;
    /// <summary>Play by the rules of the human-study build (tag v1.0.2-study-2026-10-12) so a
    /// game is seed-for-seed comparable with the study's participants. See
    /// <see cref="RuntimeConfig.StudyRules"/> for what changes. FALSE/absent: current rules.</summary>
    public bool studyRules;
}

public class WebSocketManager : MonoBehaviour
{
    public static WebSocketManager Instance { get; private set; }
    public static AppConfig LoadedConfig { get; private set; }

    [Header("Server Settings")]
    public string serverUrl = "ws://localhost:9876/ws";
    public bool enableWebSocket = true; // Master toggle - set to false to play without server
    public float reconnectDelay = 5f;
    public int maxReconnectAttempts = 3;

    [Header("Session Identity")]
    // The router validates this against its keys file / ARC_API_KEYS env.
    // Defaults to the dev key the router uses when no keys file is supplied.
    public string apiKey = "dev-local-key";
    // Config name (without .json) the router should load for this session.
    public string configName = "openai_multi_agent_config_local";

    [Header("Headless Mode (for RL training)")]
    public bool headlessMode = false; // Set true for gym environment mode
    public int headlessPort = 9876; // Port for gym environment communication

    [Header("Status")]
    public bool isConnected = false;
    // Flips to true after the first successful connect of this play session.
    // Used to suppress re-sending game_start on transient reconnects.
    private bool gameStartSentThisSession = false;
    // Provenance (seed, RNG state, build, parameters in effect) is sent once per session, but
    // only after GameDataManager has finished loading — parameters arrive asynchronously, so
    // at hello time they are often not there yet. Without this the session log could not say
    // which scenario a participant actually played.
    private bool provenanceSentThisSession = false;
    // Server-assigned session id from hello_ack. Empty until the handshake
    // completes; reset on each fresh connection.
    private string sessionId = "";
    public string connectionStatus = "Not Connected";

    private WebSocket websocket;
    private TaskDetailUI taskDetailUI;
    private int reconnectAttempts = 0;
    private bool isReconnecting = false;

    // ── Connection resilience (browser/standalone play; headless gym keeps the old path) ──
    // Playtest 2026-12-02: one player's network dropped 5 minutes in. The old client tried 3
    // times over ~30 s, gave up without telling anyone, and that player had no officers for
    // the remaining 95 minutes. Now: retry forever with a capped backoff, detect half-open
    // sockets with a ping, resume the SAME router session (officers keep their memory), and
    // show the player an "officers offline" notice while the link is down.
    // (reconnectDelay / maxReconnectAttempts above are serialized in MainScene as 5 / 3 and
    // now apply to headless mode only; these constants drive interactive play.)
    const float RetryFirstDelay = 1f, RetryMaxDelay = 10f;
    const float PingInterval = 10f, PongTimeout = 20f;
    const float OfflineNoticeDelay = 3f, OnlineNoticeSeconds = 4f;
    // Close code the client uses when it abandons a silent socket. Not 1000/1001: the router
    // reads those as "the page closed" and ends the session instead of waiting for a resume.
    const int HeartbeatCloseCode = 4001;
    private int connGeneration = 0;          // bumps per socket; stale sockets' events are ignored
    private bool routerHeartbeat = false;     // hello_ack said the router answers pings
    private float lastRecvAt, lastPingAt;
    private bool pingOutstanding = false;
    private bool sessionEstablished = false;  // a hello_ack has arrived at least once this run
    private string resumeSessionId = "";      // the session to ask the router to resume
    private float offlineSince = -1f;         // realtime the link went down; -1 = online
    private string offlineReason = "";
    private int reconnectCount = 0;
    private float onlineNoticeUntil = -1f;
    private GameObject connectionBanner;
    private TMPro.TextMeshProUGUI connectionBannerText;

    /// <summary>True while a router session is established and the socket is up.</summary>
    public bool OfficersOnline => sessionEstablished && offlineSince < 0f && IsConnected();

    void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
            DontDestroyOnLoad(gameObject);
        }
        else
        {
            Destroy(gameObject);
            return;
        }
    }

    /// <summary>Drop cached references to scene objects (e.g. after a gym in-process
    /// reset reloads MainScene). This manager is DontDestroyOnLoad and survives the
    /// reload, so its cached TaskDetailUI would otherwise dangle at the destroyed old
    /// instance. Re-resolved lazily on next use / next Start.</summary>
    public void ClearSceneRefs()
    {
        taskDetailUI = null;
    }

    void Start()
    {
        taskDetailUI = FindObjectOfType<TaskDetailUI>();

        // Pull server URL, API key, and config name from PlayerPrefs if a
        // previous launcher screen saved them. Inspector values act as
        // defaults the first time a user runs the game.
        if (PlayerPrefs.HasKey("arc_server_url"))
            serverUrl = PlayerPrefs.GetString("arc_server_url");
        if (PlayerPrefs.HasKey("arc_api_key"))
            apiKey = PlayerPrefs.GetString("arc_api_key");
        if (PlayerPrefs.HasKey("arc_config_name"))
            configName = PlayerPrefs.GetString("arc_config_name");

        if (LlmDisabled())
        {
            enableWebSocket = false;
            headlessMode = false;
            connectionStatus = "AI teammates disabled";
            Debug.Log("[WS] AI teammates DISABLED for this run (-no-llm / ARC_NO_LLM / ?llm=0). "
                    + "The game runs solo; no router connection is attempted.");
            return;
        }

        // Headless / gym training mode: auto-connect immediately — UNLESS the run asked for the
        // AI teammates to be off. Batchmode used to force enableWebSocket = true unconditionally,
        // which meant a headless run had no way to play the game without the LLM path attached;
        // the parity harness needs exactly that ("does this build still play like upstream with
        // the teammates off?"), and so does anyone collecting a no-AI control condition.
        if (Application.isBatchMode && !LlmDisabled())
        {
            Debug.Log("Running in Unity headless mode (batchmode)");
            headlessMode = true;
            enableWebSocket = true;
            serverUrl = $"ws://localhost:{headlessPort}";
            ConnectToServer();
            return;
        }

        // Editor / standalone: defer to the ServerLauncherUI. The launcher
        // pulls the config catalog from the router, lets the user pick one,
        // then invokes ConnectToServer() with the chosen settings.
        if (enableWebSocket)
        {
            connectionStatus = "Awaiting launcher";
            Debug.Log("[WS] Awaiting launcher to call ConnectToServer()…");
        }
        else
        {
            connectionStatus = "WebSocket Disabled";
            Debug.Log("WebSocket is disabled. Game will run in offline mode.");
        }
    }

    /// <summary>
    /// True when this run was explicitly started with the AI teammates OFF: `-no-llm` on the
    /// command line, ARC_NO_LLM=1 in the environment, or ?llm=0 on a WebGL page URL.
    ///
    /// Evaluated fresh rather than cached in a field so it cannot be flipped by a PlayerPrefs
    /// value or a launcher screen left over from a previous run — "off" has to mean off for the
    /// whole process, or a control condition silently becomes a treatment condition.
    /// </summary>
    public static bool LlmDisabled()
    {
        try
        {
            foreach (string a in Environment.GetCommandLineArgs())
                if (a == "-no-llm" || a == "--no-llm") return true;
            string env = Environment.GetEnvironmentVariable("ARC_NO_LLM");
            if (!string.IsNullOrEmpty(env) && env != "0") return true;
        }
        catch (Exception) { }   // WebGL has neither, and asking can throw rather than return empty
        try
        {
            string url = Application.absoluteURL;
            if (!string.IsNullOrEmpty(url) && url.Contains("llm=0")) return true;
        }
        catch (Exception) { }
        return false;
    }

    IEnumerator LoadConfigThenConnect()
    {
        // file:// or this silently fails on desktop (same defect as GameConfigLoader, ledger E2).
        string rawConfigPath = Application.streamingAssetsPath + "/config.json";
        string configPath = rawConfigPath.Contains("://") ? rawConfigPath : "file://" + rawConfigPath;
        using (UnityWebRequest req = UnityWebRequest.Get(configPath))
        {
            yield return req.SendWebRequest();

            if (req.result == UnityWebRequest.Result.Success)
            {
                var config = JsonUtility.FromJson<AppConfig>(req.downloadHandler.text);
                if (config != null)
                {
                    LoadedConfig = config;
                    if (!string.IsNullOrEmpty(config.wsUrl))
                    {
                        serverUrl = config.wsUrl;
                        Debug.Log($"[WebSocket] URL loaded from config.json: {serverUrl}");
                    }
                }
            }
            else
            {
                Debug.Log($"[WebSocket] config.json not found, using Inspector value: {serverUrl}");
            }
        }

        ConnectToServer();
    }

    void Update()
    {
        if (!headlessMode)
        {
            TickHeartbeat();
            UpdateConnectionBanner();
        }

        if (gameStartSentThisSession && !provenanceSentThisSession && isConnected
            && GameDataManager.Instance != null && GameDataManager.Instance.IsDataReady)
        {
            SendProvenance();
            provenanceSentThisSession = true;
        }

        #if !UNITY_WEBGL || UNITY_EDITOR
        // Dispatch WebSocket messages (required for NativeWebSocket)
        if (websocket != null)
        {
            websocket.DispatchMessageQueue();
        }
        #endif
    }

    /// <summary>
    /// Safe connect - won't crash if server unavailable
    /// </summary>
    public async void ConnectToServer()
    {
        if (!enableWebSocket) return;
        // Belt and braces: the switch is checked here too, so no other caller (launcher UI,
        // gym bootstrap, a reconnect timer) can quietly re-attach the LLM path to a run that
        // was started with the teammates off.
        if (LlmDisabled())
        {
            connectionStatus = "AI teammates disabled";
            return;
        }

        // Study mode (config.json strictMap): the configured map could not be applied, so this
        // run would silently use the DEFAULT layout — a different experimental condition than
        // intended. Refuse to connect rather than quietly collect mislabeled data.
        if (GameConfigLoader.MapFatal)
        {
            connectionStatus = "Map error — refusing to start (strictMap)";
            Debug.LogError("[WS] Not connecting: strictMap is set and the configured map could "
                + $"not be applied (status={GameConfigLoader.MapStatus}, url={GameConfigLoader.MapUrl}).");
            return;
        }

        try
        {
            connectionStatus = "Connecting...";
            Debug.Log($"Connecting to vLLM server at {serverUrl}...");

            int gen = ++connGeneration;
            websocket = new WebSocket(serverUrl);

            // Event handler: Connection opened
            websocket.OnOpen += () =>
            {
                if (gen != connGeneration) return;   // an abandoned socket
                isConnected = true;
                if (headlessMode) reconnectAttempts = 0;   // interactive: reset on hello_ack
                lastRecvAt = Time.realtimeSinceStartup;
                pingOutstanding = false;
                sessionId = "";
                connectionStatus = "Authenticating...";
                Debug.Log($"✅ Connected to router at {serverUrl}");

                // Multi-tenant hello handshake. Router will reply with
                // hello_ack (success) or hello_error (rejection) before any
                // gameplay traffic flows.
                // Map provenance rides along so the SESSION LOG records which map was actually
                // in play. Maps are served outside the router by design, so without this a
                // merged corpus (bulk export -> SFT) has no way to tell two map conditions
                // apart — and a silent fallback to the default layout looks identical to a
                // deliberate run. The router only RECORDS these; it never serves maps.
                string hello = "{\"type\":\"hello\""
                               + ",\"api_key\":\"" + EscapeJson(apiKey) + "\""
                               + ",\"player_id\":\"" + EscapeJson(GetOrCreatePlayerId()) + "\""
                               + IdentityJson()
                               + ",\"config\":\"" + EscapeJson(configName) + "\""
                               + ",\"map_url\":\"" + EscapeJson(GameConfigLoader.MapUrl ?? "") + "\""
                               + ",\"map_hash\":\"" + EscapeJson(GameConfigLoader.MapHash ?? "") + "\""
                               + ",\"map_status\":\"" + EscapeJson(GameConfigLoader.MapStatus ?? "") + "\""
                               // After a drop: ask for the same session back (router/service.py).
                               + (headlessMode || string.IsNullOrEmpty(resumeSessionId) ? ""
                                  : ",\"resume_session_id\":\"" + EscapeJson(resumeSessionId) + "\"")
                               + "}";
                SendRawMessage(hello);
                Debug.Log($"[WS] hello sent (config={configName}, map={GameConfigLoader.MapStatus}"
                          + $"{(string.IsNullOrEmpty(GameConfigLoader.MapHash) ? "" : " " + GameConfigLoader.MapHash)})");
            };

            // Event handler: Message received
            websocket.OnMessage += (bytes) =>
            {
                if (gen != connGeneration) return;
                lastRecvAt = Time.realtimeSinceStartup;
                pingOutstanding = false;
                string message = System.Text.Encoding.UTF8.GetString(bytes);
                OnMessageReceived(message);
            };

            // Event handler: Error occurred
            websocket.OnError += (errorMsg) =>
            {
                if (gen != connGeneration) return;
                isConnected = false;
                connectionStatus = $"Error: {errorMsg}";
                Debug.LogWarning($"⚠️ WebSocket error: {errorMsg}");
            };

            // Event handler: Connection closed
            websocket.OnClose += (closeCode) =>
            {
                if (gen != connGeneration) return;
                isConnected = false;
                connectionStatus = "Disconnected";
                Debug.Log($"WebSocket closed. Code: {closeCode}");
                MarkOffline($"closed ({(int)closeCode})");
                ScheduleReconnect();
            };

            // Connect asynchronously
            await websocket.Connect();

            // Start timeout check
            StartCoroutine(CheckConnectionTimeout(gen));
        }
        catch (Exception ex)
        {
            isConnected = false;
            connectionStatus = $"Failed to connect: {ex.Message}";
            Debug.LogWarning($"⚠️ Cannot connect to vLLM server: {ex.Message}");
            Debug.Log("Game will continue without LLM responses.");
            if (!headlessMode)
            {
                MarkOffline("connect failed");
                ScheduleReconnect();
            }
        }
    }

    /// <summary>
    /// Check if connection times out
    /// </summary>
    IEnumerator CheckConnectionTimeout(int gen)
    {
        // REALTIME: every planning phase — and the whole of day 1 — runs at Time.timeScale 0,
        // where a scaled wait never advances and this timeout can never fire.
        yield return new WaitForSecondsRealtime(5f);

        if (gen == connGeneration && !isConnected && websocket != null
            && websocket.State == WebSocketState.Connecting)
        {
            Debug.LogWarning("⚠️ Connection timeout. Server may be unavailable.");
            connectionStatus = "Connection Timeout";
            CloseWebSocket();
        }
    }

    async void CloseWebSocket()
    {
        if (websocket != null)
        {
            await websocket.Close();
        }
    }

    /// <summary>Queue the next connection attempt. Interactive play retries forever (1, 2, 4,
    /// 8, then every 10 s) until a hello_ack resets the count; headless keeps its old cap.</summary>
    void ScheduleReconnect()
    {
        if (!enableWebSocket || isReconnecting) return;
        if (headlessMode)
        {
            if (reconnectAttempts < maxReconnectAttempts) StartCoroutine(AttemptReconnect());
            return;
        }
        StartCoroutine(AttemptReconnectInteractive());
    }

    IEnumerator AttemptReconnectInteractive()
    {
        isReconnecting = true;
        reconnectAttempts++;
        float delay = Mathf.Min(RetryMaxDelay,
                                RetryFirstDelay * Mathf.Pow(2f, Mathf.Min(reconnectAttempts - 1, 6)));
        connectionStatus = $"Reconnecting in {delay:0}s (attempt {reconnectAttempts})";
        Debug.Log($"[WS] reconnecting in {delay:0.#}s (attempt {reconnectAttempts})");
        yield return new WaitForSecondsRealtime(delay);   // realtime: planning runs at timeScale 0
        isReconnecting = false;
        if (enableWebSocket && !IsConnected()) ConnectToServer();
    }

    /// <summary>A browser cannot see a half-open socket: if the network vanishes without a
    /// close, the socket reports Open indefinitely. Ping every 10 s; if a ping goes 20 s with
    /// nothing at all received since, abandon the socket and reconnect. Only when the router
    /// advertised heartbeat support, so an older router is never dropped for not answering.
    /// The check is "a ping is outstanding AND nothing arrived since it was sent", not raw
    /// time since the last message, so a backgrounded tab (Update paused, no pings sent)
    /// cannot trip it.</summary>
    void TickHeartbeat()
    {
        if (!routerHeartbeat || websocket == null || websocket.State != WebSocketState.Open) return;
        float now = Time.realtimeSinceStartup;
        if (pingOutstanding)
        {
            if (lastRecvAt < lastPingAt && now - lastPingAt > PongTimeout) HeartbeatFailed();
            return;
        }
        if (now - lastPingAt >= PingInterval)
        {
            lastPingAt = now;
            pingOutstanding = true;
            SendRawMessage("{\"type\":\"ping\",\"t\":"
                           + now.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "}");
        }
    }

    void HeartbeatFailed()
    {
        Debug.LogWarning($"[WS] no reply from the router for {PongTimeout:0}s; reconnecting");
        WebSocket dead = websocket;
        connGeneration++;              // its late close/message events are now ignored
        isConnected = false;
        pingOutstanding = false;
        connectionStatus = "Connection lost";
        MarkOffline("heartbeat timeout");
        CloseQuietly(dead);            // not awaited: a half-open close can hang in CLOSING
        ScheduleReconnect();
    }

    async void CloseQuietly(WebSocket ws)
    {
        try
        {
            if (ws == null || ws.State != WebSocketState.Open) return;
#if UNITY_WEBGL && !UNITY_EDITOR
            await ws.Close((WebSocketCloseCode)HeartbeatCloseCode, "heartbeat timeout");
#else
            // The desktop backend only closes with 1000, which the router reads as "page
            // closed" and would end the session; cancelling drops the socket without a frame.
            ws.CancelConnection();
            await System.Threading.Tasks.Task.CompletedTask;
#endif
        }
        catch (Exception) { }
    }

    void MarkOffline(string reason)
    {
        if (headlessMode || !sessionEstablished || offlineSince >= 0f) return;
        offlineSince = Time.realtimeSinceStartup;
        offlineReason = reason;
        onlineNoticeUntil = -1f;
        Debug.LogWarning($"[WS] officers OFFLINE ({reason})");
        GameLogPanel.Instance?.LogData("connection_lost", GameLogPanel.Json(
            "reason", reason, "router_session_id", resumeSessionId));
    }

    /// <summary>Called from hello_ack. Logs the outage on both sides (the game log, and the
    /// router session log via client_event) so a monitor can see drops and recoveries.</summary>
    void MarkOnline(bool resumed)
    {
        if (offlineSince < 0f) return;
        float offlineSeconds = Time.realtimeSinceStartup - offlineSince;
        offlineSince = -1f;
        reconnectCount++;
        onlineNoticeUntil = Time.realtimeSinceStartup + OnlineNoticeSeconds;
        Debug.Log($"[WS] officers back ONLINE after {offlineSeconds:0}s (resumed={resumed})");
        string payload = GameLogPanel.Json(
            "offline_seconds", (double)Math.Round(offlineSeconds, 1), "reason", offlineReason,
            "resumed", resumed, "reconnect_count", reconnectCount,
            "router_session_id", sessionId);
        GameLogPanel.Instance?.LogData("connection_restored", payload);
        SendRawMessage("{\"type\":\"client_event\",\"category\":\"connection\""
                       + ",\"name\":\"connection_restored\",\"payload\":" + payload + "}");
    }

    void UpdateConnectionBanner()
    {
        float now = Time.realtimeSinceStartup;
        string text = null;
        bool offline = false;
        if (enableWebSocket && sessionEstablished && offlineSince >= 0f
            && now - offlineSince >= OfflineNoticeDelay)
        {
            offline = true;
            text = "Officers offline — reconnecting… Your game continues. "
                 + "Messages to officers can't be sent until the connection is back.";
        }
        else if (onlineNoticeUntil > now)
        {
            text = "Officers reconnected.";
        }
        if (text == null)
        {
            if (connectionBanner != null && connectionBanner.activeSelf) connectionBanner.SetActive(false);
            return;
        }
        EnsureConnectionBanner();
        if (connectionBanner == null) return;
        if (!connectionBanner.activeSelf) connectionBanner.SetActive(true);
        if (connectionBannerText.text != text) connectionBannerText.text = text;
        var img = connectionBanner.GetComponent<UnityEngine.UI.Image>();
        if (img != null)
            img.color = offline ? new Color(0.62f, 0.16f, 0.12f, 0.95f) : new Color(0.13f, 0.42f, 0.22f, 0.95f);
    }

    /// <summary>A small strip pinned to the top of the screen, built in code so no scene edit
    /// (MainScene is LFS, merge-hostile) is needed. Lives under this DontDestroyOnLoad object.</summary>
    void EnsureConnectionBanner()
    {
        if (connectionBanner != null) return;
        try
        {
            var canvasGo = new GameObject("ConnectionBannerCanvas");
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            var scaler = canvasGo.AddComponent<UnityEngine.UI.CanvasScaler>();
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);
            scaler.matchWidthOrHeight = 0.5f;

            connectionBanner = new GameObject("ConnectionBanner");
            connectionBanner.transform.SetParent(canvasGo.transform, false);
            var rt = connectionBanner.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -84f);   // below the top HUD (budget, day)
            rt.sizeDelta = new Vector2(760f, 44f);
            var img = connectionBanner.AddComponent<UnityEngine.UI.Image>();
            img.raycastTarget = false;          // never blocks clicks on the game

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(connectionBanner.transform, false);
            var trt = textGo.AddComponent<RectTransform>();
            trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(14f, 4f); trt.offsetMax = new Vector2(-14f, -4f);
            connectionBannerText = textGo.AddComponent<TMPro.TextMeshProUGUI>();
            connectionBannerText.fontSize = 17f;
            connectionBannerText.enableWordWrapping = true;
            connectionBannerText.alignment = TMPro.TextAlignmentOptions.Center;
            connectionBannerText.color = Color.white;
            connectionBannerText.raycastTarget = false;
            connectionBanner.SetActive(false);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[WS] could not build the connection banner: {ex.Message}");
            connectionBanner = null;
        }
    }

    /// <summary>
    /// Auto-reconnect with exponential backoff (headless mode)
    /// </summary>
    IEnumerator AttemptReconnect()
    {
        isReconnecting = true;
        reconnectAttempts++;

        float delay = reconnectDelay * reconnectAttempts;
        connectionStatus = $"Reconnecting in {delay}s... (Attempt {reconnectAttempts}/{maxReconnectAttempts})";

        Debug.Log($"Attempting to reconnect to vLLM server in {delay} seconds (Attempt {reconnectAttempts}/{maxReconnectAttempts})");

        // REALTIME: this one is worse than a stall. isReconnecting is the guard that stops a
        // second attempt, and it is already set — so blocking here at timeScale 0 means NO
        // reconnect can ever be attempted. Dropping the router during a planning phase (exactly
        // when the officers are needed) would leave it down until the next unpaused moment.
        yield return new WaitForSecondsRealtime(delay);

        isReconnecting = false;
        ConnectToServer();
    }

    /// <summary>
    /// Get task context to send with messages
    /// </summary>
    TaskContext GetTaskContext(int taskId)
    {
        if (TaskSystem.Instance == null) return null;

        GameTask task = TaskSystem.Instance.GetTaskById(taskId);
        if (task == null) return null;

        TaskContext context = new TaskContext
        {
            taskId = task.taskId,
            taskTitle = task.ResolvePlaceholders(task.taskTitle, plainFacilityName: true),
            taskDescription = task.ResolvePlaceholders(task.description, plainFacilityName: true),
            taskType = task.taskType.ToString(),
            affectedFacility = task.affectedFacility,
            roundsRemaining = task.roundsRemaining
        };

        return context;
    }

    /// <summary>
    /// Receive and forward to UI (already on main thread with NativeWebSocket!)
    /// </summary>
    void OnMessageReceived(string data)
    {
        try
        {
            // Heartbeat reply: liveness was already recorded in OnMessage; don't log every 10 s.
            if (data.Length < 80 && data.Contains("\"pong\"")) return;
            Debug.Log($"📥 Received: {data}");

            // Check if this is a gym environment command
            if (headlessMode)
            {
                HandleGymCommand(data);
                return;
            }

            // Multi-tenant handshake — must run before any gameplay traffic.
            if (data.Contains("\"hello_ack\""))
            {
                HandleHelloAck(data);
                return;
            }
            if (data.Contains("\"hello_error\""))
            {
                HandleHelloError(data);
                return;
            }

            // Developer panel: load a JSON checkpoint into this running game. Checked BEFORE
            // the substring dispatch below, because the embedded checkpoint is a large blob
            // that could contain any of those type names; the parsed `type` is then confirmed.
            if (data.Contains("\"load_checkpoint\"") && HandleLoadCheckpoint(data))
                return;

            // Router → client: an officer started or finished a turn. Drives the "writing…"
            // indicator, which otherwise only cleared when a message arrived (so an officer that
            // chose to stay silent left it spinning until the timeout). Checked before the
            // substring dispatch below; the type name contains none of those names.
            if (data.Contains("\"officer_status\"") && HandleOfficerStatus(data))
                return;

            // Router → client: an officer asks for a standing order (add_to_autonomy_list), or
            // a card's outcome is known (accepted as R3 / withdrawn). Checked before the
            // substring dispatch below: the officer's condition text is free text that could
            // contain any of those type names, so the parsed `type` is what decides.
            if (data.Contains("\"autonomy_proposal\"") && HandleAutonomyProposal(data))
                return;
            if (data.Contains("\"autonomy_update\"") && HandleAutonomyUpdate(data))
                return;

            // Handle new multi-agent router message types
            if (data.Contains("\"choices_proposal\""))
            {
                HandleChoicesProposal(data);
                return;
            }

            if (data.Contains("\"director_turn\""))
            {
                HandleCommanderTurn(data);
                return;
            }

            // Handle agent conversational messages with embedded choices
            if (data.Contains("\"agent_message_with_choices\""))
            {
                HandleAgentMessageWithChoices(data);
                return;
            }

            // Handle agent conversational messages
            if (data.Contains("\"agent_message\""))
            {
                HandleAgentMessage(data);
                return;
            }

            // Try to parse as action message first
            ActionMessage actionMsg = null;
            try
            {
                actionMsg = JsonUtility.FromJson<ActionMessage>(data);
            }
            catch
            {
                // Not an action message, continue with other parsers
            }

            // Check if this is an action execution request
            if (actionMsg != null && actionMsg.type == "execute_action" && actionMsg.action != null)
            {
                Debug.Log($"🎮 Received action execution request: {actionMsg.action.description}");

                // Execute action
                if (ActionExecutor.Instance != null)
                {
                    ActionExecutionResult result = ActionExecutor.Instance.ExecuteAction(actionMsg.action);

                    // Send result back to server
                    string resultJson = JsonUtility.ToJson(result);
                    SendRawMessage(resultJson);

                    Debug.Log($"📤 Sent action execution result: {(result.success ? "✅ Success" : "❌ Failed")}");
                }
                else
                {
                    Debug.LogError("❌ ActionExecutor not found!");
                }
                return;
            }

            // On-demand state pull: the router asks for the authoritative current
            // game_state at the start of each officer turn (and for the getter tools),
            // so officers see changes the router didn't cause (human actions, sim ticks,
            // deliveries, the daily budget allocation). Reply with a correlated
            // "game_state_response" the router awaits.
            if (actionMsg != null && actionMsg.type == "get_game_state")
            {
                if (TaskSystem.Instance != null)
                {
                    var stateResp = new GymResetResponse
                    {
                        type = "game_state_response",
                        game_state = TaskSystem.Instance.GetCurrentGameState(),
                        satisfaction = SatisfactionAndBudget.Instance != null
                            ? (int)SatisfactionAndBudget.Instance.GetCurrentSatisfaction() : 0
                    };
                    SendRawMessage(JsonUtility.ToJson(stateResp, prettyPrint: false));
                }
                return;
            }

            // Check if this is a task-choice answer (a router officer selecting a
            // choice on one of its jurisdiction's tasks). Mirrors the gym-TCP
            // HandleSelectTaskChoice path: resolve to TaskDetailUI.SelectTaskChoiceHeadless
            // and reply with an ActionExecutionResult (no `type`) so the router's
            // action-result handler resolves the officer's pending choice future.
            if (actionMsg != null && actionMsg.type == "select_task_choice")
            {
                TaskChoiceMessage choiceMsg = null;
                try { choiceMsg = JsonUtility.FromJson<TaskChoiceMessage>(data); }
                catch { }

                var choiceResult = new ActionExecutionResult
                {
                    action_id = choiceMsg != null
                        ? $"choice_{choiceMsg.taskId}_{choiceMsg.choiceId}" : "choice_unknown",
                    timestamp = DateTime.UtcNow.ToString("o")
                };

                if (choiceMsg == null)
                {
                    choiceResult.success = false;
                    choiceResult.error_message = "Malformed select_task_choice message";
                }
                else
                {
                    if (taskDetailUI == null)
                        taskDetailUI = FindObjectOfType<TaskDetailUI>();

                    if (taskDetailUI == null)
                    {
                        choiceResult.success = false;
                        choiceResult.error_message = "TaskDetailUI not available";
                    }
                    else
                    {
                        string failReason;
                        bool ok = taskDetailUI.SelectTaskChoiceHeadless(
                            choiceMsg.taskId, choiceMsg.choiceId, choiceMsg.stableId, out failReason);
                        choiceResult.success = ok;
                        choiceResult.error_message = ok ? null : failReason;
                        Debug.Log($"🗳️ select_task_choice task {choiceMsg.taskId} " +
                                  $"choice {choiceMsg.choiceId}: " +
                                  (ok ? "✅ Success" : "❌ " + failReason));
                    }
                }

                SendRawMessage(JsonUtility.ToJson(choiceResult));
                return;
            }

            // Parse JSON response (existing handlers)
            var response = JsonUtility.FromJson<LLMResponse>(data);

            // Check if this is a task content generation response
            if (response.success)
            {
                // Task content generation response
                Debug.Log($"✅ Received LLM task content: {response.result.messages.Count} messages, {response.result.choices.Count} choices");

                // Forward to TaskSystem to apply the content
                if (TaskSystem.Instance != null)
                {
                    TaskSystem.Instance.ApplyLLMTaskContent(response.result);
                }
            }
            else if (!string.IsNullOrEmpty(response.error))
            {
                // Error response
                Debug.LogError($"❌ LLM server error: {response.error}");
            }
            else if (!string.IsNullOrEmpty(response.response))
            {
                // Chat message response
                if (taskDetailUI != null)
                {
                    taskDetailUI.OnReceiveLLMResponse(response.response);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to parse message: {ex.Message}");
        }
    }

    /// <summary>
    /// Minimal JSON string escaper for the hello frame. NativeWebSocket sends
    /// raw text so we have to hand-build the payload here; bigger payloads
    /// elsewhere already use a real serializer.
    /// </summary>
    private static string EscapeJson(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
    }

    /// <summary>
    /// Persistent per-browser player id. In WebGL, PlayerPrefs is backed by the
    /// browser's IndexedDB (idbfs), so this UUID survives reloads and new game
    /// sessions exactly like a localStorage id — it lets us differentiate
    /// individual players who share one API key. Generated once, then reused.
    /// </summary>
    private string GetOrCreatePlayerId()
    {
        string id = PlayerPrefs.GetString("arc_player_id", "");
        if (string.IsNullOrEmpty(id))
        {
            id = System.Guid.NewGuid().ToString();
            PlayerPrefs.SetString("arc_player_id", id);
            PlayerPrefs.Save();
        }
        return id;
    }

    /// <summary>
    /// Handshake success. Stash the server-assigned session id and now
    /// (and only now) send game_start so the router clears any leftover
    /// in-memory state from a previous session.
    /// </summary>
    [System.Serializable] public class OfficerRosterEntry { public string name; public string endpoint; }
    [System.Serializable] private class HelloAckRoster { public OfficerRosterEntry[] officers; }
    [System.Serializable] private class HelloAckCaps { public string[] capabilities; }
    [System.Serializable] private class HelloAckLink { public bool heartbeat; public bool resumed; }
    /// <summary>Team chat block of hello_ack (router config `team_channel`, router/team_chat.py).</summary>
    [System.Serializable] public class TeamMember { public string handle; public string name; public string endpoint; }
    [System.Serializable] public class TeamInfo { public bool enabled; public TeamMember[] members; }
    [System.Serializable] private class HelloAckTeam { public TeamInfo team; }

    /// <summary>Capabilities of the API key this session connected with, from hello_ack.
    /// Drives which OPTIONAL controls the client reveals — today `play_tester`, which shows
    /// Load .cora and Flag Interaction. This is a UI gate, not a security boundary: the
    /// router enforces anything that matters on the request that does the work. Empty until
    /// the handshake completes, so callers must treat "no caps yet" as "not allowed".</summary>
    public static readonly System.Collections.Generic.HashSet<string> Capabilities =
        new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>True once hello_ack has arrived AND granted the capability.</summary>
    public static bool HasCapability(string cap) => Capabilities.Contains(cap);

    /// <summary>Officer roster from the router's hello_ack: talkinghead_endpoint -> display name,
    /// for the ACTUAL loaded config. The WebGL client has no local agents_config.json, so this is
    /// the only source that lets the sidebar label its (fixed 5) slots by the config's real officer
    /// names instead of the enum slot names. Populated on each hello_ack.</summary>
    public static System.Collections.Generic.Dictionary<string, string> OfficerRoster =
        new System.Collections.Generic.Dictionary<string, string>(
            System.StringComparer.OrdinalIgnoreCase);   // tolerate endpoint case drift

    private void HandleHelloAck(string data)
    {
        // Extract session_id without pulling in a JSON dependency — the
        // payload is tiny and we only need one field.
        int idx = data.IndexOf("\"session_id\"");
        if (idx >= 0)
        {
            int colon = data.IndexOf(':', idx);
            int firstQuote = data.IndexOf('"', colon + 1);
            int secondQuote = data.IndexOf('"', firstQuote + 1);
            if (firstQuote > 0 && secondQuote > firstQuote)
                sessionId = data.Substring(firstQuote + 1, secondQuote - firstQuote - 1);
        }

        // Officer roster → so the sidebar can show the config's real officer names.
        try
        {
            HelloAckRoster roster = JsonUtility.FromJson<HelloAckRoster>(data);
            OfficerRoster.Clear();
            if (roster != null && roster.officers != null)
                foreach (var o in roster.officers)
                    if (!string.IsNullOrEmpty(o.endpoint) && !string.IsNullOrEmpty(o.name))
                        OfficerRoster[o.endpoint] = o.name;
            Debug.Log($"[WS] officer roster received: {OfficerRoster.Count} officers");
            var convUI = FindObjectOfType<AgentConversationUI>();
            if (convUI != null) convUI.ApplyOfficerRoster();
        }
        catch (System.Exception ex) { Debug.LogWarning($"[WS] officer roster parse failed: {ex.Message}"); }

        // Team chat: shows or removes the Team tab. Parsed on its own so a failure costs only the tab.
        try
        {
            HelloAckTeam t = JsonUtility.FromJson<HelloAckTeam>(data);
            var convUI = FindObjectOfType<AgentConversationUI>();
            if (convUI != null) convUI.ApplyTeam(t != null ? t.team : null);
            Debug.Log($"[WS] team chat: {(t != null && t.team != null && t.team.enabled ? "on" : "off")}");
        }
        catch (System.Exception ex) { Debug.LogWarning($"[WS] team parse failed: {ex.Message}"); }

        // Key capabilities -> optional client controls (play_tester). Parsed defensively and
        // separately from the roster: a failure here must not cost us the roster or the
        // handshake, it just means no optional controls appear.
        try
        {
            HelloAckCaps caps = JsonUtility.FromJson<HelloAckCaps>(data);
            Capabilities.Clear();
            if (caps != null && caps.capabilities != null)
                foreach (var c in caps.capabilities)
                    if (!string.IsNullOrEmpty(c)) Capabilities.Add(c);
            Debug.Log($"[WS] capabilities: {(Capabilities.Count == 0 ? "(none)" : string.Join(",", Capabilities))}");
        }
        catch (System.Exception ex) { Debug.LogWarning($"[WS] capabilities parse failed: {ex.Message}"); }

        // Resilience fields (router/service.py _hello_ack_payload). Absent on older routers,
        // which then get no pings and no resume.
        bool resumed = false;
        try
        {
            HelloAckLink link = JsonUtility.FromJson<HelloAckLink>(data);
            routerHeartbeat = link != null && link.heartbeat;
            resumed = link != null && link.resumed;
        }
        catch (System.Exception) { routerHeartbeat = false; }
        lastPingAt = Time.realtimeSinceStartup;
        pingOutstanding = false;
        reconnectAttempts = 0;
        if (sessionEstablished && !resumed)
        {
            // The router could not resume (restarted, window expired): this is a new session
            // log, so send provenance again to keep that file self-describing.
            provenanceSentThisSession = false;
            Debug.LogWarning($"[WS] reconnected to a NEW router session (could not resume "
                             + $"{resumeSessionId}); officers start without the earlier conversation");
        }
        sessionEstablished = true;
        if (!headlessMode) resumeSessionId = sessionId;
        MarkOnline(resumed);

        connectionStatus = "Connected";
        Debug.Log($"[WS] hello_ack received (session={sessionId}, resumed={resumed})");
        // The reverse link: the game log (and so the upload) names the router session it talked to.
        GameLogPanel.Instance?.LogData("router_session", GameLogPanel.Json(
            "router_session_id", sessionId, "config", configName));

        if (!gameStartSentThisSession)
        {
            SendRawMessage("{\"type\":\"game_start\",\"timestamp\":\""
                           + System.DateTime.UtcNow.ToString("o") + "\"}");
            gameStartSentThisSession = true;
            Debug.Log("[WS] game_start sent");
        }
    }

    /// <summary>
    /// Handshake rejection (bad key, unknown config, etc). Surface in the
    /// status string and let the server close us; reconnect would just be
    /// rejected again with the same credentials.
    /// </summary>
    [Serializable]
    class OfficerStatusMessage { public string type; public string agent_name; public string talkinghead_endpoint; public bool busy; public string activity; }

    /// <summary>Router → client officer busy/idle notice (see OnMessageReceived). Returns false if
    /// the message was not actually an officer_status.</summary>
    bool HandleOfficerStatus(string data)
    {
        OfficerStatusMessage msg = null;
        try { msg = JsonUtility.FromJson<OfficerStatusMessage>(data); }
        catch { return false; }
        if (msg == null || msg.type != "officer_status") return false;
        if (AgentConversationUI.Instance != null && TryResolveOfficer(msg.talkinghead_endpoint, out TaskOfficer officer))
            AgentConversationUI.Instance.SetOfficerGenerating(officer, msg.busy, msg.activity);
        return true;
    }

    /// <summary>Router → client: a standing-order card. Returns false if not one.</summary>
    bool HandleAutonomyProposal(string data)
    {
        AutonomyProposalMessage msg = null;
        try { msg = JsonUtility.FromJson<AutonomyProposalMessage>(data); }
        catch { return false; }
        if (msg == null || msg.type != "autonomy_proposal") return false;
        if (AgentConversationUI.Instance == null) return true;
        if (TryResolveOfficer(msg.talkinghead_endpoint, out TaskOfficer officer))
        {
            AgentConversationUI.Instance.SetOfficerGenerating(officer, false);
            if (msg.channel == "Team" && AgentConversationUI.Instance.TeamEnabled)
                AgentConversationUI.Instance.AddAutonomyProposal(
                    AgentConversationUI.TeamChannel, msg, officer);
            else
                AgentConversationUI.Instance.AddAutonomyProposal(officer, msg);
        }
        else
        {
            Debug.LogError($"[WS] autonomy_proposal: unknown talkinghead_endpoint "
                           + $"'{msg.talkinghead_endpoint}' (agent '{msg.agent_name}').");
        }
        return true;
    }

    /// <summary>Router → client: a standing-order card's outcome. Returns false if not one.</summary>
    bool HandleAutonomyUpdate(string data)
    {
        AutonomyUpdateMessage msg = null;
        try { msg = JsonUtility.FromJson<AutonomyUpdateMessage>(data); }
        catch { return false; }
        if (msg == null || msg.type != "autonomy_update") return false;
        AgentConversationUI.Instance?.ApplyAutonomyUpdate(msg);
        return true;
    }

    /// <summary>Send the Director's answer to a standing-order card. `decision` is "accept" or
    /// "deny"; `context` is the (possibly reworded) condition. Serialized with JsonUtility so
    /// the Director's own text is escaped properly.</summary>
    public bool SendAutonomyDecision(string proposalId, string agentName, string decision,
                                     string context, bool edited)
    {
        if (!isConnected)
        {
            Debug.LogWarning("[WS] Cannot send autonomy_decision - not connected!");
            return false;
        }
        var msg = new AutonomyDecisionMessage
        {
            proposal_id = proposalId, agent_name = agentName, decision = decision,
            context = context ?? "", edited = edited,
            click_seq = GuiInteractionRecorder.LastClickSeq,
            timestamp = System.DateTime.UtcNow.ToString("o"),
        };
        SendRawMessage(JsonUtility.ToJson(msg));
        Debug.Log($"[WS] autonomy_decision sent ({proposalId}: {decision}{(edited ? ", edited" : "")})");
        return true;
    }

    [Serializable]
    class LoadCheckpointMessage { public string type; public string request_id; public string checkpoint; }

    [Serializable]
    class LoadCheckpointResult
    {
        public string type = "checkpoint_load_result";
        public string request_id;
        public bool accepted;
        public string error;
    }

    /// <summary>Router → client: load a `.cora` JSON checkpoint (developer panel). Replies
    /// accepted/refused at once; the load itself is a scene rebuild that finishes a few frames
    /// later, keeping this manager and its connection alive (CoraSaveLoad keeps it across the
    /// reload). Returns false if the message was not actually a load_checkpoint.</summary>
    bool HandleLoadCheckpoint(string data)
    {
        LoadCheckpointMessage msg = null;
        try { msg = JsonUtility.FromJson<LoadCheckpointMessage>(data); }
        catch { return false; }
        if (msg == null || msg.type != "load_checkpoint") return false;

        var result = new LoadCheckpointResult { request_id = msg.request_id };
        if (string.IsNullOrEmpty(msg.checkpoint))
            result.error = "empty checkpoint";
        else if (CoraSaveLoad.Instance == null)
            result.error = "checkpoint loading is not available in this build/mode";
        else
        {
            result.accepted = CoraSaveLoad.Instance.LoadFromJson(msg.checkpoint);
            if (!result.accepted) result.error = "checkpoint refused (see the game's console)";
        }
        Debug.Log($"[WebSocketManager] load_checkpoint {msg.request_id}: "
                  + (result.accepted ? "accepted" : "refused — " + result.error));
        SendRawMessage(JsonUtility.ToJson(result));
        return true;
    }

    [Serializable] private class HelloErrorMsg { public string error; }

    private void HandleHelloError(string data)
    {
        string err = "";
        try { err = JsonUtility.FromJson<HelloErrorMsg>(data)?.error ?? ""; } catch (Exception) { }
        Debug.LogWarning($"[WS] hello_error: {data}");
        // The router not being ready, or failing to read a config file, can clear up on its
        // own (a restart in progress): keep retrying. Anything else (bad key, unknown or
        // disallowed config) will be refused again identically, so stop.
        if (err == "service_not_ready" || err == "config_load_failed")
        {
            connectionStatus = "Router not ready — retrying";
            return;
        }
        connectionStatus = "Auth failed";
        enableWebSocket = false; // suppress auto-reconnect on credential errors
    }

    /// <summary>
    /// Send raw message string (for action results and agent requests)
    /// </summary>
    public async void SendRawMessage(string message)
    {
        if (!isConnected || websocket == null || websocket.State != WebSocketState.Open)
        {
            Debug.LogWarning("⚠️ Cannot send message - not connected");
            return;
        }

        try
        {
            await websocket.SendText(message);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"⚠️ Failed to send message: {ex.Message}");
        }
    }

    /// <summary>
    /// Manual disconnect
    /// </summary>
    public async void Disconnect()
    {
        enableWebSocket = false;

        if (websocket != null && websocket.State == WebSocketState.Open)
        {
            await websocket.Close();
            connectionStatus = "Manually Disconnected";
            Debug.Log("WebSocket manually disconnected.");
        }
    }

    async void OnDestroy()
    {
        if (websocket != null && websocket.State == WebSocketState.Open)
        {
            await websocket.Close();
        }
    }

    /// <summary>
    /// Request LLM to generate task content with choices
    /// </summary>
    public async void RequestTaskContent(int taskId)
    {
        if (!enableWebSocket)
        {
            Debug.Log("WebSocket disabled. Cannot request task content.");
            return;
        }

        if (!isConnected || websocket == null || websocket.State != WebSocketState.Open)
        {
            Debug.LogWarning("⚠️ Cannot request task content - not connected to server.");
            return;
        }

        try
        {
            // Get comprehensive game state from TaskSystem
            GameStatePayload gameState = null;
            if (TaskSystem.Instance != null)
            {
                gameState = TaskSystem.Instance.GetCurrentGameState(taskId);
            }

            // Create payload for task content generation
            var payload = new MessagePayload
            {
                type = "generate_task_content",
                task_id = taskId,
                timestamp = System.DateTime.UtcNow.ToString("o"),
                task_context = GetTaskContext(taskId),
                game_state = gameState
            };

            string json = JsonUtility.ToJson(payload);
            await websocket.SendText(json);

            Debug.Log($"📤 Requested LLM task content for task ID: {taskId}");
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"⚠️ Failed to request task content: {ex.Message}");
        }
    }

    /// <summary>
    /// Check connection status from other scripts
    /// </summary>
    public bool IsConnected()
    {
        return isConnected && websocket != null && websocket.State == WebSocketState.Open;
    }

    // ========================================================================
    // MULTI-AGENT ROUTER MESSAGES
    // ========================================================================

    /// <summary>
    /// Receive a choices_proposal from the agent router.
    /// Routes the proposal to the correct officer tab via AgentConversationUI.
    /// </summary>
    void HandleChoicesProposal(string data)
    {
        try
        {
            var proposal = JsonUtility.FromJson<ChoicesProposalMessage>(data);
            Debug.Log($"[WS] choices_proposal from {proposal.agent_name} "
                     + $"({(proposal.packages != null ? proposal.packages.Length : 0)} packages) "
                     + $"→ {proposal.talkinghead}");

            if (TaskSystem.Instance == null)
            {
                Debug.LogError("[WS] TaskSystem not available — cannot display choices");
                return;
            }

            // Convert choices_proposal packages to LLMTaskContent format
            var llmContent = new LLMTaskContent
            {
                taskId = -1, // Special ID for multi-agent proposals
                messages = new System.Collections.Generic.List<string>(),
                choices = new System.Collections.Generic.List<LLMAgentChoice>()
            };

            // Add agent reasoning as a message
            if (!string.IsNullOrEmpty(proposal.reasoning))
            {
                string cleanReasoning = TaskSystem.Instance.ConvertSiteNamesToFriendly(proposal.reasoning);
                llmContent.messages.Add(proposal.reasoning);
            }

            // Convert each package to an LLMAgentChoice
            if (proposal.packages != null)
            {
                foreach (var pkg in proposal.packages)
                {
                    // Friendly site names for the human-visible label; our detailed
                    // description (package + action list) for the agent-facing reasoning.
                    string cleanLabel = TaskSystem.Instance.ConvertSiteNamesToFriendly(pkg.label);
                    string detailedDescription = FormatPackageDescription(pkg, proposal.available_actions);

                    llmContent.choices.Add(new LLMAgentChoice
                    {
                        choiceId = pkg.package_index,
                        choiceText = cleanLabel,
                        agentReasoning = detailedDescription,
                        confidence = pkg.confidence,
                        impacts = new System.Collections.Generic.List<LLMImpact>()
                    });
                    //llmContent.choices.Add(new LLMAgentChoice
                    //{
                    //    choiceId = pkg.package_index,
                    //    choiceText = pkg.label,
                    //    agentReasoning = pkg.description,
                    //    confidence = pkg.confidence,
                    //    impacts = new System.Collections.Generic.List<LLMImpact>()
                    //});
                }
            }

            // Before the existing multi-agent task gets cleared, snapshot its
            // current reasoning + choices into the per-officer chat history so
            // prior proposals stay visible across reproposals.
            if (AgentConversationUI.Instance != null
                && TryResolveOfficer(proposal.talkinghead, out TaskOfficer archiveOfficer))
            {
                AgentConversationUI.Instance.ArchiveExistingProposal(archiveOfficer);
            }

            // Create or update a special multi-agent task for this officer
            GameTask multiAgentTask = TaskSystem.Instance.GetOrCreateMultiAgentTask(
                proposal.talkinghead,
                proposal.agent_name
            );

            // Store proposal metadata on the task for later reference
            multiAgentTask.multiAgentProposal = proposal;

            // Apply the LLM content to display in the UI. Pass the exact officer task
            // (not by id): all officers' proposals share taskId == -1, so an id lookup
            // would cross-wire proposals between officers in multi-agent scenarios.
            TaskSystem.Instance.ApplyLLMTaskContent(multiAgentTask, llmContent);

            // If the user is currently viewing this officer's tab, re-render so the
            // newly proposed/reproposed choices appear immediately. Without this,
            // the task data updates but the panel only refreshes on next tab switch.
            if (AgentConversationUI.Instance != null
                && TryResolveOfficer(proposal.talkinghead, out TaskOfficer officerEnum))
            {
                // Proposal arrived: this officer is done generating.
                AgentConversationUI.Instance.SetOfficerGenerating(officerEnum, false);
                AgentConversationUI.Instance.OnChoicesProposalApplied(officerEnum);
            }

            // The proposal also renders in the task-detail panel (opened from the Task
            // Center). If that panel is currently showing this officer's proposal,
            // re-render it in place so reproposed options appear immediately instead of
            // only after close/reopen.
            if (taskDetailUI != null
                && TryResolveOfficer(proposal.talkinghead, out TaskOfficer detailOfficer))
            {
                taskDetailUI.RefreshProposalIfShowing(detailOfficer);
            }

            Debug.Log($"✅ Displayed {proposal.packages.Length} choice packages in {proposal.talkinghead} tab");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[WS] Failed to handle choices_proposal: {ex.Message}\n{ex.StackTrace}");
        }
    }

    /// <summary>director_turn frames received on this connection. The router sends one when every
    /// officer has finished its begin_round turn; GlobalClock compares against the count at its
    /// first begin_round to know when the opening briefs are done. A counter rather than a flag
    /// because this manager outlives MainScene reloads.</summary>
    public int DirectorTurnsReceived { get; private set; }

    /// <summary>
    /// Receive director_turn signal from router.
    /// For manual director: unlock GUI. For LLM director: router handles it.
    /// </summary>
    void HandleCommanderTurn(string data)
    {
        try
        {
            DirectorTurnsReceived++;
            Debug.Log("[WS] director_turn received - unlocking player GUI.");
            // Round over: every officer has finished, so clear any waiting bubbles
            // (including officers that ended their turn without sending a frame).
            if (AgentConversationUI.Instance != null)
                AgentConversationUI.Instance.ClearAllGenerating();
            // TODO: notify UI layer that player's turn has started
        }
        catch (Exception ex)
        {
            Debug.LogError($"[WS] Failed to handle director_turn: {ex.Message}");
        }
    }

    /// <summary>Resolve a talkinghead_endpoint string to a TaskOfficer slot, tolerantly:
    /// trimmed and CASE-INSENSITIVE, and validated with IsDefined so a numeric string can't
    /// slip through TryParse as a bogus enum value. Config endpoints are hand-authored (and
    /// will be contributor-uploaded), so exact-case matching silently dropped every frame for
    /// an officer whose spelling drifted (messaging-flow audit, config-robustness gap).</summary>
    public static bool TryResolveOfficer(string endpoint, out TaskOfficer officer)
    {
        officer = TaskOfficer.DisasterOfficer;
        if (string.IsNullOrWhiteSpace(endpoint)) return false;
        // The team chat's pseudo slot: the recipient of team lines and the Team tab's status.
        if (string.Equals(endpoint.Trim(), "Team", System.StringComparison.OrdinalIgnoreCase))
        {
            officer = AgentConversationUI.TeamChannel;
            return true;
        }
        return System.Enum.TryParse(endpoint.Trim(), true, out officer)
               && System.Enum.IsDefined(typeof(TaskOfficer), officer);
    }

    void HandleAgentMessage(string data)
    {
        try
        {
            var msg = JsonUtility.FromJson<AgentConversationMessage>(data);
            Debug.Log($"[WS] agent_message from {msg.agent_name} to {(string.IsNullOrEmpty(msg.to) ? "Director" : msg.to)}: {msg.content}");

            // Parse talkinghead_endpoint to TaskOfficer enum
            TaskOfficer officer;
            if (TryResolveOfficer(msg.talkinghead_endpoint, out officer))
            {
                // INTER-OFFICER MESSAGE. `officer` above is the SENDER; when `to` names another
                // officer the message belongs in the RECIPIENT's tab, badged with the sender.
                // Filing it under the sender would read as that officer talking to the
                // director, which is precisely the confusion this routing avoids.
                // Initialised to the sender so it is definitely assigned on every path: C#
                // cannot prove assignment through the && short-circuit below, since
                // TryResolveOfficer may never run.
                TaskOfficer recipient = officer;
                bool toPeer = !string.IsNullOrEmpty(msg.to)
                              && msg.to != "Director"
                              && TryResolveOfficer(msg.to_endpoint, out recipient);

                // Forward to conversation UI
                if (AgentConversationUI.Instance != null)
                {
                    // Response arrived: drop this officer's waiting bubble before
                    // the message is appended so the message lands at the bottom.
                    // Clear the SENDER's spinner either way — they are the one who was
                    // thinking, regardless of who the message was addressed to.
                    AgentConversationUI.Instance.SetOfficerGenerating(officer, false);
                    if (toPeer)
                        AgentConversationUI.Instance.AddAgentMessage(
                            recipient, msg.content, msg.message_type, officer, msg.agent_name);
                    else
                        AgentConversationUI.Instance.AddAgentMessage(
                            officer, msg.content, msg.message_type);
                }
                else
                {
                    Debug.LogWarning("[WS] AgentConversationUI not found, cannot display message");
                }
            }
            else
            {
                // Unroutable frame (config endpoint typo). Don't strand a spinner: the
                // director is waiting on SOME officer, so clear all waiting bubbles.
                Debug.LogError($"[WS] Invalid talkinghead_endpoint: '{msg.talkinghead_endpoint}' "
                               + $"(from agent '{msg.agent_name}') — message not rendered. "
                               + "Valid: DisasterOfficer, FoodMassCare, LodgingMassCare, "
                               + "WorkforceService, ExternalRelationship.");
                if (AgentConversationUI.Instance != null)
                    AgentConversationUI.Instance.ClearAllGenerating();
            }
        }
        catch (Exception ex)
        {
            // Malformed frame: msg is unusable, so clear all spinners rather than
            // leaving one spinning until the 90s watchdog.
            Debug.LogError($"[WS] Failed to handle agent_message: {ex.Message}");
            if (AgentConversationUI.Instance != null)
                AgentConversationUI.Instance.ClearAllGenerating();
        }
    }

    void HandleAgentMessageWithChoices(string data)
    {
        try
        {
            var msg = JsonUtility.FromJson<AgentMessageWithChoices>(data);
            Debug.Log($"[WS] agent_message_with_choices received from {msg.agent_name}: {msg.content}");

            // Parse talkinghead_endpoint to TaskOfficer enum (tolerant: see TryResolveOfficer)
            TaskOfficer officer;
            if (TryResolveOfficer(msg.talkinghead_endpoint, out officer))
            {
                // Forward to conversation UI with embedded choices
                if (AgentConversationUI.Instance != null)
                {
                    AgentConversationUI.Instance.SetOfficerGenerating(officer, false);
                    AgentConversationUI.Instance.AddAgentMessageWithChoices(
                        officer,
                        msg.content,
                        msg.message_type,
                        msg.reasoning,
                        msg.packages,
                        msg.available_actions
                    );
                }
                else
                {
                    Debug.LogWarning("[WS] AgentConversationUI not found, cannot display message with choices");
                }
            }
            else
            {
                Debug.LogError($"[WS] Invalid talkinghead_endpoint: '{msg.talkinghead_endpoint}' "
                               + $"(from agent '{msg.agent_name}') — choices not rendered.");
                if (AgentConversationUI.Instance != null)
                    AgentConversationUI.Instance.ClearAllGenerating();
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[WS] Failed to handle agent_message_with_choices: {ex.Message}");
            if (AgentConversationUI.Instance != null)
                AgentConversationUI.Instance.ClearAllGenerating();
        }
    }

    /// <summary>
    /// Send begin_round to the agent router with current game state.
    /// Call this when the game advances to a new time segment.
    /// </summary>
    /// <summary>
    /// Send begin_round to the router. Returns true only if the frame was
    /// actually sent (connected AND game state serializable). Callers that
    /// retry until success (the human first-proposal one-shot) rely on this
    /// bool so they don't flip their "done" flag before the state is ready.
    /// </summary>
    /// <summary>Send the FINAL game state at the Day-N report. begin_round stops at the last
    /// round and the client never sends round_end, so without this the router's session log has
    /// no end-of-game state at all — not the final score, budget, or reward metrics.</summary>
    public void SendGameEnd(int day)
    {
        if (!isConnected || TaskSystem.Instance == null) return;
        GameStatePayload gameState = TaskSystem.Instance.GetCurrentGameState();
        if (gameState == null) return;
        SendRawMessage(JsonUtility.ToJson(new GameEndMessage
        {
            game_state = gameState,
            day = day,
            timestamp = System.DateTime.UtcNow.ToString("o"),
        }));
        Debug.Log($"[WS] game_end sent (day={day})");
    }

    public bool SendBeginRound(int round, int day, int segment)
    {
        if (!isConnected) return false;

        GameStatePayload gameState = null;
        if (TaskSystem.Instance != null)
        {
            gameState = TaskSystem.Instance.GetCurrentGameState();
        }

        if (gameState == null)
        {
            Debug.LogWarning("[WS] SendBeginRound: could not get game state.");
            return false;
        }

        var msg = new BeginRoundMessage
        {
            game_state = gameState,
            round = round,
            day = day,
            segment = segment,
            timestamp = System.DateTime.UtcNow.ToString("o"),
        };
        SendRawMessage(JsonUtility.ToJson(msg));
        Debug.Log($"[WS] begin_round sent (round={round}, day={day}, seg={segment})");
        // All continuous officers are dispatched at once on begin_round; show a
        // waiting bubble on each until its proposal/message arrives (or director_turn).
        if (AgentConversationUI.Instance != null)
            AgentConversationUI.Instance.MarkRoundGenerating();
        return true;
    }

    /// <summary>
    /// True once the game_start frame has been sent for this session (right
    /// after hello_ack). The router clears its queue and resets its round
    /// counter on game_start, so a begin_round sent before it would be
    /// discarded — the human first-proposal must wait for this.
    /// </summary>
    public bool HasSentGameStart() => gameStartSentThisSession;

    void SendProvenance()
    {
        string msg = "{\"type\":\"provenance\""
            + ",\"seed\":" + EpisodeSeed.Seed
            + ",\"seed_source\":\"" + EscapeJson(EpisodeSeed.Source ?? "") + "\""
            + ",\"rng_state\":\"" + EscapeJson(EpisodeReproLog.RngStateJson ?? "") + "\""
            + ",\"build_guid\":\"" + EscapeJson(EpisodeReproLog.BuildGuid ?? "") + "\""
            + ",\"game_version\":\"" + EscapeJson(Application.version ?? "") + "\""
            + ",\"platform\":\"" + EscapeJson(Application.platform.ToString()) + "\""
            + ",\"param_source\":\"" + EscapeJson(GameConfigLoader.Instance != null ? GameConfigLoader.Instance.ConfigSource ?? "" : "") + "\""
            + ",\"parameters\":\"" + EscapeJson(GameDataManager.ParametersInEffectJson ?? "") + "\""
            + ",\"map_hash\":\"" + EscapeJson(GameConfigLoader.MapHash ?? "") + "\""
            + ",\"map_status\":\"" + EscapeJson(GameConfigLoader.MapStatus ?? "") + "\""
            + IdentityJson() + "}";
        SendRawMessage(msg);
        Debug.Log("[WS] provenance sent");
    }

    /// <summary>The participant ID and the game's own session ID, the two parts of the game-log
    /// file name (&lt;participant&gt;_&lt;session&gt;_final.*), so the router's session log can be
    /// matched to the uploaded game log exactly. Sent in hello (blank if the participant has not
    /// been identified yet) and again in provenance, which goes out after game_start, when the
    /// participant is always known.</summary>
    string IdentityJson()
    {
        string participant = PlayerSession.IsSessionActive ? PlayerSession.PlayerName ?? "" : "";
        return ",\"participant_id\":\"" + EscapeJson(participant) + "\""
             + ",\"game_session_id\":\"" + EscapeJson(PlayerSession.SessionId ?? "") + "\"";
    }

    /// <summary>
    /// Send choice_made back to router after player selects a package.
    /// Unity has already executed the actions before calling this.
    /// </summary>
    public void SendChoiceMade(string agentName, int packageIndex,
                               string executionResultsJson, string gameStateJson)
    {
        Debug.Log($"[WS] SendChoiceMade called: isConnected={isConnected}, websocket={(websocket != null ? websocket.State.ToString() : "null")}");

        if (!isConnected)
        {
            Debug.LogWarning("[WS] Cannot send choice_made - not connected!");
            return;
        }

        var msg = $"{{\"type\":\"choice_made\",\"agent_name\":\"{agentName}\","
                + $"\"package_index\":{packageIndex},"
                + $"\"execution_results\":{executionResultsJson},"
                + $"\"game_state\":{gameStateJson},"
                + $"\"click_seq\":{GuiInteractionRecorder.LastClickSeq},"
                + $"\"timestamp\":\"{System.DateTime.UtcNow:o}\"}}";
        SendRawMessage(msg);
        Debug.Log($"[WS] choice_made sent (agent={agentName}, package={packageIndex})");
    }

    /// <summary>
    /// Send director message to an agent.
    /// Called when player sends a conversational message to an agent.
    /// </summary>
    /// <summary>Send a director message to an agent. Returns TRUE only if the frame was
    /// actually handed to an open socket. The caller MUST gate the officer's "thinking"
    /// bubble on this: a void send let a disconnected/reconnecting client render the
    /// message, clear the input, and spin a spinner for ~90s while nothing was ever sent
    /// (messaging-flow audit #2). Guards on the full triad via IsConnected() — the bare
    /// `isConnected` bool lags the real socket state during the close/reconnect window.</summary>
    public bool SendDirectorMessage(string toAgent, string content)
    {
        if (!IsConnected())
        {
            Debug.LogWarning("[WS] Cannot send director_message - not connected!");
            return false;
        }

        var msg = new DirectorMessage
        {
            to_agent = toAgent,
            content = content,
            click_seq = GuiInteractionRecorder.LastClickSeq,
            timestamp = (System.DateTime.UtcNow - new System.DateTime(1970, 1, 1)).TotalSeconds
        };

        SendRawMessage(JsonUtility.ToJson(msg));
        Debug.Log($"[WS] director_message sent to {toAgent}: {content}");
        return true;
    }

    // ── Action / interaction logging (per-actor unified log) ─────────
    // These mirror human UI interactions to the router so they land, actor-tagged,
    // in the per-session JSONL. Guarded by isConnected so the headless/gym build
    // (which has no human UI) never emits them.

    /// <summary>
    /// Send a semantic human UI interaction (Tier-1 ui_interaction): opening an
    /// agent's conversation, switching officers, selecting/switching a choice
    /// package, clicking confirm, opening metrics, etc. The raw click coords are
    /// sent separately by GuiInteractionRecorder; clickSeq joins the two.
    /// </summary>
    public void SendClientEvent(string category, string name, string detail, long clickSeq)
    {
        if (!isConnected) return;
        string msg = "{\"type\":\"client_event\",\"actor_kind\":\"human\","
            + $"\"category\":\"{EscapeJson(category)}\",\"name\":\"{EscapeJson(name)}\","
            + $"\"payload\":{{\"detail\":\"{EscapeJson(detail ?? string.Empty)}\"}},"
            + $"\"click_seq\":{clickSeq},"
            + $"\"timestamp\":\"{System.DateTime.UtcNow:o}\"}}";
        SendRawMessage(msg);
    }

    /// <summary>
    /// Send one raw mouse click (Tier-2 every-click trace) with screen/normalized
    /// coordinates and the UI element hit. hitName == null means the click landed
    /// on no UI element (coords-only record).
    /// </summary>
    public void SendGuiEvent(long clickSeq, int button,
        float sx, float sy, float sw, float sh, float nx, float ny,
        string canvasName, float clx, float cly,
        string hitName, string hitType, string hitPath)
    {
        if (!isConnected) return;
        string hitJson = hitName == null ? "null"
            : $"{{\"name\":\"{EscapeJson(hitName)}\",\"type\":\"{EscapeJson(hitType)}\",\"path\":\"{EscapeJson(hitPath)}\"}}";
        string canvasJson = canvasName == null ? "null"
            : $"{{\"name\":\"{EscapeJson(canvasName)}\",\"local_x\":{F(clx)},\"local_y\":{F(cly)}}}";
        string payload = $"{{\"button\":{button},"
            + $"\"screen\":{{\"x\":{F(sx)},\"y\":{F(sy)},\"w\":{F(sw)},\"h\":{F(sh)}}},"
            + $"\"normalized\":{{\"x\":{F(nx)},\"y\":{F(ny)}}},"
            + $"\"canvas\":{canvasJson},\"hit\":{hitJson}}}";
        string msg = $"{{\"type\":\"gui_event\",\"click_seq\":{clickSeq},"
            + $"\"payload\":{payload},"
            + $"\"timestamp\":\"{System.DateTime.UtcNow:o}\"}}";
        SendRawMessage(msg);
    }

    // Invariant-culture float formatting so coords never serialize with a comma
    // decimal separator on non-US locales (which would corrupt the JSON).
    // (EscapeJson already exists above and is reused here.)
    private static string F(float v) =>
        v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Send request to agent to repropose choices with feedback.
    /// Called when director wants agent to generate new choices.
    /// </summary>
    public void SendRequestReproposal(string agentName, string feedback)
    {
        if (!isConnected)
        {
            Debug.LogWarning("[WS] Cannot send request_reproposal - not connected!");
            return;
        }

        var msg = $"{{\"type\":\"request_reproposal\",\"agent_name\":\"{agentName}\","
                + $"\"feedback\":\"{feedback}\","
                + $"\"timestamp\":{(System.DateTime.UtcNow - new System.DateTime(1970, 1, 1)).TotalSeconds}}}";

        SendRawMessage(msg);
        Debug.Log($"[WS] request_reproposal sent to {agentName}");
    }

    // ========================================================================
    // GYM ENVIRONMENT COMMANDS (for headless RL training)
    // ========================================================================

    /// <summary>
    /// Handle commands from Python Gymnasium environment
    /// </summary>
    void HandleGymCommand(string data)
    {
        try
        {
            var command = JsonUtility.FromJson<GymCommand>(data);

            if (command.command == "reset")
            {
                HandleGymReset();
            }
            else if (command.command == "step")
            {
                HandleGymStep(command.actions);
            }
            else if (command.command == "get_state")
            {
                SendGameState();
            }
            else
            {
                Debug.LogWarning($"Unknown gym command: {command.command}");
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"Failed to handle gym command: {ex.Message}");
        }
    }

    /// <summary>
    /// Reset the game to initial state
    /// </summary>
    void HandleGymReset()
    {
        Debug.Log("🔄 Gym Reset requested");

        // Reset all systems
        if (TaskSystem.Instance != null)
        {
            TaskSystem.Instance.activeTasks.Clear();
            TaskSystem.Instance.completedTasks.Clear();
        }

        if (GlobalClock.Instance != null)
        {
            // Reset clock to day 1, segment 1
            GlobalClock.Instance.ResetToDay1();
        }

        // Note: SatisfactionAndBudget doesn't have a reset method
        // It will be re-initialized when scene reloads or manually set if needed

        // Send initial state back
        SendGameState();
    }

    /// <summary>
    /// Execute action(s) and return new state
    /// </summary>
    void HandleGymStep(string actionsJson)
    {
        Debug.Log($"🎮 Gym Step: {actionsJson}");

        int previousSatisfaction = 0;
        if (SatisfactionAndBudget.Instance != null)
        {
            previousSatisfaction = (int)SatisfactionAndBudget.Instance.GetCurrentSatisfaction();
        }

        // Parse and execute actions
        if (!string.IsNullOrEmpty(actionsJson))
        {
            try
            {
                var actionsList = JsonUtility.FromJson<ActionsList>(actionsJson);

                foreach (var action in actionsList.actions)
                {
                    if (ActionExecutor.Instance != null)
                    {
                        var result = ActionExecutor.Instance.ExecuteAction(action);
                        if (!result.success)
                        {
                            Debug.LogWarning($"Action failed: {result.error_message}");
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogError($"Failed to execute actions: {ex.Message}");
            }
        }

        // Calculate reward (satisfaction delta)
        int currentSatisfaction = 0;
        if (SatisfactionAndBudget.Instance != null)
        {
            currentSatisfaction = (int)SatisfactionAndBudget.Instance.GetCurrentSatisfaction();
        }
        int reward = currentSatisfaction - previousSatisfaction;

        // Check termination conditions
        bool terminated = currentSatisfaction <= 0;
        bool truncated = false;
        if (GlobalClock.Instance != null)
        {
            truncated = GlobalClock.Instance.GetCurrentDay() >= 30;
        }

        // Send response
        SendGymStepResponse(reward, terminated, truncated);
    }

    /// <summary>
    /// Send current game state to gym environment
    /// </summary>
    void SendGameState()
    {
        if (TaskSystem.Instance != null)
        {
            GameStatePayload gameState = TaskSystem.Instance.GetCurrentGameState();
            string json = JsonUtility.ToJson(gameState, prettyPrint: false);

            var response = new GymResetResponse
            {
                type = "reset_response",
                game_state = gameState,
                satisfaction = SatisfactionAndBudget.Instance != null ?
                    (int)SatisfactionAndBudget.Instance.GetCurrentSatisfaction() : 0
            };

            string responseJson = JsonUtility.ToJson(response, prettyPrint: false);
            SendRawMessage(responseJson);

            Debug.Log($"📤 Sent game state ({json.Length} bytes)");
        }
    }

    /// <summary>
    /// Send step response with reward and state
    /// </summary>
    void SendGymStepResponse(int reward, bool terminated, bool truncated)
    {
        GameStatePayload gameState = null;
        if (TaskSystem.Instance != null)
        {
            gameState = TaskSystem.Instance.GetCurrentGameState();
        }

        var response = new GymStepResponse
        {
            type = "step_response",
            game_state = gameState,
            reward = reward,
            terminated = terminated,
            truncated = truncated,
            satisfaction = SatisfactionAndBudget.Instance != null ?
                (int)SatisfactionAndBudget.Instance.GetCurrentSatisfaction() : 0,
            budget = SatisfactionAndBudget.Instance != null ?
                SatisfactionAndBudget.Instance.GetCurrentBudget() : 0,
            day = GlobalClock.Instance != null ? GlobalClock.Instance.GetCurrentDay() : 0,
            segment = GlobalClock.Instance != null ? GlobalClock.Instance.GetCurrentTimeSegment() : 0
        };

        string json = JsonUtility.ToJson(response, prettyPrint: false);
        SendRawMessage(json);

        Debug.Log($"📤 Sent step response: reward={reward}, terminated={terminated}, truncated={truncated}");
    }

    /// <summary>
    /// Format package description combining LLM description + action list
    /// </summary>
    string FormatPackageDescription(ActionPackage package, GameAction[] availableActions)
    {
        // The grounded description already reads "$cost · <engine action summary>\nWhy: ..."
        // — the action summary is built server-side from the engine's OWN action list, so we
        // do NOT append a separate "Actions:" block here. It duplicated the summary and could
        // show engine numbers that contradicted the model's prose. Use the description directly.
        if (!string.IsNullOrEmpty(package.description))
            return package.description.TrimEnd();

        // Fallback only: no description was supplied — list the engine actions so the
        // card is never blank.
        System.Text.StringBuilder desc = new System.Text.StringBuilder();
        if (package.action_indices != null && package.action_indices.Length > 0 && availableActions != null)
        {
            desc.AppendLine("Actions:");
            foreach (int idx in package.action_indices)
            {
                if (idx >= 0 && idx < availableActions.Length)
                {
                    string actionName = availableActions[idx].description;
                    if (string.IsNullOrEmpty(actionName))
                        actionName = availableActions[idx].action_id;
                    desc.AppendLine($"• {actionName}");
                }
            }
        }

        return desc.ToString().TrimEnd();
    }
}

// JSON serialization classes
[System.Serializable]
public class MessagePayload
{
    public string type; // "generate_task_content"
    public int task_id;
    public string message;
    public string timestamp;
    public TaskContext task_context;
    public GameStatePayload game_state; // Full game state for LLM
}

[System.Serializable]
public class AgentDecisionRequest
{
    public string type = "request_agent_decision";
    public GameStatePayload game_state;
    public string goal;
    public string timestamp;
}

[System.Serializable]
public class LLMResponse
{
    public string response; // For chat messages
    public bool success; // For task content generation
    public string error; // For task content generation errors
    public LLMTaskContent result; // For task content generation
    public float inference_time;
    public string timestamp;
}

// Gym environment message classes
[System.Serializable]
public class GymCommand
{
    public string command; // "reset", "step", "get_state"
    public string actions; // JSON string of actions list
}

[System.Serializable]
public class ActionsList
{
    public GameAction[] actions;
}

[System.Serializable]
public class GymResetResponse
{
    public string type = "reset_response";
    public GameStatePayload game_state;
    public int satisfaction;
}

[System.Serializable]
public class GymStepResponse
{
    public string type = "step_response";
    public GameStatePayload game_state;
    public int reward;
    public bool terminated;
    public bool truncated;
    public int satisfaction;
    public int budget;
    public int day;
    public int segment;
}

// -- Multi-Agent Router message classes --------------------------------------

[System.Serializable]
public class GameEndMessage
{
    public string type = "game_end";
    public GameStatePayload game_state;
    public int day;
    public string timestamp;
}

public class BeginRoundMessage
{
    public string type = "begin_round";
    public GameStatePayload game_state;
    public int round;
    public int day;
    public int segment;
    public string timestamp;
}

[System.Serializable]
public class ActionPackage
{
    public int package_index;
    public string label;
    public string description;
    public float confidence;
    public int[] action_indices;
}

[System.Serializable]
public class ChoicesProposalMessage
{
    public string type;
    public string agent_name;
    public string talkinghead;
    public string reasoning;
    public ActionPackage[] packages;
    public GameAction[] available_actions; // Full action objects from router
}

[System.Serializable]
public class AgentConversationMessage
{
    public string type = "agent_message";
    public string agent_name;
    public string talkinghead_endpoint;
    public string content;
    public string message_type;
    public int round;
    public double timestamp;
    /// <summary>Recipient name. "Director" (or empty) for the normal case; another officer's
    /// name when officers message each other.</summary>
    public string to;
    /// <summary>Recipient's talkinghead endpoint, so the client can pick the tab without
    /// inverting OfficerRoster (which maps endpoint -> name, not the other way).</summary>
    public string to_endpoint;
}

[System.Serializable]
public class AgentMessageWithChoices
{
    public string type = "agent_message_with_choices";
    public string agent_name;
    public string talkinghead_endpoint;
    public string content;
    public string message_type;
    public int round;
    public double timestamp;
    public string reasoning;
    public ActionPackage[] packages;
    public GameAction[] available_actions;
}

/// <summary>Router → client: an officer asks for a standing order (add_to_autonomy_list).</summary>
[System.Serializable]
public class AutonomyProposalMessage
{
    public string type;
    public string proposal_id;
    public string agent_name;
    public string talkinghead_endpoint;
    public string tool;
    public string args_display;   // "(any site)", "(type kitchen)"
    public string context;        // when the officer would use it
    public string reason;
    public int round;
    public string channel;        // "Team" when asked for in the team chat: the card shows there
}

/// <summary>Router → client: a standing-order card's outcome. status: accepted | edited |
/// withdrawn (the Director moved on before answering).</summary>
[System.Serializable]
public class AutonomyUpdateMessage
{
    public string type;
    public string proposal_id;
    public string status;
    public string rule_id;
    public string context;
}

[System.Serializable]
public class AutonomyDecisionMessage
{
    public string type = "autonomy_decision";
    public string proposal_id;
    public string agent_name;
    public string decision;       // "accept" | "deny"
    public string context;
    public bool edited;
    public long click_seq = -1;
    public string timestamp;
}

[System.Serializable]
public class DirectorMessage
{
    public string type = "director_message";
    public string to_agent;
    public string content;
    public long click_seq = -1;
    public double timestamp;
}
