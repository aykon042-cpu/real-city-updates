using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

// PROJECT FRONTIER — UI/HUD: mapa grande (Tab / botão MAPA), GPS com rota
// esquemática pelas vias principais, relógio + região no HUD, pausa (P) com
// sensibilidade em PlayerPrefs e toasts reutilizáveis. Identidade roxo/branco.
//
// SEGURANÇA / CRASH:
// - Autoinstalação idempotente AfterSceneLoad; a UI só é construída na
//   primeira vez que hud.playing fica true. Antes disso NADA existe na tela,
//   logo é impossível bloquear o toque do menu.
// - Canvas próprio sortingOrder 45. raycastTarget=false em tudo que não for
//   botão/controle desta frente — EXCEÇÃO deliberada: fundo/cabeçalho/rodapé
//   do mapa e o véu da pausa têm raycast p/ o toque NÃO atravessar p/ os
//   botões de jogo atrás (AÇÃO/ATIRAR/pedais); o mapa lê toque/mouse
//   manualmente no Update e distingue botão próprio por RaycastAll.
// - Mapa/pausa congelam o tempo (timeScale=0) e zeram o TouchInput a cada
//   frame, para arrastar o mapa não virar câmera/joystick nem deixar um
//   AÇÃO/PULO engatilhado ao fechar. Se o jogo voltar ao menu (Esc) com
//   mapa/pausa abertos, tudo fecha e o timeScale é restaurado.
// - Tudo em try/catch: se algo falhar, loga uma vez, restaura o tempo e se
//   desativa em vez de derrubar o jogo.
//
// API p/ outras frentes:
//   FrontierUi.Toast("mensagem");            // toast reutilizável
//   FrontierUi.SetDestination(new Vector3(x, 0, z), "Nome");
//   FrontierUi.ClearDestination();
//   FrontierUi.Sensitivity                   // PlayerPrefs frontier_sensitivity
//   FrontierUi.OverlayOpen / OpenMap() / OpenPause() / CloseOverlays()
//
// AUDITORIA 2026-12-23: GPS/mapa/relógio usam a posição EFETIVA (carro ao
// dirigir — antes congelavam no ponto onde entrou no carro); relógio saiu
// de cima da munição (canto sup. direito) p/ a coluna esquerda; GPS desceu
// p/ não brigar com o banner de capítulo; toast virou fila e saiu da zona
// de prompts centro-baixo; pausa ganhou MAPA/MENU e configurações touch
// (sensibilidade/tamanho/opacidade/vibração/preset, via FrontierControls);
// POIs do mapa com alvo de toque 88 (visual 48); timeScale restaurado mesmo
// no caminho de erro (antes o catch zerava as flags e o jogo ficava parado).
public class FrontierUi : MonoBehaviour
{
    // ---------- mundo / mapa ----------
    const float WorldMinX = -260f, WorldMaxX = 260f;
    const float WorldMinZ = -180f, WorldMaxZ = 400f;
    const float MapScale = 1.45f;                    // px de canvas por metro
    static readonly Vector2 WorldCenter = new Vector2(0f, 110f); // (x, z)
    const string PrefSensitivity = "frontier_sensitivity";

    // ---------- cores (roxo/branco, coerente com o menu) ----------
    static readonly Color Purple = new Color(0.49f, 0.23f, 0.93f, 1f);
    static readonly Color PurpleLight = new Color(0.72f, 0.55f, 1f, 1f);
    static readonly Color PanelDark = new Color(0.07f, 0.05f, 0.13f, 0.94f);
    static readonly Color ChipDark = new Color(0.07f, 0.05f, 0.13f, 0.62f);
    static readonly Color White = Color.white;
    static readonly Color WhiteSoft = new Color(1f, 1f, 1f, 0.78f);

    struct Poi { public string Name; public string Icon; public Vector2 Pos; public Color Col; public float LabelDx; }
    static readonly Poi[] Pois =
    {
        new Poi { Name = "Posto Sol",  Icon = "P", Pos = new Vector2(26f, -18f),   Col = new Color(0.95f, 0.55f, 0.15f), LabelDx = -64f },
        new Poi { Name = "Loja 24h",   Icon = "L", Pos = new Vector2(40f, -12f),   Col = new Color(0.15f, 0.75f, 0.85f), LabelDx = 64f },
        new Poi { Name = "Oficina",    Icon = "O", Pos = new Vector2(140f, 66f),   Col = new Color(0.45f, 0.55f, 0.75f), LabelDx = 64f },
        new Poi { Name = "Fazenda Sol",Icon = "F", Pos = new Vector2(-55f, 225f),  Col = new Color(0.35f, 0.75f, 0.30f), LabelDx = 78f },
        new Poi { Name = "Mirante",    Icon = "M", Pos = new Vector2(65f, 312f),   Col = PurpleLight,                   LabelDx = 64f },
        new Poi { Name = "Delegacia",  Icon = "D", Pos = new Vector2(30f, 120f),   Col = new Color(0.20f, 0.45f, 0.95f), LabelDx = 78f },
    };

    // ---------- instalação ----------
    static bool spawned;
    static FrontierUi instance;
    static string pendingToast;
    static float pendingToastSecs = 3f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        try
        {
            if (spawned || FindFirstObjectByType<FrontierUi>() != null) { spawned = true; return; }
            spawned = true;
            var go = new GameObject("FrontierUi");
            DontDestroyOnLoad(go);
            go.AddComponent<FrontierUi>();
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_UI_BOOT_FAIL " + e.Message); }
    }

    void Awake() { instance = this; }
    void OnDestroy()
    {
        RestoreTime();
        try { if (canvasRoot != null) Destroy(canvasRoot); } catch { }
        if (instance == this) { instance = null; spawned = false; }
    }
    void OnDisable() { RestoreTime(); }

    // ---------- API pública ----------
    public static float Sensitivity
    {
        get { try { return Mathf.Clamp(PlayerPrefs.GetFloat(PrefSensitivity, 1f), 0.3f, 2.5f); } catch { return 1f; } }
    }
    public static bool HasDestination { get { return instance != null && instance.hasDest; } }
    public static bool OverlayOpen { get { return instance != null && (instance.mapOpen || instance.pauseOpen); } }
    public static bool IsMapOpen { get { return instance != null && instance.mapOpen; } }
    public static bool IsPauseOpen { get { return instance != null && instance.pauseOpen; } }

    // Retornam false se a UI ainda não foi construída (antes do 1º JOGAR),
    // p/ quem chama poder usar o caminho antigo (ex.: Start -> menu).
    public static bool OpenMap()
    {
        try
        {
            if (instance == null || !instance.built) return false;
            if (instance.pauseOpen) instance.TogglePause(false);
            if (!instance.mapOpen) instance.ToggleMap(true);
            return true;
        }
        catch { return false; }
    }
    public static bool ToggleMapFromOutside()
    {
        try
        {
            if (instance == null || !instance.built) return false;
            if (instance.pauseOpen) instance.TogglePause(false);
            instance.ToggleMap(!instance.mapOpen);
            return true;
        }
        catch { return false; }
    }
    public static bool OpenPause()
    {
        try
        {
            if (instance == null || !instance.built) return false;
            if (instance.mapOpen) instance.ToggleMap(false);
            if (!instance.pauseOpen) instance.TogglePause(true);
            return true;
        }
        catch { return false; }
    }
    public static void CloseOverlays()
    {
        try
        {
            if (instance == null) return;
            if (instance.mapOpen) instance.ToggleMap(false);
            if (instance.pauseOpen) instance.TogglePause(false);
        }
        catch { }
    }
    public static Vector2 Destination { get { return instance != null ? instance.dest : Vector2.zero; } } // (x, z)

