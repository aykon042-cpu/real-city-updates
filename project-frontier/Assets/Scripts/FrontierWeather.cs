using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

// ============================================================================
// PROJECT FRONTIER - Clima, dia/noite, agua e vegetacao dinamica.
// 100% procedural, sem assets externos. Autoinstalacao idempotente
// (AfterSceneLoad), init leve e escalonada p/ nao travar a abertura:
//   estagio 0: espera FrontierGame.I (+player) em polling leve;
//   estagio 1: maquina de clima + ceu/ambiente (barato, imediato);
//   estagio 2 (+1s): chuva/respingos/pocas/estrelas/lua/relampago/HUD;
//   estagio 3 (+2s): varredura da cena em fatias por frame (estradas,
//                    palmeiras, mar) - sem hitch de FindObjects de uma vez.
//
// DONO DO CLIMA / PRIORIDADE (anti-briga):
//   [DefaultExecutionOrder(1000)] => nosso LateUpdate roda DEPOIS do
//   FrontierGame.Update (sol/fog base 0.0016|0.004, teclas K/L) e DEPOIS do
//   FrontierWorld.LateUpdate (nevoa de amanhecer/entardecer sem chuva).
//   - fogDensity: final = max(valor dos outros, alvo do clima). Com tempo
//     limpo o alvo e 0.0016, entao a nevoa do amanhecer do World passa
//     intacta; chuva/neblina/tempestade sobem por cima e decaem suave.
//   - fogColor: mistura A PARTIR da cor atual (World) rumo ao cinza do
//     clima, proporcional a nebulosidade; limpo = nao toca.
//   - sun.intensity: multiplicador sobre o valor do FrontierGame
//     (que ja aplica 0.55 chovendo); sun.color e nosso (ninguem mexe).
//   - skybox (clone em runtime), ambiente trilight: nossos.
//   - FrontierGame.raining e sincronizado por nos; se o jogador apertar K
//     (toggle externo detectado), interpretamos como forcar chuva/limpo.
// Teclas: N = forca proximo clima (teste). K/L continuam do FrontierGame.
// Performance (S20 FE): chuva capada (<=1000), respingos <=250, pocas 36,
// sem alocacao por frame (HUD atualiza 2x/s), materiais clonados 1x.
//
// AUDITORIA 2026-12-23: InitFx era um bloco unico (~5-20 ms num frame so,
// junto da abertura) e virou 3 passos em frames seguidos; chuva/respingos/
// estrelas agora DESLIGAM o renderer quando invisiveis (antes 700 estrelas
// transparentes eram desenhadas ao meio-dia e os sistemas de chuva ficavam
// simulando com emissao 0); emissao escala com o preset de performance;
// balanco da vegetacao usa posicoes cacheadas e metade por frame; pocas
// atualizam a 4 Hz com orcamento de raycast; IDs de propriedade de shader
// cacheados (HasProperty/SetFloat por string a cada frame era hashing
// repetido); sol da chuva nao e mais atenuado em dobro (o FrontierGame ja
// aplica 0,55 chovendo — tempestade chegava a 0,33 do sol).
// ============================================================================
[DefaultExecutionOrder(1000)]
public class FrontierWeather : MonoBehaviour
{
    public enum Weather { Clear, Cloudy, LightRain, Storm, Fog }

    public static FrontierWeather I;
    public Weather Current { get; private set; } = Weather.Clear;
    public float RainIntensity { get; private set; }   // 0..1 (suavizado)
    public float WindStrength { get; private set; }    // 0..1
    public float Wetness { get; private set; }         // 0..1 asfalto molhado
    public float Temperature { get; private set; } = 26f;
    public string WeatherName => Names[(int)Current];
    public float LightningFlash => FlashValue();       // 0..1 clarao atual
    public float LastStrikeDistance { get; private set; } = 120f; // metros
    public float SecondsSinceStrike => flashT;          // p/ trovao sincronizado

    static readonly string[] Names =
        { "Limpo", "Nublado", "Chuva leve", "Tempestade", "Neblina" };

    // Parametros-alvo por estado: chuva, fog, nuvens, vento, fator do sol.
    struct Params { public float Rain, Fog, Cloud, Wind, Sun; }
    static readonly Params[] Table =
    {
        new Params { Rain = 0.00f, Fog = 0.0016f, Cloud = 0.05f, Wind = 0.25f, Sun = 1.00f },
        new Params { Rain = 0.00f, Fog = 0.0024f, Cloud = 0.65f, Wind = 0.45f, Sun = 0.72f },
        // Sun aqui e multiplicador SOBRE o FrontierGame, que ja aplica
        // 0,55 quando raining: chuva leve 0,95 (liquido ~0,52) e
        // tempestade 0,78 (liquido ~0,43) — antes era 0,47/0,33, escuro
        // demais p/ jogar de dia.
        new Params { Rain = 0.45f, Fog = 0.0038f, Cloud = 0.80f, Wind = 0.55f, Sun = 0.95f },
        new Params { Rain = 1.00f, Fog = 0.0068f, Cloud = 1.00f, Wind = 1.00f, Sun = 0.78f },
        new Params { Rain = 0.00f, Fog = 0.0100f, Cloud = 0.55f, Wind = 0.12f, Sun = 0.65f },
    };

