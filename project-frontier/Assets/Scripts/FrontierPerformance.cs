using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

// PROJECT FRONTIER — otimização, presets gráficos e resolução dinâmica.
//
// Autoinstalável e idempotente: nenhum outro sistema precisa referenciar
// esta classe. Presets MUITO BAIXO..ULTRA (F1..F5, ciclo na tecla G),
// resolução dinâmica por orçamento de frame (renderScale 0.55..1.0 mirando
// 60 FPS, com histerese e quantização p/ não realocar render target à toa),
// sombra/farClip/MSAA por preset, culling por distância de props pequenos
// e atores longe (nunca jogador, carro do jogador ou HUD), limite de FPS
// (tecla H fora do carro — dentro do carro H é a buzina do FrontierAudio),
// overlay de FPS/preset/renderScale (F3 alterna; F3 também é o preset
// MÉDIO — ver HandleKeys) e persistência do preset em PlayerPrefs.
//
// AUDITORIA 2026-12-23 (startup + Mali-G77 do Galaxy S20 FE, 2400x1080):
//  - Startup escalonado: o Awake só aplica valores baratos do preset.
//    A 1ª varredura de renderers (FindObjectsByType na cena inteira) saiu
//    do Awake e do 1º Update (antes rodava DUAS vezes nos 2 primeiros
//    frames, junto dos outros 15 sistemas) e agora acontece ~3,5 s após
//    a abertura; re-scans a cada 18 s (antes 8 s) reutilizando entradas
//    (pool) em vez de alocar milhares de objetos + HashSet por scan.
//  - Trocar de preset NÃO re-varre a cena: cada entrada guarda a
//    categoria e a distância de corte é recalculada no lugar.
//  - Culling usa centro+raio dos bounds (não a origem do transform,
//    que em mesh deslocado cortava objeto visível), distância ao
//    quadrado (sem sqrt) e contador incremental (antes contava a lista
//    inteira a cada 0,2 s). ShadowCastingMode original é preservado
//    entre scans (antes um scan capturava o "Off" que nós mesmos
//    tínhamos aplicado e a sombra nunca mais voltava).
//  - Presets calibrados p/ tile-based Mali: MSAA máx. 4x (antes 8x no
//    ULTRA a 2400x1080), soft shadows só ALTO/ULTRA, cascatas 1/1/2/2/4
//    e resolução do shadowmap aplicadas NO URP (QualitySettings.
//    shadowResolution/shadowCascades são ignorados pelo URP), limite de
//    luzes adicionais por objeto e globalMipmapLimit nos presets baixos.
//  - Modo seguro do FrontierQa tem precedência de verdade: com ele ativo
//    a resolução dinâmica trava em 0,55 e não fica brigando com o QA
//    (antes os dois reaplicavam renderScale um contra o outro a cada
//    ~0,5-2 s, realocando render target sem parar justamente no boot
//    que já estava falhando).
//  - Orçamento de frame: além do FPS médio, mede pior frame e % de
//    frames >20 ms na janela; a resolução dinâmica reage a engasgos,
//    não só à média. Se mesmo no piso de escala o jogo ficar <42 FPS
//    por várias janelas, desce um preset sozinho (e volta a subir se
//    sobrar folga) — sempre com toast/log, nunca em silêncio.
[DefaultExecutionOrder(-500)]
public class FrontierPerformance : MonoBehaviour
{
    public static FrontierPerformance Instance { get; private set; }

    // ------------------------------------------------------------------
    // Presets (calibrados p/ Mali-G77 / 2400x1080; ver cabeçalho)
    // ------------------------------------------------------------------
    struct Preset
    {
        public string name;
        public float maxRenderScale;   // teto da resolução dinâmica
        public float shadowDistance;   // URP + QualitySettings
        public int shadowmapRes;       // URP mainLightShadowmapResolution
        public float farClip;          // câmera principal
        public int msaa;               // URP msaaSampleCount
        public UnityEngine.ShadowQuality shadows;
        public int shadowCascades;     // URP shadowCascadeCount
        public bool softShadows;       // URP supportsSoftShadows
        public int pixelLights;        // URP additionalLightsPerObjectLimit
        public int mipmapLimit;        // QualitySettings.masterTextureLimit
        public float lodBias;
        public float propDistance;     // culling de props pequenos
        public float actorDistance;    // culling de NPCs/trânsito/polícia
        public float particleScale;    // p/ FrontierWeather escalar FX
    }

