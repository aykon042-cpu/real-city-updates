using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// ============================================================================
// PROJECT FRONTIER — ANIMAÇÕES PROCEDURAIS E VIDA (FrontierAnimation)
// ----------------------------------------------------------------------------
// O que faz: dá vida por código aos atores que já existem na cena, sem
// assets externos e sem tocar em nenhum outro sistema:
//   * NPCs primitivos (cápsula tronco + esfera cabeça): ganha braços e
//     pernas procedurais (cápsulas em pivôs de ombro/quadril) que balançam
//     em oposição contralateral, tronco inclina/balança, cabeça acompanha,
//     respiração parado, gesto de conversa (cabeça vira p/ o parceiro,
//     braço gesticula, acenos) quando dois NPCs parados estão perto, e
//     reação de susto (pulinho, tronco p/ trás, braços p/ cima) quando o
//     jogador corre perto / passa de carro rápido. Variação por NPC:
//     fase, frequência, amplitude, cor de calça/cabelo, lado do gesto.
//   * Cavalos primitivos (caixa corpo + caixa cabeça): ganha pescoço,
//     crina, focinho, orelhas que mexem, 4 pernas com passo (trote
//     diagonal), rabo que balança com chicotadas ocasionais e ciclo de
//     pastar (pescoço/cabeça abaixam, mordiscam, levantam p/ olhar).
//   * Jogador (modelo humano CC0 rigado, hierarquia desconhecida): NÃO
//     mexe em ossos nem depende de nomes. Aplica inclinação de corrida,
//     rolagem ao virar, balanço/bob de passada, ajuste no ar (pulo/queda)
//     e respiração parado sobre o(s) filho(s) VISUAIS diretos, girando em
//     torno do ponto dos pés — a raiz com CharacterController fica intacta.
//     Se houver Animator, ele é só observado (log 1x); se estiver com
//     applyRootMotion e for o próprio filho visual, esse filho é poupado
//     para não brigar com o root motion.
//   * Carros de trânsito e viatura: balanço leve de suspensão (bob,
//     pitch por aceleração/freada, roll em curva) só na carroceria —
//     rodas e raiz (quem move é TrafficCar/PoliceAI) não são tocadas.
//   * Pássaros procedurais: 2 bandos (~10) voando em círculos sobre a
//     orla e a fazenda, asas batendo com fases de planeio, inclinação na
//     curva; somem à noite (timeOfDay).
//
// Contrato de integração (não quebra movimento):
//   * Autoinstalação idempotente via RuntimeInitializeOnLoadMethod
//     (AfterSceneLoad) + DontDestroyOnLoad; espera FrontierGame.I e o
//     player existirem. Nenhum outro arquivo precisa ser editado.
//   * NUNCA move a raiz de NPC/cavalo/carro: guarda posição/rotação/escala
//     originais dos filhos e aplica offsets relativos em LateUpdate
//     (depois que NpcWalker/Animal/TrafficCar/PoliceAI/PlayerController
//     já moveram as raízes no Update).
//   * Membros adicionados têm prefixo "FA_", sem colisor, sem sombra
//     (cast/receive desligados) e materiais compartilhados (poucos,
//     criados 1x) p/ o SRP Batcher agrupar. Longe do jogador (>~62 m)
//     os membros adicionados são escondidos e o ator volta ao visual
//     original da cena — sem regressão visual à distância.
//   * Performance: pose só de atores a <60 m do jogador (pássaros são a
//     exceção: a raiz precisa se mover sempre p/ não congelar no ar, mas
//     são 10 transformações triviais); listas de atores em cache com
//     refresh a cada 2 s; nenhuma alocação por frame no caminho quente
//     (sem LINQ, sem GetComponent, sem strings no loop).
//
// Limites honestos: isto NÃO é IK, motion matching nem animação esquelética.
// São senos compostos sobre primitivas: não há joelho/cotovelo articulado
// (braço/perna são segmentos únicos; o sapato contra-gira p/ disfarçar),
// o pé não planta no chão (pode deslizar um pouco em velocidade fora do
// passo calibrado), a conversa é gesto genérico sem olhar nos olhos de
// verdade, o cavalo é estilizado (caixa + cápsulas) e o jogador continua
// com o modelo rigado parado por dentro — só o corpo inteiro inclina/
// balança/respira. Proporções foram calibradas p/ a cena atual (NPC raiz
// a 0,95 m, tronco cápsula 0,5x0,55x0,34, cabeça Ø0,30 a +0,72; cavalo
// raiz a 1,1 m, corpo 0,7x0,8x2,1, cabeça a (0,0,95,1,25); carroceria
// "Body"/"Cabin"). Se outra frente remodelar esses atores, os pivôs FA_
// precisam de recalibragem — a detecção de tronco/cabeça/corpo é genérica
// (maior volume / mais alto), mas as medidas dos membros são fixas.
// ============================================================================
public class FrontierAnimation : MonoBehaviour
{
    const float PoseRange = 60f;          // m: só anima atores dentro disto
    const float LimbShowRange = 62f;      // m: mostra membros adicionados
    const float LimbHideRange = 66f;      // m: histerese p/ esconder
    const float RefreshInterval = 2f;     // s: redescobre atores