    public static void Toast(string msg, float seconds = 3f)
    {
        try
        {
            if (string.IsNullOrEmpty(msg)) return;
            if (instance != null && instance.built) instance.ShowToast(msg, seconds);
            else { pendingToast = msg; pendingToastSecs = seconds; }
        }
        catch { /* toast nunca derruba o jogo */ }
    }

    public static void SetDestination(Vector3 world, string name = "Destino")
    {
        try { if (instance != null) instance.SetDest(new Vector2(world.x, world.z), name, true); }
        catch { }
    }
    public static void ClearDestination()
    {
        try { if (instance != null) instance.ClearDest(); }
        catch { }
    }

    // ---------- estado ----------
    bool built, mapOpen, pauseOpen, firstMapOpen = true;
    bool frozeTime; // nós congelamos o tempo (p/ restaurar até no erro)
    bool hasDest;
    Vector2 dest;                 // (x, z) no mundo
    string destName = "";
    float destAge;
    float zoom = 0.92f;
    Vector2 pan;                  // anchoredPosition do conteúdo do mapa
    float refreshTimer, toastTimer, toastTotal;
    bool routeDirty = true;
    Vector2 lastRouteFrom = new Vector2(9999f, 9999f);
    readonly List<Vector2> route = new List<Vector2>();

    // ---------- refs de UI ----------
    Canvas canvas;
    GameObject canvasRoot;
    Font font;
    Sprite circleSprite;
    GameObject extrasRoot, mapPanel, pausePanel, toastRoot, gpsChip, destMarker;
    RectTransform mapContent, playerMarker, gpsArrow, pauseCard;
    Text clockText, gpsText, mapInfoText, sensText, toastText;
    Text btnScaleText, btnAlphaText, vibrateBtnText, presetBtnText, mapSubtitle;
    CanvasGroup toastGroup;
    readonly List<RectTransform> routeHalo = new List<RectTransform>();
    readonly List<RectTransform> routeCore = new List<RectTransform>();

    // entrada manual do mapa
    bool pointerDown, pointerIsTouch, pinchActive;
    int pointerId = -1;
    Vector2 pointerStart, pointerLast;
    float pointerStartTime, pinchStartDist, pinchStartZoom;

    // ================= ciclo =================
    void Update()
    {
        try { Tick(); }
        catch (Exception e)
        {
            Debug.LogWarning("FRONTIER_UI_FAIL " + e.Message);
            mapOpen = pauseOpen = false;
            RestoreTime();
            SyncPanels();
            if (extrasRoot != null) extrasRoot.SetActive(false);
            enabled = false; // falha uma vez e sai do caminho
        }
    }

    void Tick()
    {
        var g = FrontierGame.I;
        if (g == null || g.hud == null || g.player == null) return; // aguarda o jogo
        bool playing = g.hud.playing;

        if (!playing)
        {
            // Esc voltou ao menu: fecha tudo e devolve o tempo.
            if (mapOpen || pauseOpen) { mapOpen = pauseOpen = false; RestoreTime(); SyncPanels(); }
            if (extrasRoot != null && extrasRoot.activeSelf) extrasRoot.SetActive(false);
            // Toast não fica congelado sobre o menu (o timer só anda jogando).
            if (toastRoot != null && toastRoot.activeSelf) toastRoot.SetActive(false);
            toastQueue.Clear();
            return;
        }

        if (!built) Build();
        if (!built) return;

        if (pendingToast != null) { ShowToast(pendingToast, pendingToastSecs); pendingToast = null; }

        // teclas (M é mudo de outra frente; Esc é do menu existente)
        if (Input.GetKeyDown(KeyCode.Tab) && !pauseOpen) ToggleMap(!mapOpen);
        if (Input.GetKeyDown(KeyCode.P) && !mapOpen) TogglePause(!pauseOpen);

        if (mapOpen) { MapInput(); ClearTouchInput(); }
        else if (pauseOpen) ClearTouchInput();

        bool showExtras = !mapOpen && !pauseOpen;
        if (extrasRoot.activeSelf != showExtras) extrasRoot.SetActive(showExtras);

        destAge += Time.unscaledDeltaTime;
        UpdateGpsArrow(g);
        UpdateToast();

        refreshTimer -= Time.unscaledDeltaTime;
        if (refreshTimer <= 0f)
        {
            refreshTimer = 0.25f;
            RefreshClockRegion(g);
            RefreshGpsText(g);
            CheckArrival(g);
            if (mapOpen) RefreshMapInfo(g);
        }
        if (mapSubtitle != null)
        {
            bool showSub = Screen.width >= Screen.height * 1.2f;
            if (mapSubtitle.gameObject.activeSelf != showSub)
                mapSubtitle.gameObject.SetActive(showSub);
        }
        if (mapOpen) RefreshMapMarkers(g);
        if (pauseOpen && pauseCard != null && canvas != null)
        {
            // Tela muito larga/baixa (DeX ultrawide): encolhe o cartão p/ caber.
            var crt = canvas.GetComponent<RectTransform>();
            float h = crt != null ? crt.rect.height : 1080f;
            float sc = Mathf.Min(1f, Mathf.Max(0.55f, (h - 32f) / 860f));
            if (!Mathf.Approximately(pauseCard.localScale.x, sc))
                pauseCard.localScale = new Vector3(sc, sc, 1f);
        }
    }

    void RestoreTime()
    {
        try { if (frozeTime) { Time.timeScale = 1f; frozeTime = false; } } catch { }
    }

    void ApplyTimeFreeze()
    {
        bool freeze = mapOpen || pauseOpen;
        Time.timeScale = freeze ? 0f : 1f;
        frozeTime = freeze;
    }

    static void ClearTouchInput()
    {
        try
        {
            TouchInput.Move = Vector2.zero;
            TouchInput.LookDelta = Vector2.zero;
            TouchInput.ActionPressed = false;
            TouchInput.JumpPressed = false;
            TouchInput.RunHeld = false;
            TouchInput.Throttle = 0f;
            TouchInput.Steer = 0f;
            TouchInput.Handbrake = false;
        }
        catch { }
    }

    // ================= abrir/fechar =================
    void ToggleMap(bool open)
    {
        var g = FrontierGame.I;
        if (open && (g == null || g.hud == null || !g.hud.playing)) return; // só jogando
        mapOpen = open;
        if (open)
        {
            routeDirty = true;
            if (firstMapOpen) { firstMapOpen = false; zoom = 0.92f; pan = Vector2.zero; ApplyMapTransform(); }
            RefreshMapMarkers(g);
            RefreshMapInfo(g);
        }
        ApplyTimeFreeze();
        ClearTouchInput();
        SyncPanels();
    }

    void TogglePause(bool open)
    {
        var g = FrontierGame.I;
        if (open && (g == null || g.hud == null || !g.hud.playing)) return;
        pauseOpen = open;
        if (open) RefreshSettingsLabels();
        ApplyTimeFreeze();
        ClearTouchInput();
        SyncPanels();
    }

    void SyncPanels()
    {
        if (mapPanel != null && mapPanel.activeSelf != mapOpen) mapPanel.SetActive(mapOpen);
        if (pausePanel != null && pausePanel.activeSelf != pauseOpen) pausePanel.SetActive(pauseOpen);
    }