    static readonly Preset[] Presets =
    {
        new Preset { name = "MUITO BAIXO", maxRenderScale = 0.55f, shadowDistance = 0f,
                     shadowmapRes = 512, farClip = 240f, msaa = 1,
                     shadows = UnityEngine.ShadowQuality.Disable, shadowCascades = 1,
                     softShadows = false, pixelLights = 1, mipmapLimit = 2,
                     lodBias = 0.7f, propDistance = 55f,  actorDistance = 80f,
                     particleScale = 0.40f },
        new Preset { name = "BAIXO",       maxRenderScale = 0.68f, shadowDistance = 40f,
                     shadowmapRes = 512, farClip = 340f, msaa = 1,
                     shadows = UnityEngine.ShadowQuality.HardOnly, shadowCascades = 1,
                     softShadows = false, pixelLights = 2, mipmapLimit = 1,
                     lodBias = 1.0f, propDistance = 80f,  actorDistance = 110f,
                     particleScale = 0.65f },
        new Preset { name = "MÉDIO",       maxRenderScale = 0.80f, shadowDistance = 65f,
                     shadowmapRes = 1024, farClip = 480f, msaa = 2,
                     shadows = UnityEngine.ShadowQuality.All, shadowCascades = 2,
                     softShadows = false, pixelLights = 2, mipmapLimit = 0,
                     lodBias = 1.4f, propDistance = 110f, actorDistance = 150f,
                     particleScale = 0.85f },
        new Preset { name = "ALTO",        maxRenderScale = 0.92f, shadowDistance = 100f,
                     shadowmapRes = 2048, farClip = 650f, msaa = 2,
                     shadows = UnityEngine.ShadowQuality.All, shadowCascades = 2,
                     softShadows = true, pixelLights = 4, mipmapLimit = 0,
                     lodBias = 2.0f, propDistance = 160f, actorDistance = 210f,
                     particleScale = 1.00f },
        new Preset { name = "ULTRA",       maxRenderScale = 1.00f, shadowDistance = 140f,
                     shadowmapRes = 2048, farClip = 850f, msaa = 4,
                     shadows = UnityEngine.ShadowQuality.All, shadowCascades = 4,
                     softShadows = true, pixelLights = 4, mipmapLimit = 0,
                     lodBias = 2.6f, propDistance = 230f, actorDistance = 300f,
                     particleScale = 1.15f },
    };

    const int DefaultPreset = 2;                 // MÉDIO + dinâmico: bom p/ S20 FE
    const float MinRenderScale = 0.55f;
    const float SafeRenderScale = 0.55f;         // teto no modo seguro (FrontierQa)
    const string PrefPreset = "FrontierPerf_Preset";
    const string PrefFpsLimit = "FrontierPerf_FpsLimit";
    const string PrefDynamic = "FrontierPerf_Dynamic";
    const string PrefOverlay = "FrontierPerf_Overlay";
    static readonly int[] FpsLimitSteps = { 30, 60, 90, 120, -1 }; // -1 = ilimitado

    public int CurrentPreset { get; private set; } = DefaultPreset;
    public string PresetName => Presets[CurrentPreset].name;
    public float CurrentFps { get; private set; }
    public float RenderScale { get; private set; } = 0.72f;
    public int TargetFpsLimit { get; private set; } = 60;
    public bool DynamicResolution { get; private set; } = true;
    public int CulledCount { get; private set; }

    // Orçamento de frame / leitura p/ outros sistemas (Weather, QA, HUD).
    public float FrameTimeMsEma { get; private set; } = 16.7f;
    public float WorstFrameMs { get; private set; }        // pior frame recente (decai)
    public float SlowFrameRatio { get; private set; }      // % frames >20 ms na última janela
    public float ParticleScale => Presets[CurrentPreset].particleScale;
    public float ShadowDistance => Presets[CurrentPreset].shadowDistance;
    public float DrawDistance => Presets[CurrentPreset].farClip;
    public bool SafeModeCapped { get; private set; }       // modo seguro segurando a escala
    public int AutoQualityChanges { get; private set; }    // ajustes automáticos de preset

    // ------------------------------------------------------------------
    // Estado interno
    // ------------------------------------------------------------------
    UniversalRenderPipelineAsset urp;
    Camera mainCamera;
    Transform playerT;
    Transform playerCarT;
    float targetScale = 0.72f;      // alvo da resolução dinâmica
    float appliedScale = -1f;       // último valor enviado ao URP
    float scaleApplyTimer;
    float fpsWindowTime;            // janela de medição p/ resolução dinâmica
    int fpsWindowFrames;
    int fpsWindowSlow;              // frames >20 ms na janela
    float fpsEma = 60f;
    float bootRealtime;
    // Timers já nascem escalonados: nada de scan/culling/overlay no frame 1.
    float cameraTimer = 0.5f, scanTimer = 3.5f, cullTimer = 4.2f;
    float overlayTimer = 0.25f, toastTimer, overlayBuildTimer = 1.5f;
    bool overlayPinned;
    Canvas overlayCanvas;
    Text overlayText;
    int lowWindows, highWindows;    // janelas seguidas p/ auto-qualidade
    float autoQualityCooldown;
    bool autoDegraded;              // preset atual veio de rebaixamento automático
    int autoCeiling = -1;           // preset do jogador: auto-qualidade nunca passa dele

