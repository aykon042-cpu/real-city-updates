using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// =====================================================================
// PROJECT FRONTIER — DIREÇÃO DE ARTE, ILUMINAÇÃO E PBR (FrontierArt)
//
// Autoinstalável e idempotente (AfterSceneLoad). Aguarda
// FrontierGame.I / hud / player / sun (timeout de 15 s: segue com o que
// houver). Init LEVE e ESCALONADA em estágios por frame (volume ->
// varredura de renderers em fatias -> materiais -> discos/blobs), tudo
// em try/catch: arte nunca derruba o jogo. Nenhuma textura grande nova:
// só um gradiente radial 64x64 gerado por código, reusado por todos os
// efeitos falsos (glow no chão, blob shadow, brilho do mar).
//
// O QUE FAZ
//  1) Gradação cinematográfica por horário via Volume global da cena.
//     O VolumeProfile original é CLONADO em runtime (deep clone dos
//     componentes) e só o clone é editado — o asset
//     Assets/Settings/RealCityVolume.asset nunca é sujado. Chaves:
//       00h noite azulada  exp 0.18 sat 10 con 12 temp -24 filtro azul
//                          bloom 0.55/thr 0.85 vinheta 0.32 grão 0.09
//       06:30 amanhecer    exp 0.48 sat 20 con  8 temp +20 dourado
//       08h manhã          exp 0.58 sat 16 con  6 temp  +6
//       12:30 meio-dia     exp 0.60 sat 14 con  6 temp   0 (base atual)
//       16:30 tarde        exp 0.58 sat 16 con  7 temp  +8
//       18:20 entardecer   exp 0.50 sat 22 con  9 temp +26 quente
//       19:20 crepúsculo   exp 0.32 sat 14 con 11 temp -10 azul/roxo
//       20:30 noite        (igual 00h; neon valorizado pelo bloom)
//     Chuva modula: exp -0.12, sat -10, con +2, temp -6, bloom +0.10.
//     Transições suaves (lerp ~1,5/s): pulo de horário (tecla L) vira
//     um glide de ~1 s, sem pop. Tonemapping ACES é preservado.
//  2) Sol complementar ao FrontierGame: NÃO mexe na rotação (quem gira
//     é o jogo) e NÃO substitui a intensidade — em LateUpdate multiplica
//     a intensidade que o jogo acabou de fixar por 0.92..1.06 conforme a
//     hora e colore a luz (dourada no amanhecer/entardecer, branca ao
//     meio-dia, azul-luar à noite). shadowStrength sobe do 0.15 lavado
//     do Bootstrap p/ 0.50 de dia / 0.32 golden / 0.20 à noite.
//  3) PBR dos materiais EXISTENTES, classificados por nome do material
//     (FW_* do FrontierWorld), nome do objeto (Roof/Warehouse/
//     Container/Barn/Road/Sea... do Bootstrap, cujos materiais se
//     chamam MatN) e heurística de cor/smoothness. Valores:
//       vidro/janela  smooth 0.85 metal 0.00   metal escuro 0.45/0.90
//       galpão/silo   smooth 0.50 metal 0.55   contêiner    0.50/0.25
//       madeira       smooth 0.28 metal 0.00   celeiro      0.35/0.00
//       telhado       smooth 0.30 metal 0.05   pintura carro 0.92/0.40
//       pneu          smooth 0.25 metal 0.00   cromo        0.90/1.00
//       fachada       smooth 0.32 metal 0.05   vegetação    0.12/0.00
//       pedra 0.10/0  areia 0.18/0  terra 0.12/0  feno 0.15/0
//     Normal maps: Assets/Textures tem *_nor.jpg p/ asfalto, fachadas
//     (facade_real_0..3), calçada, areia, carro, personagem, banco e
//     poste — mas NÃO estão em Resources, então não são carregáveis em
//     runtime sem importar nada. Aqui só normalizamos o que já está no
//     material: se _BumpMap já existe, garante keyword _NORMALMAP e
//     _BumpScale 0.85. (O Bootstrap já aplica normal em asfalto/
//     calçada/areia; fachada ele exclui de propósito — respeitado.)
//     Asfalto/calçada ficam "molhados" na chuva: smoothness
//     0.38->0.78 / 0.30->0.60 e albedo x0.82, com wetness suave
//     (molha em ~4 s, seca em ~20 s) p/ refletir neon/poste.
//  4) Reflexos falsos baratos: discos translúcidos aditivos no chão
//     sob postes (FW_LampGlow) e letreiros neon (FW_Neon*/SignGlow),
//     agrupados em grade de 6 m, teto de 110 discos, 4 materiais
//     compartilhados por cor. Opacidade por noite/chuva.
//  5) Blob shadows: pool de 28 quads com gradiente radial que seguem
//     jogador, carro do jogador, trânsito, polícia, NPCs e animais
//     próximos (<70 m), ancorados no chão por raycast escalonado.
//     Complementam a sombra direcional (e seguram o contato quando o
//     preset de Performance desliga sombras).
//  6) Mar: material do objeto "Sea" é clonado (não afeta outros usos)
//     e ganha cor/emissão por horário + faixa de brilho translúcida
//     (glitter) sobre a água ao amanhecer/entardecer.
//
// TECLA: F7 alterna a GRADAÇÃO (Volume + cor/intensidade do sol)
// ligada/desligada p/ comparação A/B. PBR/discos/blobs permanecem.
// Tudo é reversível: valores originais dos materiais são guardados e
// restaurados no OnDestroy; desligar o F7 devolve o profile original.
//
// AUDITORIA 2026-12-23 (screenshot escuro/sem textura): causas no meu
// escopo eram (a) exposição baixa + vinheta/grão + shadowStrength 0.50
// esmagando a sombra, (b) tiling FIXO do Bootstrap esticado em prédio
// alto (2,2x em 42 m) e rua longa (6x em 210/330 m) — a textura vira
// borrão sem detalhe, (c) emissão de fachada constante 0,55 de dia
// achatando o sombreamento, (d) metallic em fachada/telhado/pintura
// sem reflection probe escurecendo o difuso, (e) albedo HDR 2,3 do
// asfalto estourando no ACES e achatando o contraste da textura.
// Correções: chaves +~0,15 EV e sombra mais leve, lift de sombras
// (ShadowsMidtonesHighlights), clones de material por faixa de tamanho
// com tiling em metros reais (teto 72 clones), emissão de fachada só
// à noite, aniso 6 + mipBias -0,6 nas texturas de chão/fachada e teto
// de albedo HDR preservando o tom. Tudo reversível no OnDestroy.
//
// NÃO MEXE em: fog, céu/clima (FrontierWeather/World), presets/
// renderScale/sombras on-off (FrontierPerformance), emissão de
// neon/janelas (FrontierWorld), rotação do sol (FrontierGame).
// =====================================================================
public class FrontierArt : MonoBehaviour
{
    public static FrontierArt Instance { get; private set; }
    public bool GradingEnabled { get; private set; } = true;

    static bool installed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (installed) return;
        try
        {
            if (FindFirstObjectByType<FrontierArt>() != null)
            { installed = true; return; }
            installed = true;
            var go = new GameObject("FrontierArt");
            DontDestroyOnLoad(go);
            go.AddComponent<FrontierArt>();
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ART_INSTALL_FAIL " + e.Message); }
    }

    void OnDestroy()
    {
        installed = false;
        if (Instance == this) Instance = null;
        try { RestoreAll(); } catch { /* nunca travar o fechamento */ }
        if (fxRoot != null) Destroy(fxRoot.gameObject);
    }

    // -----------------------------------------------------------------
    // Gradação: chaves por horário (interpolação circular 0..24h)
    // -----------------------------------------------------------------
    struct GradeKey
    {
        public float hour, exposure, saturation, contrast, temperature, tint;
        public Color filter;
        public float bloom, bloomThreshold, vignette, grain;
        public Color sunColor;
        public float sunFactor, shadowStrength;
    }

