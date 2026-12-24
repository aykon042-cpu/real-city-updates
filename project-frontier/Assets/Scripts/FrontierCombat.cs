using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;

// ============================================================================
// PROJECT FRONTIER — COMBATE E ARMAS (terceira pessoa, tudo procedural/original)
// ----------------------------------------------------------------------------
// CONTROLES
//   Teclado/mouse:
//     1 = pistola P9 Fronteira | 2 = fuzil FZ-7 Sertão | 3 = soco (corpo a corpo)
//     Q ou roda do mouse = alternar arma
//     Botão DIREITO do mouse (segurar) = mirar (crosshair + zoom leve de FOV)
//     Botão ESQUERDO do mouse = atirar / socar (fuzil é automático)
//     R = recarregar | C/Ctrl = agachar (mira mais estável, polícia acerta
//     menos) | Shift segurando enquanto mira parado = prender a respiração
//   Mira estável: sensibilidade cai no rig, recuo empurra a câmera e
//   recupera, assistência magnética leve só mirando e com linha de visão,
//   hitmarker branco (acerto) / vermelho (queda), crosshair também no
//   quadril. Nadando ou no vault não atira. FOV é do CameraRig (dono
//   único); aqui só informamos aimBlend/recuo — sem briga de FOV.
//   Toque (botões no lado direito, meio-alto da tela):
//     MIRAR (liga/desliga) | ATIRAR (segurar) | ARMA (alterna) | RECARREGAR
// SISTEMAS
//   Arma visível na mão (primitivas compostas), hitscan com cadência, dispersão
//   (quadril x mira), recuo, clarão de boca, traçantes e impactos com pooling.
//   Munição/reserva/recarga, troca de arma, soco com empurrão.
//   NPCs e animais: tomam dano, fogem do tiro, caem e renascem no ponto de
//   origem. Carros de trânsito e viatura: dano com fumaça progressiva, perda
//   de velocidade e pane (reparo automático depois).
//   Atirar perto de pedestre / acertar alguém ou carro gera procurado
//   (AddWanted com cooldown entre estrelas). Com wanted >= 2 a polícia atira
//   de volta (com aviso na tela e traçante); vida do jogador cai, regenera
//   fora de combate e, ao zerar a pé, há morte/respawn com multa no spawn.
//   Som: propositalmente sem áudio (outra frente cuida disso).
// AUTOINSTALAÇÃO: RuntimeInitializeOnLoadMethod cria o sistema sozinho,
// idempotente, e aguarda FrontierGame.I + player existirem (poll no Update).
// ============================================================================

public static class FrontierCombatBoot
{
    static bool done;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (done) return;
        done = true;
        if (Object.FindFirstObjectByType<FrontierCombat>() != null) return;
        var go = new GameObject("FrontierCombat");
        Object.DontDestroyOnLoad(go);
        go.AddComponent<FrontierCombat>();
    }
}

// Marca um collider como alvo de tiro (NPC/animal ganham cápsula trigger,
// pois na cena eles não têm collider; carros só ganham se não tiverem nenhum).
public class CombatHitbox : MonoBehaviour
{
    public CombatVictim victim;
    public TrafficCar car;
    public PoliceAI police;
}

// Estado de combate de um pedestre ou animal.
public class CombatVictim
{
    public MonoBehaviour comp;      // NpcWalker ou Animal
    public Transform tr;
    public bool isNpc;
    public float hp = 100f, maxHp = 100f;
    public float baseSpeed;
    public Vector3 home;
    public Quaternion homeRot;
    public bool down;
    public float respawnT;
    public float fleeT;
    public Vector3 fleeFrom;
}

// Estado de dano de um carro de trânsito ou da viatura.
public class CombatCarState
{
    public MonoBehaviour comp;      // TrafficCar ou PoliceAI
    public Transform tr;
    public bool isPolice;
    public float hp = 140f, maxHp = 140f;
    public float baseSpeed;
    public float smokeT;
    public float repairT;
    public bool wrecked;
}

// Definição + estado de uma arma.
public class CombatWeapon
{
    public string name;
    public int damage;
    public float cadence;           // segundos entre tiros
    public int magSize;
    public float reloadTime;
    public float range;
    public float spreadHip;         // graus
    public float spreadAim;
    public float recoil;
    public bool melee;
    public int ammo;
    public int reserve;
    public int reserveMax;
    public GameObject model;
    public Transform muzzle;
}

// Item de efeito visual reaproveitado (pool): fumaça, poeira, faísca, traçante.
public class CombatFxItem
{
    public GameObject go;
    public Transform tr;
    public Renderer rend;
    public MaterialPropertyBlock block;
    public float life, maxLife;
    public Vector3 vel;
    public float size, grow, alpha;
    public Color color;
    public bool tracer;
}

public class FrontierCombat : MonoBehaviour
{
    // ---------- estado geral ----------
    bool built;
    Transform playerTr;
    PlayerController playerCtl;
    Camera cam;

    CombatWeapon[] weapons;
    int cur;                        // 0 pistola, 1 fuzil, 2 soco
    float fireCd;
    float reloadT, reloadTotal;
    bool touchAim, touchFire;
    float aimBlend;                 // 0 quadril .. 1 mirando
    bool steadyAim;                 // Shift mirando parado: respiração presa
    CameraRig rig;
    float hitT;                     // hitmarker 1 -> 0
    bool hitKill;
    float warnPoliceCd;
    int prevWanted;
    float bloom;                    // dispersão extra do recuo
    float kick;                     // recuo visual da arma
    float punchT;                   // animação do soco 1 -> 0
    float switchT;                  // animação de troca 1 -> 0
    float nextCrimeTime;
    float lastDamageTime = -99f;
    float regenHudT;
    bool dead;
    float deathT;
    int deathFine;
    float policeFireT = 1.5f;
    float warnT;
    float scanT;
    float bobPhase;
    Vector3 lastPlayerPos;
    float playerSpeed;

    readonly List<CombatVictim> victims = new List<CombatVictim>();
    readonly Dictionary<MonoBehaviour, CombatVictim> victimByComp =
        new Dictionary<MonoBehaviour, CombatVictim>();
    readonly List<CombatCarState> cars = new List<CombatCarState>();
    readonly Dictionary<MonoBehaviour, CombatCarState> carByComp =
        new Dictionary<MonoBehaviour, CombatCarState>();
    readonly RaycastHit[] hitBuf = new RaycastHit[24];

    // ---------- objetos visuais ----------
    Transform weaponRoot;
    GameObject flashGo;
    Light flashLight;
    float flashT;
    readonly List<CombatFxItem> fx = new List<CombatFxItem>();
    int fxCursor;
    Material matMetal, matGrip, matOlive, matTan, matSight, matGlove, matSkin;
    Material matPuff, matTracer, matFlash;

    // ---------- HUD ----------
    GameObject canvasRoot, buttonsRoot, crossRoot, hitRoot;
    Image[] hitImgs;
    RectTransform[] hitBars;
    Image crouchBtnImg;
    Text ammoText, warnText, hintText;
    Image flashOverlay, fadeOverlay, aimBtnImg;
    RectTransform crossT, crossB, crossL, crossR;
    string lastAmmoStr = "";
    Font font;

    static readonly Vector3 SpawnPos = new Vector3(0f, 1.05f, -32f);

    // ========================================================================
    // Construção (uma vez, quando o jogo existe)
    // ========================================================================
    void Build()
    {
        built = true;
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        MakeMaterials();
        BuildWeapons();
        BuildFxPools();
        BuildHud();
        ScanActors();
    }