    static bool installed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (installed) return;
        if (Object.FindFirstObjectByType<FrontierAnimation>() != null)
        { installed = true; return; }
        installed = true;
        var go = new GameObject("FrontierAnimation");
        Object.DontDestroyOnLoad(go);
        go.AddComponent<FrontierAnimation>();
    }

    void OnDestroy() { installed = false; }

    // ---- estados por ator (alocados 1x por ator, reusados) ----------------
    class NpcState
    {
        public Transform root, torso, head;
        public Transform armL, armR, legL, legR, shoeL, shoeR;
        public Transform foreL, foreR, shinL, shinR; // cotovelo/joelho
        public Vector3 torsoPos, headPos, torsoScale;
        public Quaternion torsoRot, headRot;
        public Vector3 armLPos, armRPos, legLPos, legRPos;
        public Renderer[] added;
        public Vector3 prevPos;
        public float phase, freqMul, ampMul, speed;
        public float talkBlend, talkTarget, gesturePhase, headYaw;
        public float startle, startleCd;
        public int talkSide, seen;
        public Transform partner;
        public bool posed, limbsVisible = true;
    }

    class HorseState
    {
        public Transform root, body, head, neck, tail, earL, earR;
        public readonly Transform[] legs = new Transform[4];
        public readonly Transform[] lowerLegs = new Transform[4]; // joelho/jarrete
        public readonly Vector3[] legPos = new Vector3[4];
        public Vector3 bodyPos, headPos, bodyScale;
        public Quaternion bodyRot, headRot;
        public Renderer[] added;
        public Vector3 prevPos;
        public float phase, speed, hash;
        public float graze, grazeTarget, grazeTimer;
        public int seen;
        public bool posed, limbsVisible = true;
    }

    class CarState
    {
        public Transform root;
        public Transform[] parts;
        public Vector3[] partPos;
        public Quaternion[] partRot;
        public Vector3 prevPos;
        public float speed, accel, yawRate, prevYaw, phase;
        public int seen;
        public bool posed, police;
    }

    class BirdState
    {
        public Transform root, wingL, wingR;
        public Vector3 center;
        public float radius, height, angle, angSpeed, phase, flapPhase;
    }

    readonly List<NpcState> npcs = new List<NpcState>(20);
    readonly List<HorseState> horses = new List<HorseState>(8);
    readonly List<CarState> cars = new List<CarState>(12);
    BirdState[] birds;
    Transform birdsRoot;
    bool birdsVisible = true;

    float refreshTimer;
    int refreshId;

    // Referência de proximidade/velocidade: jogador a pé; de carro o corpo
    // fica inativo no ponto de entrada, então usa o rig da câmera (que
    // segue o carro) como proxy de posição/velocidade.
    Transform camRig;
    Vector3 refPos, prevRefPos;
    float refSpeed;
    bool refInit;

    // Jogador: filhos visuais diretos + estado de inclinação.
    Transform cachedPlayerRoot;
    int cachedPlayerChildCount = -1;
    Transform[] playerParts;
    Vector3[] playerPartPos;
    Quaternion[] playerPartRot;
    PlayerController playerCtl;
    Vector3 feetPivot = new Vector3(0f, -0.95f, 0f);
    Vector3 prevPlayerPos;
    float playerSpeed, playerPrevSpeed, playerAccel, playerVy;
    float playerYawRate, prevPlayerYaw, playerPhase;
    float leanPitch, leanRoll;
    bool playerInit, playerPosed;

    // Materiais compartilhados (criados 1x).
    Material[] pantsMats, hairMats, horseLegMats;
    Material shoeMat, darkHairMat, maneMat, muzzleMat;
    Material birdBodyA, birdBodyB, birdWingMat, skinFallback;

    // ========================================================================
    void LateUpdate()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        if (dt <= 0f) return;
        var g = FrontierGame.I;
        if (!g || !g.player) return; // espera o jogo montar a cena

        refreshTimer -= dt;
        if (refreshTimer <= 0f) { refreshTimer = RefreshInterval; Refresh(g); }

        bool inCar = g.hud && g.hud.inCar;
        bool playing = !g.hud || g.hud.playing;

        // Ponto/velocidade de referência (susto, culling).
        refPos = (inCar && camRig) ? camRig.position : g.player.position;
        if (!refInit) { prevRefPos = refPos; refInit = true; }
        float rawRef = HorizontalDist(refPos, prevRefPos) / dt;
        if (rawRef > 32f) rawRef = 0f; // teleporte/respawn: ignora o salto
        refSpeed = Damp(refSpeed, rawRef, 7f, dt);
        prevRefPos = refPos;

        UpdatePlayer(g, dt, inCar, playing);
        UpdateNpcs(dt, inCar);
        UpdateHorses(dt);
        UpdateCars(dt);
        UpdateBirds(dt);
    }

    // ---- descoberta/cache de atores (a cada 2 s) ---------------------------
    void Refresh(FrontierGame g)
    {
        refreshId++;
        var cam = Camera.main;
        camRig = cam ? (cam.transform.parent ? cam.transform.parent : cam.transform) : null;
        EnsureMaterials();
        CachePlayer(g);
        RefreshNpcs();
        RefreshHorses();
        RefreshCars();
        PairConversations();
        if (birds == null) BuildBirds();
        // Pássaros recolhem à noite.
        float tod = g.timeOfDay;
        bool day = tod > 5.6f && tod < 19.4f;
        if (birdsRoot && day != birdsVisible)
        { birdsVisible = day; birdsRoot.gameObject.SetActive(day); }
    }

    void CachePlayer(FrontierGame g)
    {
        Transform root = g.player;
        bool stale = cachedPlayerRoot != root || playerParts == null
            || root.childCount != cachedPlayerChildCount;
        if (!stale)
            for (int i = 0; i < playerParts.Length; i++)
                if (!playerParts[i]) { stale = true; break; }
        if (!stale) return;

        if (playerPosed) RestorePlayer();
        cachedPlayerRoot = root;
        cachedPlayerChildCount = root.childCount;
        playerCtl = root.GetComponent<PlayerController>();
        var cc = root.GetComponent<CharacterController>();
        feetPivot = cc
            ? new Vector3(0f, cc.center.y - cc.height * 0.5f, 0f)
            : new Vector3(0f, -0.95f, 0f);

        // Animator (se houver) é só observado; root motion no próprio filho
        // visual é poupado p/ não brigarmos pelo transform dele.
        var anim = root.GetComponentInChildren<Animator>(true);
        Transform skip = null;
        if (anim)
        {
            Debug.Log("FRONTIER_ANIM playerAnimator rootMotion=" + anim.applyRootMotion
                + " controller=" + (anim.runtimeAnimatorController != null));
            if (anim.applyRootMotion && anim.transform.parent == root)
                skip = anim.transform;
        }

        var parts = new List<Transform>(root.childCount);
        for (int i = 0; i < root.childCount; i++)
        {
            var c = root.GetChild(i);
            // CombatWeaponRoot tem pose própria (FrontierCombat) e FA_ são
            // nossos: posá-los aqui congelava a arma no centro do corpo.
            if (c != skip && c.name != "CombatWeaponRoot"
                && !c.name.StartsWith("FA_")) parts.Add(c);
        }
        playerParts = parts.ToArray();
        playerPartPos = new Vector3[playerParts.Length];
        playerPartRot = new Quaternion[playerParts.Length];
        for (int i = 0; i < playerParts.Length; i++)
        {
            playerPartPos[i] = playerParts[i].localPosition;
            playerPartRot[i] = playerParts[i].localRotation;
        }
        playerInit = false;
    }

    void RefreshNpcs()
    {
        var found = Object.FindObjectsByType<NpcWalker>(FindObjectsSortMode.None);
        for (int i = 0; i < found.Length; i++)
        {
            Transform root = found[i].transform;
            NpcState s = null;
            for (int j = 0; j < npcs.Count; j++)
                if (npcs[j].root == root) { s = npcs[j]; break; }
            if (s == null) { s = BuildNpc(root); npcs.Add(s); }
            s.seen = refreshId;
        }
        for (int i = npcs.Count - 1; i >= 0; i--)
            if (npcs[i].seen != refreshId)
            {
                if (npcs[i].root && npcs[i].posed) RestoreNpc(npcs[i]);
                npcs.RemoveAt(i);
            }
    }

    void RefreshHorses()
    {
        var found = Object.FindObjectsByType<Animal>(FindObjectsSortMode.None);
        for (int i = 0; i < found.Length; i++)
        {
            Transform root = found[i].transform;
            HorseState s = null;
            for (int j = 0; j < horses.Count; j++)
                if (horses[j].root == root) { s = horses[j]; break; }
            if (s == null) { s = BuildHorse(root); horses.Add(s); }
            s.seen = refreshId;
        }
        for (int i = horses.Count - 1; i >= 0; i--)
            if (horses[i].seen != refreshId)
            {
                if (horses[i].root && horses[i].posed) RestoreHorse(horses[i]);
                horses.RemoveAt(i);
            }
    }

    void RefreshCars()
    {
        RefreshCarType<TrafficCar>(false);
        RefreshCarType<PoliceAI>(true);
        for (int i = cars.Count - 1; i >= 0; i--)
            if (cars[i].seen != refreshId)
            {
                if (cars[i].root && cars[i].posed) RestoreCar(cars[i]);
                cars.RemoveAt(i);
            }
    }

    void RefreshCarType<T>(bool police) where T : Component
    {
        var found = Object.FindObjectsByType<T>(FindObjectsSortMode.None);
        for (int i = 0; i < found.Length; i++)
        {
            Transform root = found[i].transform;
            CarState s = null;
            for (int j = 0; j < cars.Count; j++)
                if (cars[j].root == root) { s = cars[j]; break; }
            if (s == null) { s = BuildCar(root, police); cars.Add(s); }
            s.seen = refreshId;
        }
    }

    // Dois NPCs parados a <3,2 m viram parceiros de conversa.
    void PairConversations()
    {
        for (int i = 0; i < npcs.Count; i++)
        { npcs[i].talkTarget = 0f; npcs[i].partner = null; }
        for (int i = 0; i < npcs.Count; i++)
        {
            var a = npcs[i];
            if (!a.root || a.speed > 0.35f || a.partner) continue;
            for (int j = i + 1; j < npcs.Count; j++)
            {
                var b = npcs[j];
                if (!b.root || b.speed > 0.35f || b.partner) continue;
                if (HorizontalDist(a.root.position, b.root.position) > 3.2f) continue;
                a.talkTarget = 1f; b.talkTarget = 1f;
                a.partner = b.root; b.partner = a.root;
                break;
            }
        }
    }

    // ---- materiais / primitivas --------------------------------------------
    void EnsureMaterials()
    {
        if (pantsMats != null) return;
        pantsMats = new[]
        {
            MakeMat(new Color(0.13f, 0.15f, 0.26f)), MakeMat(new Color(0.22f, 0.20f, 0.18f)),
            MakeMat(new Color(0.30f, 0.24f, 0.16f)), MakeMat(new Color(0.16f, 0.24f, 0.20f)),
        };
        hairMats = new[]
        {
            MakeMat(new Color(0.10f, 0.07f, 0.05f)), MakeMat(new Color(0.32f, 0.20f, 0.11f)),
            MakeMat(new Color(0.62f, 0.48f, 0.28f)), MakeMat(new Color(0.55f, 0.55f, 0.57f)),
        };
        horseLegMats = new[]
        {
            MakeMat(new Color(0.40f, 0.27f, 0.17f)), MakeMat(new Color(0.30f, 0.20f, 0.13f)),
            MakeMat(new Color(0.50f, 0.36f, 0.24f)),
        };
        shoeMat = MakeMat(new Color(0.09f, 0.09f, 0.11f), 0.45f);
        darkHairMat = hairMats[0];
        maneMat = MakeMat(new Color(0.16f, 0.11f, 0.07f));
        muzzleMat = MakeMat(new Color(0.55f, 0.42f, 0.32f));
        birdBodyA = MakeMat(new Color(0.92f, 0.92f, 0.90f), 0.35f);
        birdBodyB = MakeMat(new Color(0.55f, 0.60f, 0.66f), 0.35f);
        birdWingMat = MakeMat(new Color(0.78f, 0.80f, 0.82f), 0.35f);
        skinFallback = MakeMat(new Color(0.72f, 0.50f, 0.38f));
    }

    static Material MakeMat(Color c, float smoothness = 0.25f)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit")
                     ?? Shader.Find("Standard");
        var m = new Material(shader);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        m.color = c;
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
        return m;
    }

    // Primitiva decorativa: sem colisor, sem sombra, material compartilhado.
    static Transform Prim(PrimitiveType type, string name, Transform parent,
        Vector3 pos, Vector3 scale, Material mat, List<Renderer> collect)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        var col = go.GetComponent<Collider>();
        if (col) { col.enabled = false; Object.Destroy(col); }
        var r = go.GetComponent<MeshRenderer>();
        if (mat) r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        if (collect != null) collect.Add(r);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        go.transform.localRotation = Quaternion.identity;
        return go.transform;
    }

    static Transform Pivot(string name, Transform parent, Vector3 pos)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale = Vector3.one;
        return go.transform;
    }

    static Transform FindChild(Transform parent, string name)
    {
        for (int i = 0; i < parent.childCount; i++)
        {
            var c = parent.GetChild(i);
            if (c.name == name) return c;
        }
        return null;
    }

    static void CollectRenderers(Transform t, List<Renderer> into)
    {
        var rs = t.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < rs.Length; i++) into.Add(rs[i]);
    }

    static Material RendererMat(Transform t, Material fallback)
    {
        if (!t) return fallback;
        var r = t.GetComponent<Renderer>();
        return (r && r.sharedMaterial) ? r.sharedMaterial : fallback;
    }

    // Filho de um pai com escala não-uniforme (ex.: cabeça-caixa do cavalo),
    // especificando tamanho/deslocamento em metros no espaço do avô.
    static Transform ScaledChild(PrimitiveType type, string name, Transform parent,
        Vector3 offsetMeters, Vector3 sizeMeters, Material mat, List<Renderer> collect)
    {
        Vector3 ps = parent.localScale;
        var pos = new Vector3(
            offsetMeters.x / Safe(ps.x), offsetMeters.y / Safe(ps.y),
            offsetMeters.z / Safe(ps.z));
        var scale = new Vector3(
            sizeMeters.x / Safe(ps.x), sizeMeters.y / Safe(ps.y),
            sizeMeters.z / Safe(ps.z));
        return Prim(type, name, parent, pos, scale, mat, collect);
    }

    static float Safe(float v) { return Mathf.Abs(v) < 0.001f ? 0.001f : v; }

    // Filho "principal" genérico: maior volume (tronco/corpo) ou mais alto
    // (cabeça), ignorando o que nós mesmos adicionamos (prefixo FA_).
    static Transform PickChild(Transform root, Transform exclude, bool highest)
    {
        Transform best = null;
        float bestScore = -1f;
        for (int i = 0; i < root.childCount; i++)
        {
            var c = root.GetChild(i);
            if (c == exclude || c.name.StartsWith("FA_")) continue;
            if (!c.GetComponent<Renderer>()) continue;
            float score = highest
                ? c.localPosition.y + c.localPosition.z * 0.5f
                : Mathf.Abs(c.localScale.x * c.localScale.y * c.localScale.z);
            if (score > bestScore) { bestScore = score; best = c; }
        }
        return best;
    }

    // ---- construção: NPC ----------------------------------------------------
    // Proporções p/ raiz a 0,95 m: ombro ±0,30/0,34, braço ~0,53 m;
    // quadril ±0,13/-0,30, perna até o chão (local -0,95).
    NpcState BuildNpc(Transform root)
    {
        var s = new NpcState { root = root, prevPos = root.position };
        float h = Hash01(root.position, 1f);
        s.phase = h * Mathf.PI * 2f;
        s.freqMul = 0.90f + Hash01(root.position, 2f) * 0.20f;
        s.ampMul = 0.85f + Hash01(root.position, 3f) * 0.30f;
        s.talkSide = Hash01(root.position, 4f) < 0.5f ? 0 : 1;
        s.gesturePhase = h * 10f;

        s.head = PickChild(root, null, true);
        s.torso = PickChild(root, s.head, false);
        if (s.torso)
        {
            s.torsoPos = s.torso.localPosition;
            s.torsoRot = s.torso.localRotation;
            s.torsoScale = s.torso.localScale;
        }
        if (s.head)
        {
            s.headPos = s.head.localPosition;
            s.headRot = s.head.localRotation;
        }

        var added = new List<Renderer>(10);
        Material shirt = RendererMat(s.torso, pantsMats[0]);
        Material skin = RendererMat(s.head, skinFallback);
        Material pants = pantsMats[(int)(Hash01(root.position, 5f) * 4f) % 4];
        Material hair = hairMats[(int)(Hash01(root.position, 6f) * 4f) % 4];
        float armLen = 0.95f + Hash01(root.position, 7f) * 0.10f;

        // Cabelo: calota sobre a esfera-cabeça (unidades locais da cabeça).
        if (s.head && !FindChild(s.head, "FA_Hair"))
            Prim(PrimitiveType.Sphere, "FA_Hair", s.head,
                new Vector3(0f, 0.30f, -0.10f), new Vector3(1.08f, 0.80f, 1.08f),
                hair, added);
        else if (s.head) CollectRenderers(FindChild(s.head, "FA_Hair"), added);

        s.armL = BuildArm(root, "FA_ArmL", -0.30f, armLen, shirt, skin, added, out s.foreL);
        s.armR = BuildArm(root, "FA_ArmR", 0.30f, armLen, shirt, skin, added, out s.foreR);
        s.legL = BuildLeg(root, "FA_LegL", -0.13f, pants, added, out s.shoeL, out s.shinL);
        s.legR = BuildLeg(root, "FA_LegR", 0.13f, pants, added, out s.shoeR, out s.shinR);
        s.armLPos = s.armL.localPosition; s.armRPos = s.armR.localPosition;
        s.legLPos = s.legL.localPosition; s.legRPos = s.legR.localPosition;
        s.added = added.ToArray();
        return s;
    }

    // Braço em 2 segmentos: ombro->cotovelo (manga) + antebraço (pele) +
    // mão achatada com polegar — cotovelo dobrando tira o ar de robô.
    Transform BuildArm(Transform root, string name, float x, float lenMul,
        Material sleeve, Material skin, List<Renderer> added, out Transform fore)
    {
        var existing = FindChild(root, name);
        if (existing)
        {
            existing.localPosition = new Vector3(x, 0.34f, 0f);
            existing.localRotation = Quaternion.identity;
            CollectRenderers(existing, added);
            fore = FindChild(existing, "FA_Fore");
            return existing;
        }
        var pivot = Pivot(name, root, new Vector3(x, 0.34f, 0f));
        float upper = 0.30f * lenMul, lower = 0.28f * lenMul;
        Prim(PrimitiveType.Capsule, "FA_ArmMesh", pivot,
            new Vector3(0f, -upper * 0.5f, 0f),
            new Vector3(0.135f, upper * 0.5f, 0.135f), sleeve, added);
        fore = Pivot("FA_Fore", pivot, new Vector3(0f, -upper, 0f));
        Prim(PrimitiveType.Capsule, "FA_ForeMesh", fore,
            new Vector3(0f, -lower * 0.5f, 0f),
            new Vector3(0.105f, lower * 0.5f, 0.105f), skin, added);
        // Mão: palma achatada + polegar curto (não é esfera solta).
        Prim(PrimitiveType.Sphere, "FA_Hand", fore,
            new Vector3(0f, -lower - 0.045f, 0.008f),
            new Vector3(0.085f, 0.13f, 0.045f), skin, added);
        Prim(PrimitiveType.Capsule, "FA_Thumb", fore,
            new Vector3(x < 0f ? 0.04f : -0.04f, -lower - 0.03f, 0.03f),
            new Vector3(0.035f, 0.045f, 0.035f), skin, added);
        return pivot;
    }

    // Perna em 2 segmentos: coxa + canela (joelho) + sapato na canela.
    Transform BuildLeg(Transform root, string name, float x,
        Material pants, List<Renderer> added, out Transform shoe,
        out Transform shin)
    {
        var existing = FindChild(root, name);
        if (existing)
        {
            existing.localPosition = new Vector3(x, -0.30f, 0f);
            existing.localRotation = Quaternion.identity;
            CollectRenderers(existing, added);
            shin = FindChild(existing, "FA_Shin");
            shoe = shin ? FindChild(shin, "FA_Shoe") : null;
            return existing;
        }
        var pivot = Pivot(name, root, new Vector3(x, -0.30f, 0f));
        Prim(PrimitiveType.Capsule, "FA_LegMesh", pivot,
            new Vector3(0f, -0.17f, 0f), new Vector3(0.175f, 0.175f, 0.185f),
            pants, added);
        shin = Pivot("FA_Shin", pivot, new Vector3(0f, -0.33f, 0f));
        Prim(PrimitiveType.Capsule, "FA_ShinMesh", shin,
            new Vector3(0f, -0.145f, 0f), new Vector3(0.135f, 0.15f, 0.145f),
            pants, added);
        shoe = Prim(PrimitiveType.Cube, "FA_Shoe", shin,
            new Vector3(0f, -0.295f, 0.045f), new Vector3(0.15f, 0.07f, 0.27f),
            shoeMat, added);
        return pivot;
    }

    // ---- construção: cavalo -------------------------------------------------
    // Raiz a 1,1 m, corpo centrado a +0,35, cabeça a (0, 0,95, 1,25).
    // Pivô do pescoço em (0, 0,50, 0,82): pastar gira pescoço+cabeça aí.
    static readonly Vector3 NeckPivotPos = new Vector3(0f, 0.50f, 0.82f);
    static readonly Vector3 TailPivotPos = new Vector3(0f, 0.60f, -1.02f);

    HorseState BuildHorse(Transform root)
    {
        var s = new HorseState { root = root, prevPos = root.position };
        s.hash = Hash01(root.position, 11f);
        s.phase = s.hash * Mathf.PI * 2f;
        s.grazeTimer = 1f + s.hash * 3f;

        // Cabeça: nome "Head" se houver; senão o filho mais alto/frontal.
        for (int i = 0; i < root.childCount && !s.head; i++)
        {
            var c = root.GetChild(i);
            if (!c.name.StartsWith("FA_") && c.name.Contains("Head")) s.head = c;
        }
        if (!s.head) s.head = PickChild(root, null, true);
        s.body = PickChild(root, s.head, false);
        if (s.body)
        {
            s.bodyPos = s.body.localPosition;
            s.bodyRot = s.body.localRotation;
            s.bodyScale = s.body.localScale;
        }
        if (s.head)
        {
            s.headPos = s.head.localPosition;
            s.headRot = s.head.localRotation;
        }

        var added = new List<Renderer>(18);
        Material coat = RendererMat(s.body, horseLegMats[0]);
        Material legMat = horseLegMats[(int)(s.hash * 3f) % 3];

        // Pescoço + crina.
        s.neck = FindChild(root, "FA_Neck");
        if (s.neck)
        {
            s.neck.localPosition = NeckPivotPos;
            s.neck.localRotation = Quaternion.identity;
            CollectRenderers(s.neck, added);
        }
        else
        {
            s.neck = Pivot("FA_Neck", root, NeckPivotPos);
            var neckMesh = Prim(PrimitiveType.Capsule, "FA_NeckMesh", s.neck,
                new Vector3(0f, 0.20f, 0.20f), new Vector3(0.36f, 0.34f, 0.36f),
                coat, added);
            neckMesh.localRotation = Quaternion.Euler(42f, 0f, 0f);
            var mane = Prim(PrimitiveType.Cube, "FA_Mane", s.neck,
                new Vector3(0f, 0.30f, 0.03f), new Vector3(0.10f, 0.66f, 0.18f),
                maneMat, added);
            mane.localRotation = Quaternion.Euler(42f, 0f, 0f);
        }

        // Focinho, orelhas e olhos como filhos da cabeça (seguem o pastar).
        if (s.head && !FindChild(s.head, "FA_Muzzle"))
        {
            ScaledChild(PrimitiveType.Cube, "FA_Muzzle", s.head,
                new Vector3(0f, -0.07f, 0.48f), new Vector3(0.26f, 0.30f, 0.34f),
                muzzleMat, added);
            s.earL = ScaledChild(PrimitiveType.Cube, "FA_EarL", s.head,
                new Vector3(-0.11f, 0.30f, -0.28f), new Vector3(0.07f, 0.18f, 0.05f),
                coat, added);
            s.earR = ScaledChild(PrimitiveType.Cube, "FA_EarR", s.head,
                new Vector3(0.11f, 0.30f, -0.28f), new Vector3(0.07f, 0.18f, 0.05f),
                coat, added);
            ScaledChild(PrimitiveType.Sphere, "FA_EyeL", s.head,
                new Vector3(-0.185f, 0.06f, 0.18f), Vector3.one * 0.055f,
                darkHairMat, added);
            ScaledChild(PrimitiveType.Sphere, "FA_EyeR", s.head,
                new Vector3(0.185f, 0.06f, 0.18f), Vector3.one * 0.055f,
                darkHairMat, added);
        }
        else if (s.head)
        {
            s.earL = FindChild(s.head, "FA_EarL");
            s.earR = FindChild(s.head, "FA_EarR");
            for (int i = 0; i < s.head.childCount; i++)
                if (s.head.GetChild(i).name.StartsWith("FA_"))
                    CollectRenderers(s.head.GetChild(i), added);
        }

        // Rabo.
        s.tail = FindChild(root, "FA_Tail");
        if (s.tail)
        {
            s.tail.localPosition = TailPivotPos;
            s.tail.localRotation = Quaternion.identity;
            CollectRenderers(s.tail, added);
        }
        else
        {
            s.tail = Pivot("FA_Tail", root, TailPivotPos);
            var tailMesh = Prim(PrimitiveType.Capsule, "FA_TailMesh", s.tail,
                new Vector3(0f, -0.34f, -0.10f), new Vector3(0.14f, 0.36f, 0.14f),
                maneMat, added);
            tailMesh.localRotation = Quaternion.Euler(-14f, 0f, 0f);
            Prim(PrimitiveType.Sphere, "FA_TailTuft", s.tail,
                new Vector3(0f, -0.68f, -0.19f), new Vector3(0.17f, 0.26f, 0.17f),
                maneMat, added);
        }

        // Pernas: FL, FR, HL, HR.
        var legXZ = new[]
        {
            new Vector2(-0.24f, 0.76f), new Vector2(0.24f, 0.76f),
            new Vector2(-0.24f, -0.76f), new Vector2(0.24f, -0.76f),
        };
        for (int i = 0; i < 4; i++)
        {
            string name = "FA_Leg" + i;
            var pos = new Vector3(legXZ[i].x, 0.02f, legXZ[i].y);
            var existing = FindChild(root, name);
            if (existing)
            {
                existing.localPosition = pos;
                existing.localRotation = Quaternion.identity;
                CollectRenderers(existing, added);
                s.legs[i] = existing;
                s.lowerLegs[i] = FindChild(existing, "FA_LowerLeg");
            }
            else
            {
                var pivot = Pivot(name, root, pos);
                Prim(PrimitiveType.Capsule, "FA_LegMesh", pivot,
                    new Vector3(0f, -0.27f, 0f), new Vector3(0.165f, 0.28f, 0.175f),
                    legMat, added);
                var lower = Pivot("FA_LowerLeg", pivot, new Vector3(0f, -0.54f, 0f));
                Prim(PrimitiveType.Capsule, "FA_LowerMesh", lower,
                    new Vector3(0f, -0.24f, 0f), new Vector3(0.115f, 0.25f, 0.12f),
                    legMat, added);
                Prim(PrimitiveType.Cube, "FA_Hoof", lower,
                    new Vector3(0f, -0.51f, 0.02f), new Vector3(0.17f, 0.09f, 0.20f),
                    shoeMat, added);
                s.legs[i] = pivot;
                s.lowerLegs[i] = lower;
            }
            s.legPos[i] = pos;
        }
        s.added = added.ToArray();
        return s;
    }

    // ---- construção: carro --------------------------------------------------
    CarState BuildCar(Transform root, bool police)
    {
        var s = new CarState
        {
            root = root, prevPos = root.position, police = police,
            prevYaw = root.eulerAngles.y, phase = Hash01(root.position, 21f) * 20f,
        };
        var parts = new List<Transform>(4);
        for (int i = 0; i < root.childCount; i++)
        {
            var c = root.GetChild(i);
            if (c.name.Contains("Body") || c.name.Contains("Cabin")
                || c.name.Contains("Stripe"))
                parts.Add(c);
        }
        if (parts.Count == 0) // genérico: tudo que não parece roda lateral
            for (int i = 0; i < root.childCount; i++)
            {
                var c = root.GetChild(i);
                if (Mathf.Abs(c.localPosition.x) < 0.6f && c.GetComponent<Renderer>())
                    parts.Add(c);
            }
        s.parts = parts.ToArray();
        s.partPos = new Vector3[s.parts.Length];
        s.partRot = new Quaternion[s.parts.Length];
        for (int i = 0; i < s.parts.Length; i++)
        {
            s.partPos[i] = s.parts[i].localPosition;
            s.partRot[i] = s.parts[i].localRotation;
        }
        return s;
    }

    // ---- construção: pássaros -----------------------------------------------
    void BuildBirds()
    {
        birdsRoot = Pivot("FA_Birds", transform, Vector3.zero);
        birds = new BirdState[10];
        // Bando da orla (sul, sobre o mar) e bando da fazenda (norte).
        var centers = new[] { new Vector3(10f, 24f, -78f), new Vector3(-55f, 29f, 235f) };
        var radii = new[] { 48f, 42f };
        for (int i = 0; i < birds.Length; i++)
        {
            int flock = i < 5 ? 0 : 1;
            float h = Hash01(new Vector3(i * 7.3f, 0f, flock * 13.1f), 31f);
            var b = new BirdState
            {
                center = centers[flock],
                radius = radii[flock] * (0.82f + h * 0.36f),
                height = (h - 0.5f) * 7f,
                angle = h * Mathf.PI * 2f + i * 0.7f,
                phase = h * 20f,
                flapPhase = h * 10f,
            };
            // Velocidade linear ~9-13 m/s; sentidos opostos por bando.
            float linear = 9f + h * 4f;
            b.angSpeed = linear / b.radius * (flock == 0 ? 1f : -1f);

            var collect = new List<Renderer>(5);
            b.root = Pivot("FA_Bird" + i, birdsRoot, b.center);
            Material body = (i % 2 == 0) ? birdBodyA : birdBodyB;
            Prim(PrimitiveType.Sphere, "FA_BirdBody", b.root,
                Vector3.zero, new Vector3(0.20f, 0.17f, 0.46f), body, collect);
            Prim(PrimitiveType.Sphere, "FA_BirdHead", b.root,
                new Vector3(0f, 0.06f, 0.26f), Vector3.one * 0.17f, body, collect);
            var tail = Prim(PrimitiveType.Cube, "FA_BirdTail", b.root,
                new Vector3(0f, 0.01f, -0.31f), new Vector3(0.24f, 0.03f, 0.20f),
                birdWingMat, collect);
            tail.localRotation = Quaternion.Euler(-8f, 0f, 0f);
            b.wingL = Pivot("FA_WingL", b.root, new Vector3(-0.09f, 0.06f, 0f));
            b.wingR = Pivot("FA_WingR", b.root, new Vector3(0.09f, 0.06f, 0f));
            Prim(PrimitiveType.Cube, "FA_WingMeshL", b.wingL,
                new Vector3(-0.46f, 0f, -0.02f), new Vector3(0.88f, 0.025f, 0.30f),
                birdWingMat, collect);
            Prim(PrimitiveType.Cube, "FA_WingMeshR", b.wingR,
                new Vector3(0.46f, 0f, -0.02f), new Vector3(0.88f, 0.025f, 0.30f),
                birdWingMat, collect);
            birds[i] = b;
        }
    }

    // ---- jogador -------------------------------------------------------------
    void UpdatePlayer(FrontierGame g, float dt, bool inCar, bool playing)
    {
        Transform root = g.player;
        if (!playerInit)
        {
            prevPlayerPos = root.position;
            prevPlayerYaw = root.eulerAngles.y;
            playerInit = true;
        }
        float raw = HorizontalDist(root.position, prevPlayerPos) / dt;
        if (raw > 32f) raw = 0f;
        float vy = (root.position.y - prevPlayerPos.y) / dt;
        playerVy = Damp(playerVy, Mathf.Clamp(vy, -12f, 12f), 10f, dt);
        prevPlayerPos = root.position;

        float yaw = root.eulerAngles.y;
        float yawRate = Mathf.DeltaAngle(prevPlayerYaw, yaw) / dt;
        prevPlayerYaw = yaw;
        playerYawRate = Damp(playerYawRate, Mathf.Clamp(yawRate, -360f, 360f), 8f, dt);

        bool active = !inCar && root.gameObject.activeInHierarchy;
        playerSpeed = active ? Damp(playerSpeed, raw, 10f, dt) : 0f;
        float accelRaw = (playerSpeed - playerPrevSpeed) / dt;
        playerPrevSpeed = playerSpeed;
        playerAccel = Damp(playerAccel, Mathf.Clamp(accelRaw, -14f, 14f), 6f, dt);

        if (!active || playerParts == null || playerParts.Length == 0)
        {
            if (playerPosed) RestorePlayer();
            leanPitch = leanRoll = 0f;
            return;
        }

        bool controlled = playing && (!playerCtl || playerCtl.controlEnabled);
        float speed = controlled ? playerSpeed : 0f;
        float walkBlend = Mathf.Clamp01(speed / 1.6f);
        float runBlend = Mathf.Clamp01((speed - 2.6f) / 3.4f);
        float idleBlend = 1f - walkBlend;
        float t = Time.time;

        // Inclinação p/ frente correndo + empurrão ao acelerar/frear +
        // ajuste no ar (sobe: levemente p/ trás; cai: p/ frente).
        float targetPitch = Mathf.Clamp((speed - 1.4f) * 1.7f, 0f, 9.5f)
            + Mathf.Clamp(playerAccel * 0.55f, -2.5f, 3.5f) * walkBlend;
        if (Mathf.Abs(playerVy) > 1.4f)
            targetPitch += Mathf.Clamp(-playerVy * 1.3f, -6.5f, 8.5f);
        // Rolagem para dentro da curva, proporcional a giro x velocidade.
        float targetRoll = Mathf.Clamp(
            playerYawRate * 0.05f * walkBlend, -11f, 11f);
        leanPitch = Damp(leanPitch, targetPitch, 6f, dt);
        leanRoll = Damp(leanRoll, targetRoll, 7f, dt);

        float crouch = playerCtl ? playerCtl.CrouchBlend : 0f;
        float swim = playerCtl ? playerCtl.SwimBlend : 0f;
        float aim = playerCtl ? playerCtl.aimBlend : 0f;
        float vault = (playerCtl && playerCtl.IsVaulting)
            ? Mathf.Sin(playerCtl.VaultProgress * Mathf.PI) : 0f;
        float land = playerCtl ? playerCtl.LandImpact : 0f;
        playerPhase += speed * dt * (crouch > 0.5f ? 6.2f : 4.4f);
        float bob = Mathf.Sin(playerPhase * 2f) * (0.014f + 0.020f * runBlend) * walkBlend
            + Mathf.Sin(t * 1.55f) * 0.006f * idleBlend;          // respiração
        bob *= (1f - crouch * 0.55f) * (1f - swim) * (1f - aim * 0.7f);
        // Agachado desce e inclina (pivô nos pés: pé não afunda), nadando o
        // corpo deita p/ a braçada, vault encolhe sobre o obstáculo e a
        // aterrissagem amortece — tudo sobre o modelo inteiro, sem ossos.
        bob += -crouch * 0.17f + swim * 0.52f + vault * 0.04f - land * 0.085f
            + Mathf.Sin(t * 3.1f) * 0.045f * swim;
        float sway = Mathf.Sin(playerPhase) * (1.4f + 1.2f * runBlend) * walkBlend
            * (1f - aim * 0.75f)
            + Mathf.Sin(t * 3.1f) * 7.5f * swim;                  // rolagem da braçada
        float breathPitch = Mathf.Sin(t * 1.55f) * 0.7f * idleBlend;
        float posePitch = leanPitch * (1f - swim) + breathPitch
            + crouch * 27f + swim * 54f + vault * 33f + land * 9f + aim * 3.5f;
        var euler = new Vector3(posePitch, 0f, leanRoll + sway - aim * 2.5f);
        for (int i = 0; i < playerParts.Length; i++)
            if (playerParts[i])
                Pose(playerParts[i], playerPartPos[i], playerPartRot[i],
                    feetPivot, euler, bob);
        playerPosed = true;
    }

    void RestorePlayer()
    {
        if (playerParts != null)
            for (int i = 0; i < playerParts.Length; i++)
                if (playerParts[i])
                {
                    playerParts[i].localPosition = playerPartPos[i];
                    playerParts[i].localRotation = playerPartRot[i];
                }
        playerPosed = false;
    }

    // ---- NPCs ----------------------------------------------------------------
    void UpdateNpcs(float dt, bool inCar)
    {
        float t = Time.time;
        for (int i = 0; i < npcs.Count; i++)
        {
            var s = npcs[i];
            if (!s.root) continue;
            float dist = HorizontalDist(s.root.position, refPos);
            UpdateLimbVisibility(s.added, dist, ref s.limbsVisible);
            if (dist > PoseRange)
            {
                if (s.posed) RestoreNpc(s);
                s.prevPos = s.root.position;
                s.speed = 0f;
                continue;
            }
            s.posed = true;

            float raw = HorizontalDist(s.root.position, s.prevPos) / dt;
            if (raw > 14f) raw = 0f; // teleporte
            s.prevPos = s.root.position;
            s.speed = Damp(s.speed, raw, 9f, dt);
            float speed = s.speed;
            float walkBlend = Mathf.Clamp01(speed / 0.9f);
            float idleBlend = 1f - walkBlend;
            float ampNorm = Mathf.Clamp(speed / 1.4f, 0f, 1.55f); // corre = amp. maior
            s.phase += speed * dt * 4.6f * s.freqMul; // passo ~1,37 m/ciclo
            float sin = Mathf.Sin(s.phase);

            // Susto: jogador correndo perto, encostando, ou carro rápido.
            s.startleCd -= dt;
            bool threat = (refSpeed > 3.2f && dist < 4.2f)
                || (refSpeed > 1.2f && dist < 1.4f)
                || (inCar && refSpeed > 7f && dist < 8f);
            if (threat && s.startleCd <= 0f)
            { s.startle = 1f; s.startleCd = 4f; }
            if (s.startle > 0f) s.startle = Mathf.Max(0f, s.startle - dt * 1.6f);
            float startleEnv = Mathf.Sin((1f - s.startle) * Mathf.PI);
            if (s.startle <= 0f) startleEnv = 0f;
            float jump = startleEnv * 0.10f;

            // Conversa: blend + cabeça virada p/ o parceiro (sem girar a raiz).
            s.talkBlend = Damp(s.talkBlend,
                (s.partner && speed < 0.5f) ? s.talkTarget : 0f, 3.5f, dt);
            s.gesturePhase += dt * (2.0f + s.freqMul);
            float desiredYaw = 0f;
            if (s.partner && s.talkBlend > 0.02f)
            {
                Vector3 toPartner = s.partner.position - s.root.position;
                toPartner.y = 0f;
                if (toPartner.sqrMagnitude > 0.01f)
                {
                    Vector3 local = s.root.InverseTransformDirection(toPartner.normalized);
                    desiredYaw = Mathf.Clamp(
                        Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg, -38f, 38f);
                }
            }
            s.headYaw = Damp(s.headYaw, desiredYaw, 5f, dt);

            float breath = Mathf.Sin(t * 1.7f + HashPhase(s)) * idleBlend;
            float bob = Mathf.Sin(s.phase * 2f) * 0.022f * walkBlend * s.ampMul
                + breath * 0.007f;

            // Tronco: inclina correndo, balança lateral, gira com o passo.
            if (s.torso)
            {
                float pitch = 4.5f * ampNorm * walkBlend + breath * 0.8f
                    + s.talkBlend * 2.5f - startleEnv * 9f;
                float roll = sin * 3.2f * walkBlend * s.ampMul
                    + Mathf.Sin(t * 0.5f + HashPhase(s)) * 1.2f * idleBlend;
                float yawT = sin * 4.5f * walkBlend;
                Pose(s.torso, s.torsoPos, s.torsoRot,
                    new Vector3(0f, -0.35f, 0f),
                    new Vector3(pitch, yawT, roll), bob + jump);
                float bs = 1f + breath * 0.018f;
                s.torso.localScale = new Vector3(
                    s.torsoScale.x * bs,
                    s.torsoScale.y * (1f + breath * 0.009f),
                    s.torsoScale.z * bs);
            }

            // Cabeça: compensa parte do balanço, olha em volta parado,
            // acena conversando, joga p/ trás no susto.
            if (s.head)
            {
                float pitch = 2f * walkBlend
                    + Mathf.Sin(s.gesturePhase * 3.1f) * 4f * s.talkBlend
                    + Mathf.Sin(t * 0.4f + HashPhase(s) * 2f) * 2f * idleBlend
                    - startleEnv * 11f;
                float yawH = s.headYaw * s.talkBlend
                    + Mathf.Sin(t * 0.27f + HashPhase(s) * 1.7f) * 15f
                        * idleBlend * (1f - s.talkBlend)
                    + sin * 3f * walkBlend;
                float roll = -sin * 1.9f * walkBlend * s.ampMul;
                Pose(s.head, s.headPos, s.headRot,
                    new Vector3(0f, 0.50f, 0f),
                    new Vector3(pitch, yawH, roll), bob * 1.15f + jump);
            }

            // Braços: oposição contralateral às pernas; gesto de conversa
            // num braço; susto levanta os dois p/ cima e p/ fora.
            float armAmp = 26f * ampNorm * s.ampMul;
            float armLX = sin * armAmp * walkBlend
                + Mathf.Sin(t * 1.7f + HashPhase(s)) * 2.5f * idleBlend;
            float armRX = -sin * armAmp * walkBlend
                + Mathf.Sin(t * 1.7f + HashPhase(s) + 0.6f) * 2.5f * idleBlend;
            if (s.talkBlend > 0.02f)
            {
                float talkArm = -34f + Mathf.Sin(s.gesturePhase * 2.3f) * 17f;
                float otherArm = -12f + Mathf.Sin(s.gesturePhase * 2.3f + 1.7f) * 9f;
                if (s.talkSide == 0)
                {
                    armLX = Mathf.Lerp(armLX, talkArm, s.talkBlend);
                    armRX = Mathf.Lerp(armRX, otherArm, s.talkBlend * 0.7f);
                }
                else
                {
                    armRX = Mathf.Lerp(armRX, talkArm, s.talkBlend);
                    armLX = Mathf.Lerp(armLX, otherArm, s.talkBlend * 0.7f);
                }
            }
            float spread = 6f + 3f * walkBlend;
            armLX = Mathf.Lerp(armLX, -105f, startleEnv);
            armRX = Mathf.Lerp(armRX, -105f, startleEnv);
            spread = Mathf.Lerp(spread, 40f, startleEnv);
            float armY = bob * 0.55f + jump;
            s.armL.localPosition = s.armLPos + Vector3.up * armY;
            s.armR.localPosition = s.armRPos + Vector3.up * armY;
            s.armL.localRotation = Quaternion.Euler(armLX, 0f, -spread);
            s.armR.localRotation = Quaternion.Euler(armRX, 0f, spread);
            // Cotovelo: dobra quando o braço vem p/ frente, no gesto de
            // conversa e no susto; parado mantém dobra natural leve.
            if (s.foreL)
                s.foreL.localRotation = Quaternion.Euler(
                    -(11f + Mathf.Clamp(-armLX, 0f, 42f) * 0.85f
                      + s.talkBlend * 22f + startleEnv * 26f), 0f, 0f);
            if (s.foreR)
                s.foreR.localRotation = Quaternion.Euler(
                    -(11f + Mathf.Clamp(-armRX, 0f, 42f) * 0.85f
                      + s.talkBlend * 22f + startleEnv * 26f), 0f, 0f);

            // Pernas: passo oposto, postura leve parado, encolhe no pulo.
            float legAmp = 30f * ampNorm * s.ampMul;
            float legLX = -sin * legAmp * walkBlend - startleEnv * 24f;
            float legRX = sin * legAmp * walkBlend + startleEnv * 16f;
            float legY = bob * 0.35f + jump;
            s.legL.localPosition = s.legLPos + Vector3.up * legY;
            s.legR.localPosition = s.legRPos + Vector3.up * legY;
            s.legL.localRotation = Quaternion.Euler(legLX, 0f, -2f);
            s.legR.localRotation = Quaternion.Euler(legRX, 0f, 2f);
            // Joelho: dobra na fase de balanço da perna, estica no apoio.
            if (s.shinL)
                s.shinL.localRotation = Quaternion.Euler(
                    (0.5f + 0.5f * Mathf.Sin(s.phase - 0.85f))
                        * 44f * walkBlend * ampNorm + startleEnv * 30f, 0f, 0f);
            if (s.shinR)
                s.shinR.localRotation = Quaternion.Euler(
                    (0.5f + 0.5f * Mathf.Sin(s.phase + Mathf.PI - 0.85f))
                        * 44f * walkBlend * ampNorm + startleEnv * 22f, 0f, 0f);
            // Sapato contra-gira p/ fingir tornozelo/ponta do pé.
            if (s.shoeL)
                s.shoeL.localRotation = Quaternion.Euler(
                    Mathf.Clamp(sin * 17f * walkBlend - startleEnv * 12f, -22f, 22f), 0f, 0f);
            if (s.shoeR)
                s.shoeR.localRotation = Quaternion.Euler(
                    Mathf.Clamp(-sin * 17f * walkBlend + startleEnv * 8f, -22f, 22f), 0f, 0f);
        }
    }

    // Fase estável por NPC derivada da posição de origem (sem campo extra).
    static float HashPhase(NpcState s) { return s.freqMul * 17.31f + s.ampMul * 9.17f; }

    void RestoreNpc(NpcState s)
    {
        if (s.torso)
        {
            s.torso.localPosition = s.torsoPos;
            s.torso.localRotation = s.torsoRot;
            s.torso.localScale = s.torsoScale;
        }
        if (s.head)
        {
            s.head.localPosition = s.headPos;
            s.head.localRotation = s.headRot;
        }
        s.armL.localPosition = s.armLPos; s.armR.localPosition = s.armRPos;
        s.legL.localPosition = s.legLPos; s.legR.localPosition = s.legRPos;
        s.armL.localRotation = Quaternion.Euler(0f, 0f, -6f);
        s.armR.localRotation = Quaternion.Euler(0f, 0f, 6f);
        s.legL.localRotation = Quaternion.Euler(0f, 0f, -2f);
        s.legR.localRotation = Quaternion.Euler(0f, 0f, 2f);
        if (s.foreL) s.foreL.localRotation = Quaternion.Euler(-11f, 0f, 0f);
        if (s.foreR) s.foreR.localRotation = Quaternion.Euler(-11f, 0f, 0f);
        if (s.shinL) s.shinL.localRotation = Quaternion.identity;
        if (s.shinR) s.shinR.localRotation = Quaternion.identity;
        if (s.shoeL) s.shoeL.localRotation = Quaternion.identity;
        if (s.shoeR) s.shoeR.localRotation = Quaternion.identity;
        s.startle = 0f;
        s.posed = false;
    }

    // ---- cavalos -------------------------------------------------------------
    void UpdateHorses(float dt)
    {
        float t = Time.time;
        // Trote diagonal: FL+HR juntos, FR+HL juntos (defasagem de PI).
        // Índices: 0=FL, 1=FR, 2=HL, 3=HR.
        for (int i = 0; i < horses.Count; i++)
        {
            var s = horses[i];
            if (!s.root) continue;
            float dist = HorizontalDist(s.root.position, refPos);
            UpdateLimbVisibility(s.added, dist, ref s.limbsVisible);
            if (dist > PoseRange)
            {
                if (s.posed) RestoreHorse(s);
                s.prevPos = s.root.position;
                s.speed = 0f;
                continue;
            }
            s.posed = true;

            float raw = HorizontalDist(s.root.position, s.prevPos) / dt;
            if (raw > 16f) raw = 0f;
            s.prevPos = s.root.position;
            s.speed = Damp(s.speed, raw, 8f, dt);
            float speed = s.speed;
            float walkBlend = Mathf.Clamp01(speed / 0.8f);
            float idleBlend = 1f - walkBlend;
            s.phase += speed * dt * 3.1f; // passada ~2 m/ciclo

            // Ciclo de pastar: só parado; andando/fugindo levanta a cabeça.
            s.grazeTimer -= dt;
            if (s.grazeTimer <= 0f)
            {
                bool toGraze = s.grazeTarget < 0.5f;
                s.grazeTarget = toGraze ? 1f : 0f;
                float h = Hash01(s.root.position, 41f + Mathf.Floor(t * 0.13f));
                s.grazeTimer = toGraze ? 3.5f + h * 3.5f : 2f + h * 3f;
            }
            float grazeGoal = speed < 0.35f ? s.grazeTarget : 0f;
            s.graze = Damp(s.graze, grazeGoal, 1.15f, dt);
            float graze = s.graze;

            float breath = Mathf.Sin(t * 1.15f + s.hash * 20f) * idleBlend;
            float bob = Mathf.Sin(s.phase * 2f) * 0.030f * walkBlend
                + breath * 0.006f;

            // Corpo: balanço de trote + respiração (flanco expande).
            if (s.body)
            {
                float pitch = Mathf.Sin(s.phase) * 1.7f * walkBlend;
                float roll = Mathf.Sin(s.phase) * 2.3f * walkBlend + breath * 0.5f;
                float yawB = Mathf.Sin(s.phase) * 1.6f * walkBlend;
                Pose(s.body, s.bodyPos, s.bodyRot, new Vector3(0f, 0.10f, 0f),
                    new Vector3(pitch, yawB, roll), bob);
                float bs = 1f + breath * 0.020f;
                s.body.localScale = new Vector3(
                    s.bodyScale.x * bs, s.bodyScale.y, s.bodyScale.z * (1f + breath * 0.008f));
            }

            // Pescoço/cabeça: pastar abaixa ~50° no total, mordiscando;
            // andando acena com o passo; fugindo ergue; parado olha em volta.
            float neckPitch = graze * 39f
                + Mathf.Sin(s.phase) * 3.5f * walkBlend
                - Mathf.Clamp((speed - 2.5f) * 2.2f, 0f, 7f);
            float neckYaw = Mathf.Sin(t * 0.55f + s.hash * 14f) * 5f * idleBlend * (1f - graze)
                + Mathf.Sin(t * 1.9f + s.hash * 9f) * 5.5f * graze;
            s.neck.localPosition = NeckPivotPos + Vector3.up * (bob * 0.6f);
            s.neck.localRotation = Quaternion.Euler(neckPitch, neckYaw, 0f);
            if (s.head)
            {
                float headPitch = neckPitch + graze * 11f
                    + Mathf.Sin(t * 2.3f + s.hash * 7f) * 2.6f * graze // mordisca
                    + Mathf.Sin(s.phase + 0.6f) * 2f * walkBlend;
                Pose(s.head, s.headPos, s.headRot, NeckPivotPos,
                    new Vector3(headPitch, neckYaw, 0f), bob * 0.6f);
            }

            // Orelhas: sacudidas ocasionais independentes.
            if (s.earL)
            {
                float f = Mathf.Pow(Mathf.Max(0f,
                    Mathf.Sin(t * 0.83f + s.hash * 31f)), 24f) * 32f;
                s.earL.localRotation = Quaternion.Euler(-f, 0f, -7f);
            }
            if (s.earR)
            {
                float f = Mathf.Pow(Mathf.Max(0f,
                    Mathf.Sin(t * 0.71f + s.hash * 47f)), 24f) * 32f;
                s.earR.localRotation = Quaternion.Euler(-f, 0f, 7f);
            }

            // Rabo: balanço contínuo + chicotada ocasional; correndo,
            // levanta e escoa p/ trás.
            float swishEnv = Mathf.Pow(Mathf.Max(0f,
                Mathf.Sin(t * 0.43f + s.hash * 23f)), 12f);
            float tailSway = Mathf.Sin(t * 2.1f + s.hash * 18f) * (11f + 7f * graze)
                + swishEnv * Mathf.Sin(t * 11f + s.hash * 5f) * 27f;
            float tailLift = Mathf.Clamp(speed * 4.5f, 0f, 24f);
            s.tail.localPosition = TailPivotPos + Vector3.up * (bob * 0.7f);
            s.tail.localRotation = Quaternion.Euler(tailLift, 0f, tailSway);

            // Pernas: trote diagonal, amplitude cresce com a velocidade;
            // parado, micro-deslocamento de peso.
            float legAmp = 23f * Mathf.Clamp(speed / 1.2f, 0f, 1.5f);
            for (int leg = 0; leg < 4; leg++)
            {
                float offset = (leg == 0 || leg == 3) ? 0f : Mathf.PI;
                float swing = -Mathf.Sin(s.phase + offset) * legAmp * walkBlend
                    + Mathf.Sin(t * 0.45f + leg * 1.7f + s.hash * 8f) * 1.6f * idleBlend;
                s.legs[leg].localPosition = s.legPos[leg]
                    + Vector3.up * (bob * 0.3f);
                s.legs[leg].localRotation = Quaternion.Euler(swing, 0f, 0f);
                // Joelho dianteiro dobra p/ trás, jarrete traseiro ao
                // contrário, só na fase de balanço (pé fora do chão).
                if (s.lowerLegs[leg])
                {
                    float fold = Mathf.Max(0f,
                        Mathf.Sin(s.phase + offset - 0.75f))
                        * 34f * walkBlend;
                    s.lowerLegs[leg].localRotation = Quaternion.Euler(
                        leg < 2 ? fold : -fold * 0.8f, 0f, 0f);
                }
            }
        }
    }

    void RestoreHorse(HorseState s)
    {
        if (s.body)
        {
            s.body.localPosition = s.bodyPos;
            s.body.localRotation = s.bodyRot;
            s.body.localScale = s.bodyScale;
        }
        if (s.head)
        {
            s.head.localPosition = s.headPos;
            s.head.localRotation = s.headRot;
        }
        s.neck.localPosition = NeckPivotPos;
        s.neck.localRotation = Quaternion.identity;
        s.tail.localPosition = TailPivotPos;
        s.tail.localRotation = Quaternion.identity;
        if (s.earL) s.earL.localRotation = Quaternion.Euler(0f, 0f, -7f);
        if (s.earR) s.earR.localRotation = Quaternion.Euler(0f, 0f, 7f);
        for (int leg = 0; leg < 4; leg++)
        {
            s.legs[leg].localPosition = s.legPos[leg];
            s.legs[leg].localRotation = Quaternion.identity;
            if (s.lowerLegs[leg])
                s.lowerLegs[leg].localRotation = Quaternion.identity;
        }
        s.graze = 0f;
        s.posed = false;
    }

    // ---- carros: suspensão ----------------------------------------------------
    void UpdateCars(float dt)
    {
        float t = Time.time;
        for (int i = 0; i < cars.Count; i++)
        {
            var s = cars[i];
            if (!s.root) continue;
            if (HorizontalDist(s.root.position, refPos) > PoseRange)
            {
                if (s.posed) RestoreCar(s);
                s.prevPos = s.root.position;
                s.prevYaw = s.root.eulerAngles.y;
                s.speed = 0f;
                continue;
            }
            s.posed = true;

            float raw = HorizontalDist(s.root.position, s.prevPos) / dt;
            if (raw > 45f) raw = 0f;
            s.prevPos = s.root.position;
            float prevSpeed = s.speed;
            s.speed = Damp(s.speed, raw, 9f, dt);
            float accelRaw = (s.speed - prevSpeed) / dt;
            s.accel = Damp(s.accel, Mathf.Clamp(accelRaw, -16f, 16f), 5f, dt);

            float yaw = s.root.eulerAngles.y;
            float yawRate = Mathf.DeltaAngle(s.prevYaw, yaw) / dt;
            s.prevYaw = yaw;
            s.yawRate = Damp(s.yawRate, Mathf.Clamp(yawRate, -120f, 120f), 6f, dt);

            float speedBlend = Mathf.Clamp01(s.speed / 8f);
            float stiff = s.police ? 1.35f : 1f; // viatura um pouco mais firme
            // Bob de asfalto (duas frequências) + vibração de motor parado.
            float bob = Mathf.Sin(t * (9f + s.speed * 0.55f) * stiff + s.phase)
                    * 0.014f * speedBlend
                + Mathf.Sin(t * 23f * stiff + s.phase * 2f) * 0.005f * speedBlend
                + Mathf.Sin(t * 31f + s.phase) * 0.0018f * (1f - speedBlend);
            // Pitch: acelera = nariz sobe, freia = mergulha.
            float pitch = Mathf.Clamp(-s.accel * 0.28f, -2.2f, 2.6f)
                + Mathf.Sin(t * 6.3f + s.phase) * 0.30f * speedBlend;
            // Roll p/ fora da curva + balanço lateral do asfalto.
            float roll = Mathf.Clamp(-s.yawRate * s.speed * 0.0045f, -2.6f, 2.6f)
                + Mathf.Sin(t * 7.7f + s.phase * 1.3f) * 0.38f * speedBlend;

            var euler = new Vector3(pitch, 0f, roll);
            var pivot = new Vector3(0f, 0.10f, 0f);
            for (int p = 0; p < s.parts.Length; p++)
                if (s.parts[p])
                    Pose(s.parts[p], s.partPos[p], s.partRot[p], pivot, euler, bob);
        }
    }

    void RestoreCar(CarState s)
    {
        for (int p = 0; p < s.parts.Length; p++)
            if (s.parts[p])
            {
                s.parts[p].localPosition = s.partPos[p];
                s.parts[p].localRotation = s.partRot[p];
            }
        s.posed = false;
    }

    // ---- pássaros --------------------------------------------------------------
    void UpdateBirds(float dt)
    {
        if (birds == null || !birdsVisible) return;
        float t = Time.time;
        for (int i = 0; i < birds.Length; i++)
        {
            var b = birds[i];
            b.angle += b.angSpeed * dt;
            float cos = Mathf.Cos(b.angle), sin = Mathf.Sin(b.angle);
            var pos = new Vector3(
                b.center.x + cos * b.radius,
                b.center.y + b.height + Mathf.Sin(t * 0.45f + b.phase) * 1.6f,
                b.center.z + sin * b.radius);
            b.root.position = pos;
            // Tangente do círculo; inclina p/ dentro da curva.
            float dir = Mathf.Sign(b.angSpeed);
            var tangent = new Vector3(-sin * dir, 0f, cos * dir);
            float pitch = Mathf.Sin(t * 0.8f + b.phase) * 4f;
            b.root.rotation = Quaternion.LookRotation(tangent)
                * Quaternion.Euler(pitch, 0f, 17f * dir);

            // Batida com fases de planeio (envelope lento por pássaro).
            float env = Mathf.SmoothStep(0.15f, 0.75f,
                0.5f + 0.5f * Mathf.Sin(t * 0.23f + b.phase * 2.1f));
            b.flapPhase += dt * (3.5f + 7.5f * env);
            float flap = Mathf.Lerp(9f, 4f, env)              // diedro no planeio
                + Mathf.Sin(b.flapPhase) * Mathf.Lerp(5f, 43f, env);
            b.wingL.localRotation = Quaternion.Euler(0f, 0f, -flap);
            b.wingR.localRotation = Quaternion.Euler(0f, 0f, flap);
        }
    }

    // ---- utilidades -------------------------------------------------------------
    // Aplica rotação (graus, espaço do pai) em torno de um pivô local,
    // partindo da pose original guardada — nunca acumula erro.
    static void Pose(Transform t, Vector3 origPos, Quaternion origRot,
        Vector3 pivot, Vector3 eulerDeg, float yOff)
    {
        Quaternion q = Quaternion.Euler(eulerDeg);
        t.localPosition = pivot + q * (origPos - pivot) + Vector3.up * yOff;
        t.localRotation = q * origRot;
    }

    static void UpdateLimbVisibility(Renderer[] added, float dist, ref bool visible)
    {
        if (added == null) return;
        bool want = visible ? dist < LimbHideRange : dist < LimbShowRange;
        if (want == visible) return;
        visible = want;
        for (int i = 0; i < added.Length; i++)
            if (added[i]) added[i].enabled = want;
    }

    static float Damp(float cur, float target, float lambda, float dt)
    {
        return Mathf.Lerp(cur, target, 1f - Mathf.Exp(-lambda * dt));
    }

    static float HorizontalDist(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    // Hash determinístico 0..1 a partir da posição (variação estável por ator).
    static float Hash01(Vector3 p, float salt)
    {
        float v = Mathf.Sin(p.x * 12.9898f + p.z * 78.233f + salt * 37.719f)
            * 43758.5453f;
        return v - Mathf.Floor(v);
    }
}