    static readonly GradeKey[] Keys =
    {
        // noite azulada legível (não é mais um buraco preto): neon pelo bloom
        new GradeKey { hour = 0f,    exposure = 0.34f, saturation = 12f, contrast = 8f,
            temperature = -20f, tint = 2f,  filter = new Color(0.86f, 0.94f, 1.10f),
            bloom = 0.50f, bloomThreshold = 0.90f, vignette = 0.26f, grain = 0.05f,
            sunColor = new Color(0.50f, 0.62f, 0.90f), sunFactor = 1.00f, shadowStrength = 0.16f },
        new GradeKey { hour = 5f,    exposure = 0.34f, saturation = 12f, contrast = 8f,
            temperature = -20f, tint = 2f,  filter = new Color(0.86f, 0.94f, 1.10f),
            bloom = 0.50f, bloomThreshold = 0.90f, vignette = 0.26f, grain = 0.05f,
            sunColor = new Color(0.50f, 0.62f, 0.90f), sunFactor = 1.00f, shadowStrength = 0.16f },
        // amanhecer dourado
        new GradeKey { hour = 6.5f,  exposure = 0.64f, saturation = 24f, contrast = 6f,
            temperature = 18f, tint = 4f,   filter = new Color(1.07f, 0.99f, 0.88f),
            bloom = 0.34f, bloomThreshold = 1.05f, vignette = 0.20f, grain = 0.03f,
            sunColor = new Color(1f, 0.66f, 0.42f), sunFactor = 1.02f, shadowStrength = 0.30f },
        new GradeKey { hour = 8f,    exposure = 0.74f, saturation = 20f, contrast = 4f,
            temperature = 5f, tint = 0f,    filter = new Color(1.02f, 1f, 0.97f),
            bloom = 0.24f, bloomThreshold = 1.15f, vignette = 0.16f, grain = 0.02f,
            sunColor = new Color(1f, 0.88f, 0.72f), sunFactor = 1.08f, shadowStrength = 0.40f },
        // meio-dia limpo e claro (base antiga 0.60 lia escura no aparelho)
        new GradeKey { hour = 12.5f, exposure = 0.76f, saturation = 18f, contrast = 4f,
            temperature = 0f, tint = 0f,    filter = Color.white,
            bloom = 0.22f, bloomThreshold = 1.18f, vignette = 0.16f, grain = 0.02f,
            sunColor = new Color(1f, 0.97f, 0.92f), sunFactor = 1.10f, shadowStrength = 0.42f },
        new GradeKey { hour = 16.5f, exposure = 0.74f, saturation = 20f, contrast = 5f,
            temperature = 7f, tint = 1f,    filter = new Color(1.03f, 0.99f, 0.94f),
            bloom = 0.24f, bloomThreshold = 1.12f, vignette = 0.17f, grain = 0.02f,
            sunColor = new Color(1f, 0.86f, 0.66f), sunFactor = 1.08f, shadowStrength = 0.40f },
        // entardecer quente (golden hour)
        new GradeKey { hour = 18.3f, exposure = 0.64f, saturation = 26f, contrast = 7f,
            temperature = 24f, tint = 6f,   filter = new Color(1.09f, 0.96f, 0.83f),
            bloom = 0.38f, bloomThreshold = 1.02f, vignette = 0.21f, grain = 0.03f,
            sunColor = new Color(1f, 0.58f, 0.34f), sunFactor = 1.04f, shadowStrength = 0.28f },
        // crepúsculo azul/roxo
        new GradeKey { hour = 19.3f, exposure = 0.46f, saturation = 18f, contrast = 9f,
            temperature = -8f, tint = 5f,  filter = new Color(0.92f, 0.94f, 1.08f),
            bloom = 0.46f, bloomThreshold = 0.94f, vignette = 0.24f, grain = 0.04f,
            sunColor = new Color(0.88f, 0.52f, 0.52f), sunFactor = 0.98f, shadowStrength = 0.20f },
        new GradeKey { hour = 20.5f, exposure = 0.34f, saturation = 12f, contrast = 8f,
            temperature = -20f, tint = 2f,  filter = new Color(0.86f, 0.94f, 1.10f),
            bloom = 0.50f, bloomThreshold = 0.90f, vignette = 0.26f, grain = 0.05f,
            sunColor = new Color(0.50f, 0.62f, 0.90f), sunFactor = 1.00f, shadowStrength = 0.16f },
        new GradeKey { hour = 24f,   exposure = 0.34f, saturation = 12f, contrast = 8f,
            temperature = -20f, tint = 2f,  filter = new Color(0.86f, 0.94f, 1.10f),
            bloom = 0.50f, bloomThreshold = 0.90f, vignette = 0.26f, grain = 0.05f,
            sunColor = new Color(0.50f, 0.62f, 0.90f), sunFactor = 1.00f, shadowStrength = 0.16f },
    };

    static GradeKey SampleKeys(float hour)
    {
        hour = Mathf.Repeat(hour, 24f);
        for (int i = 0; i < Keys.Length - 1; i++)
        {
            var a = Keys[i]; var b = Keys[i + 1];
            if (hour < a.hour || hour > b.hour) continue;
            float t = Mathf.InverseLerp(a.hour, b.hour, hour);
            t = t * t * (3f - 2f * t); // smoothstep: sem quina nas chaves
            return new GradeKey
            {
                hour = hour,
                exposure = Mathf.Lerp(a.exposure, b.exposure, t),
                saturation = Mathf.Lerp(a.saturation, b.saturation, t),
                contrast = Mathf.Lerp(a.contrast, b.contrast, t),
                temperature = Mathf.Lerp(a.temperature, b.temperature, t),
                tint = Mathf.Lerp(a.tint, b.tint, t),
                filter = Color.Lerp(a.filter, b.filter, t),
                bloom = Mathf.Lerp(a.bloom, b.bloom, t),
                bloomThreshold = Mathf.Lerp(a.bloomThreshold, b.bloomThreshold, t),
                vignette = Mathf.Lerp(a.vignette, b.vignette, t),
                grain = Mathf.Lerp(a.grain, b.grain, t),
                sunColor = Color.Lerp(a.sunColor, b.sunColor, t),
                sunFactor = Mathf.Lerp(a.sunFactor, b.sunFactor, t),
                shadowStrength = Mathf.Lerp(a.shadowStrength, b.shadowStrength, t),
            };
        }
        return Keys[0];
    }

    // -----------------------------------------------------------------
    // Estado / init escalonada
    // -----------------------------------------------------------------
    int stage;                 // 0 espera jogo, 1 volume, 2 varredura,
                               // 3 materiais, 4 efeitos, 5 pronto
    float stageTimer, waitTimer, rescanTimer = 60f, actorTimer;
    bool warnedStage;
    Renderer[] scanList;
    int scanIndex;
    readonly HashSet<Material> processedMats = new HashSet<Material>();

    Volume volume;
    VolumeProfile clonedProfile;
    ColorAdjustments colorAdj;
    WhiteBalance whiteBal;
    Bloom bloomFx;
    Vignette vignetteFx;
    FilmGrain grainFx;
    ShadowsMidtonesHighlights smhFx;
    bool volumeReady, ownVolume;
    float volumeSearchTimer;
    Color originalSunColor = new Color(1f, 0.92f, 0.8f);
    float originalShadowStrength = 0.15f;
    bool sunCaptured;

    // valores de gradação correntes (suavizados)
    GradeKey current;
    bool currentInit;
    float wetness;             // 0 seco .. 1 encharcado (chuva)
    float rainSmooth;
    float toastTimer;
    string toastText = "";

    void Awake() { Instance = this; }

    void Update()
    {
        try
        {
            if (Input.GetKeyDown(KeyCode.F7)) ToggleGrading();
            if (toastTimer > 0f) toastTimer -= Time.deltaTime;
            StepInit();
            if (stage >= 5)
            {
                rescanTimer -= Time.deltaTime;
                if (rescanTimer <= 0f) { rescanTimer = 60f; BeginRescan(); }
                actorTimer -= Time.deltaTime;
                if (actorTimer <= 0f) { actorTimer = 2.5f; RefreshActors(); }
            }
            TickArt(Time.deltaTime);
        }
        catch (Exception e)
        {
            if (!warnedStage)
            { warnedStage = true; Debug.LogWarning("FRONTIER_ART_TICK_FAIL " + e.Message); }
        }
    }