    const int CatProp = 0, CatMedium = 1, CatActor = 2;
    class CullEntry
    {
        public Renderer renderer;
        public Transform transform;
        public Vector3 center;      // centro dos bounds (atores: posição atual)
        public float radius;        // raio aprox. dos bounds
        public int category;
        public float cutSqr;        // (distância+raio)^2 p/ desligar
        public float returnSqr;     // idem com histerese p/ religar
        public bool culledByUs;
        public ShadowCastingMode originalShadows;
    }
    readonly List<CullEntry> cullEntries = new List<CullEntry>(2048);
    readonly List<CullEntry> entryPool = new List<CullEntry>(256);
    Dictionary<Renderer, CullEntry> prevByRenderer = new Dictionary<Renderer, CullEntry>(2048);
    Dictionary<Renderer, CullEntry> nextByRenderer = new Dictionary<Renderer, CullEntry>(2048);
    int cullCursor;

    // Nomes pré-alocados: ContainsAny com params alocava um array por
    // renderer a cada scan (milhares de alocações a cada 8 s).
    static readonly string[] ProtectedNames =
        { "Player", "Jogador", "Mission", "Marker", "Marcador",
          "Objective", "Objetivo", "Minimap", "Hud", "Menu" };
    static readonly string[] ProtectedParentNames =
        { "Player", "Jogador", "Mission", "Marker", "Objective" };
    static readonly string[] ActorNames =
        { "NPC", "Traffic", "Police", "Policia", "Horse", "Cavalo", "Walk", "Animal" };