    // ================= destino / GPS =================
    void SetDest(Vector2 worldXZ, string name, bool announce)
    {
        dest = new Vector2(Mathf.Clamp(worldXZ.x, WorldMinX, WorldMaxX),
                           Mathf.Clamp(worldXZ.y, WorldMinZ, WorldMaxZ));
        destName = string.IsNullOrEmpty(name) ? "Destino" : name;
        hasDest = true;
        destAge = 0f;
        routeDirty = true;
        if (destMarker != null)
        {
            destMarker.SetActive(true);
            destMarker.GetComponent<RectTransform>().anchoredPosition = W2M(dest);
        }
        if (announce) ShowToast("Destino marcado: " + destName, 2.5f);
        var g = FrontierGame.I;
        if (g != null) { RefreshGpsText(g); if (mapOpen) RefreshMapInfo(g); }
    }

    void ClearDest()
    {
        hasDest = false;
        routeDirty = true;
        if (destMarker != null) destMarker.SetActive(false);
        HideRoute();
        var g = FrontierGame.I;
        if (g != null) { RefreshGpsText(g); if (mapOpen) RefreshMapInfo(g); }
    }

    void CheckArrival(FrontierGame g)
    {
        if (!hasDest || mapOpen || pauseOpen || destAge < 1f) return;
        Vector2 p = PlayerXZ(g);
        if (Vector2.Distance(p, dest) < 12f)
        {
            string n = destName;
            ClearDest();
            ShowToast("Você chegou: " + n, 3f);
        }
    }

    // Posição efetiva: dirigindo, o objeto do jogador fica inativo onde
    // entrou no carro — GPS/mapa/chegada têm que seguir o carro.
    static Vector3 EffectivePos(FrontierGame g)
    {
        if (g.hud != null && g.hud.inCar && g.hud.carBody != null)
            return g.hud.carBody.position;
        return g.player != null ? g.player.position : Vector3.zero;
    }

    static Vector2 PlayerXZ(FrontierGame g)
    {
        var p = EffectivePos(g);
        return new Vector2(p.x, p.z);
    }

    // Rumo do jogador/câmera em graus (0 = norte/+Z, 90 = leste/+X).
    float HeadingDeg(FrontierGame g)
    {
        Vector3 f = Vector3.forward;
        var cam = Camera.main;
        if (cam != null) f = cam.transform.forward;
        else if (g.player != null) f = g.player.forward;
        f.y = 0f;
        if (f.sqrMagnitude < 0.001f) f = g.player != null ? g.player.forward : Vector3.forward;
        f.y = 0f;
        return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
    }

    void UpdateGpsArrow(FrontierGame g)
    {
        if (gpsChip == null) return;
        bool show = hasDest && !mapOpen && !pauseOpen;
        if (gpsChip.activeSelf != show) gpsChip.SetActive(show);
        if (!show || gpsArrow == null) return;
        Vector2 p = PlayerXZ(g);
        float bearing = Mathf.Atan2(dest.x - p.x, dest.y - p.y) * Mathf.Rad2Deg;
        float rel = Mathf.DeltaAngle(HeadingDeg(g), bearing);
        gpsArrow.localRotation = Quaternion.Euler(0f, 0f, -rel);
    }

    void RefreshGpsText(FrontierGame g)
    {
        if (gpsText == null || !hasDest) return;
        float d = Vector2.Distance(PlayerXZ(g), dest);
        gpsText.text = destName + "  •  " + FormatDist(d);
    }

    static string FormatDist(float m)
    {
        return m >= 1000f ? (m / 1000f).ToString("0.0") + " km" : Mathf.RoundToInt(m) + " m";
    }

    // ---------- rota esquemática pelas vias principais ----------
    // Grafo de cruzamentos das avenidas principais + estrada do norte/fazenda.
    // É uma aproximação honesta: segue as vias do desenho do mapa, não é
    // pathfinding da malha real de ruas.
    static List<Vector2> graphNodes;
    static List<int>[] graphEdges;

    static void BuildGraph()
    {
        if (graphNodes != null) return;
        graphNodes = new List<Vector2>();
        float[] xs = { -240f, -180f, -90f, 0f, 90f, 180f, 240f };
        float[] zs = { -20f, 40f, 100f, 160f };
        foreach (float z in zs) foreach (float x in xs) graphNodes.Add(new Vector2(x, z));
        graphNodes.Add(new Vector2(0f, 230f));    // entroncamento norte
        graphNodes.Add(new Vector2(-55f, 225f));  // fazenda
        graphNodes.Add(new Vector2(0f, 310f));    // subida dos morros
        graphNodes.Add(new Vector2(65f, 312f));   // mirante
        graphEdges = new List<int>[graphNodes.Count];
        for (int i = 0; i < graphEdges.Length; i++) graphEdges[i] = new List<int>();
        int cols = xs.Length;
        for (int r = 0; r < zs.Length; r++)
            for (int c = 0; c < cols; c++)
            {
                int i = r * cols + c;
                if (c + 1 < cols) Link(i, i + 1);
                if (r + 1 < zs.Length) Link(i, i + cols);
            }
        Link(FindNode(0f, 160f), FindNode(0f, 230f));
        Link(FindNode(-90f, 160f), FindNode(-55f, 225f));
        Link(FindNode(-55f, 225f), FindNode(0f, 230f));
        Link(FindNode(0f, 230f), FindNode(0f, 310f));
        Link(FindNode(0f, 310f), FindNode(65f, 312f));
    }

    static void Link(int a, int b)
    {
        if (a < 0 || b < 0 || a == b) return;
        if (!graphEdges[a].Contains(b)) graphEdges[a].Add(b);
        if (!graphEdges[b].Contains(a)) graphEdges[b].Add(a);
    }

    static int FindNode(float x, float z)
    {
        for (int i = 0; i < graphNodes.Count; i++)
            if (Mathf.Approximately(graphNodes[i].x, x) && Mathf.Approximately(graphNodes[i].y, z)) return i;
        return -1;
    }