    void StepInit()
    {
        stageTimer += Time.deltaTime;
        switch (stage)
        {
            case 0: // aguarda FrontierGame.I/hud/player/sun (timeout 15 s)
                var g = FrontierGame.I;
                waitTimer += Time.deltaTime;
                if ((g != null && g.hud != null && g.player != null && g.sun != null)
                    || waitTimer > 15f)
                { stage = 1; stageTimer = 0f; }
                break;
            case 1:
                if (SetupVolume() || stageTimer > 8f) { stage = 2; stageTimer = 0f; }
                break;
            case 2:
                if (scanList == null) BeginScan();
                if (ProcessScanChunk(250)) { stage = 3; stageTimer = 0f; }
                break;
            case 3:
                ApplyMaterialProfiles();
                stage = 4; stageTimer = 0f;
                break;
            case 4:
                BuildEffects();
                stage = 5;
                Debug.Log("FRONTIER_ART_OK volume=" + (volumeReady ? (ownVolume ? "proprio" : "cena") : "nenhum")
                    + " materiais=" + processedMats.Count
                    + " discos=" + glowDiscs.Count + " blobs=" + blobs.Count
                    + " tilingClones=" + tileClones.Count
                    + " facadeEmission=" + facadeEmissionMats.Count);
                break;
        }
    }

    void BeginRescan()
    {
        // Props/atores que nascem depois (interiores, frota tardia):
        // revarre em fatias e só trata material/disco ainda não vistos.
        try { if (stage >= 5 && scanList == null) { stage = 2; } }
        catch { }
    }

    // -----------------------------------------------------------------
    // Volume: clona o profile da cena (deep clone) p/ não sujar o asset
    // -----------------------------------------------------------------
    bool SetupVolume()
    {
        try
        {
            if (volumeReady) return true;
            volumeSearchTimer -= Time.deltaTime;
            if (volumeSearchTimer > 0f && stageTimer < 6f) return false;
            volumeSearchTimer = 0.5f;
            Volume found = null;
            foreach (var v in FindObjectsByType<Volume>(FindObjectsSortMode.None))
            {
                if (v == null || !v.isGlobal) continue;
                if (v.sharedProfile != null) { found = v; break; }
                if (found == null) found = v;
            }
            if (found == null)
            {
                // Sem volume na cena após a espera: cria um próprio com a
                // mesma base do Bootstrap (ACES/0.6/14/6/bloom/vinheta).
                if (stageTimer < 6f) return false;
                var go = new GameObject("FrontierArtVolume");
                go.transform.SetParent(transform, false);
                found = go.AddComponent<Volume>();
                found.isGlobal = true;
                found.priority = 0f;
                ownVolume = true;
            }
            volume = found;
            clonedProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            clonedProfile.name = "FrontierArtProfile (runtime)";
            clonedProfile.hideFlags = HideFlags.DontSave;
            if (volume.sharedProfile != null)
            {
                foreach (var comp in volume.sharedProfile.components)
                {
                    if (comp == null) continue;
                    var copy = Instantiate(comp);
                    copy.hideFlags = HideFlags.DontSave;
                    clonedProfile.components.Add(copy);
                }
            }
            colorAdj = GetOrAdd<ColorAdjustments>();
            whiteBal = GetOrAdd<WhiteBalance>();
            bloomFx = GetOrAdd<Bloom>();
            vignetteFx = GetOrAdd<Vignette>();
            grainFx = GetOrAdd<FilmGrain>();
            smhFx = GetOrAdd<ShadowsMidtonesHighlights>();
            var tm = GetOrAdd<Tonemapping>();
            tm.mode.Override(TonemappingMode.ACES);
            if (GradingEnabled) volume.profile = clonedProfile;
            volumeReady = true;
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning("FRONTIER_ART_VOLUME_FAIL " + e.Message);
            volumeReady = false;
            return true; // não trava o resto da arte
        }
    }

    T GetOrAdd<T>() where T : VolumeComponent
    {
        if (clonedProfile.TryGet<T>(out var existing) && existing != null)
            return existing;
        return clonedProfile.Add<T>();
    }