    Material Lit(Color c, float smooth, float metallic)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        m.SetColor("_BaseColor", c);
        m.SetFloat("_Smoothness", smooth);
        m.SetFloat("_Metallic", metallic);
        return m;
    }

    Material Emissive(Color c, float strength)
    {
        var m = Lit(Color.black, 0.4f, 0f);
        m.EnableKeyword("_EMISSION");
        m.SetColor("_EmissionColor", c * strength);
        return m;
    }

    void MakeMaterials()
    {
        matMetal = Lit(new Color(0.13f, 0.14f, 0.16f), 0.55f, 0.75f);
        matGrip  = Lit(new Color(0.09f, 0.09f, 0.10f), 0.35f, 0.1f);
        matOlive = Lit(new Color(0.32f, 0.36f, 0.22f), 0.4f, 0.2f);
        matTan   = Lit(new Color(0.55f, 0.42f, 0.28f), 0.45f, 0.1f);
        matSight = Emissive(new Color(0.2f, 1f, 0.35f), 2.2f);
        matGlove = Lit(new Color(0.75f, 0.32f, 0.10f), 0.5f, 0f);
        matSkin = Lit(new Color(0.72f, 0.50f, 0.38f), 0.45f, 0f);
        matTracer = Emissive(new Color(1f, 0.75f, 0.25f), 3f);
        matFlash  = Emissive(new Color(1f, 0.55f, 0.12f), 4f);

        // Material transparente p/ fumaça/poeira (URP Lit, superfície transparente).
        matPuff = Lit(new Color(0.6f, 0.6f, 0.6f, 0.35f), 0.1f, 0f);
        matPuff.SetFloat("_Surface", 1f);
        matPuff.SetFloat("_Blend", 0f);
        matPuff.SetFloat("_ZWrite", 0f);
        matPuff.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        matPuff.renderQueue = 3000;
    }

    // Peça primitiva sem collider e sem sombra (performance no S20 FE).
    GameObject Part(Transform parent, string n, PrimitiveType t, Vector3 pos,
        Vector3 scale, Material m, Vector3 euler)
    {
        var g = GameObject.CreatePrimitive(t);
        g.name = n;
        g.transform.SetParent(parent, false);
        g.transform.localPosition = pos;
        g.transform.localScale = scale;
        g.transform.localRotation = Quaternion.Euler(euler);
        var col = g.GetComponent<Collider>();
        if (col) Destroy(col);
        var r = g.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        return g;
    }

    void BuildWeapons()
    {
        var rootGo = new GameObject("CombatWeaponRoot");
        rootGo.transform.SetParent(transform, false);
        weaponRoot = rootGo.transform;

        // ----- Pistola P9 Fronteira (original): ferrolho, armação, cano,
        //       empunhadura, carregador, miras com ponto emissivo. -----
        var pistol = new GameObject("PistolaP9");
        pistol.transform.SetParent(weaponRoot, false);
        var pp = pistol.transform;
        Part(pp, "Slide", PrimitiveType.Cube, new Vector3(0, 0.015f, 0.02f),
            new Vector3(0.048f, 0.062f, 0.25f), matMetal, Vector3.zero);
        Part(pp, "Frame", PrimitiveType.Cube, new Vector3(0, -0.038f, 0.01f),
            new Vector3(0.042f, 0.045f, 0.21f), matGrip, Vector3.zero);
        Part(pp, "Barrel", PrimitiveType.Cylinder, new Vector3(0, 0.015f, 0.165f),
            new Vector3(0.032f, 0.035f, 0.032f), matMetal, new Vector3(90f, 0, 0));
        Part(pp, "Grip", PrimitiveType.Cube, new Vector3(0, -0.115f, -0.065f),
            new Vector3(0.044f, 0.135f, 0.06f), matTan, new Vector3(14f, 0, 0));
        Part(pp, "MagBase", PrimitiveType.Cube, new Vector3(0, -0.185f, -0.082f),
            new Vector3(0.05f, 0.025f, 0.07f), matMetal, new Vector3(14f, 0, 0));
        Part(pp, "TriggerGuard", PrimitiveType.Cube, new Vector3(0, -0.085f, 0.045f),
            new Vector3(0.012f, 0.05f, 0.07f), matMetal, Vector3.zero);
        Part(pp, "RearSight", PrimitiveType.Cube, new Vector3(0, 0.058f, -0.095f),
            new Vector3(0.04f, 0.025f, 0.02f), matGrip, Vector3.zero);
        Part(pp, "FrontSight", PrimitiveType.Cube, new Vector3(0, 0.058f, 0.125f),
            new Vector3(0.01f, 0.028f, 0.012f), matGrip, Vector3.zero);
        Part(pp, "SightDot", PrimitiveType.Sphere, new Vector3(0, 0.062f, 0.132f),
            Vector3.one * 0.012f, matSight, Vector3.zero);
        Hand(pp, new Vector3(0f, -0.115f, -0.068f), 14f);   // mão no cabo
        Hand(pp, new Vector3(-0.012f, -0.165f, -0.045f), 14f); // apoio
        var pistolMuzzle = new GameObject("Muzzle");
        pistolMuzzle.transform.SetParent(pp, false);
        pistolMuzzle.transform.localPosition = new Vector3(0, 0.015f, 0.21f);

        // ----- Fuzil FZ-7 Sertão (original): receptor, guarda-mão oliva,
        //       cano longo, freio de boca, coronha, carregador curvo, mira. -----
        var rifle = new GameObject("FuzilFZ7");
        rifle.transform.SetParent(weaponRoot, false);
        var rp = rifle.transform;
        Part(rp, "Receiver", PrimitiveType.Cube, new Vector3(0, 0, -0.02f),
            new Vector3(0.058f, 0.09f, 0.44f), matMetal, Vector3.zero);
        Part(rp, "Handguard", PrimitiveType.Cube, new Vector3(0, -0.005f, 0.33f),
            new Vector3(0.055f, 0.072f, 0.32f), matOlive, Vector3.zero);
        Part(rp, "Barrel", PrimitiveType.Cylinder, new Vector3(0, 0.012f, 0.62f),
            new Vector3(0.03f, 0.17f, 0.03f), matMetal, new Vector3(90f, 0, 0));
        Part(rp, "MuzzleBrake", PrimitiveType.Cylinder, new Vector3(0, 0.012f, 0.80f),
            new Vector3(0.05f, 0.04f, 0.05f), matGrip, new Vector3(90f, 0, 0));
        Part(rp, "Stock", PrimitiveType.Cube, new Vector3(0, -0.03f, -0.36f),
            new Vector3(0.05f, 0.11f, 0.26f), matOlive, new Vector3(-8f, 0, 0));
        Part(rp, "Grip", PrimitiveType.Cube, new Vector3(0, -0.11f, -0.13f),
            new Vector3(0.045f, 0.13f, 0.055f), matGrip, new Vector3(18f, 0, 0));
        Part(rp, "Mag", PrimitiveType.Cube, new Vector3(0, -0.155f, 0.06f),
            new Vector3(0.042f, 0.21f, 0.07f), matMetal, new Vector3(-16f, 0, 0));
        Part(rp, "Foregrip", PrimitiveType.Cube, new Vector3(0, -0.09f, 0.38f),
            new Vector3(0.04f, 0.1f, 0.045f), matGrip, new Vector3(10f, 0, 0));
        Part(rp, "SightPostF", PrimitiveType.Cube, new Vector3(0, 0.075f, 0.44f),
            new Vector3(0.012f, 0.07f, 0.014f), matGrip, Vector3.zero);
        Part(rp, "SightPostR", PrimitiveType.Cube, new Vector3(0, 0.075f, -0.16f),
            new Vector3(0.045f, 0.07f, 0.02f), matGrip, Vector3.zero);
        Part(rp, "SightDot", PrimitiveType.Sphere, new Vector3(0, 0.095f, 0.45f),
            Vector3.one * 0.014f, matSight, Vector3.zero);
        Hand(rp, new Vector3(0f, -0.115f, -0.132f), 18f);   // mão no cabo
        Hand(rp, new Vector3(0f, -0.095f, 0.38f), 10f);     // mão no guarda-mão
        var rifleMuzzle = new GameObject("Muzzle");
        rifleMuzzle.transform.SetParent(rp, false);
        rifleMuzzle.transform.localPosition = new Vector3(0, 0.012f, 0.86f);

        // ----- Soco: luva de couro laranja (some quando há arma na mão). -----
        var fist = new GameObject("LuvaSoco");
        fist.transform.SetParent(weaponRoot, false);
        Part(fist.transform, "Fist", PrimitiveType.Sphere, Vector3.zero,
            new Vector3(0.11f, 0.10f, 0.13f), matGlove, Vector3.zero);
        Part(fist.transform, "Cuff", PrimitiveType.Cylinder, new Vector3(0, 0, -0.09f),
            new Vector3(0.1f, 0.045f, 0.1f), matTan, new Vector3(90f, 0, 0));

        weapons = new[]
        {
            new CombatWeapon { name = "P9 FRONTEIRA", damage = 34, cadence = 0.30f,
                magSize = 12, reloadTime = 1.1f, range = 95f, spreadHip = 1.3f,
                spreadAim = 0.11f, recoil = 0.55f, ammo = 12, reserve = 120,
                reserveMax = 240, model = pistol, muzzle = pistolMuzzle.transform },
            new CombatWeapon { name = "FZ-7 SERTÃO", damage = 23, cadence = 0.115f,
                magSize = 30, reloadTime = 1.8f, range = 150f, spreadHip = 2.0f,
                spreadAim = 0.22f, recoil = 0.38f, ammo = 30, reserve = 180,
                reserveMax = 360, model = rifle, muzzle = rifleMuzzle.transform },
            new CombatWeapon { name = "SOCO", damage = 26, cadence = 0.45f,
                magSize = 0, reloadTime = 0f, range = 2.4f, spreadHip = 0f,
                spreadAim = 0f, recoil = 0f, melee = true, model = fist },
        };
        ShowWeaponModel();
    }

    // Mão humana simples segurando o cabo: palma achatada, dedos enrolados
    // (cápsula na frente do cabo) e polegar — sem mão flutuando na arma.
    void Hand(Transform parent, Vector3 pos, float pitch)
    {
        Part(parent, "HandPalm", PrimitiveType.Sphere, pos,
            new Vector3(0.078f, 0.115f, 0.095f), matSkin, new Vector3(pitch, 0, 0));
        Part(parent, "HandFingers", PrimitiveType.Capsule,
            pos + new Vector3(0f, -0.012f, 0.042f),
            new Vector3(0.082f, 0.052f, 0.05f), matSkin,
            new Vector3(pitch, 0, 90f));
        Part(parent, "HandThumb", PrimitiveType.Capsule,
            pos + new Vector3(-0.042f, 0.028f, 0.02f),
            new Vector3(0.034f, 0.045f, 0.034f), matSkin,
            new Vector3(pitch + 35f, 0, 25f));
    }

    void ShowWeaponModel()
    {
        for (int i = 0; i < weapons.Length; i++)
            if (weapons[i].model) weapons[i].model.SetActive(i == cur);
    }

    void BuildFxPools()
    {
        // Clarão de boca: esfera emissiva achatada + uma luz pontual breve.
        flashGo = Part(transform, "MuzzleFlash", PrimitiveType.Sphere, Vector3.zero,
            new Vector3(0.13f, 0.13f, 0.30f), matFlash, Vector3.zero);
        flashGo.SetActive(false);
        var lightGo = new GameObject("MuzzleLight");
        lightGo.transform.SetParent(transform, false);
        flashLight = lightGo.AddComponent<Light>();
        flashLight.type = LightType.Point;
        flashLight.color = new Color(1f, 0.6f, 0.2f);
        flashLight.range = 7f;
        flashLight.intensity = 0f;
        flashLight.shadows = LightShadows.None;

        // Pool único: 56 nuvens (fumaça/poeira/faísca) + 18 traçantes.
        for (int i = 0; i < 56; i++) fx.Add(MakeFx(PrimitiveType.Sphere, matPuff, false));
        for (int i = 0; i < 18; i++) fx.Add(MakeFx(PrimitiveType.Cube, matTracer, true));
    }

    CombatFxItem MakeFx(PrimitiveType t, Material m, bool tracer)
    {
        var g = Part(transform, tracer ? "Tracer" : "Puff", t, Vector3.zero,
            Vector3.one * 0.1f, m, Vector3.zero);
        g.SetActive(false);
        return new CombatFxItem
        {
            go = g, tr = g.transform, rend = g.GetComponent<MeshRenderer>(),
            block = new MaterialPropertyBlock(), tracer = tracer,
        };
    }

    CombatFxItem NextFx(bool tracer)
    {
        for (int n = 0; n < fx.Count; n++)
        {
            fxCursor = (fxCursor + 1) % fx.Count;
            var it = fx[fxCursor];
            if (it.tracer == tracer && it.life <= 0f) return it;
        }
        return null;
    }

    void SpawnPuff(Vector3 pos, Color color, float size, float life,
        Vector3 vel, float grow, float alpha)
    {
        var it = NextFx(false);
        if (it == null) return;
        it.life = it.maxLife = life;
        it.vel = vel; it.size = size; it.grow = grow; it.alpha = alpha;
        it.color = color;
        it.tr.position = pos;
        it.tr.rotation = Quaternion.identity;
        it.tr.localScale = Vector3.one * size;
        it.go.SetActive(true);
        SetPuffColor(it, alpha);
    }

    void SetPuffColor(CombatFxItem it, float alpha)
    {
        var c = it.color; c.a = alpha;
        it.block.SetColor("_BaseColor", c);
        it.rend.SetPropertyBlock(it.block);
    }

    void SpawnTracer(Vector3 from, Vector3 to)
    {
        var it = NextFx(true);
        if (it == null) return;
        Vector3 d = to - from;
        float len = d.magnitude;
        if (len < 0.5f) return;
        it.life = it.maxLife = 0.06f;
        it.size = 0.02f;
        it.tr.position = from + d * 0.5f;
        it.tr.rotation = Quaternion.LookRotation(d.normalized);
        it.tr.localScale = new Vector3(0.02f, 0.02f, len);
        it.go.SetActive(true);
    }

    void UpdateFx(float dt)
    {
        for (int i = 0; i < fx.Count; i++)
        {
            var it = fx[i];
            if (it.life <= 0f) continue;
            it.life -= dt;
            if (it.life <= 0f) { it.go.SetActive(false); continue; }
            float k = 1f - it.life / it.maxLife; // 0 -> 1
            if (it.tracer)
            {
                var s = it.tr.localScale;
                float w = it.size * (1f - k);
                it.tr.localScale = new Vector3(w, w, s.z);
            }
            else
            {
                it.tr.position += it.vel * dt;
                it.vel *= 1f - 1.6f * dt;
                float sc = it.size * (1f + it.grow * k);
                it.tr.localScale = Vector3.one * sc;
                SetPuffColor(it, it.alpha * (1f - k));
            }
        }
        if (flashT > 0f)
        {
            flashT -= dt;
            if (flashT <= 0f)
            {
                flashGo.SetActive(false);
                flashLight.intensity = 0f;
            }
        }
    }

    // ========================================================================
    // HUD próprio (canvas sortingOrder 50, só com hud.playing)
    // ========================================================================
    void BuildHud()
    {
        if (FindFirstObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem");
            es.transform.SetParent(transform, false);
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }

        canvasRoot = new GameObject("CombatCanvas");
        canvasRoot.transform.SetParent(transform, false);
        var canvas = canvasRoot.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        var scaler = canvasRoot.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        canvasRoot.AddComponent<GraphicRaycaster>();

        // Flash vermelho de dano (atrás dos botões, sem bloquear toque).
        flashOverlay = FullscreenImage("DamageFlash", new Color(0.75f, 0.05f, 0.05f, 0f));

        // Crosshair central: 4 traços + ponto.
        crossRoot = new GameObject("Crosshair");
        crossRoot.transform.SetParent(canvasRoot.transform, false);
        var crt = crossRoot.AddComponent<RectTransform>();
        crt.anchorMin = crt.anchorMax = new Vector2(0.5f, 0.5f);
        crt.anchoredPosition = Vector2.zero;
        crt.sizeDelta = Vector2.zero;
        crossT = CrossBar(new Vector2(3f, 18f));
        crossB = CrossBar(new Vector2(3f, 18f));
        crossL = CrossBar(new Vector2(18f, 3f));
        crossR = CrossBar(new Vector2(18f, 3f));
        var dot = CrossBar(new Vector2(4f, 4f));
        dot.anchoredPosition = Vector2.zero;
        crossRoot.SetActive(false);

        // Hitmarker: X diagonal no centro, branco=acerto, vermelho=queda.
        hitRoot = new GameObject("Hitmarker");
        hitRoot.transform.SetParent(canvasRoot.transform, false);
        var hrt = hitRoot.AddComponent<RectTransform>();
        hrt.anchorMin = hrt.anchorMax = new Vector2(0.5f, 0.5f);
        hrt.anchoredPosition = Vector2.zero;
        hrt.sizeDelta = Vector2.zero;
        hitBars = new RectTransform[4];
        hitImgs = new Image[4];
        for (int i = 0; i < 4; i++)
        {
            var g = new GameObject("HitBar");
            g.transform.SetParent(hitRoot.transform, false);
            var img = g.AddComponent<Image>();
            img.color = Color.white;
            img.raycastTarget = false;
            var sh = g.AddComponent<Shadow>();
            sh.effectColor = new Color(0f, 0f, 0f, 0.85f);
            sh.effectDistance = new Vector2(1f, -1f);
            var r = img.rectTransform;
            r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f);
            r.sizeDelta = new Vector2(20f, 4.5f);
            float sx = (i % 2 == 0) ? -1f : 1f;
            float sy = (i < 2) ? 1f : -1f;
            r.anchoredPosition = new Vector2(sx * 17f, sy * 17f);
            r.localRotation = Quaternion.Euler(0f, 0f, sx * sy * 45f);
            hitBars[i] = r;
            hitImgs[i] = img;
        }
        hitRoot.SetActive(false);

        // Munição/arma no canto superior direito + dica de teclas.
        ammoText = MkText(canvasRoot.transform, new Vector2(1f, 1f),
            new Vector2(-36f, -26f), new Vector2(560f, 130f), 38,
            TextAnchor.UpperRight, Color.white);
        hintText = MkText(canvasRoot.transform, new Vector2(1f, 1f),
            new Vector2(-36f, -150f), new Vector2(560f, 34f), 22,
            TextAnchor.UpperRight, new Color(1f, 1f, 1f, 0.55f));
        hintText.text = "1/2/3 armas · dir. mirar · clique atirar · R recarregar · C agachar";

        // Aviso central (polícia atirando, sem munição...).
        warnText = MkText(canvasRoot.transform, new Vector2(0.5f, 1f),
            new Vector2(0f, -96f), new Vector2(1100f, 60f), 38,
            TextAnchor.MiddleCenter, new Color(1f, 0.45f, 0.2f, 0f));

        // Botões touch: lado direito, meio-alto (âncora 1 / 0.5), longe dos
        // botões existentes do canto inferior direito e do joystick/minimapa.
        buttonsRoot = new GameObject("CombatButtons");
        buttonsRoot.transform.SetParent(canvasRoot.transform, false);
        var brt = buttonsRoot.AddComponent<RectTransform>();
        brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one;
        brt.offsetMin = brt.offsetMax = Vector2.zero;

        MkButton(new Vector2(-112f, 128f), 142f, "ATIRAR", 30,
            () => touchFire = true, () => touchFire = false);
        aimBtnImg = MkButton(new Vector2(-282f, 36f), 112f, "MIRAR", 28,
            () => { touchAim = !touchAim; }, null);
        MkButton(new Vector2(-282f, 196f), 100f, "ARMA", 28,
            () => CycleWeapon(1), null);
        MkButton(new Vector2(-112f, 302f), 118f, "RECARREGAR", 20,
            () => StartReload(), null);
        crouchBtnImg = MkButton(new Vector2(-282f, -96f), 104f, "AGACHAR", 24,
            () => { if (playerCtl) playerCtl.ToggleCrouch(); }, null);

        // Fade preto da morte por cima de tudo.
        fadeOverlay = FullscreenImage("DeathFade", new Color(0f, 0f, 0f, 0f));
        canvasRoot.SetActive(false);
    }

    Image FullscreenImage(string n, Color c)
    {
        var g = new GameObject(n);
        g.transform.SetParent(canvasRoot.transform, false);
        var img = g.AddComponent<Image>();
        img.color = c;
        img.raycastTarget = false;
        var r = img.rectTransform;
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = r.offsetMax = Vector2.zero;
        return img;
    }

    RectTransform CrossBar(Vector2 size)
    {
        var g = new GameObject("Bar");
        g.transform.SetParent(crossRoot.transform, false);
        var img = g.AddComponent<Image>();
        img.color = new Color(1f, 1f, 1f, 0.92f);
        img.raycastTarget = false;
        var sh = g.AddComponent<Shadow>();
        sh.effectColor = new Color(0f, 0f, 0f, 0.8f);
        sh.effectDistance = new Vector2(1f, -1f);
        var r = img.rectTransform;
        r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f);
        r.sizeDelta = size;
        return r;
    }

    Text MkText(Transform parent, Vector2 anchor, Vector2 pos, Vector2 size,
        int fontSize, TextAnchor align, Color color)
    {
        var g = new GameObject("Text");
        g.transform.SetParent(parent, false);
        var t = g.AddComponent<Text>();
        t.font = font;
        t.fontSize = fontSize;
        t.fontStyle = FontStyle.Bold;
        t.alignment = align;
        t.color = color;
        t.raycastTarget = false;
        var sh = g.AddComponent<Shadow>();
        sh.effectColor = new Color(0f, 0f, 0f, 0.75f);
        sh.effectDistance = new Vector2(2f, -2f);
        var r = t.rectTransform;
        r.anchorMin = r.anchorMax = anchor;
        r.pivot = anchor;
        r.anchoredPosition = pos;
        r.sizeDelta = size;
        return t;
    }

    Image MkButton(Vector2 pos, float size, string label, int fontSize,
        System.Action down, System.Action up)
    {
        var g = new GameObject(label);
        g.transform.SetParent(buttonsRoot.transform, false);
        var img = g.AddComponent<Image>();
        img.color = new Color(0f, 0f, 0f, 0.38f);
        var r = img.rectTransform;
        r.anchorMin = r.anchorMax = new Vector2(1f, 0.5f);
        r.anchoredPosition = pos;
        r.sizeDelta = new Vector2(size, size);

        var tGo = new GameObject("T");
        tGo.transform.SetParent(g.transform, false);
        var t = tGo.AddComponent<Text>();
        t.font = font;
        t.fontSize = fontSize;
        t.fontStyle = FontStyle.Bold;
        t.color = Color.white;
        t.text = label;
        t.alignment = TextAnchor.MiddleCenter;
        t.raycastTarget = false;
        var tr = t.rectTransform;
        tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
        tr.offsetMin = tr.offsetMax = Vector2.zero;

        var trig = g.AddComponent<EventTrigger>();
        AddEntry(trig, EventTriggerType.PointerDown, down);
        if (up != null)
        {
            AddEntry(trig, EventTriggerType.PointerUp, up);
            AddEntry(trig, EventTriggerType.PointerExit, up);
        }
        return img;
    }

    void AddEntry(EventTrigger trig, EventTriggerType type, System.Action act)
    {
        var e = new EventTrigger.Entry { eventID = type };
        e.callback.AddListener(_ => act());
        trig.triggers.Add(e);
    }

    void Warn(string msg)
    {
        warnText.text = msg;
        warnT = 2.6f;
    }

    void WarnPolice(string msg)
    {
        if (warnPoliceCd > 0f) return; // sem spam a cada tiro
        warnPoliceCd = 6f;
        Warn(msg);
    }

    // ========================================================================
    // Registro de atores (re-scan periódico: pega respawns/objetos novos)
    // ========================================================================
    void ScanActors()
    {
        foreach (var w in FindObjectsByType<NpcWalker>(FindObjectsSortMode.None))
        {
            if (victimByComp.ContainsKey(w)) continue;
            var v = new CombatVictim
            {
                comp = w, tr = w.transform, isNpc = true, baseSpeed = w.speed,
                home = w.transform.position, homeRot = w.transform.rotation,
            };
            victims.Add(v);
            victimByComp[w] = v;
            AddHitbox(w.gameObject, v, null, null, true);
        }
        foreach (var a in FindObjectsByType<Animal>(FindObjectsSortMode.None))
        {
            if (victimByComp.ContainsKey(a)) continue;
            var v = new CombatVictim
            {
                comp = a, tr = a.transform, isNpc = false, hp = 60f, maxHp = 60f,
                baseSpeed = a.speed, home = a.transform.position,
                homeRot = a.transform.rotation,
            };
            victims.Add(v);
            victimByComp[a] = v;
            AddHitbox(a.gameObject, v, null, null, false);
        }
        foreach (var c in FindObjectsByType<TrafficCar>(FindObjectsSortMode.None))
        {
            if (carByComp.ContainsKey(c)) continue;
            var s = new CombatCarState
            {
                comp = c, tr = c.transform, isPolice = false, baseSpeed = c.speed,
            };
            cars.Add(s);
            carByComp[c] = s;
            AddHitbox(c.gameObject, null, c, null, false);
        }
        foreach (var p in FindObjectsByType<PoliceAI>(FindObjectsSortMode.None))
        {
            if (carByComp.ContainsKey(p)) continue;
            var s = new CombatCarState
            {
                comp = p, tr = p.transform, isPolice = true, hp = 220f, maxHp = 220f,
                baseSpeed = p.chaseSpeed,
            };
            cars.Add(s);
            carByComp[p] = s;
            AddHitbox(p.gameObject, null, null, p, false);
        }
        // Limpa referências destruídas (troca de cena etc.).
        for (int i = victims.Count - 1; i >= 0; i--)
            if (victims[i].comp == null) victims.RemoveAt(i);
        for (int i = cars.Count - 1; i >= 0; i--)
            if (cars[i].comp == null) cars.RemoveAt(i);
    }

    void AddHitbox(GameObject go, CombatVictim v, TrafficCar car, PoliceAI police,
        bool humanoid)
    {
        var hb = go.GetComponent<CombatHitbox>();
        if (hb == null) hb = go.AddComponent<CombatHitbox>();
        hb.victim = v; hb.car = car; hb.police = police;
        // Só cria collider se o objeto não tiver nenhum (carros já têm sólidos;
        // NPC/animal não têm — ganham trigger, que não bloqueia movimento).
        if (go.GetComponentInChildren<Collider>() != null) return;
        if (v != null && humanoid)
        {
            var cap = go.AddComponent<CapsuleCollider>();
            cap.isTrigger = true;
            cap.radius = 0.36f;
            cap.height = 1.75f;
            cap.center = Vector3.zero;
        }
        else if (v != null)
        {
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(0.85f, 1.1f, 2.3f);
            box.center = new Vector3(0f, 0.35f, 0f);
        }
        else
        {
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(1.95f, 1.35f, 4.85f);
            box.center = new Vector3(0f, 0.55f, 0f);
        }
    }

    // ========================================================================
    // Loop principal
    // ========================================================================
    void Update()
    {
        var g = FrontierGame.I;
        if (g == null || g.player == null) return; // aguarda o jogo existir
        if (!built) Build();
        float dt = Time.deltaTime;

        // Jogador pode ter sido recriado: reanexa a arma.
        if (playerTr != g.player)
        {
            playerTr = g.player;
            playerCtl = playerTr.GetComponent<PlayerController>();
            rig = (playerCtl && playerCtl.cameraRig)
                ? playerCtl.cameraRig.GetComponent<CameraRig>() : null;
            weaponRoot.SetParent(playerTr, false);
            lastPlayerPos = playerTr.position;
        }
        if (cam == null) cam = Camera.main; // FOV é do CameraRig

        bool playing = g.hud == null || g.hud.playing;
        bool inCar = g.hud != null && g.hud.inCar;
        canvasRoot.SetActive(playing);
        buttonsRoot.SetActive(playing && !inCar && !dead);
        bool showWeapon = !inCar && !(playerCtl && playerCtl.SwimBlend > 0.55f);
        if (weaponRoot.gameObject.activeSelf != showWeapon)
            weaponRoot.gameObject.SetActive(showWeapon);

        scanT -= dt;
        if (scanT <= 0f) { scanT = 2f; ScanActors(); }

        // Velocidade do jogador (p/ balanço da arma e dispersão).
        if (dt > 0f)
        {
            Vector3 dp = playerTr.position - lastPlayerPos; dp.y = 0f;
            playerSpeed = Mathf.Lerp(playerSpeed, dp.magnitude / dt, 8f * dt);
            lastPlayerPos = playerTr.position;
        }

        UpdateVictims(dt);
        UpdateCars(dt);
        UpdateFx(dt);
        UpdatePoliceFire(g, dt, playing, inCar);
        UpdateHealth(g, dt, playing);

        bool busy = playerCtl != null
            && (playerCtl.IsSwimming || playerCtl.IsVaulting);
        bool canAct = playing && !inCar && !dead && !busy;
        if (canAct) HandleInput(g, dt);
        else { touchFire = false; steadyAim = false; }
        if (playerCtl) playerCtl.aimBlend = aimBlend;
        if (rig) rig.SetAimBlend(aimBlend);

        UpdateWeaponPose(dt, canAct);
        UpdateHud(g, dt, playing, inCar);
    }

    // ========================================================================
    // Entrada: troca de arma, mira, tiro, recarga
    // ========================================================================
    void HandleInput(FrontierGame g, float dt)
    {
        if (Input.GetKeyDown(KeyCode.Alpha1)) Equip(0);
        if (Input.GetKeyDown(KeyCode.Alpha2)) Equip(1);
        if (Input.GetKeyDown(KeyCode.Alpha3)) Equip(2);
        if (Input.GetKeyDown(KeyCode.Q)) CycleWeapon(1);
        float wheel = Input.GetAxis("Mouse ScrollWheel");
        if (wheel > 0.01f) CycleWeapon(1);
        else if (wheel < -0.01f) CycleWeapon(-1);
        if (Input.GetKeyDown(KeyCode.R)) StartReload();

        var w = weapons[cur];
        bool aiming = (Input.GetMouseButton(1) || touchAim) && !w.melee;
        aimBlend = Mathf.MoveTowards(aimBlend, aiming ? 1f : 0f, 9f * dt);
        steadyAim = aiming && playerSpeed < 1.3f
            && (Input.GetKey(KeyCode.LeftShift)
                || Input.GetKey(KeyCode.RightShift));

        // Mirando (ou atirando): personagem encara a direção da câmera.
        bool firing = Input.GetMouseButton(0) || touchFire;
        if ((aiming || firing) && cam != null)
        {
            Vector3 f = cam.transform.forward; f.y = 0f;
            if (f.sqrMagnitude > 0.001f)
                playerTr.rotation = Quaternion.Slerp(playerTr.rotation,
                    Quaternion.LookRotation(f.normalized), 18f * dt);
        }

        fireCd -= dt;
        if (reloadT > 0f)
        {
            reloadT -= dt;
            if (reloadT <= 0f) FinishReload();
        }
        else if (firing && fireCd <= 0f)
        {
            if (w.melee) Punch(g);
            else if (w.ammo > 0) Shoot(g);
            else { Warn("Sem munição — recarregando!"); StartReload(); fireCd = 0.35f; }
        }
    }

    void Equip(int idx)
    {
        if (idx == cur || idx < 0 || idx >= weapons.Length) return;
        cur = idx;
        reloadT = 0f;
        fireCd = Mathf.Max(fireCd, 0.25f);
        switchT = 1f;
        ShowWeaponModel();
        lastAmmoStr = ""; // força atualizar HUD
    }

    void CycleWeapon(int dir)
    {
        Equip((cur + dir + weapons.Length) % weapons.Length);
    }

    void StartReload()
    {
        var w = weapons[cur];
        if (w.melee || reloadT > 0f) return;
        if (w.ammo >= w.magSize) return;
        if (w.reserve <= 0) { Warn("Reserva vazia!"); return; }
        reloadTotal = w.reloadTime;
        reloadT = w.reloadTime;
        lastAmmoStr = "";
    }

    void FinishReload()
    {
        var w = weapons[cur];
        int need = w.magSize - w.ammo;
        int take = Mathf.Min(need, w.reserve);
        w.ammo += take;
        w.reserve -= take;
        lastAmmoStr = "";
    }

    // ========================================================================
    // Tiro hitscan / soco
    // ========================================================================
    void GetAimRay(out Vector3 origin, out Vector3 dir)
    {
        if (cam != null)
        {
            origin = cam.transform.position;
            dir = cam.transform.forward;
        }
        else
        {
            origin = playerTr.position + Vector3.up * 0.6f;
            dir = playerTr.forward;
        }
    }

    void Shoot(FrontierGame g)
    {
        var w = weapons[cur];
        w.ammo--;
        fireCd = w.cadence;
        kick = Mathf.Min(kick + w.recoil, 1.4f);
        bloom = Mathf.Min(bloom + w.recoil * 0.008f, 0.028f);
        // Recuo empurra a câmera (menos mirando) e o rig recupera sozinho.
        if (rig) rig.AddRecoil(w.recoil * Mathf.Lerp(0.85f, 0.5f, aimBlend),
            Random.Range(-0.16f, 0.16f) * w.recoil);
        lastAmmoStr = "";

        GetAimRay(out Vector3 origin, out Vector3 dir);
        if (aimBlend > 0.35f) dir = AimAssist(origin, dir, w.range);
        float crouchMul = (playerCtl && playerCtl.IsCrouching) ? 0.55f : 1f;
        float spreadDeg = (Mathf.Lerp(w.spreadHip, w.spreadAim, aimBlend)
            + bloom * 57f
            + playerSpeed * 0.12f * (1f - aimBlend * 0.65f))
            * crouchMul * (steadyAim ? 0.45f : 1f);
        float s = Mathf.Tan(spreadDeg * Mathf.Deg2Rad);
        Vector3 right = cam != null ? cam.transform.right : playerTr.right;
        Vector3 up = cam != null ? cam.transform.up : Vector3.up;
        dir = (dir + right * Random.Range(-s, s) + up * Random.Range(-s, s)).normalized;

        Vector3 muzzlePos = w.muzzle != null ? w.muzzle.position
            : playerTr.position + Vector3.up * 0.5f + playerTr.forward * 0.4f;
        MuzzleFlash(muzzlePos, dir);

        Vector3 end = origin + dir * w.range;
        if (RaycastWorld(origin, dir, w.range, out RaycastHit hit))
        {
            end = hit.point;
            int res = ResolveHit(g, hit, dir, w.damage);
            if (res > 0) ShowHitmarker(res > 1);
        }
        SpawnTracer(muzzlePos, end);

        // Tiro ouvido por pedestre perto = crime (com cooldown de estrela).
        for (int i = 0; i < victims.Count; i++)
        {
            var v = victims[i];
            if (!v.isNpc || v.down || v.comp == null) continue;
            if (Vector3.Distance(v.tr.position, playerTr.position) < 24f)
            {
                v.fleeT = Mathf.Max(v.fleeT, 3.5f);
                v.fleeFrom = playerTr.position;
                ReportCrime(g);
            }
        }
    }

    // Assistência leve de mira (mobile/gamepad): só mirando, alvo a <3,5°
    // do centro e com linha de visão — curva o tiro p/ o peito, nunca
    // atravessa parede nem acerta quem está fora do retículo.
    Vector3 AimAssist(Vector3 origin, Vector3 dir, float range)
    {
        Vector3 bestPoint = Vector3.zero;
        float bestAngle = 3.5f;
        for (int i = 0; i < victims.Count; i++)
        {
            var v = victims[i];
            if (v.down || v.comp == null) continue;
            Vector3 pt = v.tr.position + Vector3.up * 0.25f;
            ConsiderAssist(origin, dir, range, pt, ref bestPoint, ref bestAngle);
        }
        for (int i = 0; i < cars.Count; i++)
        {
            var c = cars[i];
            if (c.comp == null) continue;
            Vector3 pt = c.tr.position + Vector3.up * 0.45f;
            ConsiderAssist(origin, dir, range, pt, ref bestPoint, ref bestAngle);
        }
        if (bestAngle >= 3.5f) return dir;
        Vector3 to = bestPoint - origin;
        float dist = to.magnitude;
        // Parede no caminho cancela a assistência.
        if (RaycastWorld(origin, to.normalized, dist - 0.7f,
                out RaycastHit block) && block.distance < dist - 1.1f)
            return dir;
        return Vector3.Slerp(dir, to.normalized, 0.72f).normalized;
    }

    void ConsiderAssist(Vector3 origin, Vector3 dir, float range, Vector3 pt,
        ref Vector3 bestPoint, ref float bestAngle)
    {
        Vector3 to = pt - origin;
        float dist = to.magnitude;
        if (dist < 2.5f || dist > range) return;
        float angle = Vector3.Angle(dir, to / dist);
        if (angle < bestAngle) { bestAngle = angle; bestPoint = pt; }
    }

    void ShowHitmarker(bool kill)
    {
        hitT = 1f;
        hitKill = kill;
    }

    void MuzzleFlash(Vector3 pos, Vector3 dir)
    {
        flashGo.transform.position = pos + dir * 0.08f;
        flashGo.transform.rotation = Quaternion.LookRotation(dir)
            * Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));
        float sc = Random.Range(0.8f, 1.25f);
        flashGo.transform.localScale = new Vector3(0.13f * sc, 0.13f * sc, 0.30f * sc);
        flashGo.SetActive(true);
        flashLight.transform.position = pos + dir * 0.15f;
        flashLight.intensity = 2.4f;
        flashT = 0.045f;
    }

    // Raycast ignorando o próprio jogador/arma, marcadores e triggers que
    // não são hitboxes de combate (zonas de outras frentes não bloqueiam tiro).
    bool RaycastWorld(Vector3 origin, Vector3 dir, float range,
        out RaycastHit best, bool ignoreVictims = false)
    {
        best = default;
        int n = Physics.RaycastNonAlloc(origin, dir, hitBuf, range, ~0,
            QueryTriggerInteraction.Collide);
        float bestDist = float.MaxValue;
        bool found = false;
        for (int i = 0; i < n; i++)
        {
            var h = hitBuf[i];
            if (h.distance >= bestDist || h.distance < 0.05f) continue;
            var t = h.transform;
            if (playerTr != null && t.IsChildOf(playerTr)) continue;
            if (h.collider.isTrigger && t.GetComponentInParent<CombatHitbox>() == null)
                continue;
            var hbSkip = t.GetComponentInParent<CombatHitbox>();
            if (hbSkip != null && hbSkip.victim != null
                && (hbSkip.victim.down || ignoreVictims))
                continue; // corpo caído/pedestre não é cobertura
            if (t.GetComponentInParent<MissionMarker>() != null) continue;
            best = h;
            bestDist = h.distance;
            found = true;
        }
        return found;
    }

    int ResolveHit(FrontierGame g, RaycastHit hit, Vector3 dir, int damage)
    {
        var hb = hit.transform.GetComponentInParent<CombatHitbox>();
        if (hb != null && hb.victim != null)
        {
            bool down = DamageVictim(g, hb.victim, damage, dir);
            SpawnPuff(hit.point, new Color(0.55f, 0.12f, 0.12f), 0.16f, 0.35f,
                dir * 1.2f + Vector3.up * 0.6f, 1.5f, 0.75f);
            return down ? 2 : 1;
        }
        var traffic = hb != null && hb.car != null ? hb.car
            : hit.transform.GetComponentInParent<TrafficCar>();
        var police = hb != null && hb.police != null ? hb.police
            : hit.transform.GetComponentInParent<PoliceAI>();
        if (traffic != null && carByComp.TryGetValue(traffic, out var cs1))
        {
            bool wreck1 = DamageCar(g, cs1, damage);
            ImpactSparks(hit);
            return wreck1 ? 2 : 1;
        }
        if (police != null && carByComp.TryGetValue(police, out var cs2))
        {
            bool wreck2 = DamageCar(g, cs2, damage);
            ReportCrime(g);
            ImpactSparks(hit);
            return wreck2 ? 2 : 1;
        }
        // Cenário / carro do jogador / resto: poeira e faísca.
        SpawnPuff(hit.point, new Color(0.62f, 0.58f, 0.5f), 0.14f, 0.45f,
            hit.normal * 0.9f + Vector3.up * 0.5f, 2f, 0.55f);
        ImpactSparks(hit);
        return 0;
    }

    void ImpactSparks(RaycastHit hit)
    {
        for (int i = 0; i < 2; i++)
        {
            Vector3 v = hit.normal * Random.Range(1f, 2.2f)
                + new Vector3(Random.Range(-0.8f, 0.8f), Random.Range(0.4f, 1.4f),
                    Random.Range(-0.8f, 0.8f));
            SpawnPuff(hit.point, new Color(1f, 0.72f, 0.25f), 0.045f, 0.22f,
                v, -0.4f, 0.95f);
        }
    }

    void Punch(FrontierGame g)
    {
        var w = weapons[cur];
        fireCd = w.cadence;
        punchT = 1f;
        Vector3 fwd = playerTr.forward; fwd.y = 0f; fwd.Normalize();
        Vector3 chest = playerTr.position + Vector3.up * 0.35f;

        CombatVictim best = null;
        float bestDist = w.range;
        for (int i = 0; i < victims.Count; i++)
        {
            var v = victims[i];
            if (v.down || v.comp == null) continue;
            Vector3 d = v.tr.position - playerTr.position; d.y = 0f;
            float dist = d.magnitude;
            if (dist < bestDist && dist > 0.01f
                && Vector3.Dot(fwd, d / dist) > 0.45f)
            {
                best = v; bestDist = dist;
            }
        }
        if (best != null)
        {
            best.tr.position += fwd * 0.55f; // empurrão do soco
            if (playerCtl) playerCtl.AddImpulse(fwd * 1.1f); // avanço do soco
            ShowHitmarker(DamageVictim(g, best, w.damage, fwd));
            SpawnPuff(chest + fwd * bestDist, new Color(0.9f, 0.85f, 0.7f),
                0.15f, 0.3f, fwd * 0.8f + Vector3.up * 0.4f, 1.6f, 0.6f);
            return;
        }
        // Soco em carro de trânsito: amassa um pouco e solta faísca.
        for (int i = 0; i < cars.Count; i++)
        {
            var c = cars[i];
            if (c.comp == null) continue;
            Vector3 d = c.tr.position - playerTr.position; d.y = 0f;
            if (d.magnitude < 3.1f && Vector3.Dot(fwd, d.normalized) > 0.4f)
            {
                ShowHitmarker(DamageCar(g, c, 5));
                if (c.isPolice) ReportCrime(g);
                SpawnPuff(chest + fwd * 1.6f, new Color(1f, 0.72f, 0.25f),
                    0.06f, 0.25f, Vector3.up * 0.8f, 0.5f, 0.9f);
                return;
            }
        }
    }

    // ========================================================================
    // Dano em NPCs/animais/carros + crime
    // ========================================================================
    void ReportCrime(FrontierGame g)
    {
        if (Time.time < nextCrimeTime) return;
        nextCrimeTime = Time.time + 10f; // no máximo 1 estrela a cada 10 s
        g.AddWanted(1);
    }

    bool DamageVictim(FrontierGame g, CombatVictim v, int damage, Vector3 dir)
    {
        if (v.down || v.comp == null) return false;
        v.hp -= damage;
        v.fleeT = 4.5f;
        v.fleeFrom = playerTr.position;
        if (v.isNpc) ReportCrime(g);
        if (v.hp > 0f) return false;

        // Cai no chão, some da rotina e renasce depois no ponto de origem.
        v.down = true;
        v.respawnT = 20f;
        v.comp.enabled = false;
        float yaw = v.tr.eulerAngles.y;
        v.tr.rotation = Quaternion.Euler(-88f, yaw, 0f);
        var p = v.tr.position;
        v.tr.position = new Vector3(p.x, v.home.y - 0.55f, p.z);
        if (v.isNpc) nextCrimeTime = Mathf.Min(nextCrimeTime, Time.time + 4f);
        return true;
    }

    void UpdateVictims(float dt)
    {
        for (int i = 0; i < victims.Count; i++)
        {
            var v = victims[i];
            if (v.comp == null) continue;
            if (v.down)
            {
                v.respawnT -= dt;
                if (v.respawnT <= 0f)
                {
                    v.down = false;
                    v.hp = v.maxHp;
                    v.fleeT = 0f;
                    v.tr.position = v.home;
                    v.tr.rotation = v.homeRot;
                    SetVictimSpeed(v, v.baseSpeed);
                    v.comp.enabled = true;
                }
                continue;
            }
            if (v.fleeT > 0f)
            {
                v.fleeT -= dt;
                SetVictimSpeed(v, v.baseSpeed + 3.4f);
                // Corre para longe do atirador, além da rotina própria.
                Vector3 away = v.tr.position - v.fleeFrom; away.y = 0f;
                if (away.sqrMagnitude > 0.01f)
                    v.tr.position += away.normalized * 2.6f * dt;
                if (v.fleeT <= 0f) SetVictimSpeed(v, v.baseSpeed);
            }
        }
    }

    void SetVictimSpeed(CombatVictim v, float s)
    {
        if (v.comp is NpcWalker w) w.speed = s;
        else if (v.comp is Animal a) a.speed = s;
    }

    bool DamageCar(FrontierGame g, CombatCarState c, int damage)
    {
        if (c.comp == null || c.wrecked) return false;
        c.hp -= damage;
        if (!c.isPolice) ReportCrime(g);
        if (c.hp <= 0f)
        {
            c.hp = 0f;
            c.wrecked = true;
            c.repairT = c.isPolice ? 22f : 30f;
            SetCarSpeed(c, 0f);
            if (c.isPolice)
            {
                c.comp.enabled = false; // viatura fora de ação por um tempo
                Warn("Viatura neutralizada! Aproveite para fugir.");
            }
        }
        else if (c.hp < c.maxHp * 0.35f)
        {
            SetCarSpeed(c, c.baseSpeed * 0.45f); // motor falhando
        }
        return c.wrecked;
    }

    void SetCarSpeed(CombatCarState c, float s)
    {
        if (c.comp is TrafficCar t) t.speed = s;
        else if (c.comp is PoliceAI p) { p.chaseSpeed = s; p.patrolSpeed = s * 0.5f; }
    }

    void UpdateCars(float dt)
    {
        for (int i = 0; i < cars.Count; i++)
        {
            var c = cars[i];
            if (c.comp == null) continue;
            float frac = c.hp / c.maxHp;
            if (c.wrecked)
            {
                c.repairT -= dt;
                if (c.repairT <= 0f)
                {
                    c.wrecked = false;
                    c.hp = c.maxHp;
                    SetCarSpeed(c, c.baseSpeed);
                    c.comp.enabled = true;
                }
            }
            // Fumaça progressiva: leve abaixo de 65%, densa/preta e fogo na pane.
            if (frac < 0.65f)
            {
                c.smokeT -= dt;
                float interval = c.wrecked ? 0.07f : Mathf.Lerp(0.08f, 0.4f, frac / 0.65f);
                if (c.smokeT <= 0f)
                {
                    c.smokeT = interval;
                    Vector3 pos = c.tr.position + c.tr.forward * 1.7f
                        + Vector3.up * 0.95f
                        + new Vector3(Random.Range(-0.25f, 0.25f), 0f,
                            Random.Range(-0.25f, 0.25f));
                    float dark = Mathf.Lerp(0.12f, 0.55f, frac);
                    SpawnPuff(pos, new Color(dark, dark, dark),
                        c.wrecked ? 0.55f : 0.38f, 1.7f,
                        Vector3.up * Random.Range(1.3f, 2f), 2.2f, 0.5f);
                    if (c.wrecked && Random.value < 0.6f)
                        SpawnPuff(pos + Vector3.up * 0.1f,
                            new Color(1f, 0.45f, 0.08f), 0.34f, 0.4f,
                            Vector3.up * 1.1f, 0.8f, 0.85f);
                }
            }
        }
    }

    // ========================================================================
    // Polícia atira de volta (wanted >= 2), vida, morte e respawn
    // ========================================================================
    void UpdatePoliceFire(FrontierGame g, float dt, bool playing, bool inCar)
    {
        if (g.wanted >= 2 && prevWanted < 2)
            policeFireT = Mathf.Max(policeFireT, 2.4f); // graça p/ fugir/cobrir
        prevWanted = g.wanted;
        warnPoliceCd -= dt;
        if (!playing || dead || g.wanted < 2) { policeFireT = 1.2f; return; }
        CombatCarState nearest = null;
        float bestDist = 48f;
        for (int i = 0; i < cars.Count; i++)
        {
            var c = cars[i];
            if (!c.isPolice || c.wrecked || c.comp == null || !c.comp.enabled) continue;
            float d = Vector3.Distance(c.tr.position, playerTr.position);
            if (d < bestDist) { bestDist = d; nearest = c; }
        }
        if (nearest == null) { policeFireT = 0.8f; return; }

        policeFireT -= dt;
        if (policeFireT > 0f) return;
        policeFireT = Mathf.Max(0.95f, 2.3f - g.wanted * 0.22f)
            * Random.Range(0.85f, 1.25f);

        Vector3 from = nearest.tr.position + Vector3.up * 1.15f
            + nearest.tr.forward * 1.6f;
        Vector3 chest = playerTr.position + Vector3.up * 0.35f;
        // Linha de visão: parede/prédio entre a viatura e o jogador bloqueia.
        Vector3 toPlayer = chest - from;
        float dist = toPlayer.magnitude;
        if (RaycastWorld(from, toPlayer.normalized, dist - 0.8f,
                out RaycastHit block, true)
            && block.distance < dist - 1.2f)
        {
            SpawnTracer(from, block.point);
            ImpactSparks(block);
            WarnPolice("A polícia está atirando! Use cobertura e fuja.");
            return;
        }

        // Justiça: teto de acerto menor, cai com distância, agachar/correr/
        // carro protegem — cobertura de verdade continua bloqueando acima.
        float hitChance = Mathf.Clamp(0.55f - bestDist * 0.008f, 0.12f, 0.55f);
        if (inCar) hitChance *= 0.55f;
        if (playerCtl && playerCtl.IsCrouching) hitChance *= 0.68f;
        if (playerSpeed > 4.2f) hitChance *= 0.82f;
        if (playerCtl && playerCtl.IsSwimming) hitChance *= 0.6f;
        bool hit = Random.value < hitChance;
        Vector3 end = chest + (hit ? Vector3.zero
            : new Vector3(Random.Range(-1.6f, 1.6f), Random.Range(-0.4f, 1.2f),
                Random.Range(-1.6f, 1.6f)));
        MuzzleFlash(from, toPlayer.normalized);
        SpawnTracer(from, end);
        WarnPolice("A polícia abriu fogo! Despiste as estrelas ou aguente.");
        if (hit)
        {
            float dmg = Random.Range(5f, 9f) * (inCar ? 0.5f : 1f);
            DamagePlayer(g, dmg, inCar);
        }
        else
        {
            SpawnPuff(end, new Color(0.62f, 0.58f, 0.5f), 0.13f, 0.4f,
                Vector3.up * 0.6f, 2f, 0.5f);
        }
    }

    void DamagePlayer(FrontierGame g, float dmg, bool inCar)
    {
        if (dead) return;
        lastDamageTime = Time.time;
        g.health -= dmg;
        var c = flashOverlay.color;
        c.a = Mathf.Min(0.5f, c.a + 0.38f);
        flashOverlay.color = c;
        // Dentro do carro a lataria protege: não morre dirigindo (o estado
        // entrar/sair do carro pertence a outra frente).
        if (inCar) g.health = Mathf.Max(g.health, 1f);
        g.RefreshHud();
        if (g.health <= 0f) Die(g);
    }

    void Die(FrontierGame g)
    {
        dead = true;
        deathT = 0f;
        deathFine = Mathf.Min(g.money, 400 + 250 * g.wanted);
        touchFire = false;
        touchAim = false;
        if (playerCtl != null) playerCtl.controlEnabled = false;
    }

    void Respawn(FrontierGame g)
    {
        g.AddMoney(-deathFine);
        g.wanted = 0;
        g.health = 100f;
        playerTr.position = SpawnPos;
        playerTr.rotation = Quaternion.Euler(0f, 90f, 0f); // olhando p/ leste
        lastPlayerPos = SpawnPos;
        // Se entrou no carro durante o fade da morte, traz o carro junto p/
        // não quebrar o estado entrar/sair (que é de outra frente).
        if (g.hud != null && g.hud.inCar)
        {
            var carCtl = FindFirstObjectByType<CarController>();
            if (carCtl != null)
            {
                carCtl.transform.position = new Vector3(9f, 0.7f, -32f);
                carCtl.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
                var rb = carCtl.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
        }
        for (int i = 0; i < weapons.Length; i++)
        {
            if (weapons[i].melee) continue;
            weapons[i].ammo = weapons[i].magSize;
            weapons[i].reserve = Mathf.Max(weapons[i].reserve, weapons[i].reserveMax / 2);
        }
        reloadT = 0f;
        lastAmmoStr = "";
        g.RefreshHud();
        g.SetObjective("Você acordou na orla. Multa de $ " + deathFine
            + " paga — vida que segue em Frontier County.");
        g.Save();
        if (playerCtl != null && (g.hud == null || g.hud.playing))
            playerCtl.controlEnabled = true;
    }

    void UpdateHealth(FrontierGame g, float dt, bool playing)
    {
        if (dead)
        {
            deathT += dt;
            float a = deathT < 0.9f ? deathT / 0.9f
                : deathT < 1.5f ? 1f
                : Mathf.Max(0f, 1f - (deathT - 1.5f) / 0.9f);
            var fc = fadeOverlay.color; fc.a = a; fadeOverlay.color = fc;
            if (deathT >= 0.95f && deathT - dt < 0.95f) Respawn(g);
            if (deathT >= 2.45f) dead = false;
            return;
        }
        if (!playing) return;
        // Regeneração fora de combate.
        if (g.health > 0f && g.health < 100f && Time.time - lastDamageTime > 8f)
        {
            g.health = Mathf.Min(100f, g.health + 5f * dt);
            regenHudT -= dt;
            if (regenHudT <= 0f) { regenHudT = 0.25f; g.RefreshHud(); }
        }
    }

    // ========================================================================
    // Pose da arma na mão + FOV da mira
    // ========================================================================
    void UpdateWeaponPose(float dt, bool canAct)
    {
        if (weaponRoot == null) return;
        if (!canAct) aimBlend = Mathf.MoveTowards(aimBlend, 0f, 7f * dt);
        kick = Mathf.MoveTowards(kick, 0f, 6f * dt);
        bloom = Mathf.MoveTowards(bloom, 0f, 0.09f * dt);
        punchT = Mathf.Max(0f, punchT - dt / 0.32f);
        switchT = Mathf.Max(0f, switchT - dt / 0.28f);

        var w = weapons[cur];
        // Posição na mão direita: quadril baixo -> ombro ao mirar.
        float crouch = playerCtl ? playerCtl.CrouchBlend : 0f;
        Vector3 hip = new Vector3(0.34f, 0.28f - crouch * 0.16f, 0.30f);
        Vector3 aim = new Vector3(0.25f, 0.52f - crouch * 0.16f, 0.36f);
        Vector3 pos = Vector3.Lerp(hip, aim, aimBlend);
        float pitch = Mathf.Lerp(12f, 0f, aimBlend); // cano levemente p/ baixo no quadril

        // Balanço ao andar/correr (some ao mirar).
        bobPhase += dt * (4f + playerSpeed * 1.6f);
        float bobAmt = Mathf.Clamp01(playerSpeed / 5f) * (1f - aimBlend * 0.85f);
        pos.y += Mathf.Sin(bobPhase * 2f) * 0.014f * bobAmt;
        pos.x += Mathf.Cos(bobPhase) * 0.010f * bobAmt;

        // Recuo, recarga (inclina a arma) e troca (abaixa e levanta).
        pos.z -= kick * 0.055f;
        pitch -= kick * 7f;
        if (reloadT > 0f && reloadTotal > 0f)
        {
            float k = Mathf.Sin((1f - reloadT / reloadTotal) * Mathf.PI);
            pitch += k * 38f;
            pos.y -= k * 0.07f;
        }
        float sw = Mathf.Sin(switchT * Mathf.PI);
        pos.y -= sw * 0.16f;
        pitch += sw * 30f;

        // Soco: luva avança rápido e volta.
        if (w.melee)
        {
            float k = Mathf.Sin((1f - punchT) * Mathf.PI);
            pos = new Vector3(0.32f, 0.42f, 0.30f + k * 0.55f);
            pitch = -k * 12f;
        }

        weaponRoot.localPosition = pos;
        weaponRoot.localRotation = Quaternion.Euler(pitch, 0f,
            Mathf.Sin(bobPhase) * 2.2f * bobAmt);

        // FOV de mira/velocidade é do CameraRig (aimBlend informado no
        // Update): um dono só, sem dois sistemas lutando pelo mesmo valor.
    }

    // ========================================================================
    // HUD: munição, crosshair, avisos, flash de dano
    // ========================================================================
    void UpdateHud(FrontierGame g, float dt, bool playing, bool inCar)
    {
        ammoText.gameObject.SetActive(!inCar);
        hintText.gameObject.SetActive(!inCar);
        var w = weapons[cur];
        string s;
        if (w.melee) s = w.name + "\n—";
        else if (reloadT > 0f) s = w.name + "\nRECARREGANDO...";
        else s = w.name + "\n" + w.ammo + " / " + w.magSize
            + "   reserva " + w.reserve;
        if (s != lastAmmoStr)
        {
            lastAmmoStr = s;
            ammoText.text = s;
            ammoText.color = !w.melee && w.ammo == 0
                ? new Color(1f, 0.35f, 0.3f) : Color.white;
        }

        bool showCross = playing && !inCar && !dead && !w.melee;
        crossRoot.SetActive(showCross);
        if (showCross)
        {
            // Quadril: retículo aberto; mirando: fecha e estabiliza.
            float gap = Mathf.Lerp(27f, 10f, aimBlend) + bloom * 520f
                + playerSpeed * 1.6f * (1f - aimBlend * 0.6f)
                - (steadyAim ? 3.5f : 0f);
            crossT.anchoredPosition = new Vector2(0f, gap + 9f);
            crossB.anchoredPosition = new Vector2(0f, -gap - 9f);
            crossL.anchoredPosition = new Vector2(-gap - 9f, 0f);
            crossR.anchoredPosition = new Vector2(gap + 9f, 0f);
        }

        if (aimBtnImg != null)
            aimBtnImg.color = touchAim
                ? new Color(0.85f, 0.45f, 0.1f, 0.6f)
                : new Color(0f, 0f, 0f, 0.38f);
        if (crouchBtnImg != null)
            crouchBtnImg.color = (playerCtl && playerCtl.IsCrouching)
                ? new Color(0.2f, 0.55f, 0.85f, 0.6f)
                : new Color(0f, 0f, 0f, 0.38f);

        // Hitmarker: pop + fade rápido.
        if (hitT > 0f)
        {
            hitT = Mathf.Max(0f, hitT - dt / 0.22f);
            hitRoot.SetActive(hitT > 0f);
            float a = Mathf.Clamp01(hitT * 1.6f);
            var hc = hitKill ? new Color(1f, 0.22f, 0.16f, a)
                             : new Color(1f, 1f, 1f, a);
            float off = 13f + (1f - hitT) * 7f;
            for (int i = 0; i < 4; i++)
            {
                hitImgs[i].color = hc;
                var pos = hitBars[i].anchoredPosition;
                hitBars[i].anchoredPosition = new Vector2(
                    Mathf.Sign(pos.x) * off, Mathf.Sign(pos.y) * off);
            }
        }
        else if (hitRoot.activeSelf) hitRoot.SetActive(false);

        if (warnT > 0f)
        {
            warnT -= dt;
            var c = warnText.color;
            c.a = Mathf.Clamp01(warnT / 0.6f);
            warnText.color = c;
        }

        // Flash de dano some; vida baixa pulsa vermelho nas bordas (tela toda).
        var fc = flashOverlay.color;
        float floor = (!dead && g.health < 30f && playing)
            ? 0.10f + 0.06f * Mathf.Sin(Time.time * 5f) : 0f;
        fc.a = Mathf.Max(floor, fc.a - 0.55f * dt);
        flashOverlay.color = fc;
    }
}