    // ------------------------------------------------------------------
    // Instalação (sem FindObjects: flag estática + guarda no Awake bastam;
    // cada Find na abertura varria a cena inteira junto dos outros sistemas)
    // ------------------------------------------------------------------
    static bool installed;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (installed || Instance != null) return;
        installed = true;
        var go = new GameObject("FrontierPerformance");
        DontDestroyOnLoad(go);
        go.AddComponent<FrontierPerformance>();
    }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        installed = true;
        DontDestroyOnLoad(gameObject);
        bootRealtime = Time.realtimeSinceStartup;

        CurrentPreset = Mathf.Clamp(PlayerPrefs.GetInt(PrefPreset, DefaultPreset),
                                    0, Presets.Length - 1);
        TargetFpsLimit = PlayerPrefs.GetInt(PrefFpsLimit, 60);
        DynamicResolution = PlayerPrefs.GetInt(PrefDynamic, 1) != 0;
        overlayPinned = PlayerPrefs.GetInt(PrefOverlay, 0) != 0;
        autoCeiling = CurrentPreset;

        // Aquecimento: começa abaixo do teto (a abertura é o momento mais
        // pesado de GPU/memória) e a resolução dinâmica sobe se houver folga.
        float ceiling = EffectiveCeiling();
        targetScale = Mathf.Min(ceiling, Mathf.Max(MinRenderScale, ceiling - 0.10f));
        RenderScale = targetScale;
        ApplyPreset(CurrentPreset, save: false);   // só valores baratos aqui
        Debug.Log("FRONTIER_PERF preset=" + PresetName + " dinamico=" + DynamicResolution +
                  " fpsLimit=" + TargetFpsLimit + " (F1..F5 preset, G ciclo, F3 overlay, " +
                  "F6 dinâmico on/off, H limite FPS fora do carro)");
    }

    void OnDestroy()
    {
        // Devolve tudo que o culling desligou, p/ não deixar a cena mutilada.
        foreach (var e in cullEntries)
        {
            if (e.renderer == null) continue;
            if (e.culledByUs) e.renderer.enabled = true;
            try { e.renderer.shadowCastingMode = e.originalShadows; } catch { }
        }
        if (Instance == this) { Instance = null; installed = false; }
    }

    // Modo seguro (FrontierQa) manda: teto de escala e de FPS enquanto ativo.
    static bool SafeModeOn()
    {
        var qa = FrontierQa.Instance;
        return qa != null && qa.SafeModeActive;
    }

    float EffectiveCeiling()
    {
        float ceiling = Presets[CurrentPreset].maxRenderScale;
        if (SafeModeOn()) ceiling = Mathf.Min(ceiling, SafeRenderScale);
        return ceiling;
    }

    // ------------------------------------------------------------------
    // API pública
    // ------------------------------------------------------------------
    public void SetPreset(int index, bool save = true)
    {
        index = Mathf.Clamp(index, 0, Presets.Length - 1);
        CurrentPreset = index;
        autoDegraded = false;
        autoCeiling = index; // escolha manual vira o teto do automático
        lowWindows = highWindows = 0;
        // Ao trocar de preset, parte um pouco abaixo do teto dele; o
        // dinâmico ajusta depois (evita pico de GPU na troca).
        float ceiling = EffectiveCeiling();
        targetScale = Mathf.Min(ceiling, Mathf.Max(MinRenderScale, ceiling - 0.05f));
        ApplyPreset(index, save);
        ShowToast();
        Debug.Log("FRONTIER_PERF preset=" + PresetName);
    }

    public void CyclePreset() => SetPreset((CurrentPreset + 1) % Presets.Length);

    public void SetTargetFps(int fps)
    {
        TargetFpsLimit = fps;
        ApplyFpsLimit();
        PlayerPrefs.SetInt(PrefFpsLimit, fps);
        PlayerPrefs.Save();
        ShowToast();
    }

    public void SetDynamicResolution(bool on)
    {
        DynamicResolution = on;
        if (!on) targetScale = EffectiveCeiling();
        PlayerPrefs.SetInt(PrefDynamic, on ? 1 : 0);
        PlayerPrefs.Save();
        ShowToast();
    }

    public void ToggleOverlay()
    {
        overlayPinned = !overlayPinned;
        PlayerPrefs.SetInt(PrefOverlay, overlayPinned ? 1 : 0);
        PlayerPrefs.Save();
        if (overlayPinned) EnsureOverlay();
        RefreshOverlayVisibility();
    }

    // ------------------------------------------------------------------
    // Aplicação do preset (URP + QualitySettings + câmera), tudo protegido:
    // algumas propriedades podem não existir/aplicar conforme a plataforma.
    // NÃO varre a cena: distâncias de culling são recalculadas no lugar.
    // ------------------------------------------------------------------
    void ApplyPreset(int index, bool save)
    {
        var p = Presets[index];
        bool safe = SafeModeOn();
        SafeModeCapped = safe;
        try { QualitySettings.vSyncCount = 0; } catch { } // targetFrameRate manda
        ApplyFpsLimit();

        urp = ResolveUrp();
        if (urp != null)
        {
            try { urp.shadowDistance = safe ? 0f : p.shadowDistance; }
            catch (Exception e) { Warn("shadowDistance", e); }
            try { urp.msaaSampleCount = safe ? 1 : p.msaa; }
            catch (Exception e) { Warn("msaaSampleCount", e); }
            // Estas três o QualitySettings NÃO controla no URP — sem isto
            // os presets mudavam quase nada de sombra de verdade.
            try { urp.shadowCascadeCount = p.shadowCascades; }
            catch (Exception e) { Warn("shadowCascadeCount", e); }
            try { urp.mainLightShadowmapResolution = p.shadowmapRes; }
            catch (Exception e) { Warn("mainLightShadowmapResolution", e); }
            try { urp.additionalLightsShadowmapResolution = Mathf.Min(512, p.shadowmapRes); }
            catch (Exception e) { Warn("additionalLightsShadowmapResolution", e); }
            appliedScale = -1f; // força reaplicar o renderScale no próximo tick
        }
        else Debug.LogWarning("FRONTIER_PERF URP asset não encontrado; só QualitySettings aplicado.");

        try
        {
            QualitySettings.shadowDistance = safe ? 0f : p.shadowDistance;
            QualitySettings.shadows = safe ? UnityEngine.ShadowQuality.Disable : p.shadows;
            QualitySettings.shadowCascades = p.shadowCascades;
            QualitySettings.lodBias = p.lodBias;
            QualitySettings.anisotropicFiltering =
                index <= 1 ? AnisotropicFiltering.Disable : AnisotropicFiltering.Enable;
            QualitySettings.masterTextureLimit = p.mipmapLimit;
            QualitySettings.particleRaycastBudget = index <= 1 ? 64 : 256;
            QualitySettings.skinWeights = index <= 1
                ? SkinWeights.OneBone : SkinWeights.TwoBones;
        }
        catch (Exception e) { Warn("QualitySettings", e); }

        // Sol: sem sombra no MUITO BAIXO/modo seguro, suave só nos altos.
        try
        {
            var sun = FrontierGame.I != null ? FrontierGame.I.sun : null;
            if (sun != null)
                sun.shadows = (safe || index == 0) ? LightShadows.None
                            : index <= 2 ? LightShadows.Hard
                            : LightShadows.Soft;
        }
        catch (Exception e) { Warn("sun.shadows", e); }

        ApplyFarClip(p.farClip);
        RefreshCullDistances(); // sem re-scan: só recalcula os cortes

        if (save)
        {
            PlayerPrefs.SetInt(PrefPreset, index);
            PlayerPrefs.Save();
        }
    }

    UniversalRenderPipelineAsset ResolveUrp()
    {
        try
        {
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null)
                asset = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            return asset;
        }
        catch { return null; }
    }

    void ApplyFpsLimit()
    {
        try
        {
            int fps = TargetFpsLimit;
            if (SafeModeOn() && (fps < 0 || fps > 30)) fps = 30; // QA manda
            Application.targetFrameRate = fps;
        }
        catch { }
    }

    void ApplyFarClip(float farClip)
    {
        if (mainCamera == null) mainCamera = Camera.main;
        if (mainCamera != null)
        {
            try { mainCamera.farClipPlane = farClip; } catch { }
        }
    }

    static void Warn(string what, Exception e) =>
        Debug.LogWarning("FRONTIER_PERF " + what + " não aplicou: " + e.Message);

    // ------------------------------------------------------------------
    // Loop
    // ------------------------------------------------------------------
    void Update()
    {
        float dt = Time.unscaledDeltaTime;
        if (dt > 0f)
        {
            float ms = dt * 1000f;
            fpsEma = Mathf.Lerp(fpsEma, 1f / dt, 0.05f);
            CurrentFps = fpsEma;
            FrameTimeMsEma = Mathf.Lerp(FrameTimeMsEma, ms, 0.05f);
            // Pior frame recente com decaimento lento (diagnóstico honesto).
            WorstFrameMs = Mathf.Max(ms, WorstFrameMs * Mathf.Exp(-dt / 4f));
            // Janela da resolução dinâmica ignora o aquecimento da abertura
            // e frames absurdos de loading (>250 ms não são culpa da GPU).
            if (Time.realtimeSinceStartup - bootRealtime > 2f && dt < 0.25f)
            {
                fpsWindowTime += dt;
                fpsWindowFrames++;
                if (ms > 20f) fpsWindowSlow++;
            }
        }

        HandleKeys();
        TickDynamicResolution(dt);
        TickTimers(dt);
    }

    void HandleKeys()
    {
        // F3 é overlay E preset MÉDIO (contrato pede os dois): apertar F3
        // aplica MÉDIO e alterna o overlay — se já estava em MÉDIO, só
        // alterna o overlay. Os demais presets mostram o overlay como
        // "toast" por alguns segundos sem fixá-lo.
        if (Input.GetKeyDown(KeyCode.F1)) SetPreset(0);
        else if (Input.GetKeyDown(KeyCode.F2)) SetPreset(1);
        else if (Input.GetKeyDown(KeyCode.F3))
        {
            if (CurrentPreset != 2) SetPreset(2);
            ToggleOverlay();
        }
        else if (Input.GetKeyDown(KeyCode.F4)) SetPreset(3);
        else if (Input.GetKeyDown(KeyCode.F5)) SetPreset(4);
        else if (Input.GetKeyDown(KeyCode.G)) CyclePreset();
        else if (Input.GetKeyDown(KeyCode.F6)) SetDynamicResolution(!DynamicResolution);
        else if (Input.GetKeyDown(KeyCode.H))
        {
            // H dentro do carro é a buzina (FrontierAudio). Antes os dois
            // sistemas ouviam a mesma tecla: buzinar ciclava o limite de FPS.
            var game = FrontierGame.I;
            bool inCar = game != null && game.hud != null && game.hud.inCar;
            if (!inCar)
            {
                int i = Array.IndexOf(FpsLimitSteps, TargetFpsLimit);
                SetTargetFps(FpsLimitSteps[(i + 1) % FpsLimitSteps.Length]);
            }
        }
    }

    // Resolução dinâmica por orçamento de frame: janela de ~0,8 s com FPS
    // médio + % de frames lentos, alvo quantizado em passos de 0,025 e
    // aplicado no máximo ~1,3x/s (trocar renderScale realoca render
    // targets no Mali; aplicar todo frame é hitch garantido).
    void TickDynamicResolution(float dt)
    {
        bool safe = SafeModeOn();
        SafeModeCapped = safe;
        float ceiling = EffectiveCeiling();
        autoQualityCooldown -= dt;

        if (safe)
        {
            // QA tem precedência absoluta: trava no piso e não briga.
            targetScale = SafeRenderScale;
            fpsWindowTime = 0f; fpsWindowFrames = 0; fpsWindowSlow = 0;
        }
        else if (DynamicResolution && fpsWindowTime >= 0.8f && fpsWindowFrames > 0)
        {
            float avgFps = fpsWindowFrames / fpsWindowTime;
            SlowFrameRatio = (float)fpsWindowSlow / fpsWindowFrames;
            float goal = TargetFpsLimit > 0 ? Mathf.Min(60f, TargetFpsLimit) : 60f;

            if (avgFps < goal * 0.92f || SlowFrameRatio > 0.25f)
                targetScale -= 0.05f;                                // engasgando: corta
            else if (avgFps < goal * 0.97f || SlowFrameRatio > 0.12f)
                targetScale -= 0.025f;                               // abaixo: corta pouco
            else if (avgFps > goal * 0.99f && SlowFrameRatio < 0.05f
                     && targetScale < ceiling)
                targetScale += 0.025f;                               // folga: sobe devagar
            // Entre 0,97 e 0,99 do alvo: histerese, não mexe.

            targetScale = Mathf.Clamp(
                Mathf.Round(targetScale / 0.025f) * 0.025f, MinRenderScale, ceiling);
            fpsWindowTime = 0f; fpsWindowFrames = 0; fpsWindowSlow = 0;

            TickAutoQuality(avgFps, goal);
        }
        else if (!DynamicResolution)
        {
            targetScale = ceiling;
            fpsWindowTime = 0f; fpsWindowFrames = 0; fpsWindowSlow = 0;
        }

        // Aproximação suave do valor exibido/aplicado rumo ao alvo.
        RenderScale = Mathf.MoveTowards(RenderScale, targetScale, 0.20f * dt);

        scaleApplyTimer -= dt;
        if (scaleApplyTimer <= 0f && Mathf.Abs(RenderScale - appliedScale) >= 0.02f)
        {
            scaleApplyTimer = 0.75f;
            if (urp == null) urp = ResolveUrp();
            if (urp != null)
            {
                try
                {
                    urp.renderScale = Mathf.Clamp(RenderScale, MinRenderScale, 1f);
                    appliedScale = RenderScale;
                }
                catch (Exception e) { Warn("renderScale", e); appliedScale = RenderScale; }
            }
        }
    }

    // Se nem no piso de escala o orçamento fecha, desce um preset (sombra/
    // farClip/MSAA pesam mais que resolução em cena de cidade). Se sobrar
    // folga sustentada depois de um rebaixamento automático, volta um preset.
    // Nunca abaixo de BAIXO, nunca mexe sem avisar, cooldown de 30 s.
    void TickAutoQuality(float avgFps, float goal)
    {
        if (autoQualityCooldown > 0f) return;
        bool atFloor = targetScale <= MinRenderScale + 0.001f;
        bool atCeiling = targetScale >= EffectiveCeiling() - 0.001f;

        if (atFloor && avgFps < goal * 0.70f && CurrentPreset > 1)
        {
            if (++lowWindows >= 3)
            {
                lowWindows = 0;
                autoQualityCooldown = 30f;
                AutoQualityChanges++;
                int next = CurrentPreset - 1;
                Debug.LogWarning("FRONTIER_PERF auto-qualidade: " + avgFps.ToString("0") +
                                 " FPS no piso de escala; descendo p/ " + Presets[next].name);
                int ceilingBefore = autoCeiling;
                SetPreset(next, save: false); // não sobrescreve a escolha do jogador
                autoDegraded = true;
                autoCeiling = ceilingBefore;
            }
        }
        else lowWindows = 0;

        if (autoDegraded && atCeiling && avgFps > goal * 0.99f
            && SlowFrameRatio < 0.03f && CurrentPreset < autoCeiling)
        {
            if (++highWindows >= 8)
            {
                highWindows = 0;
                autoQualityCooldown = 30f;
                AutoQualityChanges++;
                int next = CurrentPreset + 1;
                Debug.Log("FRONTIER_PERF auto-qualidade: folga sustentada; voltando p/ " +
                          Presets[next].name);
                int ceilingBefore = autoCeiling;
                SetPreset(next, save: false);
                autoCeiling = ceilingBefore;
                autoDegraded = CurrentPreset < autoCeiling;
            }
        }
        else highWindows = 0;
    }

    void TickTimers(float dt)
    {
        // Referências do jogo: aguarda FrontierGame/player existirem e
        // revalida de tempos em tempos (troca de cena, respawn etc.).
        cameraTimer -= dt;
        if (cameraTimer <= 0f)
        {
            cameraTimer = 2f;
            var cam = Camera.main;
            if (cam != null && cam != mainCamera)
            {
                mainCamera = cam;
                ApplyFarClip(Presets[CurrentPreset].farClip);
            }
            var game = FrontierGame.I;
            if (game != null)
            {
                if (game.player != null) playerT = game.player;
                if (game.hud != null && game.hud.carBody != null)
                    playerCarT = game.hud.carBody.transform;
            }
        }

        // Re-scan de renderers p/ pegar objetos spawnados depois; espaçado
        // porque FindObjectsByType varre a cena inteira. 18 s é suficiente:
        // quem spawna longe nasce visível por no máximo esse tempo, e o
        // custo de um scan (array grande + classificação) não vira hitch
        // recorrente a cada 8 s como antes.
        scanTimer -= dt;
        if (scanTimer <= 0f)
        {
            scanTimer = 18f;
            RescanCullables();
        }

        // Culling em fatias: ~320 entradas a cada 0,15 s (~2.100/s). Com
        // alguns milhares de entradas o ciclo completo leva ~2 s — a
        // 30 m/s são 60 m, dentro da histerese; antes (160/0,2 s) o ciclo
        // podia passar de 5 s e o prop aparecia/sumia na cara do jogador.
        cullTimer -= dt;
        if (cullTimer <= 0f)
        {
            cullTimer = 0.15f;
            TickCulling(320);
        }

        if (toastTimer > 0f)
        {
            toastTimer -= dt;
            if (toastTimer <= 0f) RefreshOverlayVisibility();
        }

        // Overlay só é construído sob demanda (ou 1,5 s após abrir, se
        // estava fixado) — canvas novo no Awake competia com a abertura.
        if (overlayCanvas == null && overlayPinned)
        {
            overlayBuildTimer -= dt;
            if (overlayBuildTimer <= 0f)
            {
                EnsureOverlay();
                RefreshOverlayVisibility();
            }
        }

        overlayTimer -= dt;
        if (overlayTimer <= 0f)
        {
            overlayTimer = 0.25f;
            if (overlayCanvas != null && overlayCanvas.gameObject.activeSelf)
                UpdateOverlayText();
        }
    }

    // ------------------------------------------------------------------
    // Culling por distância
    // ------------------------------------------------------------------
    float CategoryDistance(int category, Preset preset)
    {
        if (category == CatActor) return preset.actorDistance;
        if (category == CatMedium) return preset.propDistance * 1.8f;
        return preset.propDistance;
    }

    void RefreshCullDistances()
    {
        var preset = Presets[CurrentPreset];
        for (int i = 0; i < cullEntries.Count; i++)
        {
            var e = cullEntries[i];
            float cut = CategoryDistance(e.category, preset) + e.radius;
            e.cutSqr = cut * cut;
            float back = CategoryDistance(e.category, preset) * 0.9f + e.radius;
            e.returnSqr = back * back;
        }
    }

    CullEntry RentEntry()
    {
        int n = entryPool.Count;
        if (n == 0) return new CullEntry();
        var e = entryPool[n - 1];
        entryPool.RemoveAt(n - 1);
        return e;
    }

    void RescanCullables()
    {
        var game = FrontierGame.I;
        if (game != null && game.player != null) playerT = game.player;
        if (game != null && game.hud != null && game.hud.carBody != null)
            playerCarT = game.hud.carBody.transform;

        Renderer[] all;
        try { all = FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None); }
        catch { return; }

        // Reutiliza entradas do scan anterior (preserva culledByUs e o
        // ShadowCastingMode ORIGINAL, não o que nós desligamos).
        prevByRenderer.Clear();
        for (int i = 0; i < cullEntries.Count; i++)
        {
            var e = cullEntries[i];
            if (e.renderer != null) prevByRenderer[e.renderer] = e;
            else entryPool.Add(e);
        }
        cullEntries.Clear();
        nextByRenderer.Clear();
        cullCursor = 0;
        CulledCount = 0;

        var preset = Presets[CurrentPreset];
        foreach (var r in all)
        {
            if (r == null) continue;
            CullEntry e;
            bool known = prevByRenderer.TryGetValue(r, out e);
            if (known) prevByRenderer.Remove(r);
            bool culled = known && e.culledByUs;
            if (!r.enabled && !culled) { if (known) entryPool.Add(e); continue; }
            if (IsProtected(r.transform)) { if (known) entryPool.Add(e); continue; }

            int category = CategoryFor(r, out Vector3 center, out float radius);
            if (category < 0) { if (known) entryPool.Add(e); continue; } // grande: farClip cuida

            if (!known)
            {
                e = RentEntry();
                e.originalShadows = SafeShadowMode(r);
                e.culledByUs = false;
            }
            e.renderer = r;
            e.transform = r.transform;
            e.center = center;
            e.radius = radius;
            e.category = category;
            float cut = CategoryDistance(category, preset) + radius;
            e.cutSqr = cut * cut;
            float back = CategoryDistance(category, preset) * 0.9f + radius;
            e.returnSqr = back * back;
            if (e.culledByUs) CulledCount++;
            cullEntries.Add(e);
            nextByRenderer[r] = e;
        }
        // Entradas que sumiram da cena voltam p/ o pool (sem vazar objeto).
        foreach (var leftover in prevByRenderer.Values) entryPool.Add(leftover);
        prevByRenderer.Clear();
        // Troca os dicionários p/ reusar a capacidade no próximo scan.
        var swap = prevByRenderer;
        prevByRenderer = nextByRenderer;
        nextByRenderer = swap;
    }

    // Nunca culla: jogador, carro do jogador, HUD/marcadores de missão
    // (precisam ser vistos de longe) e o próprio overlay. Sem
    // GetComponentInParent<Canvas> por renderer: UI usa CanvasRenderer,
    // que nem entra na lista de Renderer — era custo puro no scan.
    bool IsProtected(Transform t)
    {
        if (t == null) return true;
        if (t.IsChildOf(transform)) return true;
        string n = t.name;
        if (ContainsAny(n, ProtectedNames)) return true;
        if (t.parent != null && ContainsAny(t.parent.name, ProtectedParentNames))
            return true;
        if (playerT != null && (t == playerT || t.IsChildOf(playerT))) return true;
        if (playerCarT != null && (t == playerCarT || t.IsChildOf(playerCarT))) return true;
        return false;
    }

    static bool ContainsAny(string s, string[] needles)
    {
        for (int i = 0; i < needles.Length; i++)
            if (s.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    // Categoria de corte; -1 = não cullar (prédios/terreno ficam: são a
    // silhueta da cidade e o farClip+fog cuidam do resto). Ator é
    // procurado em até 4 ancestrais (NPC > Corpo > Mesh escapava antes e
    // caía na distância de prop).
    int CategoryFor(Renderer r, out Vector3 center, out float radius)
    {
        center = r.transform.position;
        radius = 0f;
        try
        {
            var b = r.bounds;
            center = b.center;
            var ext = b.extents;
            radius = Mathf.Max(ext.x, Mathf.Max(ext.y, ext.z));
        }
        catch { /* bounds inválido: usa posição/raio 0 */ }

        Transform t = r.transform;
        for (int depth = 0; depth < 4 && t != null; depth++)
        {
            if (ContainsAny(t.name, ActorNames)) return CatActor;
            t = t.parent;
        }

        float size = radius * 2f;
        if (size <= 2.5f) return CatProp;          // props pequenos
        if (size <= 8f) return CatMedium;          // médios
        return -1;                                 // prédios/terreno: ficam
    }

    static ShadowCastingMode SafeShadowMode(Renderer r)
    {
        try { return r.shadowCastingMode; }
        catch { return ShadowCastingMode.On; }
    }

    void TickCulling(int budget)
    {
        Vector3 origin;
        if (mainCamera != null) origin = mainCamera.transform.position;
        else if (playerT != null) origin = playerT.position;
        else return; // ainda aguardando o jogo montar

        float shadowDist = SafeModeOn() ? 0f : Presets[CurrentPreset].shadowDistance;
        float shadowSqr = shadowDist * shadowDist;
        int count = cullEntries.Count;
        if (count == 0) { CulledCount = 0; return; }

        for (int step = 0; step < budget && count > 0; step++)
        {
            if (cullCursor >= count) cullCursor = 0;
            var e = cullEntries[cullCursor++];
            if (e.renderer == null || e.transform == null)
            {
                if (e.culledByUs) { e.culledByUs = false; CulledCount--; }
                continue;
            }

            // Ator se move: centro acompanha. Prop é estático: centro dos
            // bounds capturado no scan (correto p/ mesh deslocado).
            Vector3 c = e.category == CatActor ? e.transform.position : e.center;
            float dSqr = (origin - c).sqrMagnitude;

            if (!e.culledByUs && dSqr > e.cutSqr)
            {
                e.renderer.enabled = false;
                e.culledByUs = true;
                CulledCount++;
            }
            else if (e.culledByUs && dSqr < e.returnSqr) // histerese na volta
            {
                e.renderer.enabled = true;
                e.culledByUs = false;
                CulledCount--;
            }

            // Fora do alcance da sombra, nem projetar: economiza shadow pass.
            if (!e.culledByUs)
            {
                try
                {
                    var wanted = dSqr > shadowSqr
                        ? ShadowCastingMode.Off
                        : e.originalShadows;
                    if (e.renderer.shadowCastingMode != wanted)
                        e.renderer.shadowCastingMode = wanted;
                }
                catch { }
            }
        }
        if (CulledCount < 0) CulledCount = 0;
    }

    // ------------------------------------------------------------------
    // Overlay FPS/preset/renderScale (canvas próprio, sortingOrder 60,
    // sem GraphicRaycaster e raycastTarget=false em tudo: nunca bloqueia
    // toque nem menu). Construído sob demanda, nunca no Awake.
    // ------------------------------------------------------------------
    void EnsureOverlay()
    {
        if (overlayCanvas != null) return;
        var canvasGo = new GameObject("FrontierPerfOverlay");
        canvasGo.transform.SetParent(transform, false);
        overlayCanvas = canvasGo.AddComponent<Canvas>();
        overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        overlayCanvas.sortingOrder = 60;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        // Sem GraphicRaycaster de propósito.

        var panelGo = new GameObject("Panel");
        panelGo.transform.SetParent(canvasGo.transform, false);
        var panel = panelGo.AddComponent<Image>();
        panel.color = new Color(0f, 0f, 0f, 0.45f);
        panel.raycastTarget = false;
        var panelRect = panelGo.GetComponent<RectTransform>();
        panelRect.anchorMin = new Vector2(0f, 1f);
        panelRect.anchorMax = new Vector2(0f, 1f);
        panelRect.pivot = new Vector2(0f, 1f);
        panelRect.anchoredPosition = new Vector2(16f, -16f);
        panelRect.sizeDelta = new Vector2(470f, 118f);

        var textGo = new GameObject("Text");
        textGo.transform.SetParent(panelGo.transform, false);
        overlayText = textGo.AddComponent<Text>();
        overlayText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        overlayText.fontSize = 26;
        overlayText.color = Color.white;
        overlayText.raycastTarget = false;
        overlayText.alignment = TextAnchor.UpperLeft;
        var textRect = textGo.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(14f, 8f);
        textRect.offsetMax = new Vector2(-14f, -8f);
        UpdateOverlayText();
    }

    void ShowToast()
    {
        toastTimer = 3f;
        EnsureOverlay();
        RefreshOverlayVisibility();
        UpdateOverlayText();
    }

    void RefreshOverlayVisibility()
    {
        if (overlayCanvas != null)
            overlayCanvas.gameObject.SetActive(overlayPinned || toastTimer > 0f);
    }

    void UpdateOverlayText()
    {
        if (overlayText == null) return;
        string limit = TargetFpsLimit > 0 ? TargetFpsLimit.ToString() : "∞";
        overlayText.text =
            Mathf.RoundToInt(CurrentFps) + " FPS  (" +
            FrameTimeMsEma.ToString("0.0") + " ms, pior " +
            WorstFrameMs.ToString("0") + ", lentos " +
            Mathf.RoundToInt(SlowFrameRatio * 100f) + "%)\n" +
            PresetName + (DynamicResolution ? " dinâmico" : " fixo") +
            "  escala " + Mathf.RoundToInt(RenderScale * 100f) + "%" +
            "  limite " + limit + (SafeModeCapped ? "  MODO SEGURO" : "") + "\n" +
            "cull " + CulledCount + "  •  F1-F5/G preset  F3 overlay  H FPS";
    }
}