    static int NearestNode(Vector2 p)
    {
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i < graphNodes.Count; i++)
        {
            float d = (graphNodes[i] - p).sqrMagnitude;
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    void ComputeRoute(Vector2 from, Vector2 to)
    {
        BuildGraph();
        route.Clear();
        int start = NearestNode(from), goal = NearestNode(to);
        int n = graphNodes.Count;
        var dist = new float[n]; var prev = new int[n]; var done = new bool[n];
        for (int i = 0; i < n; i++) { dist[i] = float.MaxValue; prev[i] = -1; }
        dist[start] = 0f;
        for (int iter = 0; iter < n; iter++)
        {
            int u = -1; float bd = float.MaxValue;
            for (int i = 0; i < n; i++) if (!done[i] && dist[i] < bd) { bd = dist[i]; u = i; }
            if (u < 0 || u == goal) break;
            done[u] = true;
            foreach (int v in graphEdges[u])
            {
                float nd = dist[u] + Vector2.Distance(graphNodes[u], graphNodes[v]);
                if (nd < dist[v]) { dist[v] = nd; prev[v] = u; }
            }
        }
        var path = new List<Vector2>();
        int cur = goal;
        while (cur >= 0) { path.Add(graphNodes[cur]); if (cur == start) break; cur = prev[cur]; }
        path.Reverse();
        route.Add(from);
        foreach (var p in path)
            if (Vector2.Distance(route[route.Count - 1], p) > 2f) route.Add(p);
        if (Vector2.Distance(route[route.Count - 1], to) > 2f) route.Add(to);
        else route[route.Count - 1] = to;
    }

    void DrawRoute()
    {
        int segs = Mathf.Max(0, route.Count - 1);
        for (int i = 0; i < routeHalo.Count; i++)
        {
            bool on = i < segs;
            if (routeHalo[i].gameObject.activeSelf != on) routeHalo[i].gameObject.SetActive(on);
            if (routeCore[i].gameObject.activeSelf != on) routeCore[i].gameObject.SetActive(on);
            if (!on) continue;
            SetSeg(routeHalo[i], W2M(route[i]), W2M(route[i + 1]), 15f);
            SetSeg(routeCore[i], W2M(route[i]), W2M(route[i + 1]), 8f);
        }
    }

    void HideRoute()
    {
        foreach (var r in routeHalo) if (r.gameObject.activeSelf) r.gameObject.SetActive(false);
        foreach (var r in routeCore) if (r.gameObject.activeSelf) r.gameObject.SetActive(false);
    }

    // ================= HUD discreto =================
    void RefreshClockRegion(FrontierGame g)
    {
        if (clockText == null) return;
        float t = ((g.timeOfDay % 24f) + 24f) % 24f;
        int h = Mathf.FloorToInt(t);
        int m = Mathf.FloorToInt((t - h) * 60f);
        clockText.text = h.ToString("00") + ":" + m.ToString("00") + "\n" + RegionName(EffectivePos(g));
    }

    static string RegionName(Vector3 p)
    {
        if (p.x > 400f) return "Interior";
        if (p.z < -45f) return "Maré Alta";
        if (p.z < -22f) return "Orla";
        if (p.z >= 285f) return "Morros do Norte";
        if (p.z >= 185f) return p.x < 90f ? "Fazenda / Interior" : "Campo Norte";
        if (p.x < -95f) return "Subúrbios do Oeste";
        if (p.x > 95f) return "Distrito Industrial";
        return "Metrópole";
    }

    // ================= toast =================
    // Fila curta: missão/economia/combate disparam toast ao mesmo tempo e
    // antes um apagava o outro. Repetido idêntico é ignorado.
    struct ToastItem { public string Msg; public float Secs; }
    readonly Queue<ToastItem> toastQueue = new Queue<ToastItem>();

    void ShowToast(string msg, float seconds)
    {
        if (toastRoot == null) { pendingToast = msg; pendingToastSecs = seconds; return; }
        if (toastRoot.activeSelf && toastText.text == msg) return;
        if (toastRoot.activeSelf)
        {
            if (toastQueue.Count < 3)
                toastQueue.Enqueue(new ToastItem { Msg = msg, Secs = seconds });
            return;
        }
        PresentToast(msg, seconds);
    }

    void PresentToast(string msg, float seconds)
    {
        toastText.text = msg;
        toastTotal = toastTimer = Mathf.Max(0.8f, seconds);
        toastRoot.SetActive(true);
        if (toastGroup != null) toastGroup.alpha = 1f;
        toastRoot.transform.SetAsLastSibling(); // acima de mapa/pausa
    }

    void UpdateToast()
    {
        if (toastRoot == null || !toastRoot.activeSelf) return;
        toastTimer -= Time.unscaledDeltaTime;
        if (toastTimer <= 0f)
        {
            if (toastQueue.Count > 0)
            {
                var next = toastQueue.Dequeue();
                PresentToast(next.Msg, next.Secs);
            }
            else toastRoot.SetActive(false);
            return;
        }
        if (toastGroup != null)
            toastGroup.alpha = Mathf.Clamp01(Mathf.Min(toastTimer / 0.4f, (toastTotal - toastTimer) / 0.2f + 0.01f));
    }

    // ================= entrada do mapa =================
    void MapInput()
    {
        // pinça (2 toques) = zoom; 1 toque/mouse = arrastar (pan) ou tocar (destino)
        if (Input.touchCount >= 2)
        {
            var a = Input.GetTouch(0).position;
            var b = Input.GetTouch(1).position;
            float d = Vector2.Distance(a, b);
            if (!pinchActive) { pinchActive = true; pinchStartDist = Mathf.Max(1f, d); pinchStartZoom = zoom; pointerDown = false; }
            else SetZoom(pinchStartZoom * d / pinchStartDist);
            return;
        }
        pinchActive = false;

        if (Input.touchCount == 1)
        {
            var t = Input.GetTouch(0);
            if (t.phase == TouchPhase.Began)
            {
                if (OverOwnButton(t.position)) { pointerDown = false; return; }
                BeginPointer(t.position, true, t.fingerId);
            }
            else if (pointerDown && pointerIsTouch && t.fingerId == pointerId)
            {
                if (t.phase == TouchPhase.Moved) DragPointer(t.position);
                else if (t.phase == TouchPhase.Ended) EndPointer(t.position);
                else if (t.phase == TouchPhase.Canceled) pointerDown = false;
            }
            return;
        }

        // mouse (só quando não há toque, p/ não duplicar com emulação)
        float wheel = Input.mouseScrollDelta.y;
        if (Mathf.Abs(wheel) > 0.01f) SetZoom(zoom * (wheel > 0f ? 1.12f : 0.89f));
        if (Input.GetMouseButtonDown(0))
        {
            if (OverOwnButton(Input.mousePosition)) { pointerDown = false; return; }
            BeginPointer(Input.mousePosition, false, -1);
        }
        else if (pointerDown && !pointerIsTouch)
        {
            if (Input.GetMouseButton(0)) DragPointer(Input.mousePosition);
            else if (Input.GetMouseButtonUp(0)) EndPointer(Input.mousePosition);
        }
    }

    // O fundo do mapa TEM raycast (p/ não vazar toque p/ AÇÃO/ATIRAR atrás),
    // então IsPointerOverGameObject seria sempre true. O que importa é se o
    // PRIMEIRO alvo do raycast é um botão nosso (FECHAR/zoom/POI/...).
    bool OverOwnButton(Vector2 screenPos)
    {
        var es = EventSystem.current;
        if (es == null) return false;
        var data = new PointerEventData(es) { position = screenPos };
        var hits = new List<RaycastResult>();
        es.RaycastAll(data, hits);
        if (hits.Count == 0) return false;
        var go = hits[0].gameObject;
        return go != null && mapPanel != null &&
               go.transform.IsChildOf(mapPanel.transform) &&
               go.GetComponentInParent<Button>() != null;
    }

    void BeginPointer(Vector2 screenPos, bool isTouch, int id)
    {
        pointerDown = true; pointerIsTouch = isTouch; pointerId = id;
        pointerStart = pointerLast = screenPos;
        pointerStartTime = Time.unscaledTime;
    }

    void DragPointer(Vector2 screenPos)
    {
        float sf = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        pan += (screenPos - pointerLast) / sf;
        pointerLast = screenPos;
        ApplyMapTransform();
    }

    void EndPointer(Vector2 screenPos)
    {
        pointerDown = false;
        bool tap = Vector2.Distance(screenPos, pointerStart) < 16f &&
                   Time.unscaledTime - pointerStartTime < 0.45f;
        if (!tap || mapContent == null || InMapChrome(screenPos)) return;
        Vector2 local;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(mapContent, screenPos, null, out local))
        {
            Vector2 world = new Vector2(local.x / MapScale + WorldCenter.x,
                                        local.y / MapScale + WorldCenter.y);
            string name = "Destino";
            foreach (var poi in Pois)
                if (Vector2.Distance(world, poi.Pos) < 14f) { world = poi.Pos; name = poi.Name; break; }
            SetDest(world, name, true);
            RefreshMapMarkers(FrontierGame.I);
        }
    }