    public void ToggleGrading()
    {
        try
        {
            GradingEnabled = !GradingEnabled;
            if (volume != null && clonedProfile != null)
                volume.profile = GradingEnabled ? clonedProfile : null;
            if (!GradingEnabled) RestoreSun();
            toastText = GradingEnabled
                ? "ARTE: gradacao LIGADA (F7)"
                : "ARTE: gradacao DESLIGADA (F7)";
            toastTimer = 2.5f;
            Debug.Log("FRONTIER_ART_GRADING " + (GradingEnabled ? "on" : "off"));
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ART_F7_FAIL " + e.Message); }
    }

    void RestoreSun()
    {
        var g = FrontierGame.I;
        if (g != null && g.sun != null && sunCaptured)
        {
            g.sun.color = originalSunColor;
            g.sun.shadowStrength = originalShadowStrength;
        }
    }

    void RestoreAll()
    {
        if (volume != null && !ownVolume) volume.profile = null;
        RestoreSun();
        foreach (var kv in originalMats)
        {
            var m = kv.Key; var o = kv.Value;
            if (m == null) continue;
            if (o.hasSmoothness && m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", o.smoothness);
            if (o.hasMetallic && m.HasProperty("_Metallic")) m.SetFloat("_Metallic", o.metallic);
            if (o.hasBumpScale && m.HasProperty("_BumpScale")) m.SetFloat("_BumpScale", o.bumpScale);
            if (o.hasBaseColor && m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", o.baseColor);
            if (o.hasEmission && m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", o.emissionColor);
        }
        foreach (var t in tileRestore)
        {
            if (t.renderer == null) continue;
            var arr = t.renderer.sharedMaterials;
            if (t.slot >= 0 && t.slot < arr.Length)
            { arr[t.slot] = t.original; t.renderer.sharedMaterials = arr; }
        }
        foreach (var kv in texOriginals)
            if (kv.Key != null)
            { kv.Key.anisoLevel = kv.Value.aniso; kv.Key.mipMapBias = kv.Value.bias; }
        foreach (var c in tileClones.Values)
            if (c != null) Destroy(c);
        if (seaRenderer != null && seaOriginalMat != null)
            seaRenderer.sharedMaterial = seaOriginalMat;
    }

    // -----------------------------------------------------------------
    // Tick: gradação + chuva/wetness + mar + discos + blobs
    // -----------------------------------------------------------------
    void TickArt(float dt)
    {
        var g = FrontierGame.I;
        if (g == null) return;
        float hour = g.timeOfDay;
        rainSmooth = Mathf.MoveTowards(rainSmooth, g.raining ? 1f : 0f, dt * 0.5f);
        wetness = Mathf.MoveTowards(wetness, g.raining ? 1f : 0f,
            dt * (g.raining ? 0.25f : 0.05f));

        var target = SampleKeys(hour);
        // Chuva: fecha a luz, dessatura e acende o bloom do neon molhado.
        target.exposure -= 0.08f * rainSmooth;
        target.saturation -= 8f * rainSmooth;
        target.contrast += 2f * rainSmooth;
        target.temperature -= 6f * rainSmooth;
        target.bloom += 0.10f * rainSmooth;
        target.vignette += 0.03f * rainSmooth;

        if (!currentInit) { current = target; currentInit = true; }
        float k = 1f - Mathf.Exp(-1.5f * dt);
        current.exposure = Mathf.Lerp(current.exposure, target.exposure, k);
        current.saturation = Mathf.Lerp(current.saturation, target.saturation, k);
        current.contrast = Mathf.Lerp(current.contrast, target.contrast, k);
        current.temperature = Mathf.Lerp(current.temperature, target.temperature, k);
        current.tint = Mathf.Lerp(current.tint, target.tint, k);
        current.filter = Color.Lerp(current.filter, target.filter, k);
        current.bloom = Mathf.Lerp(current.bloom, target.bloom, k);
        current.bloomThreshold = Mathf.Lerp(current.bloomThreshold, target.bloomThreshold, k);
        current.vignette = Mathf.Lerp(current.vignette, target.vignette, k);
        current.grain = Mathf.Lerp(current.grain, target.grain, k);
        current.sunColor = Color.Lerp(current.sunColor, target.sunColor, k);
        current.sunFactor = Mathf.Lerp(current.sunFactor, target.sunFactor, k);
        current.shadowStrength = Mathf.Lerp(current.shadowStrength, target.shadowStrength, k);

        if (GradingEnabled && volumeReady)
        {
            if (colorAdj != null)
            {
                colorAdj.postExposure.Override(current.exposure);
                colorAdj.saturation.Override(current.saturation);
                colorAdj.contrast.Override(current.contrast);
                colorAdj.colorFilter.Override(current.filter);
            }
            if (whiteBal != null)
            {
                whiteBal.temperature.Override(current.temperature);
                whiteBal.tint.Override(current.tint);
            }
            if (bloomFx != null)
            {
                bloomFx.intensity.Override(current.bloom);
                bloomFx.threshold.Override(current.bloomThreshold);
                bloomFx.scatter.Override(0.65f);
            }
            if (vignetteFx != null)
            {
                vignetteFx.intensity.Override(current.vignette);
                vignetteFx.smoothness.Override(0.45f);
                vignetteFx.color.Override(Color.black);
            }
            if (grainFx != null)
            {
                grainFx.intensity.Override(current.grain);
                grainFx.response.Override(0.8f);
            }
            if (smhFx != null)
            {
                // Lift de sombras (azul-teal frio) + highlights domados:
                // fachada na sombra continua lendo textura em vez de
                // virar silhueta preta; à noite o lift recua p/ não lavar.
                float nightSmh = NightFactor(hour);
                smhFx.active = true;
                smhFx.shadows.Override(new Vector4(0.97f, 1.00f, 1.05f,
                    Mathf.Lerp(0.055f, 0.020f, nightSmh)));
                smhFx.midtones.Override(new Vector4(1.01f, 1.00f, 0.99f, 0.010f));
                smhFx.highlights.Override(new Vector4(1.00f, 0.99f, 0.97f, -0.020f));
                smhFx.shadowsStart.Override(0f);
                smhFx.shadowsEnd.Override(0.55f);
                smhFx.highlightsStart.Override(0.55f);
                smhFx.highlightsEnd.Override(1f);
            }
        }

        UpdateWetMaterials();
        UpdateFacadeEmission(hour);
        UpdateSea(hour);
        UpdateGlowDiscs(hour);
        UpdateBlobs(hour);
    }

    // Sol: roda DEPOIS do FrontierGame.Update (que fixa rotação e
    // intensidade absoluta). Só modula cor/fator/sombra — se o Weather
    // também escrever no sol em LateUpdate, quem rodar por último vence
    // naquele frame; o fator é pequeno (0.92..1.06) p/ não brigar.
    void LateUpdate()
    {
        try
        {
            var g = FrontierGame.I;
            if (g == null || g.sun == null || !currentInit) return;
            if (!sunCaptured)
            {
                originalSunColor = g.sun.color;
                originalShadowStrength = g.sun.shadowStrength;
                sunCaptured = true;
            }
            if (!GradingEnabled) return;
            g.sun.color = current.sunColor;
            g.sun.intensity *= current.sunFactor * (g.raining ? 0.96f : 1f);
            g.sun.shadowStrength = current.shadowStrength;
        }
        catch { /* sol é do jogo; arte nunca quebra o frame */ }
    }

    static float NightFactor(float hour)
    {
        float day = Mathf.Clamp01(Mathf.Sin((hour - 6f) / 12f * Mathf.PI) * 1.7f);
        return 1f - day;
    }

    static float GoldenFactor(float hour)
    {
        float dawn = Mathf.Exp(-Mathf.Pow((hour - 6.6f) / 0.95f, 2f));
        float dusk = Mathf.Exp(-Mathf.Pow((hour - 18.3f) / 0.95f, 2f));
        return Mathf.Clamp01(Mathf.Max(dawn, dusk));
    }

    void OnGUI()
    {
        if (toastTimer <= 0f) return;
        var style = new GUIStyle(GUI.skin.label)
        { fontSize = 26, fontStyle = FontStyle.Bold };
        GUI.color = new Color(0f, 0f, 0f, 0.55f);
        GUI.Label(new Rect(22f, 22f, 700f, 40f), toastText, style);
        GUI.color = Color.white;
        GUI.Label(new Rect(20f, 20f, 700f, 40f), toastText, style);
        GUI.color = Color.white;
    }

    // -----------------------------------------------------------------
    // PBR: varredura em fatias + classificação + aplicação
    // -----------------------------------------------------------------
    enum MatCat
    {
        Generic, Glass, EmissiveWindow, Emissive, MetalDark, MetalShed,
        PaintedMetal, Chrome, Tire, Wood, WoodDark, BarnWood, Roof,
        Facade, Asphalt, Sidewalk, Sand, Dirt, Vegetation, Rock, Hay,
        Water, CarPaint, Painted, Textured
    }

    struct MatOriginal
    {
        public bool hasSmoothness, hasMetallic, hasBumpScale, hasBaseColor, hasEmission;
        public float smoothness, metallic, bumpScale;
        public Color baseColor;   // valor de fábrica (p/ restaurar)
        public Color dryColor;    // albedo seco já corrigido (p/ o wet)
        public Color emissionColor;
    }

    // Correção de tiling por tamanho real do objeto (ver cabeçalho).
    struct TileFix
    {
        public Renderer renderer; public int slot;
        public Material mat; public MatCat cat; public Vector3 scale;
    }
    readonly List<TileFix> tileFixes = new List<TileFix>();
    readonly HashSet<long> tileFixSeen = new HashSet<long>();
    readonly Dictionary<string, Material> tileClones = new Dictionary<string, Material>();
    readonly List<(Renderer renderer, int slot, Material original)> tileRestore =
        new List<(Renderer, int, Material)>();
    readonly List<Material> facadeEmissionMats = new List<Material>();
    readonly Dictionary<Texture, (int aniso, float bias)> texOriginals =
        new Dictionary<Texture, (int, float)>();

    readonly Dictionary<Material, MatOriginal> originalMats =
        new Dictionary<Material, MatOriginal>();
    readonly Dictionary<Material, MatCat> matCategory =
        new Dictionary<Material, MatCat>();
    readonly HashSet<Material> matConflict = new HashSet<Material>();
    readonly List<Material> wetAsphalt = new List<Material>();
    readonly List<Material> wetSidewalk = new List<Material>();

    Renderer seaRenderer;
    Material seaOriginalMat, seaMat;
    Transform seaTransform;

    struct GlowSpot { public Vector3 pos; public int colorClass; public float size; }
    readonly List<GlowSpot> glowSpots = new List<GlowSpot>();
    readonly HashSet<long> glowCells = new HashSet<long>();

    void BeginScan()
    {
        try
        {
            scanList = FindObjectsByType<Renderer>(FindObjectsSortMode.None);
            scanIndex = 0;
        }
        catch (Exception e)
        {
            Debug.LogWarning("FRONTIER_ART_SCAN_FAIL " + e.Message);
            scanList = new Renderer[0];
        }
    }

    // Processa até `budget` renderers; true quando a varredura acabou.
    bool ProcessScanChunk(int budget)
    {
        if (scanList == null) return true;
        int end = Mathf.Min(scanList.Length, scanIndex + budget);
        for (; scanIndex < end; scanIndex++)
        {
            try { ScanRenderer(scanList[scanIndex]); }
            catch { /* um renderer estranho não para a varredura */ }
        }
        if (scanIndex >= scanList.Length) { scanList = null; return true; }
        return false;
    }

    void ScanRenderer(Renderer r)
    {
        if (r == null) return;
        if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) return;
        string obj = r.gameObject.name;
        if (obj.StartsWith("FA_")) return; // nossos próprios efeitos
        var mats = r.sharedMaterials;
        if (mats == null) return;
        for (int slot = 0; slot < mats.Length; slot++)
        {
            var m = mats[slot];
            if (m == null || m.shader == null) continue;
            string mn = m.name;
            if (mn.StartsWith("FA_")) continue;
            NoteGlowSpot(r, mn);
            var cat = Classify(mn, obj, m);
            NoteTileFix(r, slot, m, cat);
            if (obj == "Sea" && seaRenderer == null)
            { seaRenderer = r; seaTransform = r.transform; }
            // Material já tratado numa varredura anterior: o renderer
            // novo ainda ganha tiling acima, mas o PBR não é refeito.
            if (processedMats.Contains(m)) continue;
            if (matCategory.TryGetValue(m, out var prev))
            {
                if (prev != cat && prev != MatCat.Generic && cat != MatCat.Generic
                    && prev != MatCat.Textured && cat != MatCat.Textured)
                    matConflict.Add(m); // material reusado em papéis distintos
                else if (prev == MatCat.Generic || prev == MatCat.Textured)
                    matCategory[m] = cat;
            }
            else matCategory[m] = cat;
        }
    }

    void NoteTileFix(Renderer r, int slot, Material m, MatCat cat)
    {
        // Só superfícies grandes texturizadas de caixa primitiva, onde o
        // tiling fixo estica: rua longa, praia, fachada alta. Modelo FBX
        // (UV própria, escala ~1) fica de fora pelo corte de tamanho.
        if (cat != MatCat.Asphalt && cat != MatCat.Sidewalk
            && cat != MatCat.Sand && cat != MatCat.Facade) return;
        if (!m.HasProperty("_BaseMap") || m.GetTexture("_BaseMap") == null) return;
        Vector3 sc = r.transform.lossyScale;
        sc = new Vector3(Mathf.Abs(sc.x), Mathf.Abs(sc.y), Mathf.Abs(sc.z));
        bool big = cat == MatCat.Facade
            ? (sc.y > 6f && Mathf.Max(sc.x, sc.z) > 6f)
            : Mathf.Max(sc.x, sc.z) > 6f;
        if (!big || tileFixes.Count >= 500) return;
        long key = ((long)r.GetInstanceID() << 8) | (uint)slot;
        if (!tileFixSeen.Add(key)) return;
        tileFixes.Add(new TileFix
        { renderer = r, slot = slot, mat = m, cat = cat, scale = sc });
    }

    static bool Has(string s, params string[] needles)
    {
        foreach (var n in needles) if (s.Contains(n)) return true;
        return false;
    }

    MatCat Classify(string matName, string objName, Material m)
    {
        string mn = matName.ToLowerInvariant();
        string on = objName.ToLowerInvariant();
        // 1) nome do material (FW_* do World, nomes descritivos futuros)
        if (Has(mn, "windowwarm", "windowcool")) return MatCat.EmissiveWindow;
        if (Has(mn, "neon", "lampglow", "signglow", "emissive", "headlight", "taillight"))
            return MatCat.Emissive;
        if (Has(mn, "glass", "vidro", "window", "janela", "windshield")) return MatCat.Glass;
        if (Has(mn, "chrome", "cromo")) return MatCat.Chrome;
        if (Has(mn, "tire", "pneu", "rubber", "borracha")) return MatCat.Tire;
        if (Has(mn, "darkmetal", "metal")) return MatCat.MetalDark;
        if (Has(mn, "wooddark", "trunkdark")) return MatCat.WoodDark;
        if (Has(mn, "wood", "trunk", "madeira", "bench")) return MatCat.Wood;
        if (Has(mn, "leaf", "pine", "bush", "grass", "crop", "cactus", "reed",
                "flower", "folha", "arvore", "tree")) return MatCat.Vegetation;
        if (Has(mn, "rock", "pedra", "stone")) return MatCat.Rock;
        if (Has(mn, "sand", "areia")) return MatCat.Sand;
        if (Has(mn, "dirt", "terra")) return MatCat.Dirt;
        if (Has(mn, "water", "sea", "mar", "agua")) return MatCat.Water;
        if (Has(mn, "hay", "feno")) return MatCat.Hay;
        if (Has(mn, "barrel", "container", "signboard", "board", "awning", "thatch")) return MatCat.PaintedMetal;
        if (Has(mn, "concrete", "curb", "tile")) return MatCat.Sidewalk;
        if (Has(mn, "roadpaint")) return MatCat.Painted;
        if (Has(mn, "roof", "telha")) return MatCat.Roof;
        if (Has(mn, "asphalt", "asfalto")) return MatCat.Asphalt;
        if (Has(mn, "sidewalk", "calcada")) return MatCat.Sidewalk;
        if (Has(mn, "facade", "fachada", "building")) return MatCat.Facade;
        if (Has(mn, "paint", "carbody", "lataria")) return MatCat.CarPaint;
        // 2) nome do objeto (materiais MatN do Bootstrap)
        if (on == "sea") return MatCat.Water;
        if (Has(on, "roof", "telhado")) return MatCat.Roof;
        if (Has(on, "warehouse", "galpao", "shed", "silo")) return MatCat.MetalShed;
        if (Has(on, "container")) return MatCat.PaintedMetal;
        if (Has(on, "barn", "celeiro")) return MatCat.BarnWood;
        if (Has(on, "road", "asphalt", "rua", "avenida")) return MatCat.Asphalt;
        if (Has(on, "walk", "sidewalk", "calcada")) return MatCat.Sidewalk;
        if (Has(on, "beach", "praia", "sand")) return MatCat.Sand;
        if (Has(on, "building", "house", "casa", "predio", "gasstation", "block"))
            return MatCat.Facade;
        if (Has(on, "fence", "cerca", "bridge", "ponte", "deck", "pier", "trunk", "tronco")) return MatCat.Wood;
        if (Has(on, "frond", "leaf", "folha", "palm", "tree", "arvore")) return MatCat.Vegetation;
        if (Has(on, "window", "glass", "vidro")) return MatCat.Glass;
        if (Has(on, "wheel", "tire", "pneu")) return MatCat.Tire;
        if (Has(on, "lamp", "poste", "pole")) return MatCat.MetalDark;
        if (Has(on, "ground", "chao", "terrain")) return MatCat.Vegetation;
        if (Has(on, "hay")) return MatCat.Hay;
        if (Has(on, "body", "cabin", "car", "vehicle", "moto"))
        {
            // Só é pintura se já era brilhante (evita pintar tronco de NPC
            // chamado "Body" de metálico).
            float sm = m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : 0f;
            if (sm >= 0.55f) return MatCat.CarPaint;
            return MatCat.Painted;
        }
        // 3) heurística: texturizado = fachada/chão PBR; cor viva brilhante
        //    sem textura = pintura; resto = genérico pintado fosco.
        bool textured = m.HasProperty("_BaseMap") && m.GetTexture("_BaseMap") != null;
        if (textured) return MatCat.Textured;
        float smooth = m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : 0.2f;
        return smooth >= 0.7f ? MatCat.CarPaint : MatCat.Painted;
    }

    static void ProfileFor(MatCat cat, out float smoothness, out float metallic)
    {
        switch (cat)
        {
            case MatCat.Glass:         smoothness = 0.85f; metallic = 0.00f; break;
            case MatCat.EmissiveWindow:smoothness = 0.80f; metallic = 0.00f; break;
            case MatCat.Emissive:      smoothness = 0.45f; metallic = 0.00f; break;
            case MatCat.MetalDark:     smoothness = 0.50f; metallic = 0.65f; break;
            case MatCat.MetalShed:     smoothness = 0.48f; metallic = 0.35f; break;
            case MatCat.PaintedMetal:  smoothness = 0.50f; metallic = 0.25f; break;
            case MatCat.Chrome:        smoothness = 0.90f; metallic = 1.00f; break;
            case MatCat.Tire:          smoothness = 0.25f; metallic = 0.00f; break;
            case MatCat.Wood:          smoothness = 0.28f; metallic = 0.00f; break;
            case MatCat.WoodDark:      smoothness = 0.24f; metallic = 0.00f; break;
            case MatCat.BarnWood:      smoothness = 0.35f; metallic = 0.00f; break;
            case MatCat.Roof:         smoothness = 0.30f; metallic = 0.00f; break;
            case MatCat.Facade:        smoothness = 0.28f; metallic = 0.00f; break;
            case MatCat.Asphalt:       smoothness = 0.30f; metallic = 0.00f; break;
            case MatCat.Sidewalk:      smoothness = 0.26f; metallic = 0.00f; break;
            case MatCat.Sand:          smoothness = 0.14f; metallic = 0.00f; break;
            case MatCat.Dirt:          smoothness = 0.12f; metallic = 0.00f; break;
            case MatCat.Vegetation:    smoothness = 0.12f; metallic = 0.00f; break;
            case MatCat.Rock:          smoothness = 0.10f; metallic = 0.00f; break;
            case MatCat.Hay:           smoothness = 0.15f; metallic = 0.00f; break;
            case MatCat.Water:         smoothness = 0.90f; metallic = 0.00f; break;
            case MatCat.CarPaint:      smoothness = 0.88f; metallic = 0.25f; break;
            case MatCat.Textured:      smoothness = 0.30f; metallic = 0.00f; break;
            default:                   smoothness = 0.38f; metallic = 0.00f; break;
        }
    }

    void ApplyMaterialProfiles()
    {
        foreach (var kv in matCategory)
        {
            var m = kv.Key;
            if (m == null || processedMats.Contains(m)) continue;
            try
            {
                processedMats.Add(m);
                var orig = new MatOriginal
                {
                    hasSmoothness = m.HasProperty("_Smoothness"),
                    hasMetallic = m.HasProperty("_Metallic"),
                    hasBumpScale = m.HasProperty("_BumpScale"),
                    hasBaseColor = m.HasProperty("_BaseColor"),
                };
                if (orig.hasSmoothness) orig.smoothness = m.GetFloat("_Smoothness");
                if (orig.hasMetallic) orig.metallic = m.GetFloat("_Metallic");
                if (orig.hasBumpScale) orig.bumpScale = m.GetFloat("_BumpScale");
                if (orig.hasBaseColor) orig.baseColor = m.GetColor("_BaseColor");
                orig.dryColor = orig.baseColor;
                orig.hasEmission = m.HasProperty("_EmissionColor");
                if (orig.hasEmission) orig.emissionColor = m.GetColor("_EmissionColor");
                originalMats[m] = orig;

                ProfileFor(kv.Value, out float smooth, out float metal);
                if (matConflict.Contains(m))
                {
                    // Material reusado em papéis distintos: compromisso
                    // suave, sem metalizar o que pode ser parede.
                    smooth = Mathf.Clamp((smooth + orig.smoothness) * 0.5f, 0.25f, 0.55f);
                    metal = Mathf.Min(metal, 0.15f);
                }
                if (orig.hasSmoothness) m.SetFloat("_Smoothness", smooth);
                if (orig.hasMetallic) m.SetFloat("_Metallic", metal);
                if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
                // Normal map só se já estiver no material (nada importado).
                if (m.HasProperty("_BumpMap") && m.GetTexture("_BumpMap") != null)
                {
                    m.EnableKeyword("_NORMALMAP");
                    if (orig.hasBumpScale) m.SetFloat("_BumpScale", 0.85f);
                }
                if (m.HasProperty("_SpecularHighlights"))
                    m.SetFloat("_SpecularHighlights", 1f);
                if (m.HasProperty("_EnvironmentReflections"))
                    m.SetFloat("_EnvironmentReflections", 1f);
                if (kv.Value == MatCat.Asphalt && !wetAsphalt.Contains(m)) wetAsphalt.Add(m);
                if (kv.Value == MatCat.Sidewalk && !wetSidewalk.Contains(m)) wetSidewalk.Add(m);
                ApplyAlbedoFix(m, kv.Value);
                SharpenTexture(m, kv.Value);
                RegisterFacadeEmission(m, kv.Value);
            }
            catch { /* material exótico: segue o baile */ }
        }
        ApplyTileFixes();
        SetupSea();
    }

    // Albedo: teto no HDR que estourava no ACES (asfalto 2,3 / calçada
    // 1,9 viram cinza chapado) e lift leve onde a textura é escura
    // (areia média 130/255). Tom preservado, só a escala muda.
    static Color CapAlbedo(Color c, float cap)
    {
        float mx = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        if (mx > cap && mx > 0.0001f)
        { float f = cap / mx; c.r *= f; c.g *= f; c.b *= f; }
        return c;
    }

    void ApplyAlbedoFix(Material m, MatCat cat)
    {
        if (!m.HasProperty("_BaseColor")) return;
        if (!originalMats.TryGetValue(m, out var o) || !o.hasBaseColor) return;
        Color c = o.baseColor;
        switch (cat)
        {
            case MatCat.Asphalt:  c = CapAlbedo(c, 1.60f); break;
            case MatCat.Sidewalk: c = CapAlbedo(c, 1.42f); break;
            case MatCat.Sand:     c = CapAlbedo(c * 1.22f, 1.35f); break;
            case MatCat.Facade:   c = CapAlbedo(c * 1.10f, 1.18f); break;
            case MatCat.Dirt:     c = CapAlbedo(c * 1.15f, 1.10f); break;
            case MatCat.Roof:     c = CapAlbedo(c * 1.08f, 1.10f); break;
            default: return;
        }
        c.a = o.baseColor.a;
        m.SetColor("_BaseColor", c);
        o.dryColor = c;
        originalMats[m] = o;
    }

    // Textura de chão/fachada em ângulo rasante some sem aniso: 6x e
    // mipBias -0,6 devolvem o grão do asfalto e a junta da calçada.
    // Custo: amostragem, sem textura nova. Restaurado no OnDestroy.
    void SharpenTexture(Material m, MatCat cat)
    {
        if (cat != MatCat.Asphalt && cat != MatCat.Sidewalk && cat != MatCat.Sand
            && cat != MatCat.Facade && cat != MatCat.Textured) return;
        if (!m.HasProperty("_BaseMap")) return;
        var tex = m.GetTexture("_BaseMap");
        if (tex == null) return;
        if (!texOriginals.ContainsKey(tex))
            texOriginals[tex] = (tex.anisoLevel, tex.mipMapBias);
        tex.anisoLevel = Mathf.Max(tex.anisoLevel, 6);
        tex.mipMapBias = Mathf.Min(tex.mipMapBias, -0.6f);
    }

    // Fachada do Bootstrap emite a própria textura a 0,55 o dia todo:
    // de dia isso apaga sombra/profundidade (parece sem textura); à
    // noite é a janela acesa. Guardamos o original e modulamos por hora.
    void RegisterFacadeEmission(Material m, MatCat cat)
    {
        if (cat != MatCat.Facade) return;
        if (!m.HasProperty("_EmissionMap") || m.GetTexture("_EmissionMap") == null) return;
        if (!m.HasProperty("_EmissionColor")) return;
        m.EnableKeyword("_EMISSION");
        if (!facadeEmissionMats.Contains(m)) facadeEmissionMats.Add(m);
    }

    static float NightSmooth(float hour)
    {
        float s = Mathf.Sin((hour - 6f) / 12f * Mathf.PI);
        float n = Mathf.Clamp01((0.14f - s) / 0.38f);
        return n * n * (3f - 2f * n);
    }

    void UpdateFacadeEmission(float hour)
    {
        if (facadeEmissionMats.Count == 0) return;
        float f = 0.04f + 0.96f * NightSmooth(hour);
        foreach (var m in facadeEmissionMats)
        {
            if (m == null) continue;
            if (originalMats.TryGetValue(m, out var o) && o.hasEmission)
                m.SetColor("_EmissionColor", o.emissionColor * f);
        }
    }

    // Clones por faixa de tamanho com tiling em metros reais. O material
    // original continua valendo p/ quem já estava certo; teto de 72
    // clones compartilhados por (material, tiling arredondado).
    void ApplyTileFixes()
    {
        foreach (var fix in tileFixes)
        {
            try
            {
                if (fix.renderer == null || fix.mat == null) continue;
                Vector2 want;
                switch (fix.cat)
                {
                    case MatCat.Asphalt:
                        want = new Vector2(fix.scale.x / 6.5f, fix.scale.z / 6.5f); break;
                    case MatCat.Sidewalk:
                        want = new Vector2(fix.scale.x / 5f, fix.scale.z / 5f); break;
                    case MatCat.Sand:
                        want = new Vector2(fix.scale.x / 9f, fix.scale.z / 9f); break;
                    default: // Facade: textura retrato ~14 m x 28 m por tile
                        want = new Vector2(Mathf.Max(fix.scale.x, fix.scale.z) / 14f,
                                           fix.scale.y / 28f); break;
                }
                want.x = Mathf.Clamp(Mathf.Round(want.x * 20f) / 20f, 0.35f, 40f);
                want.y = Mathf.Clamp(Mathf.Round(want.y * 20f) / 20f, 0.35f, 40f);
                Vector2 cur = fix.mat.GetTextureScale("_BaseMap");
                float rx = want.x / Mathf.Max(cur.x, 0.01f);
                float ry = want.y / Mathf.Max(cur.y, 0.01f);
                if (rx > 0.78f && rx < 1.28f && ry > 0.78f && ry < 1.28f) continue;
                string key = fix.mat.GetInstanceID() + "|" + want.x + "|" + want.y;
                if (!tileClones.TryGetValue(key, out var clone))
                {
                    if (tileClones.Count >= 72) continue;
                    clone = new Material(fix.mat) { name = fix.mat.name + "_FA_tile" };
                    foreach (string prop in new[] { "_BaseMap", "_BumpMap", "_EmissionMap" })
                        if (clone.HasProperty(prop) && clone.GetTexture(prop) != null)
                            clone.SetTextureScale(prop, want);
                    tileClones[key] = clone;
                    if (originalMats.TryGetValue(fix.mat, out var o))
                        originalMats[clone] = o;
                    if (fix.cat == MatCat.Asphalt && !wetAsphalt.Contains(clone))
                        wetAsphalt.Add(clone);
                    if (fix.cat == MatCat.Sidewalk && !wetSidewalk.Contains(clone))
                        wetSidewalk.Add(clone);
                    RegisterFacadeEmission(clone, fix.cat);
                }
                var arr = fix.renderer.sharedMaterials;
                if (fix.slot < 0 || fix.slot >= arr.Length) continue;
                if (arr[fix.slot] == clone) continue;
                tileRestore.Add((fix.renderer, fix.slot, arr[fix.slot]));
                arr[fix.slot] = clone;
                fix.renderer.sharedMaterials = arr;
            }
            catch { /* um renderer estranho não para o resto */ }
        }
        tileFixes.Clear();
    }

    void UpdateWetMaterials()
    {
        if (wetness <= 0.001f && rainSmooth <= 0.001f && !wetApplied) return;
        wetApplied = wetness > 0.001f;
        foreach (var m in wetAsphalt) ApplyWet(m, 0.30f, 0.78f);
        foreach (var m in wetSidewalk) ApplyWet(m, 0.26f, 0.60f);
    }
    bool wetApplied;

    void ApplyWet(Material m, float drySmooth, float wetSmooth)
    {
        if (m == null) return;
        if (m.HasProperty("_Smoothness"))
            m.SetFloat("_Smoothness", Mathf.Lerp(drySmooth, wetSmooth, wetness));
        if (m.HasProperty("_BaseColor") && originalMats.TryGetValue(m, out var o) && o.hasBaseColor)
        {
            var c = o.dryColor;
            float f = Mathf.Lerp(1f, 0.82f, wetness);
            m.SetColor("_BaseColor", new Color(c.r * f, c.g * f, c.b * f, c.a));
        }
    }

    // -----------------------------------------------------------------
    // Mar: clone do material do "Sea" + cor por horário + glitter
    // -----------------------------------------------------------------
    void SetupSea()
    {
        try
        {
            if (seaRenderer == null || seaMat != null) return;
            seaOriginalMat = seaRenderer.sharedMaterial;
            if (seaOriginalMat == null) return;
            seaMat = new Material(seaOriginalMat) { name = "FA_Sea" };
            if (seaMat.HasProperty("_Smoothness")) seaMat.SetFloat("_Smoothness", 0.92f);
            if (seaMat.HasProperty("_Metallic")) seaMat.SetFloat("_Metallic", 0.05f);
            seaMat.EnableKeyword("_EMISSION");
            seaRenderer.sharedMaterial = seaMat;
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ART_SEA_FAIL " + e.Message); }
    }

    void UpdateSea(float hour)
    {
        if (seaMat == null) return;
        float night = NightFactor(hour);
        float golden = GoldenFactor(hour);
        Color day = new Color(0.10f, 0.46f, 0.66f);
        Color gold = new Color(0.12f, 0.36f, 0.52f);
        Color nightC = new Color(0.02f, 0.08f, 0.16f);
        Color c = Color.Lerp(Color.Lerp(day, gold, golden), nightC, night);
        if (seaMat.HasProperty("_BaseColor")) seaMat.SetColor("_BaseColor", c);
        if (seaMat.HasProperty("_EmissionColor"))
        {
            // Brilho quente do sol baixo + leve luar azul à noite.
            Color e = new Color(0.30f, 0.13f, 0.04f) * (golden * (1f - night))
                    + new Color(0.01f, 0.03f, 0.06f) * night;
            seaMat.SetColor("_EmissionColor", e);
        }
        if (glitterRenderer != null)
        {
            float a = 0.34f * golden * (1f - night) * (1f - rainSmooth * 0.8f);
            glitterRenderer.enabled = a > 0.01f;
            if (glitterMat != null)
                SetMatColor(glitterMat, new Color(1f, 0.62f, 0.32f, a));
        }
    }

    // -----------------------------------------------------------------
    // Reflexos falsos: discos aditivos sob postes/neon
    // -----------------------------------------------------------------
    // classes de cor: 0 poste quente, 1 neon rosa, 2 neon ciano, 3 neon
    // laranja/verde/placa
    static readonly Color[] GlowColors =
    {
        new Color(1f, 0.72f, 0.42f), new Color(1f, 0.28f, 0.66f),
        new Color(0.30f, 0.90f, 1f), new Color(1f, 0.58f, 0.22f),
    };
    readonly List<MeshRenderer> glowDiscs = new List<MeshRenderer>();
    readonly Material[] glowMats = new Material[4];
    Material blobMat, glitterMat;
    MeshRenderer glitterRenderer;
    Texture2D radialTex;
    Mesh quadMesh;
    Transform fxRoot;
    bool announced;

    void NoteGlowSpot(Renderer r, string matName)
    {
        string mn = matName.ToLowerInvariant();
        int cls; float size;
        if (mn.Contains("lampglow")) { cls = 0; size = 7.5f; }
        else if (mn.Contains("neonpink")) { cls = 1; size = 9f; }
        else if (mn.Contains("neoncyan")) { cls = 2; size = 9f; }
        else if (mn.Contains("neonorange") || mn.Contains("neongreen")
                 || mn.Contains("signglow")) { cls = 3; size = 8f; }
        else return;
        Vector3 p = r.bounds.center;
        if (p.y > 13f) return; // letreiro alto demais p/ reflexo no chão
        // Grade de 6 m: letras de neon viram 1 disco por trecho, não 1/letra.
        long key = ((long)Mathf.RoundToInt(p.x / 6f) << 32)
                 | (uint)Mathf.RoundToInt(p.z / 6f);
        if (!glowCells.Add(key)) return;
        if (glowSpots.Count >= 140) return;
        glowSpots.Add(new GlowSpot
        { pos = new Vector3(p.x, 0.18f, p.z), colorClass = cls, size = size });
    }

    Texture2D RadialTexture()
    {
        if (radialTex != null) return radialTex;
        radialTex = new Texture2D(64, 64, TextureFormat.RGBA32, false)
        { name = "FA_Radial64", wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
        {
            float dx = (x - 31.5f) / 31.5f, dy = (y - 31.5f) / 31.5f;
            float d = Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy));
            float a = (1f - d) * (1f - d);
            radialTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
        }
        radialTex.Apply();
        return radialTex;
    }

    Mesh QuadMesh()
    {
        if (quadMesh != null) return quadMesh;
        quadMesh = new Mesh { name = "FA_QuadXZ" };
        quadMesh.SetVertices(new[]
        {
            new Vector3(-0.5f, 0f, -0.5f), new Vector3(0.5f, 0f, -0.5f),
            new Vector3(0.5f, 0f, 0.5f),   new Vector3(-0.5f, 0f, 0.5f),
        });
        quadMesh.SetUVs(0, new[]
        { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) });
        quadMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
        quadMesh.RecalculateNormals();
        quadMesh.RecalculateBounds();
        return quadMesh;
    }

    Material FxMaterial(string name, bool additive, int queue)
    {
        var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (sh == null) sh = Shader.Find("Sprites/Default");
        var m = new Material(sh) { name = name };
        var tex = RadialTexture();
        if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
        if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
        if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
        if (m.HasProperty("_Blend")) m.SetFloat("_Blend", additive ? 2f : 0f);
        if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetOverrideTag("RenderType", "Transparent");
        m.renderQueue = queue;
        return m;
    }

    static void SetMatColor(Material m, Color c)
    {
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
    }

    MeshRenderer MakeQuad(string name, Material mat, Vector3 pos, Vector3 scale)
    {
        var go = new GameObject(name);
        go.transform.SetParent(fxRoot, false);
        go.transform.position = pos;
        go.transform.localScale = scale;
        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = QuadMesh();
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mr;
    }

    void BuildEffects()
    {
        try
        {
            if (fxRoot == null)
            {
                var root = new GameObject("FA_Effects");
                DontDestroyOnLoad(root);
                fxRoot = root.transform;
            }
            for (int i = 0; i < glowMats.Length; i++)
                if (glowMats[i] == null)
                    glowMats[i] = FxMaterial("FA_Glow" + i, true, 3100);
            if (blobMat == null) blobMat = FxMaterial("FA_BlobShadow", false, 2950);
            if (glitterMat == null) glitterMat = FxMaterial("FA_SeaGlitter", true, 3050);

            // Discos novos (1ª vez: todos; revarredura: só os inéditos).
            int cap = Mathf.Min(glowSpots.Count, 110);
            while (glowDiscs.Count < cap)
            {
                var s = glowSpots[glowDiscs.Count];
                var disc = MakeQuad("FA_GlowDisc", glowMats[s.colorClass],
                    s.pos, new Vector3(s.size, 1f, s.size * 0.72f));
                glowDiscs.Add(disc);
            }
            // Faixa de brilho do mar (sol baixo sobre a água, z do Sea).
            if (glitterRenderer == null && seaTransform != null)
            {
                Vector3 sp = seaTransform.position;
                glitterRenderer = MakeQuad("FA_SeaGlitter", glitterMat,
                    new Vector3(sp.x, 0.05f, sp.z + 18f),
                    new Vector3(150f, 1f, 42f));
            }
            if (blobs.Count == 0)
            {
                for (int i = 0; i < BlobPool; i++)
                {
                    var b = MakeQuad("FA_BlobShadow", blobMat,
                        new Vector3(0f, -50f, 0f), Vector3.one);
                    b.enabled = false;
                    blobs.Add(new Blob { renderer = b, groundY = 0.15f });
                }
                RefreshActors();
            }
            if (!announced)
            {
                announced = true;
                toastText = "ARTE: gradacao por horario ativa (F7 compara)";
                toastTimer = 3f;
            }
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ART_FX_FAIL " + e.Message); }
    }

    void UpdateGlowDiscs(float hour)
    {
        if (glowDiscs.Count == 0) return;
        float night = NightFactor(hour);
        float vis = Mathf.Clamp01(night * 0.9f + rainSmooth * 0.45f);
        bool on = vis > 0.02f;
        for (int i = 0; i < glowMats.Length; i++)
        {
            if (glowMats[i] == null) continue;
            var c = GlowColors[i];
            c.a = (i == 0 ? 0.30f : 0.26f) * vis;
            SetMatColor(glowMats[i], c);
        }
        foreach (var d in glowDiscs)
            if (d != null && d.enabled != on) d.enabled = on;
    }

    // -----------------------------------------------------------------
    // Blob shadows: pool fixo seguindo atores próximos
    // -----------------------------------------------------------------
    const int BlobPool = 28;
    const float BlobRange = 70f;
    class Blob
    {
        public MeshRenderer renderer;
        public Transform target;
        public float width, length, groundY;
        public bool isCar;
    }
    readonly List<Blob> blobs = new List<Blob>();
    int blobGroundCursor;
    readonly RaycastHit[] blobHits = new RaycastHit[8];

    void RefreshActors()
    {
        try
        {
            if (blobs.Count == 0) return;
            var g = FrontierGame.I;
            Vector3 center = (g != null && g.player != null)
                ? g.player.position : Vector3.zero;
            var found = new List<(Transform t, float w, float l, bool car, float d2)>();
            void Add(Transform t, float w, float l, bool car)
            {
                if (t == null) return;
                float d2 = (t.position - center).sqrMagnitude;
                if (d2 <= BlobRange * BlobRange) found.Add((t, w, l, car, d2));
            }
            if (g != null) Add(g.player, 1.0f, 1.0f, false);
            foreach (var c in FindObjectsByType<CarController>(FindObjectsSortMode.None))
                Add(c.transform, 2.5f, 4.9f, true);
            foreach (var c in FindObjectsByType<TrafficCar>(FindObjectsSortMode.None))
                Add(c.transform, 2.5f, 4.9f, true);
            foreach (var c in FindObjectsByType<PoliceAI>(FindObjectsSortMode.None))
                Add(c.transform, 2.5f, 4.9f, true);
            foreach (var n in FindObjectsByType<NpcWalker>(FindObjectsSortMode.None))
                Add(n.transform, 0.95f, 0.95f, false);
            foreach (var a in FindObjectsByType<Animal>(FindObjectsSortMode.None))
                Add(a.transform, 1.1f, 1.7f, false);
            found.Sort((x, y) => x.d2.CompareTo(y.d2));
            for (int i = 0; i < blobs.Count; i++)
            {
                if (i < found.Count)
                {
                    blobs[i].target = found[i].t;
                    blobs[i].width = found[i].w;
                    blobs[i].length = found[i].l;
                    blobs[i].isCar = found[i].car;
                }
                else blobs[i].target = null;
            }
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ART_ACTORS_FAIL " + e.Message); }
    }

    void UpdateBlobs(float hour)
    {
        if (blobs.Count == 0 || blobMat == null) return;
        float night = NightFactor(hour);
        float alpha = Mathf.Lerp(0.38f, 0.16f, night) * (1f - rainSmooth * 0.25f);
        SetMatColor(blobMat, new Color(0f, 0f, 0f, alpha));
        // Raycast de chão escalonado: 7 blobs por frame, não 28.
        for (int n = 0; n < 7; n++)
        {
            blobGroundCursor = (blobGroundCursor + 1) % blobs.Count;
            var b = blobs[blobGroundCursor];
            if (b.target == null) continue;
            Vector3 origin = b.target.position + Vector3.up * 1.2f;
            int hits = Physics.RaycastNonAlloc(origin, Vector3.down,
                blobHits, 4f, ~0, QueryTriggerInteraction.Ignore);
            float bestY = float.NaN, bestDist = float.MaxValue;
            for (int h = 0; h < hits; h++)
            {
                var ht = blobHits[h].transform;
                // Ignora o próprio ator (senão o blob cola no teto do
                // carro) e os nossos quads de efeito.
                if (ht == b.target || ht.IsChildOf(b.target)) continue;
                if (ht.name.StartsWith("FA_")) continue;
                if (blobHits[h].distance < bestDist)
                { bestDist = blobHits[h].distance; bestY = blobHits[h].point.y; }
            }
            b.groundY = !float.IsNaN(bestY)
                ? bestY + 0.04f
                : Mathf.Max(0.15f, b.target.position.y - 0.4f);
        }
        foreach (var b in blobs)
        {
            if (b.renderer == null) continue;
            if (b.target == null) { b.renderer.enabled = false; continue; }
            b.renderer.enabled = true;
            Vector3 p = b.target.position;
            var tr = b.renderer.transform;
            tr.position = new Vector3(p.x, b.groundY, p.z);
            tr.rotation = b.isCar
                ? Quaternion.Euler(0f, b.target.eulerAngles.y, 0f)
                : Quaternion.identity;
            tr.localScale = new Vector3(b.width, 1f, b.length);
        }
    }
}