    static bool installed;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (installed) return;
        try
        {
            // Sem FindFirstObjectByType: varria a cena na abertura junto
            // dos outros 15 sistemas; a flag + guarda do Awake bastam.
            installed = true;
            var go = new GameObject("FrontierWeather");
            DontDestroyOnLoad(go);
            go.AddComponent<FrontierWeather>();
        }
        catch (System.Exception e)
        { Debug.LogWarning("FRONTIER_WEATHER_INSTALL_FAIL " + e.Message); }
    }

    // ---------------- estado interno ----------------
    FrontierGame game;
    Transform player;
    Camera cam;
    int stage;                 // 0 espera, 1 clima/ceu+fx, 2 fx pronto, 3 varredura, 4 pronto
    int fxStep;                // InitFx em 3 passos (1 por frame)
    float stageTimer, pollTimer, camTimer;
    Params cur;                // parametros suavizados atuais
    float stateTimer;          // tempo restante do clima atual
    bool lastSetRaining;       // p/ detectar toggle externo (tecla K)
    float temperature = 26f;

    // ceu/ambiente originais (restaurar no OnDestroy)
    Material skyOrig, skyClone;
    float skyExposure0 = 1.25f, skyAtmo0 = 0.85f;
    Color skyTint0 = new Color(0.35f, 0.58f, 0.92f);
    Color ambSky0, ambEq0, ambGnd0; float ambInt0 = 1f;
    Color sunColor0 = Color.white; bool sunColorCached;

    // relampago
    float nextStrike = 6f, flashT = 99f;
    LineRenderer bolt;
    readonly Vector3[] boltPts = new Vector3[12];

    // chuva / respingos / pocas
    ParticleSystem rainPs, splashPs;
    ParticleSystemRenderer rainRenderer, splashRenderer, starRenderer;
    Transform rainTr, splashTr;
    Texture2D dotTex;
    Material rainMat, splashMat;
    const int PuddleCount = 36;
    Transform[] puddles; float[] puddleScale, puddleThresh;
    Material puddleMat; float puddleTimer;
    static readonly RaycastHit[] rayHits = new RaycastHit[4];

    // estradas molhadas / mar (materiais clonados, originais restaurados)
    readonly List<MeshRenderer> roadRenderers = new List<MeshRenderer>();
    Material roadOrig, roadClone; Color roadColor0; float roadSmooth0 = 0.35f;
    float wetApplied = -1f;
    Transform sea; float seaY0; MeshRenderer seaRenderer;
    Material seaOrig, seaClone; Color seaColor0;
    MeshRenderer waveOverlay; Material waveMat; float waveOffsetY;
    MeshRenderer[] foamBands; Material[] foamMats; float[] foamZ;

    // vegetacao ao vento
    Transform[] swayTr; Quaternion[] swayBase; float[] swayPhase, swayAmp;
    Vector3[] swayPos; int swayParity;

    // estrelas / lua
    Transform skyAnchor; Material starMat;
    Transform moon; MeshRenderer moonRenderer; Material moonMat;

    // IDs de shader cacheados (string a cada frame = hashing repetido)
    static readonly int IdBaseColor = Shader.PropertyToID("_BaseColor");
    static readonly int IdBaseMap = Shader.PropertyToID("_BaseMap");
    static readonly int IdExposure = Shader.PropertyToID("_Exposure");
    static readonly int IdAtmo = Shader.PropertyToID("_AtmosphereThickness");
    static readonly int IdSkyTint = Shader.PropertyToID("_SkyTint");
    bool skyHasExposure, skyHasAtmo, skyHasTint;

    // HUD minimo proprio
    Canvas hudCanvas; Text hudText; float hudTimer;

    // varredura escalonada
    Transform[] scanAll; int scanIdx; float rescanTimer; bool rescanned;
    readonly List<Transform> swayList = new List<Transform>();

    void Awake() { I = this; cur = Table[0]; stateTimer = Random.Range(120f, 240f); }
    void OnDestroy()
    {
        installed = false;
        if (I == this) I = null;
        RestoreScene();
    }

    // ========================================================================
    // Maquina de clima
    // ========================================================================
    public void ForceWeather(Weather w)
    {
        Current = w;
        stateTimer = DurationFor(w);
    }

    float DurationFor(Weather w)
    {
        switch (w)
        {
            case Weather.Clear:     return Random.Range(140f, 300f);
            case Weather.Cloudy:    return Random.Range(100f, 220f);
            case Weather.LightRain: return Random.Range(90f, 200f);
            case Weather.Storm:     return Random.Range(70f, 150f);
            default:                return Random.Range(80f, 180f); // Fog
        }
    }

    Weather PickNext()
    {
        float t = game ? game.timeOfDay : 12f;
        bool dawnOrNight = t < 8f || t > 18.5f;
        // Pesos por estado atual (sem repetir o mesmo).
        float wClear = 0f, wCloudy = 0f, wRain = 0f, wStorm = 0f, wFog = 0f;
        switch (Current)
        {
            case Weather.Clear:
                wCloudy = 0.55f; wRain = 0.22f; wStorm = 0.05f;
                wFog = dawnOrNight ? 0.30f : 0.08f; break;
            case Weather.Cloudy:
                wClear = 0.38f; wRain = 0.34f; wStorm = 0.10f;
                wFog = dawnOrNight ? 0.22f : 0.08f; break;
            case Weather.LightRain:
                wClear = 0.25f; wCloudy = 0.40f; wStorm = 0.20f; wFog = 0.15f; break;
            case Weather.Storm:
                wClear = 0.15f; wCloudy = 0.35f; wRain = 0.40f; wFog = 0.10f; break;
            default: // Fog
                wClear = 0.45f; wCloudy = 0.35f; wRain = 0.20f; break;
        }
        float total = wClear + wCloudy + wRain + wStorm + wFog;
        float r = Random.value * total;
        if ((r -= wClear) < 0f) return Weather.Clear;
        if ((r -= wCloudy) < 0f) return Weather.Cloudy;
        if ((r -= wRain) < 0f) return Weather.LightRain;
        if ((r -= wStorm) < 0f) return Weather.Storm;
        return Weather.Fog;
    }

    void UpdateWeather(float dt)
    {
        if (Input.GetKeyDown(KeyCode.N))
            ForceWeather((Weather)(((int)Current + 1) % 5));

        // Tecla K do FrontierGame alternou raining por fora: respeita.
        if (game && game.raining != lastSetRaining)
        {
            if (game.raining && Current != Weather.LightRain && Current != Weather.Storm)
                ForceWeather(Weather.LightRain);
            else if (!game.raining && (Current == Weather.LightRain || Current == Weather.Storm))
                ForceWeather(Weather.Clear);
            lastSetRaining = game.raining;
        }

        stateTimer -= dt;
        if (stateTimer <= 0f) ForceWeather(PickNext());

        // Suavizacao exponencial rumo ao alvo (transicao ~15-30s, sem salto).
        Params tgt = Table[(int)Current];
        float kRain = 1f - Mathf.Exp(-dt / 6f);
        float kSlow = 1f - Mathf.Exp(-dt / 10f);
        cur.Rain  += (tgt.Rain  - cur.Rain)  * kRain;
        cur.Fog   += (tgt.Fog   - cur.Fog)   * kSlow;
        cur.Cloud += (tgt.Cloud - cur.Cloud) * kSlow;
        cur.Wind  += (tgt.Wind  - cur.Wind)  * kSlow;
        cur.Sun   += (tgt.Sun   - cur.Sun)   * kSlow;
        RainIntensity = cur.Rain;
        WindStrength = cur.Wind;

        // Sincroniza o flag publico com histerese.
        if (game)
        {
            bool shouldRain = lastSetRaining ? cur.Rain > 0.08f : cur.Rain > 0.15f;
            if (game.raining != shouldRain) game.raining = shouldRain;
            lastSetRaining = game.raining;
        }

        // Molhado: sobe rapido na chuva, seca devagar depois.
        float wetTarget = Mathf.Clamp01(cur.Rain * 1.6f);
        float wetRate = wetTarget > Wetness ? dt / 25f : dt / 150f;
        Wetness = Mathf.MoveTowards(Wetness, wetTarget, wetRate);

        // Temperatura simulada: curva diaria (pico ~15h) + efeito do clima.
        float t = game ? game.timeOfDay : 12f;
        float daily = 26f + 5f * Mathf.Sin((t - 9f) / 24f * Mathf.PI * 2f);
        float offset = -2f * cur.Cloud - 3.5f * cur.Rain
                     - (Current == Weather.Fog ? 2f : 0f);
        temperature += (daily + offset - temperature) * (1f - Mathf.Exp(-dt / 20f));
        Temperature = temperature;
    }

    // ========================================================================
    // Loop principal (init escalonada; nada pesado no primeiro frame)
    // ========================================================================
    void Update()
    {
        float dt = Time.deltaTime;
        if (stage == 0)
        {
            pollTimer -= dt;
            if (pollTimer > 0f) return;
            pollTimer = 0.5f;
            game = FrontierGame.I;
            if (game == null) return;
            player = game.player; // pode vir depois; clima/ceu ja andam
            try { InitSky(); } catch (System.Exception e)
            { Debug.LogWarning("FRONTIER_WEATHER_SKY_FAIL " + e.Message); }
            if (game.raining) { Current = Weather.LightRain; lastSetRaining = true; }
            stage = 1; stageTimer = 1f;
            Debug.Log("FRONTIER_WEATHER_ON clima=" + WeatherName);
            return;
        }

        if (player == null && game != null) player = game.player;
        camTimer -= dt;
        if (cam == null && camTimer <= 0f) { cam = Camera.main; camTimer = 1f; }

        UpdateWeather(dt);
        UpdateLightning(dt);

        if (stage == 1)
        {
            stageTimer -= dt;
            if (stageTimer <= 0f)
            {
                // Um passo de FX por frame: texturas/particulas/pocas/
                // estrelas/HUD nao competem mais num frame so da abertura.
                try { InitFxStep(fxStep); } catch (System.Exception e)
                { Debug.LogWarning("FRONTIER_WEATHER_FX_FAIL passo=" + fxStep + " " + e.Message); }
                fxStep++;
                stageTimer = 0f;
                if (fxStep >= 3) { stage = 2; stageTimer = 1f; }
            }
        }
        else if (stage == 2)
        {
            stageTimer -= dt;
            if (stageTimer <= 0f && player != null)
            {
                try { BeginScan(); } catch (System.Exception e)
                { Debug.LogWarning("FRONTIER_WEATHER_SCAN_FAIL " + e.Message); stage = 4; }
            }
        }
        else if (stage == 3) StepScan();

        if (stage >= 2)
        {
            UpdateRainFx(dt);
            UpdateSea(dt);
            UpdateSway();
            UpdateSkyBodies();
            UpdateHud(dt);
        }
        // Se a varredura nao achou palmeiras (mundo ainda construindo),
        // tenta de novo uma vez, sem pressa.
        if (stage == 4 && (swayTr == null || swayTr.Length == 0) && rescanTimer > 0f)
        {
            rescanTimer -= dt;
            if (rescanTimer <= 0f) { try { BeginScan(); } catch { stage = 4; } }
        }
    }

    // Prioridade documentada no cabecalho: roda apos Game e World.
    void LateUpdate()
    {
        if (stage == 0 || game == null) return;
        ApplySkyAndFog();
    }

    // ========================================================================
    // Ceu, ambiente, fog e sol por horario + clima
    // ========================================================================
    void InitSky()
    {
        skyOrig = RenderSettings.skybox;
        if (skyOrig != null)
        {
            skyClone = new Material(skyOrig) { name = "FWx_SkyClone" };
            skyHasExposure = skyClone.HasProperty(IdExposure);
            skyHasAtmo = skyClone.HasProperty(IdAtmo);
            skyHasTint = skyClone.HasProperty(IdSkyTint);
            if (skyHasExposure) skyExposure0 = skyClone.GetFloat(IdExposure);
            if (skyHasAtmo) skyAtmo0 = skyClone.GetFloat(IdAtmo);
            if (skyHasTint) skyTint0 = skyClone.GetColor(IdSkyTint);
            RenderSettings.skybox = skyClone; // clone: nao suja o asset
        }
        ambSky0 = RenderSettings.ambientSkyColor;
        ambEq0 = RenderSettings.ambientEquatorColor;
        ambGnd0 = RenderSettings.ambientGroundColor;
        ambInt0 = RenderSettings.ambientIntensity;
        if (RenderSettings.ambientMode == AmbientMode.Skybox)
            RenderSettings.ambientMode = AmbientMode.Trilight;
    }

    static float DayFactor(float t) =>
        Mathf.Clamp01(Mathf.Sin((t - 6f) / 12f * Mathf.PI));
    static float NightFactor(float t)
    {
        float s = Mathf.Sin((t - 6f) / 12f * Mathf.PI);
        float n = Mathf.Clamp01((0.14f - s) / 0.38f);
        return n * n * (3f - 2f * n);
    }
    static float WarmFactor(float t) // amanhecer/entardecer
    {
        float dawn = Mathf.Exp(-Mathf.Pow((t - 6.6f) / 1.1f, 2f));
        float dusk = Mathf.Exp(-Mathf.Pow((t - 18.3f) / 1.1f, 2f));
        return Mathf.Max(dawn, dusk);
    }

    float FlashValue()
    {
        if (flashT > 0.6f) return 0f;
        float a = Mathf.Exp(-flashT * 16f);
        float b = 0.75f * Mathf.Exp(-Mathf.Pow(flashT - 0.14f, 2f) / 0.0012f);
        return Mathf.Clamp01(a + b);
    }

    void ApplySkyAndFog()
    {
        float t = game.timeOfDay;
        float day = DayFactor(t), night = NightFactor(t), warm = WarmFactor(t);
        float cloud = cur.Cloud, flash = FlashValue();

        // --- fog: max(outros, clima) na densidade; cor a partir da atual ---
        RenderSettings.fog = true;
        float current = RenderSettings.fogDensity;
        RenderSettings.fogDensity = Mathf.Max(current, cur.Fog);
        Color weatherFog = Color.Lerp(
            new Color(0.62f, 0.68f, 0.75f), new Color(0.10f, 0.13f, 0.19f), night);
        if (Current == Weather.Fog)
            weatherFog = Color.Lerp(weatherFog, new Color(0.78f, 0.82f, 0.86f), 0.6f * (1f - night));
        float fogBlend = Mathf.Clamp01(cloud * 0.85f + (Current == Weather.Fog ? 0.35f : 0f));
        RenderSettings.fogColor = Color.Lerp(RenderSettings.fogColor, weatherFog, fogBlend);
        if (flash > 0f)
            RenderSettings.fogColor = Color.Lerp(RenderSettings.fogColor,
                new Color(0.85f, 0.88f, 1f), flash * 0.5f);

        // --- ambiente trilight por horario, abafado pelas nuvens ---
        float ambDim = 1f - 0.38f * cloud;
        Color sky = Color.Lerp(new Color(0.10f, 0.14f, 0.26f), ambSky0, day);
        sky = Color.Lerp(sky, new Color(0.98f, 0.62f, 0.40f), warm * 0.45f);
        Color eq = Color.Lerp(new Color(0.08f, 0.10f, 0.16f), ambEq0, day);
        eq = Color.Lerp(eq, new Color(0.85f, 0.55f, 0.38f), warm * 0.35f);
        Color gnd = Color.Lerp(new Color(0.05f, 0.06f, 0.09f), ambGnd0, day);
        RenderSettings.ambientSkyColor = sky * ambDim;
        RenderSettings.ambientEquatorColor = eq * ambDim;
        RenderSettings.ambientGroundColor = gnd * ambDim;
        RenderSettings.ambientIntensity =
            Mathf.Lerp(0.55f, ambInt0, day) * (1f - 0.25f * cloud) + flash * 1.6f;

        // --- skybox procedural: exposicao/tint por horario + nuvens ---
        if (skyClone != null)
        {
            float exposure = Mathf.Lerp(0.10f, skyExposure0, Mathf.Pow(day, 0.7f));
            exposure *= 1f - 0.55f * cloud;
            exposure += flash * 0.9f;
            if (skyHasExposure) skyClone.SetFloat(IdExposure, exposure);
            if (skyHasAtmo) skyClone.SetFloat(IdAtmo, skyAtmo0 + 1.1f * cloud);
            if (skyHasTint)
            {
                Color tint = Color.Lerp(new Color(0.04f, 0.07f, 0.16f), skyTint0, day);
                tint = Color.Lerp(tint, new Color(0.98f, 0.52f, 0.30f), warm * 0.55f);
                tint = Color.Lerp(tint, new Color(0.42f, 0.46f, 0.52f), cloud * 0.75f);
                skyClone.SetColor(IdSkyTint, tint);
            }
        }

        // --- sol: multiplicador de nuvens + cor quente rasante + clarao ---
        Light sun = game.sun;
        if (sun != null)
        {
            if (!sunColorCached) { sunColor0 = sun.color; sunColorCached = true; }
            sun.intensity = sun.intensity * cur.Sun + flash * 5f;
            Color sc = Color.Lerp(sunColor0, new Color(1f, 0.55f, 0.30f), warm * 0.7f);
            sc = Color.Lerp(sc, new Color(0.75f, 0.80f, 0.88f), cloud * 0.6f);
            sun.color = flash > 0f ? Color.Lerp(sc, Color.white, flash) : sc;
        }

        ApplyWetAsphalt();
        ApplySeaTint(day, cloud);
    }

    // ========================================================================
    // Relampago + clarao (so tempestade)
    // ========================================================================
    void UpdateLightning(float dt)
    {
        flashT += dt;
        if (bolt != null) bolt.enabled = FlashValue() > 0.25f;
        if (Current != Weather.Storm || cur.Rain < 0.65f) return;
        nextStrike -= dt;
        if (nextStrike > 0f) return;
        nextStrike = Random.Range(3.5f, 12f);
        flashT = 0f;
        LastStrikeDistance = Random.Range(70f, 170f);
        if (bolt != null && player != null)
        {
            float ang = Random.Range(0f, Mathf.PI * 2f);
            float dist = LastStrikeDistance;
            Vector3 top = player.position + new Vector3(
                Mathf.Cos(ang) * dist, 95f, Mathf.Sin(ang) * dist);
            Vector3 p = top;
            for (int i = 0; i < boltPts.Length; i++)
            {
                float f = i / (float)(boltPts.Length - 1);
                p = Vector3.Lerp(top, new Vector3(top.x, 0f, top.z), f);
                if (i > 0 && i < boltPts.Length - 1)
                    p += new Vector3(Random.Range(-4f, 4f), 0f, Random.Range(-4f, 4f));
                boltPts[i] = p;
            }
            bolt.SetPositions(boltPts);
        }
    }

    // ========================================================================
    // HUD minimo: temperatura + clima + relogio (sem bloquear toque)
    // ========================================================================
    void InitHud()
    {
        var go = new GameObject("FrontierWeatherHud");
        go.transform.SetParent(transform, false);
        hudCanvas = go.AddComponent<Canvas>();
        hudCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        hudCanvas.sortingOrder = 40;
        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280f, 720f);
        scaler.matchWidthOrHeight = 0.5f;
        var tgo = new GameObject("WeatherText");
        tgo.transform.SetParent(go.transform, false);
        hudText = tgo.AddComponent<Text>();
        hudText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (hudText.font == null)
            hudText.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        hudText.fontSize = 22;
        hudText.alignment = TextAnchor.UpperRight;
        hudText.color = new Color(1f, 1f, 1f, 0.92f);
        hudText.raycastTarget = false;
        var outline = tgo.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.65f);
        outline.effectDistance = new Vector2(1.5f, -1.5f);
        var rt = hudText.rectTransform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 1f);
        rt.anchoredPosition = new Vector2(-18f, -14f);
        rt.sizeDelta = new Vector2(360f, 32f);
        hudCanvas.enabled = false;
    }

    void UpdateHud(float dt)
    {
        if (hudCanvas == null) return;
        bool show = game == null || game.hud == null || game.hud.playing;
        if (hudCanvas.enabled != show) hudCanvas.enabled = show;
        if (!show) return;
        hudTimer -= dt;
        if (hudTimer > 0f) return;
        hudTimer = 0.5f;
        float t = game ? game.timeOfDay : 12f;
        int hh = Mathf.FloorToInt(t) % 24;
        int mm = Mathf.FloorToInt((t - Mathf.Floor(t)) * 60f);
        hudText.text = Mathf.RoundToInt(Temperature) + "°C  " + WeatherName
                     + "  " + hh.ToString("00") + ":" + mm.ToString("00");
    }

    // ========================================================================
    // FX procedurais (estagio 2)
    // ========================================================================
    static Texture2D MakeTexture(int w, int h, System.Func<float, float, float> alpha)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
        var px = new Color[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            px[y * w + x] = new Color(1f, 1f, 1f,
                Mathf.Clamp01(alpha(x / (float)(w - 1), y / (float)(h - 1))));
        tex.SetPixels(px); tex.Apply(false, true);
        return tex;
    }

    static Material UnlitTransparent(Color color, Texture2D tex, int queue)
    {
        Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        Material m;
        if (sh != null)
        {
            m = new Material(sh);
            m.SetFloat("_Surface", 1f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            if (tex != null) m.SetTexture(IdBaseMap, tex);
            m.SetColor(IdBaseColor, color);
        }
        else
        {
            m = new Material(Shader.Find("Sprites/Default")) { color = color };
            if (tex != null) m.mainTexture = tex;
        }
        m.renderQueue = queue;
        return m;
    }

    static void SetMatColor(Material m, Color c)
    {
        if (m == null) return;
        if (m.HasProperty(IdBaseColor)) m.SetColor(IdBaseColor, c);
        else m.color = c;
    }

    // Escala de particulas do preset grafico (1 se performance nao instalou)
    static float ParticleScale()
    {
        var perf = FrontierPerformance.Instance;
        return perf != null ? perf.ParticleScale : 1f;
    }

    ParticleSystem MakeParticles(string name, int cap, Material mat,
        ParticleSystemRenderMode mode)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.maxParticles = cap;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.playOnAwake = false;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.material = mat;
        r.renderMode = mode;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        return ps;
    }

    void InitFxStep(int step)
    {
        if (step == 0) InitRainFx();
        else if (step == 1) InitPuddlesAndBolt();
        else { InitSkyBodies(dotTex); InitHud(); }
    }

    void InitRainFx()
    {
        // --- chuva: riscos esticados ao redor da camera, pool capado ---
        var streak = MakeTexture(8, 64, (x, y) =>
            Mathf.Pow(1f - Mathf.Abs(x - 0.5f) * 2f, 2f) * Mathf.Sin(y * Mathf.PI));
        rainMat = UnlitTransparent(new Color(0.72f, 0.82f, 1f, 0.34f), streak, 3000);
        rainPs = MakeParticles("Rain", 1000, rainMat, ParticleSystemRenderMode.Stretch);
        rainTr = rainPs.transform;
        rainRenderer = rainPs.GetComponent<ParticleSystemRenderer>();
        rainRenderer.enabled = false; // liga so quando chover de verdade
        var rm = rainPs.main;
        rm.startLifetime = 0.85f; rm.startSpeed = 0f; rm.startSize = 0.32f;
        rm.startColor = Color.white; rm.gravityModifier = 0f;
        var rem = rainPs.emission; rem.rateOverTime = 0f;
        var rsh = rainPs.shape;
        rsh.shapeType = ParticleSystemShapeType.Box;
        rsh.scale = new Vector3(46f, 1f, 46f);
        var rvel = rainPs.velocityOverLifetime;
        rvel.enabled = true; rvel.space = ParticleSystemSimulationSpace.World;
        var rr = rainPs.GetComponent<ParticleSystemRenderer>();
        rr.lengthScale = 2.4f; rr.velocityScale = 0.055f;
        rainPs.Play();

        // --- respingos no chao ao redor do jogador ---
        dotTex = MakeTexture(32, 32, (x, y) =>
        {
            float d = Vector2.Distance(new Vector2(x, y), new Vector2(0.5f, 0.5f)) * 2f;
            return Mathf.Pow(Mathf.Clamp01(1f - d), 1.6f);
        });
        splashMat = UnlitTransparent(new Color(0.80f, 0.88f, 1f, 0.5f), dotTex, 3000);
        splashPs = MakeParticles("Splashes", 250, splashMat,
            ParticleSystemRenderMode.Billboard);
        splashTr = splashPs.transform;
        splashRenderer = splashPs.GetComponent<ParticleSystemRenderer>();
        splashRenderer.enabled = false;
        var sm = splashPs.main;
        sm.startLifetime = 0.38f; sm.startSpeed = 0f; sm.startSize = 0.14f;
        sm.startColor = Color.white; sm.gravityModifier = 0f;
        var sem = splashPs.emission; sem.rateOverTime = 0f;
        var ssh = splashPs.shape;
        ssh.shapeType = ParticleSystemShapeType.Box;
        ssh.scale = new Vector3(32f, 0.1f, 32f);
        var svel = splashPs.velocityOverLifetime;
        svel.enabled = true; svel.space = ParticleSystemSimulationSpace.World;
        svel.y = new ParticleSystem.MinMaxCurve(1.1f);
        var scol = splashPs.colorOverLifetime;
        scol.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f),
                    new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0.9f, 0f),
                    new GradientAlphaKey(0f, 1f) });
        scol.color = grad;
        splashPs.Play();
    }

    void InitPuddlesAndBolt()
    {
        // --- pocas falsas: discos translucidos que surgem com o molhado ---
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        puddleMat = lit != null ? new Material(lit)
            : new Material(Shader.Find("Sprites/Default"));
        if (puddleMat.HasProperty("_BaseColor"))
        {
            puddleMat.SetFloat("_Surface", 1f);
            puddleMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            puddleMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            puddleMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            puddleMat.SetFloat("_ZWrite", 0f);
            puddleMat.SetFloat("_Smoothness", 0.95f);
            puddleMat.SetFloat("_Metallic", 0.05f);
            puddleMat.SetColor("_BaseColor", new Color(0.30f, 0.40f, 0.52f, 0f));
        }
        puddleMat.SetOverrideTag("RenderType", "Transparent");
        puddleMat.renderQueue = 2990;
        var disc = MakeDiscMesh(20);
        puddles = new Transform[PuddleCount];
        puddleScale = new float[PuddleCount];
        puddleThresh = new float[PuddleCount];
        for (int i = 0; i < PuddleCount; i++)
        {
            var go = new GameObject("Puddle" + i);
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>(); mf.sharedMesh = disc;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = puddleMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            go.SetActive(false);
            puddles[i] = go.transform;
            puddleScale[i] = Random.Range(1.2f, 3.4f);
            puddleThresh[i] = Random.Range(0f, 0.55f);
        }

        // --- raio (linha quebrada, so aparece no clarao) ---
        var boltGo = new GameObject("LightningBolt");
        boltGo.transform.SetParent(transform, false);
        bolt = boltGo.AddComponent<LineRenderer>();
        bolt.positionCount = boltPts.Length;
        bolt.startWidth = 0.5f; bolt.endWidth = 0.18f;
        bolt.useWorldSpace = true;
        bolt.material = UnlitTransparent(new Color(0.85f, 0.90f, 1f, 0.9f), null, 3100);
        bolt.shadowCastingMode = ShadowCastingMode.Off;
        bolt.enabled = false;
    }

    static Mesh MakeDiscMesh(int seg)
    {
        var verts = new Vector3[seg + 1];
        var tris = new int[seg * 3];
        verts[0] = Vector3.zero;
        for (int i = 0; i < seg; i++)
        {
            float a = i / (float)seg * Mathf.PI * 2f;
            verts[i + 1] = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            tris[i * 3] = 0; tris[i * 3 + 1] = i + 1;
            tris[i * 3 + 2] = (i + 1) % seg + 1;
        }
        var mesh = new Mesh { name = "FWx_Disc" };
        mesh.vertices = verts; mesh.triangles = tris;
        mesh.RecalculateNormals(); mesh.RecalculateBounds();
        return mesh;
    }

    void UpdateRainFx(float dt)
    {
        Vector3 focus = cam != null ? cam.transform.position
                      : player != null ? player.position : Vector3.zero;
        float rain = cur.Rain;
        float pScale = ParticleScale();
        if (rainPs != null)
        {
            bool showRain = rain > 0.02f;
            if (rainRenderer != null && rainRenderer.enabled != showRain)
                rainRenderer.enabled = showRain;
            rainTr.position = new Vector3(focus.x, focus.y + 17f, focus.z);
            var em = rainPs.emission;
            em.rateOverTime = showRain ? 880f * rain * pScale : 0f;
            float gust = 0.7f + 0.6f * Mathf.PerlinNoise(Time.time * 0.12f, 3.7f);
            var vel = rainPs.velocityOverLifetime;
            vel.x = new ParticleSystem.MinMaxCurve(cur.Wind * 7f * gust);
            vel.y = new ParticleSystem.MinMaxCurve(-23f);
            vel.z = new ParticleSystem.MinMaxCurve(cur.Wind * 2.5f * gust);
        }
        if (splashPs != null && player != null)
        {
            bool showSplash = rain > 0.05f;
            if (splashRenderer != null && splashRenderer.enabled != showSplash)
                splashRenderer.enabled = showSplash;
            splashTr.position = new Vector3(
                player.position.x, player.position.y - 0.85f, player.position.z);
            var em = splashPs.emission;
            em.rateOverTime = showSplash ? 190f * rain * pScale : 0f;
        }
        UpdatePuddles(dt);
    }

    float puddleTickTimer;
    void UpdatePuddles(float dt)
    {
        if (puddles == null) return;
        // 4 Hz basta: poca cresce/seca em dezenas de segundos. Antes eram
        // 36 transforms + material reescritos todo frame.
        puddleTickTimer -= dt;
        if (puddleTickTimer > 0f) return;
        puddleTickTimer = 0.25f;
        bool visible = Wetness > 0.04f;
        if (puddleMat != null && puddleMat.HasProperty(IdBaseColor))
        {
            Color c = puddleMat.GetColor(IdBaseColor);
            c.a = 0.52f * Mathf.Clamp01(Wetness * 1.3f);
            puddleMat.SetColor(IdBaseColor, c);
        }
        puddleTimer -= 0.25f;
        bool recycle = puddleTimer <= 0f;
        if (recycle) puddleTimer = 1f;
        int maxShown = Mathf.RoundToInt(PuddleCount * Mathf.Clamp01(ParticleScale()));
        int shown = 0, rayBudget = 4; // teleporte nao dispara 36 raycasts num frame
        for (int i = 0; i < PuddleCount; i++)
        {
            var tr = puddles[i];
            float grow = Mathf.Clamp01(Wetness * 1.5f - puddleThresh[i]);
            bool show = visible && grow > 0.02f && shown < maxShown;
            if (show) shown++;
            if (tr.gameObject.activeSelf != show) tr.gameObject.SetActive(show);
            if (!show) continue;
            float s = puddleScale[i] * grow;
            tr.localScale = new Vector3(s, 1f, s * 0.75f);
            if (recycle && player != null && rayBudget > 0)
            {
                Vector3 d = tr.position - player.position; d.y = 0f;
                if (d.sqrMagnitude > 48f * 48f || tr.position == Vector3.zero)
                { PlacePuddle(tr); rayBudget--; }
            }
        }
    }

    void PlacePuddle(Transform tr)
    {
        float ang = Random.Range(0f, Mathf.PI * 2f);
        float dist = Random.Range(5f, 34f);
        Vector3 p = player.position + new Vector3(
            Mathf.Cos(ang) * dist, 0f, Mathf.Sin(ang) * dist);
        float y = 0.16f;
        int hits = Physics.RaycastNonAlloc(
            new Vector3(p.x, player.position.y + 25f, p.z),
            Vector3.down, rayHits, 60f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.NegativeInfinity;
        for (int i = 0; i < hits; i++)
            if (rayHits[i].point.y < player.position.y + 1.2f
                && rayHits[i].point.y > best)
                best = rayHits[i].point.y;
        if (best > float.NegativeInfinity) y = best + 0.03f;
        tr.position = new Vector3(p.x, y, p.z);
        tr.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
    }

    // ========================================================================
    // Estrelas + lua (domo que segue a camera)
    // ========================================================================
    void InitSkyBodies(Texture2D dot)
    {
        var anchor = new GameObject("SkyAnchor");
        anchor.transform.SetParent(transform, false);
        skyAnchor = anchor.transform;

        starMat = UnlitTransparent(new Color(1f, 1f, 1f, 0f), dot, 2000);
        var go = new GameObject("Stars");
        go.transform.SetParent(skyAnchor, false);
        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.maxParticles = 700;
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        main.playOnAwake = false;
        main.startLifetime = 100000f;
        main.startSpeed = 0f;
        main.startColor = Color.white;
        var em = ps.emission; em.rateOverTime = 0f;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.material = starMat;
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        starRenderer = r;
        starRenderer.enabled = false; // 700 quads nao desenham ao meio-dia
        ps.Play();
        var ep = new ParticleSystem.EmitParams();
        for (int i = 0; i < 700; i++)
        {
            Vector3 dir = Random.onUnitSphere;
            dir.y = Mathf.Abs(dir.y) * 0.92f + 0.06f;
            ep.position = dir.normalized * 420f;
            ep.startSize = Random.Range(0.7f, 1.9f);
            float b = Random.Range(0.55f, 1f);
            ep.startColor = new Color(b, b, b * Random.Range(0.9f, 1.05f), 1f);
            ps.Emit(ep, 1);
        }

        moonMat = UnlitTransparent(new Color(0.92f, 0.95f, 1f, 0.95f), dot, 2000);
        var mgo = GameObject.CreatePrimitive(PrimitiveType.Quad);
        mgo.name = "Moon";
        var col = mgo.GetComponent<Collider>();
        if (col != null) Destroy(col);
        mgo.transform.SetParent(skyAnchor, false);
        mgo.transform.localScale = new Vector3(30f, 30f, 1f);
        moonRenderer = mgo.GetComponent<MeshRenderer>();
        moonRenderer.sharedMaterial = moonMat;
        moonRenderer.shadowCastingMode = ShadowCastingMode.Off;
        moonRenderer.receiveShadows = false;
        moon = mgo.transform;
        moonRenderer.enabled = false;
    }

    void UpdateSkyBodies()
    {
        if (skyAnchor == null || game == null) return;
        Vector3 focus = cam != null ? cam.transform.position
                      : player != null ? player.position : Vector3.zero;
        skyAnchor.position = focus;
        float night = NightFactor(game.timeOfDay);
        float clear = 1f - cur.Cloud * 0.92f;
        float starAlpha = Mathf.Clamp01(night * clear) * 0.95f;
        if (starRenderer != null && starRenderer.enabled != (starAlpha > 0.01f))
            starRenderer.enabled = starAlpha > 0.01f;
        if (starMat != null && starAlpha > 0.01f)
            SetMatColor(starMat, new Color(1f, 1f, 1f, starAlpha));
        if (moon != null)
        {
            // Arco noturno: nasce ~18h no leste (+x), se poe ~6h no oeste.
            float a = (Mathf.Repeat(game.timeOfDay - 18f, 24f)) / 12f * Mathf.PI;
            Vector3 dir = new Vector3(Mathf.Cos(a) * 0.85f,
                Mathf.Sin(a) * 0.72f + 0.10f, -0.42f).normalized;
            moon.localPosition = dir * 415f;
            if (cam != null)
                moon.rotation = Quaternion.LookRotation(
                    moon.position - cam.transform.position);
            bool show = night > 0.04f && clear > 0.12f;
            if (moonRenderer.enabled != show) moonRenderer.enabled = show;
            if (show) SetMatColor(moonMat,
                new Color(0.92f, 0.95f, 1f, 0.95f * night * clear));
        }
    }

    // ========================================================================
    // Varredura escalonada da cena (estradas, palmeiras, mar)
    // ========================================================================
    void BeginScan()
    {
        scanAll = FindObjectsByType<Transform>(FindObjectsSortMode.None);
        scanIdx = 0;
        swayList.Clear();
        roadRenderers.Clear();
        stage = 3;
    }

    void StepScan()
    {
        int budget = 250;
        while (budget-- > 0 && scanIdx < scanAll.Length)
        {
            Transform tr = scanAll[scanIdx++];
            if (tr == null) continue;
            string n = tr.name;
            if (n.StartsWith("Road") || n.StartsWith("CrossRoad")
                || n.StartsWith("InnerRoad"))
            {
                if (roadRenderers.Count < 220)
                {
                    var mr = tr.GetComponent<MeshRenderer>();
                    if (mr != null) roadRenderers.Add(mr);
                }
            }
            else if (n.StartsWith("Frond") || n.StartsWith("Palm")
                     || n.Contains("Tree"))
            {
                if (swayList.Count < 180) swayList.Add(tr);
            }
            else if (n == "Sea" && sea == null)
            {
                sea = tr; seaY0 = tr.position.y;
                seaRenderer = tr.GetComponent<MeshRenderer>();
            }
        }
        if (scanIdx < scanAll.Length) return;
        scanAll = null;
        stage = 4;
        rescanTimer = (swayList.Count == 0 && !rescanned) ? 20f : -1f;
        rescanned = true;
        try { FinishScan(); } catch (System.Exception e)
        { Debug.LogWarning("FRONTIER_WEATHER_FINISH_SCAN_FAIL " + e.Message); }
        Debug.Log("FRONTIER_WEATHER_SCAN estradas=" + roadRenderers.Count
            + " vegetacao=" + swayList.Count + " mar=" + (sea != null));
    }

    void FinishScan()
    {
        // Asfalto: clona o material compartilhado e reaplica nas estradas.
        if (roadRenderers.Count > 0 && roadClone == null)
        {
            roadOrig = roadRenderers[0].sharedMaterial;
            if (roadOrig != null)
            {
                roadClone = new Material(roadOrig) { name = "FWx_AsphaltWet" };
                if (roadClone.HasProperty("_BaseColor"))
                    roadColor0 = roadClone.GetColor("_BaseColor");
                else roadColor0 = roadClone.color;
                if (roadClone.HasProperty("_Smoothness"))
                    roadSmooth0 = roadClone.GetFloat("_Smoothness");
                for (int i = 0; i < roadRenderers.Count; i++)
                    if (roadRenderers[i].sharedMaterial == roadOrig)
                        roadRenderers[i].sharedMaterial = roadClone;
                wetApplied = -1f;
            }
        }
        // Mar: clone p/ tingir por horario/clima sem sujar o asset.
        if (seaRenderer != null && seaClone == null)
        {
            seaOrig = seaRenderer.sharedMaterial;
            if (seaOrig != null)
            {
                seaClone = new Material(seaOrig) { name = "FWx_Sea" };
                seaColor0 = seaClone.HasProperty("_BaseColor")
                    ? seaClone.GetColor("_BaseColor") : seaClone.color;
                seaRenderer.sharedMaterial = seaClone;
            }
            BuildSeaOverlay();
        }
        // Vegetacao: guarda rotacoes-base p/ balanco ao vento.
        swayTr = swayList.ToArray();
        swayBase = new Quaternion[swayTr.Length];
        swayPhase = new float[swayTr.Length];
        swayAmp = new float[swayTr.Length];
        swayPos = new Vector3[swayTr.Length];
        for (int i = 0; i < swayTr.Length; i++)
        {
            swayBase[i] = swayTr[i].localRotation;
            swayPhase[i] = Random.Range(0f, Mathf.PI * 2f);
            swayAmp[i] = swayTr[i].name.StartsWith("Frond") ? 1f : 0.3f;
            swayPos[i] = swayTr[i].position; // vegetacao e estatica: cacheia
        }
    }

    // ========================================================================
    // Asfalto molhado / mar / vento na vegetacao
    // ========================================================================
    void ApplyWetAsphalt()
    {
        if (roadClone == null) return;
        if (Mathf.Abs(Wetness - wetApplied) < 0.01f) return;
        wetApplied = Wetness;
        Color c = roadColor0 * Mathf.Lerp(1f, 0.42f, Wetness);
        c.a = roadColor0.a;
        SetMatColor(roadClone, c);
        if (roadClone.HasProperty("_Smoothness"))
            roadClone.SetFloat("_Smoothness",
                Mathf.Lerp(roadSmooth0, 0.93f, Wetness));
    }

    void BuildSeaOverlay()
    {
        // Veu de ondas sobre o mar (z=-140): faixas procedurais rolando.
        var stripes = MakeTexture(128, 128, (x, y) =>
        {
            float band = Mathf.Pow(0.5f + 0.5f * Mathf.Sin(y * Mathf.PI * 6f), 3f);
            float breaks = 0.55f + 0.45f * Mathf.Sin(x * 37f + y * 11f);
            return band * breaks;
        });
        waveMat = UnlitTransparent(new Color(0.75f, 0.90f, 1f, 0.10f), stripes, 2950);
        waveMat.SetTextureScale(IdBaseMap, new Vector2(18f, 5f));
        var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
        go.name = "SeaWaves";
        var col = go.GetComponent<Collider>();
        if (col != null) Destroy(col);
        go.transform.SetParent(transform, false);
        go.transform.position = new Vector3(0f, 0.02f, -140f);
        go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        go.transform.localScale = new Vector3(600f, 130f, 1f);
        waveOverlay = go.GetComponent<MeshRenderer>();
        waveOverlay.sharedMaterial = waveMat;
        waveOverlay.shadowCastingMode = ShadowCastingMode.Off;
        waveOverlay.receiveShadows = false;

        // Espuma da arrebentacao: 3 faixas avancando p/ a praia (z -76..-68).
        foamBands = new MeshRenderer[3];
        foamMats = new Material[3];
        foamZ = new float[3];
        for (int i = 0; i < 3; i++)
        {
            foamMats[i] = UnlitTransparent(
                new Color(0.95f, 0.98f, 1f, 0.25f), stripes, 2960);
            foamMats[i].SetTextureScale(IdBaseMap, new Vector2(30f, 1f));
            var fgo = GameObject.CreatePrimitive(PrimitiveType.Quad);
            fgo.name = "FoamBand" + i;
            var fcol = fgo.GetComponent<Collider>();
            if (fcol != null) Destroy(fcol);
            fgo.transform.SetParent(transform, false);
            fgo.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            fgo.transform.localScale = new Vector3(520f, 2.6f, 1f);
            foamZ[i] = -76f + i * 3f;
            fgo.transform.position = new Vector3(0f, 0.05f, foamZ[i]);
            foamBands[i] = fgo.GetComponent<MeshRenderer>();
            foamBands[i].sharedMaterial = foamMats[i];
            foamBands[i].shadowCastingMode = ShadowCastingMode.Off;
            foamBands[i].receiveShadows = false;
        }
    }

    void UpdateSea(float dt)
    {
        if (sea == null) return;
        float bob = Mathf.Sin(Time.time * 0.5f) * 0.045f * (0.5f + cur.Wind);
        Vector3 p = sea.position; p.y = seaY0 + bob; sea.position = p;
        bool nearCoast = cam == null || cam.transform.position.z < 60f;
        if (waveOverlay != null)
        {
            if (waveOverlay.enabled != nearCoast) waveOverlay.enabled = nearCoast;
            if (nearCoast && waveMat != null)
            {
                waveOffsetY -= dt * (0.015f + 0.05f * cur.Wind);
                waveMat.SetTextureOffset(IdBaseMap, new Vector2(0f, waveOffsetY));
                SetMatColor(waveMat, new Color(0.75f, 0.90f, 1f,
                    0.08f + 0.16f * cur.Wind + 0.10f * cur.Rain));
            }
        }
        if (foamBands != null)
        {
            float speed = 0.55f + 1.5f * cur.Wind;
            for (int i = 0; i < foamBands.Length; i++)
            {
                if (foamBands[i].enabled != nearCoast)
                    foamBands[i].enabled = nearCoast;
                if (!nearCoast) continue;
                foamZ[i] += dt * speed;
                if (foamZ[i] > -67f) foamZ[i] = -77f;
                Transform tr = foamBands[i].transform;
                tr.position = new Vector3(0f, 0.05f, foamZ[i]);
                float fade = Mathf.Sin((foamZ[i] + 77f) / 10f * Mathf.PI);
                SetMatColor(foamMats[i], new Color(0.95f, 0.98f, 1f,
                    fade * (0.16f + 0.22f * cur.Wind)));
            }
        }
    }

    void ApplySeaTint(float day, float cloud)
    {
        if (seaClone == null) return;
        float f = Mathf.Lerp(0.32f, 1f, day) * (1f - 0.30f * cloud);
        Color c = seaColor0 * f; c.a = seaColor0.a;
        SetMatColor(seaClone, c);
    }

    void UpdateSway()
    {
        if (swayTr == null || swayTr.Length == 0) return;
        Vector3 focus = cam != null ? cam.transform.position
                      : player != null ? player.position : Vector3.zero;
        float gust = cur.Wind * (0.65f + 0.55f *
            Mathf.PerlinNoise(Time.time * 0.18f, 7.3f));
        float time = Time.time;
        // Metade por frame (30 Hz por planta e imperceptivel) e posicao
        // cacheada: antes 180 .position + 180 rotacoes todo frame.
        swayParity ^= 1;
        for (int i = swayParity; i < swayTr.Length; i += 2)
        {
            Transform tr = swayTr[i];
            if (tr == null) continue;
            Vector3 d = swayPos[i] - focus; d.y = 0f;
            if (d.sqrMagnitude > 110f * 110f) continue;
            float s = Mathf.Sin(time * (1.6f + gust * 1.8f) + swayPhase[i]);
            float amp = (0.6f + 3.2f * gust) * swayAmp[i];
            tr.localRotation = swayBase[i] * Quaternion.Euler(
                s * amp, 0f, Mathf.Cos(time * 1.3f + swayPhase[i]) * amp * 0.7f);
        }
    }

    // ========================================================================
    // Restauracao (nao deixar a cena suja)
    // ========================================================================
    void RestoreScene()
    {
        try
        {
            if (skyOrig != null && RenderSettings.skybox == skyClone)
                RenderSettings.skybox = skyOrig;
            RenderSettings.ambientSkyColor = ambSky0;
            RenderSettings.ambientEquatorColor = ambEq0;
            RenderSettings.ambientGroundColor = ambGnd0;
            RenderSettings.ambientIntensity = ambInt0;
            if (game != null && game.sun != null && sunColorCached)
                game.sun.color = sunColor0;
            if (roadOrig != null)
                for (int i = 0; i < roadRenderers.Count; i++)
                    if (roadRenderers[i] != null
                        && roadRenderers[i].sharedMaterial == roadClone)
                        roadRenderers[i].sharedMaterial = roadOrig;
            if (seaRenderer != null && seaOrig != null
                && seaRenderer.sharedMaterial == seaClone)
                seaRenderer.sharedMaterial = seaOrig;
            if (swayTr != null)
                for (int i = 0; i < swayTr.Length; i++)
                    if (swayTr[i] != null) swayTr[i].localRotation = swayBase[i];
        }
        catch { /* destruicao nunca deve lancar */ }
    }
}