    // Toque sobre cabeçalho/rodapé/botões de zoom não marca destino
    // (o IsPointerOverGameObject pode estar um frame atrasado no Began).
    bool InMapChrome(Vector2 screenPos)
    {
        float sf = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        if (screenPos.y > Screen.height - 105f * sf) return true;
        if (screenPos.y < 180f * sf) return true;
        if (screenPos.x > Screen.width - 125f * sf &&
            Mathf.Abs(screenPos.y - Screen.height * 0.5f) < 175f * sf) return true;
        return false;
    }

    void SetZoom(float z)
    {
        zoom = Mathf.Clamp(z, 0.55f, 3.2f);
        ApplyMapTransform();
    }

    void ApplyMapTransform()
    {
        if (mapContent == null) return;
        // limita o pan para o mapa não fugir da tela
        Vector2 view = new Vector2(1920f, 1080f);
        var crt = canvas != null ? canvas.GetComponent<RectTransform>() : null;
        if (crt != null && crt.rect.width > 10f) view = crt.rect.size;
        Vector2 half = new Vector2((WorldMaxX - WorldMinX) * MapScale,
                                   (WorldMaxZ - WorldMinZ) * MapScale) * 0.5f * zoom;
        float maxX = Mathf.Max(0f, half.x - view.x * 0.5f) + 140f;
        float maxY = Mathf.Max(0f, half.y - view.y * 0.5f) + 140f;
        pan.x = Mathf.Clamp(pan.x, -maxX, maxX);
        pan.y = Mathf.Clamp(pan.y, -maxY, maxY);
        mapContent.anchoredPosition = pan;
        mapContent.localScale = new Vector3(zoom, zoom, 1f);
    }

    void CenterOnPlayer()
    {
        var g = FrontierGame.I;
        if (g == null || g.player == null) return;
        if (zoom < 1.4f) zoom = 1.6f;
        pan = -W2M(PlayerXZ(g)) * zoom;
        ApplyMapTransform();
    }

    // ================= desenho do mapa =================
    static Vector2 W2M(Vector2 worldXZ)
    {
        return new Vector2((worldXZ.x - WorldCenter.x) * MapScale,
                           (worldXZ.y - WorldCenter.y) * MapScale);
    }

    void RefreshMapMarkers(FrontierGame g)
    {
        if (g == null || g.player == null || playerMarker == null) return;
        Vector2 p = PlayerXZ(g);
        playerMarker.anchoredPosition = W2M(p);
        playerMarker.localRotation = Quaternion.Euler(0f, 0f, -HeadingDeg(g));
        if (hasDest && (routeDirty || Vector2.Distance(p, lastRouteFrom) > 5f))
        {
            routeDirty = false;
            lastRouteFrom = p;
            ComputeRoute(p, dest);
            DrawRoute();
        }
    }

    void RefreshMapInfo(FrontierGame g)
    {
        if (mapInfoText == null || g == null || g.player == null) return;
        mapInfoText.text = hasDest
            ? "Destino: " + destName + "  •  " + FormatDist(Vector2.Distance(PlayerXZ(g), dest)) +
              "   —   toque no mapa p/ mudar, arraste p/ mover, pinça p/ zoom"
            : "Sem destino — toque no mapa ou num ponto de interesse   •   arraste p/ mover, pinça p/ zoom";
    }

    // ================= construção da UI (uma vez, leve) =================
    void Build()
    {
        try
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            circleSprite = MakeCircleSprite();

            if (FindFirstObjectByType<EventSystem>() == null)
            {
                var es = new GameObject("EventSystem");
                DontDestroyOnLoad(es);
                es.AddComponent<EventSystem>();
                es.AddComponent<StandaloneInputModule>();
            }

            var root = new GameObject("FrontierUiCanvas");
            canvasRoot = root;
            DontDestroyOnLoad(root);
            canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 45;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            root.AddComponent<GraphicRaycaster>();

            BuildExtras(root.transform);
            BuildMap(root.transform);
            BuildPause(root.transform);
            BuildToast(root.transform);
            built = true;
            SyncPanels();
            if (extrasRoot != null) extrasRoot.SetActive(false); // Tick liga se jogando
        }
        catch (Exception e)
        {
            Debug.LogWarning("FRONTIER_UI_BUILD_FAIL " + e.Message);
            try { if (canvasRoot != null) Destroy(canvasRoot); } catch { }
            canvasRoot = null; extrasRoot = mapPanel = pausePanel = toastRoot = null;
            built = false;
            enabled = false;
        }
    }

    void BuildExtras(Transform parent)
    {
        extrasRoot = MkStretch(parent, "Extras");
        // Coluna esquerda (hierarquia sem briga com os outros HUDs):
        // vida (cena) -> MAPA -> PAUSA -> relógio/região. O canto superior
        // direito já tem dinheiro + munição + clima; o topo-centro tem
        // objetivo + banner de capítulo. Alvos >= 68 de altura.
        MkBtn(extrasRoot.transform, new Vector2(0f, 1f), new Vector2(0f, 1f),
              new Vector2(24f, -62f), new Vector2(168f, 76f), "MAPA", 32, () => ToggleMap(true));
        MkBtn(extrasRoot.transform, new Vector2(0f, 1f), new Vector2(0f, 1f),
              new Vector2(24f, -150f), new Vector2(168f, 68f), "II  PAUSA", 28, () => TogglePause(true));

        var chip = MkBox(extrasRoot.transform, "ClockChip", new Vector2(0f, 1f), new Vector2(0f, 1f),
                        new Vector2(24f, -230f), new Vector2(252f, 76f), ChipDark, false);
        clockText = MkText(chip.transform, new Vector2(0f, 1f), new Vector2(0f, 1f),
                           new Vector2(16f, -8f), new Vector2(224f, 62f), 28, White,
                           TextAnchor.UpperLeft, true);
        clockText.lineSpacing = 0.95f;

        // GPS: topo-centro ABAIXO do banner de capítulo (que fica em -93..-151).
        gpsChip = MkBox(extrasRoot.transform, "GpsChip", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                        new Vector2(0f, -162f), new Vector2(440f, 64f), ChipDark, false);
        var arrowGo = new GameObject("GpsArrow");
        arrowGo.transform.SetParent(gpsChip.transform, false);
        gpsArrow = arrowGo.AddComponent<RectTransform>();
        gpsArrow.anchorMin = gpsArrow.anchorMax = new Vector2(0f, 0.5f);
        gpsArrow.pivot = new Vector2(0.5f, 0.5f);
        gpsArrow.anchoredPosition = new Vector2(38f, 0f);
        gpsArrow.sizeDelta = new Vector2(52f, 52f);
        var at = arrowGo.AddComponent<Text>();
        at.font = font; at.fontSize = 42; at.fontStyle = FontStyle.Bold;
        at.color = PurpleLight; at.alignment = TextAnchor.MiddleCenter;
        at.raycastTarget = false; at.text = "▲";
        gpsText = MkText(gpsChip.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                         new Vector2(72f, 0f), new Vector2(360f, 52f), 30, White,
                         TextAnchor.MiddleLeft, true);
        gpsChip.SetActive(false);
    }

    void BuildMap(Transform parent)
    {
        mapPanel = MkStretch(parent, "BigMap");
        // Fundo COM raycast: bloqueia os botões de jogo atrás do mapa
        // (AÇÃO/ATIRAR/pedais recebiam o toque de marcar destino). A entrada
        // do mapa continua manual (Input.touch/mouse no Update).
        var bg = MkBox(mapPanel.transform, "Bg", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                       Vector2.zero, new Vector2(4000f, 3000f), new Color(0.05f, 0.10f, 0.20f, 1f), true);
        bg.GetComponent<RectTransform>().anchorMin = Vector2.zero;
        bg.GetComponent<RectTransform>().anchorMax = Vector2.one;
        bg.GetComponent<RectTransform>().offsetMin = bg.GetComponent<RectTransform>().offsetMax = Vector2.zero;

        // viewport com máscara p/ o conteúdo não vazar sobre o cabeçalho
        var view = MkStretch(mapPanel.transform, "Viewport");
        var viewImg = view.AddComponent<Image>();
        viewImg.color = new Color(1f, 1f, 1f, 0.01f);
        viewImg.raycastTarget = false;
        var mask = view.AddComponent<Mask>();
        mask.showMaskGraphic = false;

        var contentGo = new GameObject("MapContent");
        contentGo.transform.SetParent(view.transform, false);
        mapContent = contentGo.AddComponent<RectTransform>();
        mapContent.anchorMin = mapContent.anchorMax = new Vector2(0.5f, 0.5f);
        mapContent.pivot = new Vector2(0.5f, 0.5f);
        mapContent.sizeDelta = new Vector2((WorldMaxX - WorldMinX) * MapScale,
                                           (WorldMaxZ - WorldMinZ) * MapScale);
        mapContent.anchoredPosition = pan;
        mapContent.localScale = new Vector3(zoom, zoom, 1f);

        DrawRegions(mapContent);
        DrawRoads(mapContent);
        DrawRoutePool(mapContent);
        DrawPois(mapContent);
        DrawPlayerAndDest(mapContent);

        // cabeçalho
        MkBox(mapPanel.transform, "Header", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              Vector2.zero, new Vector2(4000f, 92f), PanelDark, true);
        MkText(mapPanel.transform, new Vector2(0f, 1f), new Vector2(0f, 1f),
               new Vector2(32f, -14f), new Vector2(700f, 64f), 44, White,
               TextAnchor.MiddleLeft, true).text = "FRONTIER COUNTY";
        mapSubtitle = MkText(mapPanel.transform, new Vector2(0f, 1f), new Vector2(0f, 1f),
               new Vector2(540f, -24f), new Vector2(700f, 44f), 28, PurpleLight,
               TextAnchor.MiddleLeft, false);
        mapSubtitle.text = "Tab fecha  •  rota pelas vias principais (aproximada)";
        MkBtn(mapPanel.transform, new Vector2(1f, 1f), new Vector2(1f, 1f),
              new Vector2(-24f, -8f), new Vector2(200f, 76f), "FECHAR", 32, () => ToggleMap(false));
        // Norte (o mapa é sempre norte-p/ cima, igual ao minimapa).
        MkText(mapPanel.transform, new Vector2(1f, 1f), new Vector2(1f, 1f),
               new Vector2(-248f, -16f), new Vector2(90f, 60f), 36, White,
               TextAnchor.MiddleCenter, true).text = "N ▲";

        // zoom +/-, centrar, limpar rota
        MkBtn(mapPanel.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
              new Vector2(-24f, 58f), new Vector2(92f, 92f), "+", 46, () => SetZoom(zoom * 1.3f));
        MkBtn(mapPanel.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
              new Vector2(-24f, -50f), new Vector2(92f, 92f), "−", 46, () => SetZoom(zoom / 1.3f));
        MkBtn(mapPanel.transform, new Vector2(0f, 0f), new Vector2(0f, 0f),
              new Vector2(24f, 92f), new Vector2(220f, 76f), "CENTRAR", 30, CenterOnPlayer);
        MkBtn(mapPanel.transform, new Vector2(1f, 0f), new Vector2(1f, 0f),
              new Vector2(-24f, 92f), new Vector2(260f, 76f), "LIMPAR ROTA", 30,
              () => { ClearDest(); ShowToast("Rota limpa", 1.6f); });

        // rodapé com destino/dica
        MkBox(mapPanel.transform, "Footer", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
              Vector2.zero, new Vector2(4000f, 76f), PanelDark, true);
        mapInfoText = MkText(mapPanel.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                             new Vector2(0f, 14f), new Vector2(1500f, 50f), 29, WhiteSoft,
                             TextAnchor.MiddleCenter, false);
        mapPanel.SetActive(false);
    }

    void Region(Transform parent, float x0, float z0, float x1, float z1, Color col, string label, float labelZ)
    {
        var center = new Vector2((x0 + x1) * 0.5f, (z0 + z1) * 0.5f);
        var size = new Vector2((x1 - x0) * MapScale, (z1 - z0) * MapScale);
        MkBox(parent, "Region_" + label, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
              W2M(center), size, col, false);
        if (!string.IsNullOrEmpty(label))
        {
            var t = MkText(parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                           W2M(new Vector2(center.x, labelZ)), new Vector2(460f, 44f), 30,
                           new Color(1f, 1f, 1f, 0.85f), TextAnchor.MiddleCenter, true);
            t.text = label;
        }
    }

    void DrawRegions(Transform parent)
    {
        // base terra
        MkBox(parent, "Land", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
              Vector2.zero, mapContent.sizeDelta, new Color(0.30f, 0.42f, 0.28f), false);
        Region(parent, WorldMinX, WorldMinZ, WorldMaxX, -45f, new Color(0.10f, 0.35f, 0.55f), "MARÉ ALTA", -105f);
        Region(parent, WorldMinX, -45f, WorldMaxX, -22f, new Color(0.87f, 0.78f, 0.55f), "ORLA", -33f);
        Region(parent, -95f, -22f, 95f, 185f, new Color(0.36f, 0.30f, 0.48f), "METRÓPOLE", 78f);
        Region(parent, WorldMinX, -22f, -95f, 185f, new Color(0.35f, 0.52f, 0.32f), "SUBÚRBIOS", 78f);
        Region(parent, 95f, -22f, WorldMaxX, 185f, new Color(0.55f, 0.42f, 0.30f), "INDUSTRIAL", 78f);
        Region(parent, WorldMinX, 185f, 90f, 285f, new Color(0.48f, 0.62f, 0.30f), "FAZENDA / INTERIOR", 250f);
        Region(parent, 90f, 185f, WorldMaxX, 285f, new Color(0.42f, 0.52f, 0.30f), "CAMPO NORTE", 235f);
        Region(parent, WorldMinX, 285f, WorldMaxX, WorldMaxZ, new Color(0.24f, 0.34f, 0.30f), "MORROS DO NORTE", 345f);
    }

    void DrawRoads(Transform parent)
    {
        BuildGraph();
        // ruas secundárias da metrópole (esquemáticas, fracas)
        var minor = new Color(1f, 1f, 1f, 0.20f);
        for (float x = -60f; x <= 60f; x += 30f)
            MkSeg(parent, W2M(new Vector2(x, -20f)), W2M(new Vector2(x, 160f)), 4f, minor);
        for (float z = 10f; z <= 130f; z += 30f)
            MkSeg(parent, W2M(new Vector2(-90f, z)), W2M(new Vector2(90f, z)), 4f, minor);
        // vias principais = arestas do grafo do GPS (o desenho e a rota batem)
        var road = new Color(1f, 1f, 1f, 0.62f);
        var seen = new HashSet<long>();
        for (int i = 0; i < graphNodes.Count; i++)
            foreach (int j in graphEdges[i])
            {
                long key = ((long)Mathf.Min(i, j) << 32) | (uint)Mathf.Max(i, j);
                if (!seen.Add(key)) continue;
                MkSeg(parent, W2M(graphNodes[i]), W2M(graphNodes[j]), 11f, road);
            }
    }

    void DrawRoutePool(Transform parent)
    {
        const int pool = 40;
        for (int i = 0; i < pool; i++)
        {
            var halo = MkSeg(parent, Vector2.zero, Vector2.right, 15f, White);
            halo.gameObject.SetActive(false);
            routeHalo.Add(halo);
        }
        for (int i = 0; i < pool; i++)
        {
            var core = MkSeg(parent, Vector2.zero, Vector2.right, 8f, Purple);
            core.gameObject.SetActive(false);
            routeCore.Add(core);
        }
    }

    void DrawPois(Transform parent)
    {
        foreach (var poi in Pois)
        {
            var p = poi; // captura p/ o clique
            var go = new GameObject("Poi_" + p.Icon);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = W2M(p.Pos);
            rt.sizeDelta = new Vector2(88f, 88f); // alvo de toque generoso
            var hit = go.AddComponent<Image>();
            hit.color = new Color(1f, 1f, 1f, 0f);
            hit.raycastTarget = true; // botão próprio: tocar marca destino
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = hit;
            var colors = btn.colors;
            colors.normalColor = new Color(1f, 1f, 1f, 0f);
            colors.highlightedColor = new Color(1f, 1f, 1f, 0.25f);
            colors.pressedColor = new Color(1f, 1f, 1f, 0.45f);
            colors.selectedColor = new Color(1f, 1f, 1f, 0f);
            btn.colors = colors;
            btn.onClick.AddListener(() => SetDest(p.Pos, p.Name, true));
            var visual = new GameObject("Visual");
            visual.transform.SetParent(go.transform, false);
            var vrt = visual.AddComponent<RectTransform>();
            vrt.anchorMin = vrt.anchorMax = new Vector2(0.5f, 0.5f);
            vrt.pivot = new Vector2(0.5f, 0.5f);
            vrt.anchoredPosition = Vector2.zero;
            vrt.sizeDelta = new Vector2(48f, 48f);
            var img = visual.AddComponent<Image>();
            img.sprite = circleSprite;
            img.color = p.Col;
            img.raycastTarget = false;
            var icon = MkText(go.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                              Vector2.zero, new Vector2(48f, 48f), 30, White,
                              TextAnchor.MiddleCenter, true);
            icon.text = p.Icon;
            var label = MkText(parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                               W2M(p.Pos) + new Vector2(p.LabelDx, 0f), new Vector2(170f, 36f), 25,
                               White, TextAnchor.MiddleCenter, true);
            label.text = p.Name;
        }
        // spawn/início
        var spawn = MkText(parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                           W2M(new Vector2(0f, -32f)) + new Vector2(-58f, 0f),
                           new Vector2(120f, 34f), 24, WhiteSoft, TextAnchor.MiddleCenter, true);
        spawn.text = "★ Início";
    }

    void DrawPlayerAndDest(Transform parent)
    {
        // destino (losango roxo)
        destMarker = new GameObject("DestMarker");
        destMarker.transform.SetParent(parent, false);
        var drt = destMarker.AddComponent<RectTransform>();
        drt.anchorMin = drt.anchorMax = new Vector2(0.5f, 0.5f);
        drt.pivot = new Vector2(0.5f, 0.5f);
        drt.sizeDelta = new Vector2(56f, 56f);
        var dt = destMarker.AddComponent<Text>();
        dt.font = font; dt.fontSize = 52; dt.fontStyle = FontStyle.Bold;
        dt.color = PurpleLight; dt.alignment = TextAnchor.MiddleCenter;
        dt.raycastTarget = false; dt.text = "◆";
        destMarker.SetActive(hasDest);
        if (hasDest) drt.anchoredPosition = W2M(dest);

        // jogador: círculo branco com seta roxa girando p/ o rumo
        var go = new GameObject("PlayerMarker");
        go.transform.SetParent(parent, false);
        playerMarker = go.AddComponent<RectTransform>();
        playerMarker.anchorMin = playerMarker.anchorMax = new Vector2(0.5f, 0.5f);
        playerMarker.pivot = new Vector2(0.5f, 0.5f);
        playerMarker.sizeDelta = new Vector2(52f, 52f);
        var img = go.AddComponent<Image>();
        img.sprite = circleSprite;
        img.color = White;
        img.raycastTarget = false;
        var t = MkText(go.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                       Vector2.zero, new Vector2(52f, 52f), 38, Purple,
                       TextAnchor.MiddleCenter, true);
        t.text = "▲";
    }

    void BuildPause(Transform parent)
    {
        pausePanel = MkStretch(parent, "Pause");
        var dim = MkBox(pausePanel.transform, "Dim", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                        Vector2.zero, new Vector2(4000f, 3000f),
                        new Color(0.03f, 0.02f, 0.07f, 0.72f), true); // tela própria: bloqueia
        var drt = dim.GetComponent<RectTransform>();
        drt.anchorMin = Vector2.zero; drt.anchorMax = Vector2.one;
        drt.offsetMin = drt.offsetMax = Vector2.zero;

        var panel = MkBox(pausePanel.transform, "Panel", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                          Vector2.zero, new Vector2(760f, 860f), PanelDark, false);
        pauseCard = panel.GetComponent<RectTransform>();
        MkText(panel.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
               new Vector2(0f, -24f), new Vector2(560f, 64f), 52, White,
               TextAnchor.MiddleCenter, true).text = "PAUSA";
        MkBox(panel.transform, "Accent", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(0f, -98f), new Vector2(180f, 6f), Purple, false);

        MkBtn(panel.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(0f, -118f), new Vector2(560f, 76f), "CONTINUAR", 34, () => TogglePause(false));
        // Touch não tinha caminho p/ mapa/menu a partir da pausa (só Esc).
        MkBtn(panel.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(-168f, -206f), new Vector2(320f, 72f), "MAPA", 32,
              () => { TogglePause(false); ToggleMap(true); });
        MkBtn(panel.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(168f, -206f), new Vector2(320f, 72f), "MENU", 32, GoToMenu);

        // Configurações acessíveis no toque (antes só teclas F7/[ ]/, ./; ').
        sensText = BuildSettingRow(panel.transform, -302f, "Sensibilidade da câmera",
            () => StepSensitivity(-0.1f), () => StepSensitivity(0.1f));
        btnScaleText = BuildSettingRow(panel.transform, -382f, "Tamanho dos botões",
            () => StepButtonScale(-0.05f), () => StepButtonScale(0.05f));
        btnAlphaText = BuildSettingRow(panel.transform, -462f, "Opacidade dos botões",
            () => StepButtonAlpha(-0.05f), () => StepButtonAlpha(0.05f));

        var vibBtn = MkBtn(panel.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(-168f, -542f), new Vector2(320f, 72f), "VIBRAÇÃO", 30, ToggleVibrate);
        vibrateBtnText = vibBtn.GetComponentInChildren<Text>();
        var presetBtn = MkBtn(panel.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(168f, -542f), new Vector2(320f, 72f), "MOBILADOR", 30, CyclePreset);
        presetBtnText = presetBtn.GetComponentInChildren<Text>();

        MkBtn(panel.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(0f, -628f), new Vector2(560f, 76f), "SALVAR JOGO", 34, SaveGame);
        var hint = MkText(panel.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
               new Vector2(0f, 20f), new Vector2(700f, 64f), 25, WhiteSoft,
               TextAnchor.MiddleCenter, false);
        hint.text = "Start/P continua  •  Tab/Select mapa  •  Esc fecha, depois menu\n" +
                    "F9 ajuda de controles  •  F8 posições do mobilador";
        hint.lineSpacing = 1.1f;
        pausePanel.SetActive(false);
    }

    // Linha de ajuste: rótulo à esquerda, [-] valor [+] à direita (alvos 76).
    Text BuildSettingRow(Transform panel, float y, string label, Action minus, Action plus)
    {
        MkText(panel, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
               new Vector2(-168f, y), new Vector2(320f, 68f), 29, WhiteSoft,
               TextAnchor.MiddleLeft, false).text = label;
        MkBtn(panel, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(76f, y), new Vector2(76f, 68f), "−", 42, minus);
        var value = MkText(panel, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
               new Vector2(184f, y), new Vector2(128f, 68f), 34, White,
               TextAnchor.MiddleCenter, true);
        MkBtn(panel, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
              new Vector2(292f, y), new Vector2(76f, 68f), "+", 42, plus);
        return value;
    }

    void GoToMenu()
    {
        TogglePause(false);
        var g = FrontierGame.I;
        if (g != null && g.hud != null) g.hud.ShowMenu();
    }

    void RefreshSettingsLabels()
    {
        if (sensText != null) sensText.text = Sensitivity.ToString("0.0") + "x";
        if (btnScaleText != null)
            btnScaleText.text = FrontierControls.ButtonScale.ToString("0.00") + "x";
        if (btnAlphaText != null)
            btnAlphaText.text = Mathf.RoundToInt(FrontierControls.ButtonAlpha * 100f) + "%";
        if (vibrateBtnText != null)
            vibrateBtnText.text = "VIBRAÇÃO " + (FrontierControls.VibrateOn ? "ON" : "OFF");
        if (presetBtnText != null)
            presetBtnText.text = "PRESET: " + FrontierControls.PresetName.ToUpperInvariant();
    }

    void StepSensitivity(float delta)
    {
        // Via FrontierControls p/ aplicar na câmera já (antes só gravava o
        // PlayerPrefs e a câmera só mudava ao reiniciar o jogo).
        float v = FrontierControls.SetSensitivityValue(Sensitivity + delta, false);
        if (sensText != null) sensText.text = v.ToString("0.0") + "x";
    }

    void StepButtonScale(float delta)
    {
        FrontierControls.SetButtonScaleValue(FrontierControls.ButtonScale + delta, false);
        RefreshSettingsLabels();
    }

    void StepButtonAlpha(float delta)
    {
        FrontierControls.SetButtonAlphaValue(FrontierControls.ButtonAlpha + delta, false);
        RefreshSettingsLabels();
    }

    void ToggleVibrate()
    {
        FrontierControls.ToggleVibrateValue(false);
        RefreshSettingsLabels();
    }

    void CyclePreset()
    {
        FrontierControls.CyclePresetValue(false);
        RefreshSettingsLabels();
    }

    void SaveGame()
    {
        try
        {
            var g = FrontierGame.I;
            if (g != null) g.Save();
            PlayerPrefs.Save();
            ShowToast("Jogo salvo", 2.2f);
        }
        catch (Exception e) { ShowToast("Falha ao salvar", 2.2f); Debug.LogWarning("FRONTIER_UI_SAVE_FAIL " + e.Message); }
    }

    void BuildToast(Transform parent)
    {
        // Esquerda-centro: fora da zona de prompts centro-baixo (interiores/
        // veículos/economia/história) e dos botões da direita.
        toastRoot = MkBox(parent, "Toast", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                          new Vector2(24f, 150f), new Vector2(620f, 76f), PanelDark, false);
        toastGroup = toastRoot.AddComponent<CanvasGroup>();
        toastGroup.blocksRaycasts = false;
        toastGroup.interactable = false;
        MkBox(toastRoot.transform, "Accent", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
              Vector2.zero, new Vector2(8f, 76f), Purple, false);
        toastText = MkText(toastRoot.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                           new Vector2(8f, 0f), new Vector2(580f, 68f), 32, White,
                           TextAnchor.MiddleCenter, true);
        toastText.horizontalOverflow = HorizontalWrapMode.Wrap;
        toastText.verticalOverflow = VerticalWrapMode.Truncate;
        toastText.resizeTextForBestFit = true;
        toastText.resizeTextMinSize = 22;
        toastText.resizeTextMaxSize = 32;
        toastRoot.SetActive(false);
    }

    // ================= helpers de construção =================
    GameObject MkStretch(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        return go;
    }

    GameObject MkBox(Transform parent, string name, Vector2 anchor, Vector2 pivot,
                     Vector2 pos, Vector2 size, Color col, bool raycast)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        var img = go.AddComponent<Image>();
        img.color = col;
        img.raycastTarget = raycast;
        return go;
    }

    Text MkText(Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size,
                int fontSize, Color col, TextAnchor align, bool bold)
    {
        var go = new GameObject("Text");
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        var t = go.AddComponent<Text>();
        t.font = font;
        t.fontSize = fontSize;
        t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        t.color = col;
        t.alignment = align;
        t.raycastTarget = false;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        var sh = go.AddComponent<Shadow>();
        sh.effectColor = new Color(0f, 0f, 0f, 0.75f);
        sh.effectDistance = new Vector2(2f, -2f);
        return t;
    }

    GameObject MkBtn(Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size,
                     string label, int fontSize, Action onClick)
    {
        var go = MkBox(parent, "Btn_" + label, anchor, pivot, pos, size, Purple, true);
        var btn = go.AddComponent<Button>();
        btn.targetGraphic = go.GetComponent<Image>();
        var colors = btn.colors;
        colors.normalColor = Purple;
        colors.highlightedColor = PurpleLight;
        colors.pressedColor = new Color(0.36f, 0.16f, 0.72f, 1f);
        colors.selectedColor = Purple;
        btn.colors = colors;
        btn.onClick.AddListener(() => { try { onClick(); } catch (Exception e) { Debug.LogWarning("FRONTIER_UI_BTN_FAIL " + e.Message); } });
        var t = MkText(go.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                       Vector2.zero, size, fontSize, White, TextAnchor.MiddleCenter, true);
        t.text = label;
        return go;
    }

    RectTransform MkSeg(Transform parent, Vector2 a, Vector2 b, float width, Color col)
    {
        var go = new GameObject("Seg");
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        var img = go.AddComponent<Image>();
        img.color = col;
        img.raycastTarget = false;
        SetSeg(rt, a, b, width);
        return rt;
    }

    static void SetSeg(RectTransform rt, Vector2 a, Vector2 b, float width)
    {
        Vector2 d = b - a;
        rt.anchoredPosition = (a + b) * 0.5f;
        rt.sizeDelta = new Vector2(Mathf.Max(1f, d.magnitude), width);
        rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
    }

    static Sprite MakeCircleSprite()
    {
        try
        {
            const int s = 64;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            var px = new Color32[s * s];
            float r = s * 0.5f;
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                    byte a = (byte)(Mathf.Clamp01(r - d) * 255f);
                    px[y * s + x] = new Color32(255, 255, 255, a);
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f));
        }
        catch { return null; }
    }
}
