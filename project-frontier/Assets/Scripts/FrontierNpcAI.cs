using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// ============================================================================
// PROJECT FRONTIER — NPCs / IA AVANÇADA E ROTINAS (população viva original)
// ----------------------------------------------------------------------------
// O QUE FAZ
//   * População extra de até 24 moradores com identidade (nomes fictícios,
//     profissão, personalidade: coragem / sociabilidade / senso cívico,
//     medo e confiança no jogador que evoluem com o tempo).
//   * Rotinas por horário (FrontierGame.timeOfDay): casa -> trabalho ->
//     loja/almoço -> praça/orla -> casa, conforme o papel de cada um.
//     À noite, quem está em casa "entra" (some da rua) e volta de manhã.
//   * Estados: andar, esperar, conversar em dupla/grupo, comprar, descansar
//     (sentado), trabalhar, observar, fugir, pedir ajuda, buscar cobertura.
//   * Percepção: visão por distância + ângulo do olhar; "audição" de carro
//     rápido (velocidade do jogador) e de crime (aumento de procurado é o
//     sinal audível disponível — não há evento público de tiro na API).
//   * Memória de testemunha: quem VÊ o crime pode ligar para a polícia
//     (AddWanted) se o jogador continuar por perto; fugir para longe antes
//     da ligação faz a testemunha desistir. Cooldown global evita empilhar.
//   * Chuva (FrontierGame.raining): quem tem guarda-chuva abre e segue;
//     quem não tem corre para a cobertura mais próxima e espera passar.
//   * NPCs de serviço com balão de fala ocasional: vendedor no posto
//     (26,-18), mecânico na industrial leste e fazendeiro no norte.
//   * NPCs primitivos existentes (NpcWalker/Animal): NUNCA move a raiz nem
//     briga com o dono do movimento — só modula o campo público `speed`
//     (chuva = anda mais rápido, noite = mais devagar, procurado/carro
//     rápido perto = apressa o passo) e devolve o valor original depois.
//     Se outro sistema (ex.: combate) assumir o `speed`, detecta a
//     divergência e fica de fora por alguns segundos.
// AUDITORIA 2026-12-23: membros animados em "radianos" passados ao
//   Quaternion.Euler (graus) = balanço de 0,55 grau, NPCs sem vida;
//   movimento sem desvio (atravessava prédio/carro/jogador), travessia
//   sem olhar, sem reação a buzina, spawn/casa com pop na frente do
//   jogador, alvo de passeio dentro de prédio e sem anti-travamento.
//   Tudo corrigido abaixo sem mudar campos públicos nem o LOD/startup.
//   * Deslocamento entre regiões usa uma malha simples de calçadas
//     (BFS em ~40 nós, calculado só ao trocar de destino) para não
//     atravessar quarteirões; o trecho final é direto até a âncora.
//
// PERFORMANCE / CRASH DE ABERTURA (prioridade do projeto)
//   * Instalador leve com try/catch; nada pesado no primeiro frame.
//   * Aguarda FrontierGame.I + player, espera ~1,2 s e nasce 2 NPCs a cada
//     0,4 s (população completa em ~5 s, sem pico de abertura).
//   * Um único Update central (NPCs não têm Update próprio); percepção em
//     timers escalonados (~4 Hz perto, desligada longe); sem FindObjects
//     por frame (varredura dos existentes a cada 6 s).
//   * LOD por distância: perto = completo (animação de membros, balão,
//     percepção); médio = movimento simples; longe (>125 m) = renderers
//     desligados e passo simplificado; muito longe = congelado.
//   * Corpos baratos: 7 primitivas, materiais compartilhados (paleta),
//     sem colliders/rigidbodies, sem sombras projetadas.
// ============================================================================

public static class FrontierNpcAIBoot
{
    static bool done;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (done) return;
        done = true;
        try
        {
            if (Object.FindFirstObjectByType<FrontierNpcAI>() != null) return;
            var go = new GameObject("FrontierNpcAI");
            Object.DontDestroyOnLoad(go);
            go.AddComponent<FrontierNpcAI>();
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("FRONTIER_NPCAI_BOOT_FAIL " + e.Message);
        }
    }
}

public enum FrontierNpcRole
{
    Worker, Shopper, Elder, Beach, Resident, NightOwl,
    Vendor, Mechanic, Farmer, Farmhand
}

public enum FrontierNpcState
{
    Walk, Wait, Chat, Buy, Rest, Work, Observe, Flee, AskHelp, SeekCover
}

// Um morador da população nova. Sem Update próprio: o gerente central
// (FrontierNpcAI) dirige todos — campos públicos para outros sistemas
// lerem identidade/estado (ex.: combate, missões, minimapa).
public class FrontierNpc : MonoBehaviour
{
    public string displayName = "";
    public FrontierNpcRole role;
    public FrontierNpcState state = FrontierNpcState.Wait;
    public float fear;          // 0..1 — sobe com crime/carro rápido/perigo
    public float trust;         // 0..1 — sobe com convivência pacífica perto
    public bool indoors;        // em casa à noite (renderers desligados)

    // Personalidade (fixa por morador).
    internal float courage, sociability, civic, baseSpeed, heightScale;
    internal bool hasUmbrella, isService;

    // Âncoras da rotina.
    internal Vector3 home, work, shop, plaza, orla, extra;
    internal Vector3 routineAnchor;
    internal float anchorRadius = 6f;
    internal int routineKey = -1;

    // Movimento / estado.
    internal readonly List<Vector3> path = new List<Vector3>();
    internal int pathIndex;
    internal FrontierNpcState purpose = FrontierNpcState.Wait; // destino do Walk
    internal float stateT, thinkT, phase, sitBlend, lookYaw, lookT;
    internal Vector3 facePoint; internal bool hasFacePoint;
    internal Vector3 threatPos;
    internal FrontierNpc partner;
    internal float chatLineT, bubbleT, greetCd, helpCd, helpStayT;
    internal bool helpedOnce, rainWait;
    internal float witnessedCallAt = -1f; // Time.time da ligação p/ polícia
    internal int lod = 2;                 // 0 perto, 1 médio, 2 longe
    internal bool visible = true;
    // Desvio de obstáculo / travessia / anti-travamento (auditoria).
    internal Vector3 avoidDir, stuckPos;
    internal float probeT, avoidT, curbT, stuckT;
    internal int repaths;

    // Visual.
    internal Transform body, armL, armR, legL, legR, head;
    internal GameObject umbrella, bubble;
    internal TextMesh bubbleText;
    internal Transform bubbleBg;
    internal Renderer[] renderers;
}

public class FrontierNpcAI : MonoBehaviour
{
    const int MaxNpcs = 24;
    const float GroundY = 0.95f;        // mesma raiz dos NPCs da cena
    const float LodMid = 55f, LodFar = 125f;

    bool ready;
    float readyAt, spawnT;
    int spawnIndex, errorCount;
    // Registro estático: trânsito freia p/ morador na pista sem FindObjects.
    public static readonly List<FrontierNpc> All = new List<FrontierNpc>();
    readonly List<FrontierNpc> npcs = All;
    readonly List<ExistingMod> existing = new List<ExistingMod>();
    float scanT, pairT, modT;
    Camera cam;

    // Jogador (percepção).
    Vector3 prevPlayerPos, playerVel, curPlayerPos;
    float playerSpeed;
    int spawnRetries;
    int lastWanted;
    bool suppressCrimeEvent;
    float policeCallCdUntil, helpCdUntil;

    // Materiais compartilhados.
    Material[] shirtMats, pantsMats, skinMats, hairMats, umbrellaMats;
    Material bubbleMat, accentMat, hatMat;
    Font bubbleFont;
    bool matsBuilt;

    // Malha de calçadas (BFS).
    Vector3[] nodes;
    List<int>[] edges;
    readonly int[] bfsParent = new int[64];
    readonly int[] bfsQueue = new int[64];

    class ExistingMod
    {
        public MonoBehaviour comp;      // NpcWalker ou Animal
        public float baseSpeed, lastSet, holdUntil;
    }

    struct Schedule
    {
        public Vector3 anchor;
        public FrontierNpcState purpose;
        public float radius;
        public int key;
    }

    // ------------------------------------------------------------------
    // Identidade da população (nomes fictícios, conteúdo original).
    // ------------------------------------------------------------------
    static readonly string[] Names =
    {
        "Marina Duarte", "Caio Ferraz", "Lívia Prado", "Tomás Ribeiro",
        "Alice Nogueira", "Rafael Couto", "Beatriz Lins", "Enzo Barreto",
        "Sofia Menezes", "Lucas Valente", "Helena Vasques", "Bruno Sales",
        "Clara Monteiro", "Diego Farias", "Rosa Almeida", "Otávio Pires",
        "Júlia Câmara", "André Lacerda", "Marta Silveira", "Paulo Henriques",
        "Nina Barros", "Rui Tavares", "Célia Fontoura", "Vitor Amaral"
    };
    static readonly FrontierNpcRole[] Roles =
    {
        FrontierNpcRole.Vendor,   FrontierNpcRole.Mechanic,
        FrontierNpcRole.Farmer,   FrontierNpcRole.Worker,
        FrontierNpcRole.Worker,   FrontierNpcRole.Worker,
        FrontierNpcRole.Worker,   FrontierNpcRole.Worker,
        FrontierNpcRole.Worker,   FrontierNpcRole.Shopper,
        FrontierNpcRole.Shopper,  FrontierNpcRole.Shopper,
        FrontierNpcRole.Shopper,  FrontierNpcRole.Elder,
        FrontierNpcRole.Elder,    FrontierNpcRole.Elder,
        FrontierNpcRole.Beach,    FrontierNpcRole.Beach,
        FrontierNpcRole.Beach,    FrontierNpcRole.Resident,
        FrontierNpcRole.Resident, FrontierNpcRole.Resident,
        FrontierNpcRole.Farmhand, FrontierNpcRole.NightOwl
    };

    static readonly string[] ChatLines =
    {
        "Você viu o pôr do sol na orla?", "O café subiu de novo...",
        "Domingo tem feira na praça.", "A maré estava perfeita hoje.",
        "Meu primo arrumou o carro no leste.", "Que vento bom, né?"
    };
    static readonly string[] GreetLines =
    {
        "Olá! Dia bonito em Frontier.", "E aí, tudo bem?",
        "Bom te ver por aqui.", "Oi! Aproveitando a cidade?"
    };
    static readonly string[] BuyLines =
    {
        "Quanto custa isso?", "Vou levar dois, obrigado.", "Aceita cartão?"
    };
    static readonly string[] VendorLines =
    {
        "Combustível e café quentinho!", "Precisa de algo pra viagem?",
        "O posto fica aberto até tarde.", "Enche o tanque, amigo?"
    };
    static readonly string[] MechanicLines =
    {
        "Seu carro tá fazendo barulho?", "Deixa comigo que eu resolvo.",
        "Troca de óleo é rapidinho.", "Freio gasto é perigo, viu?"
    };
    static readonly string[] FarmerLines =
    {
        "A colheita esse ano promete.", "Cuidado com os cavalos no curral.",
        "Chuva boa pra plantação.", "O campo acorda cedo, moço."
    };
    static readonly string[] HelpLines =
    {
        "Moço, me ajuda aqui rapidinho?", "Pode me dar uma mão?",
        "Perdi minha chave por aqui...", "Me ajuda a carregar isso?"
    };

    // Âncoras do mapa (orla z≈-32, praça/fonte -12,74, posto 26,-18,
    // metrópole z 26..170, subúrbios oeste, industrial leste, fazenda norte).
    static readonly Vector3 Posto = new Vector3(26f, GroundY, -13.5f);
    static readonly Vector3 Industrial = new Vector3(112f, GroundY, 54f);
    static readonly Vector3 FarmPorch = new Vector3(-48f, GroundY, 217f);
    static readonly Vector3 FarmField = new Vector3(-94f, GroundY, 211f);
    static readonly Vector3 FarmCurral = new Vector3(-53f, GroundY, 231f);
    static readonly Vector3[] CoverPoints =
    {
        new Vector3(26f, GroundY, -16f),   // marquise do posto
        new Vector3(30f, GroundY, 40f),    // toldos da metrópole
        new Vector3(-16f, GroundY, 88f),
        new Vector3(76f, GroundY, 40f),
        new Vector3(-30f, GroundY, -28f),  // quiosques da orla
        new Vector3(45f, GroundY, -28f),
        new Vector3(112f, GroundY, 53f),   // beiral do galpão
        new Vector3(-48f, GroundY, 217f),  // varanda do celeiro
        new Vector3(-108f, GroundY, 58f),  // varandas dos subúrbios
        new Vector3(-62f, GroundY, 24f)
    };

    void Awake()
    {
        BuildNavGraph();
    }

    // ==================================================================
    // Loop central (único Update do sistema).
    // ==================================================================
    void Update()
    {
        try { Tick(); }
        catch (System.Exception e)
        {
            if (++errorCount <= 3)
                Debug.LogWarning("FRONTIER_NPCAI_TICK_FAIL " + e.Message);
        }
    }

    void Tick()
    {
        var g = FrontierGame.I;
        if (!g || !g.player) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        float now = Time.time;

        if (!ready)
        {
            ready = true;
            readyAt = now + 1.2f;               // respiro pós-abertura
            prevPlayerPos = g.player.position;
            lastWanted = g.wanted;
            scanT = 2f;                          // primeira varredura logo
            return;
        }

        // --- velocidade do jogador (percepção de carro rápido / corrida) ---
        // No carro o objeto do jogador é desativado e não se move: a posição
        // efetiva passa a ser a do carro (hud.carBody).
        Vector3 pp = g.player.position;
        if (g.hud && g.hud.inCar && g.hud.carBody)
            pp = g.hud.carBody.transform.position;
        if (dt > 0.0001f)
        {
            Vector3 v = (pp - prevPlayerPos) / dt; v.y = 0f;
            if (v.magnitude < 60f)               // ignora teleporte/respawn
            {
                playerVel = Vector3.Lerp(playerVel, v, 0.35f);
                playerSpeed = playerVel.magnitude;
            }
            else { playerVel = Vector3.zero; playerSpeed = 0f; }
        }
        prevPlayerPos = pp;
        curPlayerPos = pp;

        // Buzina (H no carro): quem está perto/na frente se assusta e sai
        // da frente. Antes só fazia barulho — ninguém reagia.
        if (g.hud && g.hud.inCar && Input.GetKeyDown(KeyCode.H))
            OnHorn(pp);

        // --- crime audível: aumento de procurado = som de tiro/confusão ---
        if (g.wanted > lastWanted && !suppressCrimeEvent)
            OnCrimeEvent(g, pp);
        lastWanted = g.wanted;

        // --- nascimento escalonado da população ---
        if (spawnIndex < MaxNpcs && now >= readyAt)
        {
            spawnT -= dt;
            if (spawnT <= 0f)
            {
                spawnT = 0.4f;
                // Não nasce na cara do jogador (pop): adia alguns ciclos;
                // se ele ficar plantado no local, nasce mesmo assim.
                var s0 = ScheduleForPreview(spawnIndex, g);
                if (spawnRetries < 6 &&
                    Vector3.Distance(s0, pp) < 16f)
                { spawnRetries++; spawnT = 1.2f; }
                else
                {
                    spawnRetries = 0;
                    for (int k = 0; k < 2 && spawnIndex < MaxNpcs; k++)
                        SpawnNpc(spawnIndex++, g);
                }
            }
        }

        // --- varredura rara dos atores existentes + câmera ---
        scanT -= dt;
        if (scanT <= 0f) { scanT = 6f; ScanExisting(); if (!cam) cam = Camera.main; }

        // --- modulação suave do speed dos existentes (2 Hz) ---
        modT -= dt;
        if (modT <= 0f) { modT = 0.5f; ModulateExisting(g, pp, now); }

        // --- formar duplas de conversa (0,4 Hz) ---
        pairT -= dt;
        if (pairT <= 0f) { pairT = 2.5f; PairChatters(pp); }

        // --- moradores novos ---
        for (int i = 0; i < npcs.Count; i++)
        {
            var n = npcs[i];
            if (!n) continue;
            // Longe: passo simplificado em 1 de cada 6 frames.
            if (n.lod == 2 && ((Time.frameCount + i) % 6) != 0) continue;
            TickNpc(n, g, pp, n.lod == 2 ? dt * 6f : dt, now);
        }
    }

    // ==================================================================
    // Nascimento (2 por vez, materiais uma única vez).
    // ==================================================================
    // Âncora aproximada do próximo morador (só p/ evitar pop de spawn).
    Vector3 ScheduleForPreview(int idx, FrontierGame g)
    {
        // Reusa as âncoras genéricas pelo índice; precisão não importa aqui.
        Vector3[] approx =
        {
            Posto, Industrial, FarmPorch, new Vector3(30, GroundY, 40),
            new Vector3(-12, GroundY, 74), new Vector3(0, GroundY, -31)
        };
        return approx[idx % approx.Length];
    }

    void OnHorn(Vector3 pp)
    {
        for (int i = 0; i < npcs.Count; i++)
        {
            var n = npcs[i];
            if (!n || n.indoors || n.lod == 2) continue;
            float dist = Vector3.Distance(n.transform.position, pp);
            if (dist > 19f) continue;
            Vector3 toN = n.transform.position - pp; toN.y = 0f;
            bool inFront = playerVel.sqrMagnitude < 1f ||
                Vector3.Dot(playerVel.normalized, toN.normalized) > 0.35f;
            n.fear = Mathf.Min(1f, n.fear + (inFront ? 0.35f : 0.12f));
            if (inFront && dist < 15f &&
                n.state != FrontierNpcState.AskHelp)
            {
                StartFlee(n, pp);
                if (n.lod == 0) ShowBubble(n, "Ei! Calma aí!", 2.2f);
            }
            else if (n.lod == 0 && Random.value < 0.4f)
                ShowBubble(n, "Que susto!", 2f);
        }
    }

    void SpawnNpc(int idx, FrontierGame g)
    {
        if (!matsBuilt) BuildMaterials();
        var rng = new System.Random(7100 + idx * 131);
        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);

        var role = Roles[idx];
        var go = new GameObject("FrontierNpc_" + Names[idx]);
        go.transform.SetParent(transform, false);
        var n = go.AddComponent<FrontierNpc>();
        n.displayName = Names[idx];
        n.role = role;
        n.isService = role == FrontierNpcRole.Vendor ||
                      role == FrontierNpcRole.Mechanic ||
                      role == FrontierNpcRole.Farmer;
        n.courage = R(0.15f, 0.9f);
        n.sociability = R(0.2f, 0.95f);
        n.civic = R(0.2f, 0.95f);
        n.trust = R(0.25f, 0.5f);
        n.hasUmbrella = rng.NextDouble() < 0.6;
        n.heightScale = role == FrontierNpcRole.Elder ? R(0.9f, 0.96f) : R(0.94f, 1.06f);
        n.baseSpeed = role == FrontierNpcRole.Elder ? R(0.85f, 1.05f) : R(1.2f, 1.65f);
        n.thinkT = R(0f, 0.3f);
        n.phase = R(0f, 6.28f);
        AssignAnchors(n, idx, rng);
        BuildBody(n, idx, rng);

        // Nasce já no lugar certo para o horário atual.
        var s = ScheduleFor(n, g.timeOfDay);
        n.routineKey = s.key;
        n.routineAnchor = s.anchor;
        n.anchorRadius = s.radius;
        n.purpose = s.purpose;
        Vector3 start = s.anchor + new Vector3(R(-s.radius, s.radius) * 0.6f, 0f,
                                               R(-s.radius, s.radius) * 0.6f);
        start.y = GroundY;
        go.transform.position = start;
        go.transform.rotation = Quaternion.Euler(0f, R(0f, 360f), 0f);
        EnterPurpose(n, s.purpose);
        npcs.Add(n);
    }

    void AssignAnchors(FrontierNpc n, int idx, System.Random rng)
    {
        float J(float a) => (float)(rng.NextDouble() * 2.0 - 1.0) * a;
        // Casas: calçadas dos subúrbios (oeste) e da metrópole/orla.
        Vector3[] homes =
        {
            new Vector3(-108, GroundY, 24), new Vector3(-108, GroundY, 58),
            new Vector3(-108, GroundY, 92), new Vector3(-62, GroundY, 24),
            new Vector3(-62, GroundY, 92),  new Vector3(30, GroundY, 88),
            new Vector3(-16, GroundY, 120), new Vector3(76, GroundY, 88),
            new Vector3(-62, GroundY, -26), new Vector3(76, GroundY, -26)
        };
        Vector3[] works =
        {
            new Vector3(30, GroundY, 40), new Vector3(-16, GroundY, 40),
            new Vector3(76, GroundY, 40), new Vector3(30, GroundY, 120),
            new Vector3(-16, GroundY, 88), new Vector3(124, GroundY, 54)
        };
        Vector3[] shops =
        {
            new Vector3(-16, GroundY, 34), new Vector3(30, GroundY, 64),
            new Vector3(76, GroundY, 34),  new Vector3(26, GroundY, -13)
        };
        n.home = homes[idx % homes.Length] + new Vector3(J(2f), 0f, J(3f));
        n.work = works[idx % works.Length] + new Vector3(J(2f), 0f, J(3f));
        n.shop = shops[idx % shops.Length] + new Vector3(J(1.5f), 0f, J(2f));
        float ang = idx * 2.399f; // ângulo áureo: espalha em volta da fonte
        n.plaza = new Vector3(-12f + Mathf.Cos(ang) * 9.5f, GroundY,
                              74f + Mathf.Sin(ang) * 9.5f);
        n.orla = new Vector3(-80f + (idx * 37 % 180), GroundY, -31f + J(2f));
        n.extra = new Vector3(96f + (idx % 4) * 14f, GroundY, 54f);

        switch (n.role)
        {
            case FrontierNpcRole.Vendor:
                n.work = Posto; n.home = new Vector3(30, GroundY, -26); break;
            case FrontierNpcRole.Mechanic:
                n.work = Industrial; n.extra = new Vector3(130, GroundY, 54); break;
            case FrontierNpcRole.Farmer:
                n.home = new Vector3(-42, GroundY, 214);
                n.work = FarmField; n.extra = FarmCurral; n.plaza = FarmPorch; break;
            case FrontierNpcRole.Farmhand:
                n.home = new Vector3(-62, GroundY, 120);
                n.work = FarmCurral; n.extra = FarmField; n.plaza = FarmPorch; break;
        }
    }

    // ==================================================================
    // Rotinas por horário. Retorna âncora + atividade + chave do bloco;
    // quando a chave muda, o morador se desloca para a nova atividade.
    // ==================================================================
    Schedule ScheduleFor(FrontierNpc n, float hour)
    {
        int seg; Vector3 anchor; FrontierNpcState purpose; float radius = 6f;
        FrontierNpcState plazaPurpose =
            n.sociability > 0.45f ? FrontierNpcState.Chat : FrontierNpcState.Rest;

        switch (n.role)
        {
            case FrontierNpcRole.Vendor:
                if (hour >= 6f && hour < 22f) { seg = 1; anchor = Posto; purpose = FrontierNpcState.Work; radius = 2.5f; }
                else { seg = 2; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            case FrontierNpcRole.Mechanic:
                if (hour >= 7f && hour < 12f) { seg = 1; anchor = Industrial; purpose = FrontierNpcState.Work; radius = 5f; }
                else if (hour >= 12f && hour < 13f) { seg = 2; anchor = n.extra; purpose = FrontierNpcState.Rest; radius = 3f; }
                else if (hour >= 13f && hour < 18.5f) { seg = 3; anchor = Industrial; purpose = FrontierNpcState.Work; radius = 5f; }
                else if (hour >= 18.5f && hour < 21f) { seg = 4; anchor = n.plaza; purpose = plazaPurpose; radius = 7f; }
                else { seg = 5; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            case FrontierNpcRole.Farmer:
            case FrontierNpcRole.Farmhand:
                if (hour >= 5f && hour < 11f) { seg = 1; anchor = n.work; purpose = FrontierNpcState.Work; radius = 9f; }
                else if (hour >= 11f && hour < 13f) { seg = 2; anchor = FarmPorch; purpose = FrontierNpcState.Rest; radius = 4f; }
                else if (hour >= 13f && hour < 18f) { seg = 3; anchor = n.extra; purpose = FrontierNpcState.Work; radius = 8f; }
                else if (hour >= 18f && hour < 20.5f) { seg = 4; anchor = FarmPorch; purpose = FrontierNpcState.Chat; radius = 4f; }
                else { seg = 5; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            case FrontierNpcRole.Elder:
                if (hour >= 6f && hour < 9f) { seg = 1; anchor = n.orla; purpose = FrontierNpcState.Wait; radius = 14f; }
                else if (hour >= 9f && hour < 12f) { seg = 2; anchor = n.plaza; purpose = plazaPurpose; radius = 7f; }
                else if (hour >= 12f && hour < 15f) { seg = 3; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                else if (hour >= 15f && hour < 19f) { seg = 4; anchor = n.plaza; purpose = plazaPurpose; radius = 7f; }
                else { seg = 5; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            case FrontierNpcRole.Beach:
                if (hour >= 8f && hour < 17f) { seg = 1; anchor = n.orla; purpose = FrontierNpcState.Rest; radius = 16f; }
                else if (hour >= 17f && hour < 20f) { seg = 2; anchor = n.plaza; purpose = plazaPurpose; radius = 7f; }
                else if (hour >= 20f && hour < 22.5f) { seg = 3; anchor = n.shop; purpose = FrontierNpcState.Buy; radius = 3f; }
                else { seg = 4; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            case FrontierNpcRole.Shopper:
                if (hour >= 9f && hour < 12f) { seg = 1; anchor = n.shop; purpose = FrontierNpcState.Buy; radius = 4f; }
                else if (hour >= 12f && hour < 15f) { seg = 2; anchor = n.plaza; purpose = plazaPurpose; radius = 7f; }
                else if (hour >= 15f && hour < 18f) { seg = 3; anchor = n.orla; purpose = FrontierNpcState.Wait; radius = 14f; }
                else if (hour >= 18f && hour < 20.5f) { seg = 4; anchor = n.shop; purpose = FrontierNpcState.Buy; radius = 4f; }
                else { seg = 5; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            case FrontierNpcRole.NightOwl:
                if (hour >= 17f && hour < 21f) { seg = 1; anchor = n.plaza; purpose = FrontierNpcState.Chat; radius = 8f; }
                else if (hour >= 21f || hour < 1f) { seg = 2; anchor = n.orla; purpose = FrontierNpcState.Wait; radius = 16f; }
                else if (hour >= 1f && hour < 3f) { seg = 3; anchor = n.shop; purpose = FrontierNpcState.Buy; radius = 3f; }
                else { seg = 4; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            case FrontierNpcRole.Resident:
                if (hour >= 7f && hour < 10f) { seg = 1; anchor = n.home; purpose = FrontierNpcState.Wait; radius = 10f; }
                else if (hour >= 10f && hour < 13f) { seg = 2; anchor = n.shop; purpose = FrontierNpcState.Buy; radius = 4f; }
                else if (hour >= 13f && hour < 17f) { seg = 3; anchor = n.home; purpose = FrontierNpcState.Work; radius = 9f; }
                else if (hour >= 17f && hour < 20f) { seg = 4; anchor = n.plaza; purpose = plazaPurpose; radius = 7f; }
                else { seg = 5; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
            default: // Worker
                if (hour >= 6f && hour < 8f) { seg = 1; anchor = n.work; purpose = FrontierNpcState.Work; radius = 5f; }
                else if (hour >= 8f && hour < 12f) { seg = 2; anchor = n.work; purpose = FrontierNpcState.Work; radius = 5f; }
                else if (hour >= 12f && hour < 13.5f) { seg = 3; anchor = n.shop; purpose = FrontierNpcState.Buy; radius = 4f; }
                else if (hour >= 13.5f && hour < 18f) { seg = 4; anchor = n.work; purpose = FrontierNpcState.Work; radius = 5f; }
                else if (hour >= 18f && hour < 20.5f) { seg = 5; anchor = n.plaza; purpose = plazaPurpose; radius = 7f; }
                else if (hour >= 20.5f && hour < 22.5f) { seg = 6; anchor = n.orla; purpose = FrontierNpcState.Wait; radius = 12f; }
                else { seg = 7; anchor = n.home; purpose = FrontierNpcState.Rest; radius = 3f; }
                break;
        }
        return new Schedule
        {
            anchor = anchor,
            purpose = purpose,
            radius = radius,
            key = (int)n.role * 100 + seg
        };
    }

    // ==================================================================
    // Cérebro de um morador (chamado pelo gerente, com LOD).
    // ==================================================================
    void TickNpc(FrontierNpc n, FrontierGame g, Vector3 pp, float dt, float now)
    {
        Vector3 pos = n.transform.position;
        float distP = Vector3.Distance(pos, pp);
        n.lod = distP < LodMid ? 0 : (distP < LodFar ? 1 : 2);
        UpdateVisibility(n, g);

        n.fear = Mathf.Max(0f, n.fear - dt * 0.03f);
        n.greetCd -= dt; n.helpCd -= dt;
        if (n.bubbleT > 0f)
        {
            n.bubbleT -= dt;
            if (n.bubbleT <= 0f && n.bubble) n.bubble.SetActive(false);
        }

        // Percepção/rotina em timer escalonado (só perto/médio).
        n.thinkT -= dt;
        if (n.thinkT <= 0f)
        {
            n.thinkT = n.lod == 0 ? 0.22f : 0.6f;
            if (n.lod < 2) Think(n, g, pp, distP, now);
            else CheckRoutine(n, g);
        }

        // Testemunha: liga para a polícia se o jogador continuar perto.
        if (n.witnessedCallAt > 0f && now >= n.witnessedCallAt)
        {
            n.witnessedCallAt = -1f;
            if (distP < 42f && g.wanted < 5 && now >= policeCallCdUntil)
            {
                policeCallCdUntil = now + 50f;
                suppressCrimeEvent = true;
                g.AddWanted(1);
                suppressCrimeEvent = false;
                lastWanted = g.wanted;
                n.fear = Mathf.Min(1f, n.fear + 0.3f);
                ShowBubble(n, "Alô, polícia? Eu vi tudo!", 3.5f);
                Debug.Log("FRONTIER_NPC_WITNESS_CALL " + n.displayName);
                StartFlee(n, pp);
            }
        }

        // --- máquina de estados ---
        n.stateT -= dt;
        switch (n.state)
        {
            case FrontierNpcState.Walk:
            case FrontierNpcState.SeekCover:
            {
                float sp = n.baseSpeed * (g.raining && !n.hasUmbrella ? 1.9f
                           : g.raining ? 1.15f : 1f);
                if (NpcWalker.OnRoad(pos)) sp *= 1.4f; // na pista, apressa
                if (n.stateT <= 0f) { EnterPurpose(n, n.purpose); break; }
                // Anti-travamento: preso num canto, refaz a rota; se
                // insistir, assume a atividade onde está (sem loop eterno).
                n.stuckT += dt;
                if (n.stuckT > 3f)
                {
                    if (Vector3.Distance(pos, n.stuckPos) < 0.35f &&
                        n.curbT <= 0f)
                    {
                        if (++n.repaths <= 2 && n.path.Count > 0)
                        {
                            BuildPath(pos, n.path[n.path.Count - 1], n.path);
                            n.pathIndex = 0;
                        }
                        else { n.repaths = 0; EnterPurpose(n, n.purpose); break; }
                    }
                    n.stuckT = 0f; n.stuckPos = pos;
                }
                if (MoveAlongPath(n, sp, dt))
                {
                    if (n.state == FrontierNpcState.SeekCover)
                    {
                        n.state = FrontierNpcState.Wait;
                        n.rainWait = true;
                        n.stateT = 999f; // Think libera quando a chuva parar
                    }
                    else EnterPurpose(n, n.purpose);
                }
                break;
            }
            case FrontierNpcState.Flee:
            {
                if (distP < 20f) n.threatPos = pp; // ameaça se move: atualiza
                MoveDirect(n, n.threatPos, 3.4f, dt, away: true);
                if ((distP > 27f && n.stateT < 3.5f) || n.stateT <= 0f)
                {
                    n.state = FrontierNpcState.Observe;
                    n.stateT = Random.Range(2.5f, 5f);
                    n.routineKey = -1; // retoma a rotina depois de observar
                }
                break;
            }
            case FrontierNpcState.Chat:
            {
                if (!n.partner || n.partner.state == FrontierNpcState.Flee ||
                    n.partner.state == FrontierNpcState.SeekCover ||
                    n.partner.state == FrontierNpcState.AskHelp)
                {
                    n.partner = null;
                    EnterPurpose(n, FrontierNpcState.Wait);
                    break;
                }
                Vector3 pp2 = n.partner.transform.position;
                float d = Vector3.Distance(pos, pp2);
                if (d > 2.4f) MoveDirect(n, pp2, n.baseSpeed, dt, away: false);
                else
                {
                    FaceTowards(n, pp2, dt);
                    n.chatLineT -= dt;
                    if (n.chatLineT <= 0f && n.lod == 0)
                    {
                        n.chatLineT = Random.Range(5f, 9f);
                        if (Random.value < 0.75f)
                            ShowBubble(n, Pick(ChatLines), 3f);
                    }
                }
                if (n.stateT <= 0f) { n.partner = null; NextActivity(n); }
                break;
            }
            case FrontierNpcState.Observe:
                FaceTowards(n, pp, dt);
                if (n.stateT <= 0f) { n.routineKey = -1; NextActivity(n); }
                break;
            case FrontierNpcState.AskHelp:
            {
                FaceTowards(n, pp, dt);
                if (distP < 3.4f)
                {
                    n.helpStayT += dt;
                    if (n.helpStayT >= 2.5f)
                    {
                        n.helpedOnce = true;
                        n.trust = Mathf.Min(1f, n.trust + 0.25f);
                        g.AddMoney(Random.Range(15, 41));
                        ShowBubble(n, "Muito obrigado! Toma isso.", 3.5f);
                        EnterPurpose(n, FrontierNpcState.Wait);
                        break;
                    }
                }
                else n.helpStayT = 0f;
                if (n.stateT <= 0f || distP > 16f)
                {
                    n.helpCd = 120f;
                    ShowBubble(n, "Tudo bem, deixa pra lá...", 2.5f);
                    n.routineKey = -1;
                    NextActivity(n);
                }
                break;
            }
            default: // Wait / Buy / Rest / Work — atividades no lugar
            {
                IdleBehaviour(n, g, pp, distP, dt);
                if (n.stateT <= 0f && !n.rainWait) NextActivity(n);
                break;
            }
        }

        AnimateBody(n, dt);
        BillboardBubble(n);
    }

    // Percepção + reações (visão, audição, medo/confiança, chuva, rotina).
    void Think(FrontierNpc n, FrontierGame g, Vector3 pp, float distP, float now)
    {
        Vector3 pos = n.transform.position;
        Vector3 toP = pp - pos; toP.y = 0f;
        float angle = toP.sqrMagnitude > 0.01f
            ? Vector3.Angle(n.transform.forward, toP) : 0f;
        bool sees = distP < 34f && (angle < 55f || distP < 4f);
        bool inCar = g.hud && g.hud.inCar;
        bool busy = n.state == FrontierNpcState.Flee ||
                    n.state == FrontierNpcState.AskHelp;

        // Chuva: sem guarda-chuva e a céu aberto -> cobertura; com -> abre.
        if (n.umbrella)
            n.umbrella.SetActive(g.raining && n.hasUmbrella && !n.indoors && n.lod < 2);
        if (g.raining && !n.hasUmbrella && !n.indoors && !busy &&
            n.state != FrontierNpcState.SeekCover && !n.rainWait &&
            !(n.isService && n.state == FrontierNpcState.Work))
        {
            Vector3 cover = NearestCover(pos);
            if (Vector3.Distance(pos, cover) > 2.2f)
            {
                n.partner = null;
                GoTo(n, cover, FrontierNpcState.Wait, 1.5f, cover: true);
                if (n.lod == 0 && Random.value < 0.4f)
                    ShowBubble(n, "Ai, essa chuva!", 2.5f);
                return;
            }
            n.rainWait = true;
        }
        if (!g.raining && n.rainWait)
        {
            n.rainWait = false;
            n.routineKey = -1;
            if (n.state == FrontierNpcState.Wait) n.stateT = 0f;
        }

        // Carro rápido vindo na direção: desvia/foge (audição + visão).
        if (inCar && playerSpeed > 13f && distP < 17f && !busy)
        {
            Vector3 velDir = playerVel.normalized;
            Vector3 toN = (pos - pp); toN.y = 0f;
            if (toN.sqrMagnitude > 0.01f &&
                Vector3.Dot(velDir, toN.normalized) > 0.65f)
            {
                n.fear = Mathf.Min(1f, n.fear + 0.45f);
                n.trust = Mathf.Max(0f, n.trust - 0.05f);
                StartFlee(n, pp);
                if (n.lod == 0) ShowBubble(n, "Cuidado!!", 2f);
                return;
            }
        }

        // Jogador procurado e perto: medo conforme coragem.
        if (sees && g.wanted >= 2 && distP < 19f && !busy)
        {
            n.fear = Mathf.Min(1f, n.fear + 0.12f + g.wanted * 0.03f);
            if (n.fear > 0.35f + n.courage * 0.45f || (g.wanted >= 3 && distP < 11f))
            {
                StartFlee(n, pp);
                if (n.lod == 0 && Random.value < 0.6f)
                    ShowBubble(n, Pick(new[] { "Socorro!", "Sai daqui!", "Não me machuca!" }), 2.5f);
                return;
            }
            if (n.state != FrontierNpcState.Chat && n.state != FrontierNpcState.Work)
            {
                n.state = FrontierNpcState.Observe;
                n.stateT = Random.Range(3f, 6f);
                if (n.lod == 0 && Random.value < 0.35f)
                    ShowBubble(n, "É ele... melhor ficar longe.", 3f);
                return;
            }
        }

        // Jogador correndo a pé colado: sai da frente, assustado.
        if (!inCar && playerSpeed > 5.5f && distP < 4.5f && !busy &&
            n.state != FrontierNpcState.Chat)
        {
            n.fear = Mathf.Min(1f, n.fear + 0.15f);
            n.state = FrontierNpcState.Observe;
            n.stateT = 2f;
            return;
        }

        // Convivência pacífica: confiança sobe, cumprimenta, pede ajuda.
        if (sees && !inCar && playerSpeed < 3.5f && distP > 2.5f && distP < 9f &&
            g.wanted == 0 && !busy)
        {
            n.trust = Mathf.Min(1f, n.trust + 0.012f);
            if (n.isService && n.state == FrontierNpcState.Work && n.greetCd <= 0f)
            {
                n.greetCd = Random.Range(16f, 26f);
                ShowBubble(n, ServiceLine(n.role), 3.5f);
            }
            else if (n.greetCd <= 0f && n.sociability > 0.5f && Random.value < 0.25f)
            {
                n.greetCd = Random.Range(25f, 45f);
                ShowBubble(n, Pick(GreetLines), 3f);
            }
            // Pedido de ajuda ocasional (uma vez por morador, com recompensa).
            if (!n.isService && !n.helpedOnce && n.helpCd <= 0f &&
                n.trust > 0.38f && now >= helpCdUntil &&
                (n.state == FrontierNpcState.Wait || n.state == FrontierNpcState.Rest ||
                 n.state == FrontierNpcState.Chat) && Random.value < 0.05f)
            {
                helpCdUntil = now + 90f;
                n.partner = null;
                n.state = FrontierNpcState.AskHelp;
                n.stateT = 14f;
                n.helpStayT = 0f;
                ShowBubble(n, Pick(HelpLines), 4f);
                return;
            }
        }

        // Testemunha desiste se o jogador some de vista/longe.
        if (n.witnessedCallAt > 0f && distP > 48f)
        {
            n.witnessedCallAt = -1f;
            Debug.Log("FRONTIER_NPC_WITNESS_GAVEUP " + n.displayName);
        }

        // Entra em casa quando o jogador se afasta (pop adiado acima).
        if (!n.indoors && n.state == FrontierNpcState.Rest &&
            Vector3.Distance(n.routineAnchor, n.home) < 1f &&
            (g.timeOfDay >= 23f || g.timeOfDay < 5.5f) && distP > 26f)
            n.indoors = true;

        if (!busy && n.state != FrontierNpcState.Chat &&
            n.state != FrontierNpcState.Observe)
            CheckRoutine(n, g);
    }

    void CheckRoutine(FrontierNpc n, FrontierGame g)
    {
        if (n.state == FrontierNpcState.Flee || n.state == FrontierNpcState.AskHelp ||
            n.state == FrontierNpcState.SeekCover || n.rainWait) return;
        var s = ScheduleFor(n, g.timeOfDay);
        if (s.key == n.routineKey) return;
        // Sair de casa também sem pop: espera o jogador se afastar.
        if (n.indoors &&
            Vector3.Distance(n.transform.position, curPlayerPos) < 26f)
            return;
        n.routineKey = s.key;
        n.routineAnchor = s.anchor;
        n.anchorRadius = s.radius;
        n.partner = null;
        n.indoors = false;
        GoTo(n, s.anchor, s.purpose, s.radius, cover: false);
    }

    // Crime aconteceu (procurado subiu): quem ouviu reage, quem viu vira
    // testemunha com memória — liga se o jogador ficar por perto.
    void OnCrimeEvent(FrontierGame g, Vector3 pp)
    {
        for (int i = 0; i < npcs.Count; i++)
        {
            var n = npcs[i];
            if (!n || n.indoors) continue;
            Vector3 pos = n.transform.position;
            float dist = Vector3.Distance(pos, pp);
            if (dist > 48f) continue; // fora do alcance do som
            Vector3 toP = pp - pos; toP.y = 0f;
            bool sees = dist < 34f && toP.sqrMagnitude > 0.01f &&
                        (Vector3.Angle(n.transform.forward, toP) < 60f || dist < 5f);
            n.fear = Mathf.Min(1f, n.fear + 0.4f * (1f - dist / 48f) + 0.1f);
            n.trust = Mathf.Max(0f, n.trust - 0.08f);
            if (sees)
            {
                // Memória de testemunha: prazo menor p/ quem é mais cívico.
                n.witnessedCallAt = Time.time + Mathf.Lerp(13f, 7f, n.civic)
                                    + Random.Range(0f, 3f);
                if (n.lod == 0 && Random.value < 0.7f)
                    ShowBubble(n, Pick(new[] { "Eu vi tudo!", "Meu Deus!",
                                                "Isso não vai ficar assim!" }), 3f);
            }
            if (dist < 15f || n.fear > 0.75f)
                StartFlee(n, pp);
            else if (n.state != FrontierNpcState.Work || dist < 22f)
            {
                n.partner = null;
                n.state = FrontierNpcState.Observe;
                n.stateT = Random.Range(3f, 6f);
            }
        }
    }

    // ==================================================================
    // Atividades / transições.
    // ==================================================================
    void GoTo(FrontierNpc n, Vector3 anchor, FrontierNpcState purpose,
              float radius, bool cover)
    {
        n.purpose = purpose;
        Vector3 target = anchor + new Vector3(
            Random.Range(-radius, radius) * 0.55f, 0f,
            Random.Range(-radius, radius) * 0.55f);
        target.y = GroundY;
        target = NudgeOutOfObstacle(target, anchor);
        BuildPath(n.transform.position, target, n.path);
        n.pathIndex = 0;
        n.repaths = 0; n.stuckT = 0f; n.stuckPos = n.transform.position;
        n.state = cover ? FrontierNpcState.SeekCover : FrontierNpcState.Walk;
        n.stateT = 240f; // teto de segurança p/ deslocamentos longos
        n.hasFacePoint = false;
    }

    void EnterPurpose(FrontierNpc n, FrontierNpcState purpose)
    {
        n.state = purpose;
        n.purpose = purpose;
        switch (purpose)
        {
            case FrontierNpcState.Work: n.stateT = Random.Range(14f, 30f); break;
            case FrontierNpcState.Buy:
                n.stateT = Random.Range(7f, 14f);
                if (n.lod == 0 && Random.value < 0.5f)
                    ShowBubble(n, Pick(BuyLines), 2.8f);
                break;
            case FrontierNpcState.Rest: n.stateT = Random.Range(12f, 26f); break;
            case FrontierNpcState.Chat:
                n.stateT = Random.Range(14f, 26f);
                n.chatLineT = Random.Range(1f, 4f);
                break;
            default: n.stateT = Random.Range(6f, 14f); break;
        }
        // Em casa de madrugada: entra e some da rua (realismo + perf).
        var g = FrontierGame.I;
        if (g && purpose == FrontierNpcState.Rest &&
            Vector3.Distance(n.routineAnchor, n.home) < 1f &&
            (g.timeOfDay >= 23f || g.timeOfDay < 5.5f) &&
            Vector3.Distance(n.transform.position, curPlayerPos) > 26f)
            n.indoors = true; // longe do jogador: sem sumir na cara dele
    }

    // Depois de uma atividade: passeia perto da âncora ou repete a atividade.
    void NextActivity(FrontierNpc n)
    {
        if (n.rainWait) { n.stateT = 999f; return; }
        float wanderChance = n.isService ? 0.35f : 0.5f;
        if (Random.value < wanderChance)
        {
            float r = n.isService ? 2.5f : n.anchorRadius;
            Vector3 target = n.routineAnchor + new Vector3(
                Random.Range(-r, r), 0f, Random.Range(-r, r));
            target.y = GroundY;
            target = NudgeOutOfObstacle(target, n.routineAnchor);
            BuildPath(n.transform.position, target, n.path);
            n.pathIndex = 0;
            n.repaths = 0; n.stuckT = 0f; n.stuckPos = n.transform.position;
            n.state = FrontierNpcState.Walk; // purpose preservado p/ voltar
            n.stateT = 120f;
        }
        else EnterPurpose(n, n.purpose);
    }

    // Alvo dentro de prédio/poste: puxa de volta p/ a âncora até sair.
    static Vector3 NudgeOutOfObstacle(Vector3 target, Vector3 anchor)
    {
        for (int i = 0; i < 4; i++)
        {
            if (!Physics.CheckSphere(
                    new Vector3(target.x, target.y + 0.1f, target.z), 0.45f,
                    ~0, QueryTriggerInteraction.Ignore))
                break;
            target = Vector3.Lerp(target, anchor, 0.45f);
            target.y = GroundY;
        }
        return target;
    }

    void StartFlee(FrontierNpc n, Vector3 threat)
    {
        n.partner = null;
        n.rainWait = false;
        n.indoors = false;
        n.state = FrontierNpcState.Flee;
        n.stateT = 6f;
        n.threatPos = threat;
    }

    void IdleBehaviour(FrontierNpc n, FrontierGame g, Vector3 pp,
                       float distP, float dt)
    {
        // Serviço encara o cliente perto; comprador encara a loja (âncora);
        // demais olham em volta devagar.
        if (n.isService && n.state == FrontierNpcState.Work && distP < 10f)
        {
            FaceTowards(n, pp, dt);
            return;
        }
        if (n.state == FrontierNpcState.Buy)
        {
            FaceTowards(n, n.routineAnchor + Vector3.forward * 4f, dt);
            return;
        }
        n.lookT -= dt;
        if (n.lookT <= 0f)
        {
            n.lookT = Random.Range(2.5f, 6f);
            n.lookYaw = n.transform.eulerAngles.y + Random.Range(-70f, 70f);
        }
        Quaternion want = Quaternion.Euler(0f, n.lookYaw, 0f);
        n.transform.rotation = Quaternion.Slerp(
            n.transform.rotation, want, 1.6f * dt);
    }

    // Duplas de conversa entre quem está socializando perto um do outro.
    void PairChatters(Vector3 pp)
    {
        for (int i = 0; i < npcs.Count; i++)
        {
            var a = npcs[i];
            if (!a || a.partner || a.indoors || a.rainWait || a.lod == 2) continue;
            if (a.state != FrontierNpcState.Chat && a.state != FrontierNpcState.Wait)
                continue;
            if (a.sociability < 0.4f) continue;
            for (int j = i + 1; j < npcs.Count; j++)
            {
                var b = npcs[j];
                if (!b || b.partner || b.indoors || b.lod == 2) continue;
                if (b.state != FrontierNpcState.Chat &&
                    b.state != FrontierNpcState.Wait) continue;
                if (Vector3.Distance(a.transform.position,
                                     b.transform.position) > 15f) continue;
                a.partner = b; b.partner = a;
                a.state = b.state = FrontierNpcState.Chat;
                a.purpose = b.purpose = FrontierNpcState.Chat;
                float t = Random.Range(16f, 28f);
                a.stateT = b.stateT = t;
                a.chatLineT = Random.Range(0.5f, 2f);
                b.chatLineT = a.chatLineT + Random.Range(2.5f, 4f);
                break;
            }
        }
    }

    // ==================================================================
    // Movimento (raiz própria, chão fixo por região — y constante).
    // ==================================================================
    bool MoveAlongPath(FrontierNpc n, float speed, float dt)
    {
        if (n.pathIndex >= n.path.Count) return true;
        Vector3 target = n.path[n.pathIndex];
        // Travessia com cuidado: prestes a entrar na pista, espera na
        // calçada olhando p/ os lados se vem veículo. Já na pista, segue
        // (e o Walk apressa o passo). Fuga não passa por aqui.
        Vector3 pos0 = n.transform.position;
        Vector3 toT = target - pos0; toT.y = 0f;
        if (toT.sqrMagnitude > 0.04f && !NpcWalker.OnRoad(pos0) &&
            NpcWalker.OnRoad(pos0 + toT.normalized * 1.5f))
        {
            if (n.curbT > 0f)
            {
                n.curbT -= dt;
                float scan = Mathf.Sin(Time.time * 1.7f + n.phase) * 50f;
                FaceTowards(n, pos0 + Quaternion.Euler(0f, scan, 0f) * toT, dt);
                if (VehicleApproaching(pos0)) return false;
                n.curbT = 0f;
            }
            else if (VehicleApproaching(pos0))
            {
                n.curbT = Random.Range(3f, 6f); // teto: não espera p/ sempre
                return false;
            }
        }
        bool last = n.pathIndex == n.path.Count - 1;
        if (MoveDirect(n, target, speed, dt, away: false, arrive: last ? 0.9f : 1.6f))
        {
            n.pathIndex++;
            return n.pathIndex >= n.path.Count;
        }
        return false;
    }

    bool VehicleApproaching(Vector3 pos)
    {
        for (int i = 0; i < TrafficCar.All.Count; i++)
        {
            var c = TrafficCar.All[i];
            if (!c) continue;
            Vector3 to = pos - c.transform.position; to.y = 0f;
            if (to.magnitude < 16f && c.CurrentSpeed > 2f &&
                Vector3.Dot(c.transform.forward, to.normalized) > 0.55f)
                return true;
        }
        var pol = PoliceAI.Instance;
        if (pol)
        {
            Vector3 to = pos - pol.transform.position; to.y = 0f;
            if (to.magnitude < 17f && pol.CurrentSpeed > 3f &&
                Vector3.Dot(pol.transform.forward, to.normalized) > 0.55f)
                return true;
        }
        var g = FrontierGame.I;
        if (g && g.hud && g.hud.inCar && g.hud.carBody &&
            playerSpeed > 3f)
        {
            Vector3 to = pos - curPlayerPos; to.y = 0f;
            if (to.magnitude < 18f &&
                Vector3.Dot(playerVel.normalized, to.normalized) > 0.55f)
                return true;
        }
        return false;
    }

    // Move em direção a (ou para longe de) um ponto. Retorna true ao chegar.
    bool MoveDirect(FrontierNpc n, Vector3 target, float speed, float dt,
                    bool away, float arrive = 0.9f)
    {
        Vector3 pos = n.transform.position;
        Vector3 d = away ? pos - target : target - pos;
        d.y = 0f;
        float dist = d.magnitude;
        if (!away && dist < arrive) return true;
        if (dist < 0.01f) d = n.transform.forward;
        else d /= dist;
        if (away) // fuga com leve zigue-zague por morador
            d = (d + n.transform.right * Mathf.Sin(Time.time * 2.2f + n.phase) * 0.35f).normalized;
        if (away && NpcWalker.OnRoad(pos))
        {
            // Fugindo na pista: sai dela (p/ o lado de casa/âncora), não
            // corre ao longo da faixa na frente dos carros.
            Vector3 exit = n.routineAnchor - pos; exit.y = 0f;
            if (exit.sqrMagnitude > 1f)
                d = (d + exit.normalized * 0.85f).normalized;
        }

        // Separação leve: vizinhos novos, primitivos, animais e jogador
        // (só perto, listas curtas — antes atravessava todo mundo).
        if (n.lod == 0)
        {
            for (int i = 0; i < npcs.Count; i++)
            {
                var o = npcs[i];
                if (!o || o == n || o.indoors) continue;
                Vector3 od = pos - o.transform.position; od.y = 0f;
                float od2 = od.sqrMagnitude;
                if (od2 > 0.001f && od2 < 0.64f)
                    d = (d + od.normalized * 0.6f).normalized;
            }
            for (int i = 0; i < NpcWalker.All.Count; i++)
            {
                var o = NpcWalker.All[i];
                if (!o) continue;
                Vector3 od = pos - o.transform.position; od.y = 0f;
                if (od.sqrMagnitude > 0.001f && od.sqrMagnitude < 0.64f)
                    d = (d + od.normalized * 0.6f).normalized;
            }
            for (int i = 0; i < Animal.All.Count; i++)
            {
                var o = Animal.All[i];
                if (!o) continue;
                Vector3 od = pos - o.transform.position; od.y = 0f;
                if (od.sqrMagnitude > 0.001f && od.sqrMagnitude < 2.25f)
                    d = (d + od.normalized * 0.7f).normalized;
            }
            Vector3 pd = pos - curPlayerPos; pd.y = 0f;
            if (!away && pd.sqrMagnitude > 0.001f && pd.sqrMagnitude < 0.81f)
                d = (d + pd.normalized * 0.8f).normalized; // não entra no jogador
        }

        // Desvio de obstáculo físico (prédio/poste/carro parado): probe
        // escalonado ~5 Hz só perto/médio; desvio tangencial que decai.
        n.probeT -= dt;
        if (n.probeT <= 0f && n.lod < 2)
        {
            n.probeT = 0.2f;
            n.avoidDir = ProbeAvoid(pos, d);
            n.avoidT = n.avoidDir.sqrMagnitude > 0.01f ? 0.45f : 0f;
        }
        if (n.avoidT > 0f)
        {
            n.avoidT -= dt;
            d = (d + n.avoidDir * 1.1f).normalized;
        }

        pos += d * speed * dt;
        pos.y = GroundY;
        n.transform.position = pos;
        n.phase += speed * dt * 3.6f;
        Quaternion want = Quaternion.LookRotation(d);
        n.transform.rotation = Quaternion.Slerp(
            n.transform.rotation, want, 7f * dt);
        return false;
    }

    static Vector3 ProbeAvoid(Vector3 pos, Vector3 dir)
    {
        Vector3 origin = pos + Vector3.up * 0.1f;
        if (!Physics.Raycast(origin, dir, 2.0f, ~0,
                             QueryTriggerInteraction.Ignore))
            return Vector3.zero;
        Vector3 left = Quaternion.Euler(0f, -40f, 0f) * dir;
        Vector3 right = Quaternion.Euler(0f, 40f, 0f) * dir;
        bool lFree = !Physics.Raycast(origin, left, 2.2f, ~0,
                                      QueryTriggerInteraction.Ignore);
        bool rFree = !Physics.Raycast(origin, right, 2.2f, ~0,
                                      QueryTriggerInteraction.Ignore);
        if (lFree && !rFree) return left;
        if (rFree && !lFree) return right;
        if (lFree && rFree) return Random.value < 0.5f ? left : right;
        return -dir;
    }

    void FaceTowards(FrontierNpc n, Vector3 point, float dt)
    {
        Vector3 d = point - n.transform.position; d.y = 0f;
        if (d.sqrMagnitude < 0.01f) return;
        n.transform.rotation = Quaternion.Slerp(
            n.transform.rotation, Quaternion.LookRotation(d.normalized), 5f * dt);
    }

    // Balanço de membros, sentar, balão — só perto/médio.
    void AnimateBody(FrontierNpc n, float dt)
    {
        if (n.lod == 2 || !n.body) return;
        bool moving = n.state == FrontierNpcState.Walk ||
                      n.state == FrontierNpcState.SeekCover ||
                      n.state == FrontierNpcState.Flee ||
                      (n.state == FrontierNpcState.Chat && n.partner &&
                       Vector3.Distance(n.transform.position,
                                        n.partner.transform.position) > 2.4f);
        // GRAUS (Quaternion.Euler): antes 0,55 grau = membro imóvel.
        float swing = moving ? Mathf.Sin(n.phase) * 32f : 0f;
        float k = Mathf.Min(1f, 14f * dt);
        if (n.legL) n.legL.localRotation = Quaternion.Slerp(n.legL.localRotation,
            Quaternion.Euler(n.state == FrontierNpcState.Rest ? -68f : swing, 0, 0), k);
        if (n.legR) n.legR.localRotation = Quaternion.Slerp(n.legR.localRotation,
            Quaternion.Euler(n.state == FrontierNpcState.Rest ? -68f : -swing, 0, 0), k);
        float gesture = (n.state == FrontierNpcState.Chat ||
                         n.state == FrontierNpcState.Work)
                        ? Mathf.Sin(Time.time * 2.4f + n.phase) * 14f : 0f;
        if (n.armL) n.armL.localRotation = Quaternion.Slerp(n.armL.localRotation,
            Quaternion.Euler(moving ? -swing : gesture, 0, 6f), k);
        if (n.armR) n.armR.localRotation = Quaternion.Slerp(n.armR.localRotation,
            Quaternion.Euler(moving ? swing : -gesture, 0, -6f), k);

        float sitTarget = n.state == FrontierNpcState.Rest ? 1f : 0f;
        n.sitBlend = Mathf.MoveTowards(n.sitBlend, sitTarget, dt * 2.5f);
        float bob = moving ? Mathf.Abs(Mathf.Sin(n.phase)) * 0.045f : 0f;
        Vector3 bp = n.body.localPosition;
        bp.y = bob - n.sitBlend * 0.38f;
        n.body.localPosition = bp;
    }

    void UpdateVisibility(FrontierNpc n, FrontierGame g)
    {
        bool want = !n.indoors && n.lod < 2;
        if (want == n.visible) return;
        n.visible = want;
        if (n.renderers != null)
            for (int i = 0; i < n.renderers.Length; i++)
                if (n.renderers[i]) n.renderers[i].enabled = want;
        if (!want && n.bubble) n.bubble.SetActive(false);
        if (!want && n.umbrella) n.umbrella.SetActive(false);
    }

    // ==================================================================
    // Balão de fala (TextMesh + fundo, billboard só quando visível/perto).
    // ==================================================================
    void ShowBubble(FrontierNpc n, string text, float dur)
    {
        if (!n.bubble || n.lod == 2 || n.indoors) return;
        n.bubbleText.text = text;
        if (n.bubbleBg)
            n.bubbleBg.localScale = new Vector3(
                Mathf.Max(0.7f, text.Length * 0.105f + 0.25f), 0.42f, 1f);
        n.bubble.SetActive(true);
        n.bubbleT = dur;
    }

    void BillboardBubble(FrontierNpc n)
    {
        if (!n.bubble || !n.bubble.activeSelf || n.lod != 0 || !cam) return;
        Vector3 d = cam.transform.position - n.bubble.transform.position;
        d.y = 0f;
        if (d.sqrMagnitude > 0.01f)
            n.bubble.transform.rotation = Quaternion.LookRotation(d.normalized);
    }

    string ServiceLine(FrontierNpcRole role)
    {
        switch (role)
        {
            case FrontierNpcRole.Vendor: return Pick(VendorLines);
            case FrontierNpcRole.Mechanic: return Pick(MechanicLines);
            default: return Pick(FarmerLines);
        }
    }

    static string Pick(string[] lines) => lines[Random.Range(0, lines.Length)];

    Vector3 NearestCover(Vector3 pos)
    {
        Vector3 best = CoverPoints[0];
        float bd = float.MaxValue;
        for (int i = 0; i < CoverPoints.Length; i++)
        {
            float d = (CoverPoints[i] - pos).sqrMagnitude;
            if (d < bd) { bd = d; best = CoverPoints[i]; }
        }
        return best;
    }

    // ==================================================================
    // Existentes (NpcWalker/Animal): só modula `speed`, nunca a raiz.
    // ==================================================================
    void ScanExisting()
    {
        var known = new Dictionary<int, ExistingMod>();
        for (int i = 0; i < existing.Count; i++)
            if (existing[i].comp) known[existing[i].comp.GetInstanceID()] = existing[i];
        existing.Clear();
        foreach (var w in FindObjectsByType<NpcWalker>(FindObjectsSortMode.None))
            existing.Add(known.TryGetValue(w.GetInstanceID(), out var m)
                ? m : new ExistingMod { comp = w, lastSet = w.speed,
                    // Se a 1ª leitura pegou fuga do combate, usa o padrão.
                    baseSpeed = w.speed > 2.6f ? 1.4f : w.speed });
        foreach (var a in FindObjectsByType<Animal>(FindObjectsSortMode.None))
            existing.Add(known.TryGetValue(a.GetInstanceID(), out var m)
                ? m : new ExistingMod { comp = a, lastSet = a.speed,
                    baseSpeed = a.speed > 2.6f ? 1.1f : a.speed });
    }

    void ModulateExisting(FrontierGame g, Vector3 pp, float now)
    {
        bool night = g.timeOfDay >= 22f || g.timeOfDay < 6f;
        for (int i = 0; i < existing.Count; i++)
        {
            var m = existing[i];
            if (!m.comp || now < m.holdUntil) continue;
            float current = m.comp is NpcWalker w ? w.speed : ((Animal)m.comp).speed;
            // Outro sistema assumiu o speed (ex.: fuga/dano do combate):
            // não briga — espera devolver perto do valor base.
            if (Mathf.Abs(current - m.lastSet) > 0.75f)
            {
                m.holdUntil = now + 4f;
                m.lastSet = current;
                continue;
            }
            float factor = 1f;
            if (g.raining) factor *= 1.35f;                 // corre da chuva
            if (night) factor *= 0.8f;                      // rua calma à noite
            // Perigo NÃO entra aqui: acelerar o primitivo na direção do
            // alvo aleatório não é fugir. NpcWalker/Animal agora percebem
            // carro/buzina/procurado e fogem na direção certa sozinhos.
            float target = m.baseSpeed * factor;
            if (Mathf.Abs(target - current) < 0.02f) continue;
            if (m.comp is NpcWalker walker) walker.speed = target;
            else ((Animal)m.comp).speed = target;
            m.lastSet = target;
        }
    }

    // ==================================================================
    // Malha de calçadas + BFS (só ao trocar de destino).
    // ==================================================================
    void BuildNavGraph()
    {
        float[] xs = { -108f, -62f, -16f, 30f, 76f, 122f };
        float[] zs = { -32f, 9f, 57f, 105f, 153f };
        var list = new List<Vector3>();
        for (int iz = 0; iz < zs.Length; iz++)
            for (int ix = 0; ix < xs.Length; ix++)
                list.Add(new Vector3(xs[ix], GroundY, zs[iz]));
        int plaza = list.Count;    list.Add(new Vector3(-12, GroundY, 66));
        int posto = list.Count;    list.Add(new Vector3(26, GroundY, -13));
        int indust = list.Count;   list.Add(new Vector3(112, GroundY, 54));
        int suburb = list.Count;   list.Add(new Vector3(-85, GroundY, 64));
        int farmGate = list.Count; list.Add(new Vector3(-30, GroundY, 185));
        int farm = list.Count;     list.Add(new Vector3(-50, GroundY, 214));
        int field = list.Count;    list.Add(new Vector3(-94, GroundY, 211));
        int curral = list.Count;   list.Add(new Vector3(-53, GroundY, 231));
        nodes = list.ToArray();
        edges = new List<int>[nodes.Length];
        for (int i = 0; i < edges.Length; i++) edges[i] = new List<int>();

        int Idx(int ix, int iz) => iz * xs.Length + ix;
        for (int iz = 0; iz < zs.Length; iz++)
            for (int ix = 0; ix < xs.Length; ix++)
            {
                if (ix + 1 < xs.Length) AddEdge(Idx(ix, iz), Idx(ix + 1, iz));
                if (iz + 1 < zs.Length) AddEdge(Idx(ix, iz), Idx(ix, iz + 1));
            }
        AddEdge(plaza, Idx(2, 2)); AddEdge(plaza, Idx(2, 3));
        AddEdge(posto, Idx(3, 0)); AddEdge(posto, Idx(3, 1));
        AddEdge(indust, Idx(5, 2)); AddEdge(indust, Idx(5, 1));
        AddEdge(suburb, Idx(0, 2)); AddEdge(suburb, Idx(1, 2));
        AddEdge(farmGate, Idx(2, 4)); AddEdge(farmGate, farm);
        AddEdge(farm, field); AddEdge(farm, curral);
    }

    void AddEdge(int a, int b)
    {
        if (!edges[a].Contains(b)) edges[a].Add(b);
        if (!edges[b].Contains(a)) edges[b].Add(a);
    }

    int NearestNode(Vector3 p)
    {
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i < nodes.Length; i++)
        {
            float d = (nodes[i] - p).sqrMagnitude;
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    void BuildPath(Vector3 from, Vector3 to, List<Vector3> path)
    {
        path.Clear();
        // Perto: direto (passeio local, fuga p/ cobertura, etc.).
        if (Vector3.Distance(from, to) < 20f) { path.Add(to); return; }
        int start = NearestNode(from), goal = NearestNode(to);
        if (start == goal) { path.Add(to); return; }
        for (int i = 0; i < nodes.Length; i++) bfsParent[i] = -2;
        int head = 0, tail = 0;
        bfsQueue[tail++] = start;
        bfsParent[start] = -1;
        while (head < tail)
        {
            int cur = bfsQueue[head++];
            if (cur == goal) break;
            for (int i = 0; i < edges[cur].Count; i++)
            {
                int nb = edges[cur][i];
                if (bfsParent[nb] != -2) continue;
                bfsParent[nb] = cur;
                bfsQueue[tail++] = nb;
            }
        }
        if (bfsParent[goal] == -2) { path.Add(to); return; } // sem rota: direto
        var rev = new List<Vector3>();
        for (int c = goal; c != -1; c = bfsParent[c]) rev.Add(nodes[c]);
        for (int i = rev.Count - 1; i >= 0; i--) path.Add(rev[i]);
        path.Add(to);
    }

    // ==================================================================
    // Visual barato: primitivas, materiais compartilhados, sem sombras.
    // ==================================================================
    void BuildMaterials()
    {
        matsBuilt = true;
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        Material Mat(Color c)
        {
            var m = new Material(shader);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.18f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f); // frente e verso
            return m;
        }
        shirtMats = new[]
        {
            Mat(new Color(0.85f, 0.35f, 0.25f)), Mat(new Color(0.2f, 0.5f, 0.85f)),
            Mat(new Color(0.25f, 0.7f, 0.4f)),  Mat(new Color(0.95f, 0.8f, 0.25f)),
            Mat(new Color(0.6f, 0.35f, 0.8f)),  Mat(new Color(0.95f, 0.55f, 0.2f)),
            Mat(new Color(0.9f, 0.9f, 0.92f)),  Mat(new Color(0.2f, 0.75f, 0.75f))
        };
        pantsMats = new[]
        {
            Mat(new Color(0.2f, 0.25f, 0.45f)), Mat(new Color(0.35f, 0.3f, 0.25f)),
            Mat(new Color(0.15f, 0.15f, 0.18f)), Mat(new Color(0.5f, 0.42f, 0.3f)),
            Mat(new Color(0.4f, 0.2f, 0.2f))
        };
        skinMats = new[]
        {
            Mat(new Color(0.98f, 0.8f, 0.65f)), Mat(new Color(0.85f, 0.62f, 0.45f)),
            Mat(new Color(0.62f, 0.42f, 0.3f)), Mat(new Color(0.45f, 0.3f, 0.22f))
        };
        hairMats = new[]
        {
            Mat(new Color(0.12f, 0.09f, 0.07f)), Mat(new Color(0.35f, 0.22f, 0.12f)),
            Mat(new Color(0.75f, 0.6f, 0.35f)),  Mat(new Color(0.8f, 0.8f, 0.82f))
        };
        umbrellaMats = new[]
        {
            Mat(new Color(0.85f, 0.2f, 0.25f)), Mat(new Color(0.2f, 0.4f, 0.9f)),
            Mat(new Color(0.95f, 0.75f, 0.2f)), Mat(new Color(0.25f, 0.7f, 0.45f))
        };
        bubbleMat = Mat(new Color(0.97f, 0.97f, 0.95f));
        accentMat = Mat(new Color(0.9f, 0.45f, 0.15f));
        hatMat = Mat(new Color(0.85f, 0.7f, 0.4f));
        bubbleFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
    }

    void BuildBody(FrontierNpc n, int idx, System.Random rng)
    {
        var body = new GameObject("Body");
        body.transform.SetParent(n.transform, false);
        body.transform.localScale = Vector3.one * n.heightScale;
        n.body = body.transform;

        Material shirt = shirtMats[idx % shirtMats.Length];
        Material pants = pantsMats[(idx * 3 + 1) % pantsMats.Length];
        Material skin = skinMats[idx % skinMats.Length];
        Material hair = n.role == FrontierNpcRole.Elder
            ? hairMats[3] : hairMats[idx % 3];

        Part(PrimitiveType.Capsule, body.transform, new Vector3(0, 0.08f, 0),
             new Vector3(0.52f, 0.52f, 0.36f), shirt, "Torso");
        n.head = Part(PrimitiveType.Sphere, body.transform,
                      new Vector3(0, 0.74f, 0), Vector3.one * 0.32f, skin, "Head");
        Part(PrimitiveType.Sphere, body.transform, new Vector3(0, 0.83f, -0.03f),
             new Vector3(0.34f, 0.25f, 0.34f), hair, "Hair");

        n.armL = Limb(body.transform, new Vector3(-0.33f, 0.38f, 0), shirt, "ArmL");
        n.armR = Limb(body.transform, new Vector3(0.33f, 0.38f, 0), shirt, "ArmR");
        n.legL = Limb(body.transform, new Vector3(-0.14f, -0.32f, 0), pants, "LegL");
        n.legR = Limb(body.transform, new Vector3(0.14f, -0.32f, 0), pants, "LegR");

        // Identidade visual dos serviços: avental/colete + chapéu/boné.
        if (n.isService)
        {
            Part(PrimitiveType.Cube, body.transform, new Vector3(0, 0.05f, 0.19f),
                 new Vector3(0.42f, 0.62f, 0.05f), accentMat, "Apron");
            Part(PrimitiveType.Cylinder, body.transform, new Vector3(0, 0.92f, 0),
                 new Vector3(0.52f, 0.03f, 0.52f), hatMat, "HatBrim");
            Part(PrimitiveType.Cylinder, body.transform, new Vector3(0, 0.98f, 0),
                 new Vector3(0.34f, 0.09f, 0.34f), hatMat, "HatTop");
        }

        // Guarda-chuva (só aparece na chuva).
        var umb = new GameObject("Umbrella");
        umb.transform.SetParent(body.transform, false);
        umb.transform.localPosition = new Vector3(0.4f, 0.35f, 0.08f);
        umb.transform.localRotation = Quaternion.Euler(6f, 0f, -8f);
        Part(PrimitiveType.Cylinder, umb.transform, new Vector3(0, 0.42f, 0),
             new Vector3(0.035f, 0.45f, 0.035f), pantsMats[2], "Stick");
        Part(PrimitiveType.Sphere, umb.transform, new Vector3(0, 0.88f, 0),
             new Vector3(1.2f, 0.34f, 1.2f),
             umbrellaMats[idx % umbrellaMats.Length], "Dome");
        umb.SetActive(false);
        n.umbrella = umb;

        // Balão de fala.
        var bub = new GameObject("Bubble");
        bub.transform.SetParent(n.transform, false);
        bub.transform.localPosition = new Vector3(0f, 1.35f, 0f);
        var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
        bg.name = "BubbleBg";
        bg.transform.SetParent(bub.transform, false);
        bg.transform.localPosition = new Vector3(0f, 0f, -0.02f);
        bg.transform.localScale = new Vector3(1.6f, 0.42f, 1f);
        var bgRend = bg.GetComponent<MeshRenderer>();
        bgRend.sharedMaterial = bubbleMat;
        bgRend.shadowCastingMode = ShadowCastingMode.Off;
        bgRend.receiveShadows = false;
        Object.DestroyImmediate(bg.GetComponent<Collider>());
        n.bubbleBg = bg.transform;

        var txtGo = new GameObject("BubbleText");
        txtGo.transform.SetParent(bub.transform, false);
        var tm = txtGo.AddComponent<TextMesh>();
        tm.font = bubbleFont;
        tm.fontSize = 64;
        tm.characterSize = 0.045f;
        tm.anchor = TextAnchor.MiddleCenter;
        tm.alignment = TextAlignment.Center;
        tm.color = new Color(0.12f, 0.12f, 0.14f);
        var tmRend = txtGo.GetComponent<MeshRenderer>();
        if (bubbleFont) tmRend.sharedMaterial = bubbleFont.material;
        tmRend.shadowCastingMode = ShadowCastingMode.Off;
        tmRend.receiveShadows = false;
        n.bubbleText = tm;
        bub.SetActive(false);
        n.bubble = bub;

        // Renderers do corpo (balão/guarda-chuva têm vida própria).
        var rends = new List<Renderer>();
        foreach (var r in body.GetComponentsInChildren<Renderer>(true))
            if (!r.transform.IsChildOf(umb.transform)) rends.Add(r);
        n.renderers = rends.ToArray();
        n.visible = true;
    }

    Transform Limb(Transform parent, Vector3 pivot, Material mat, string name)
    {
        var p = new GameObject(name + "Pivot");
        p.transform.SetParent(parent, false);
        p.transform.localPosition = pivot;
        bool leg = name.StartsWith("Leg");
        Part(PrimitiveType.Capsule, p.transform,
             new Vector3(0f, leg ? -0.30f : -0.26f, 0f),
             leg ? new Vector3(0.2f, 0.32f, 0.2f) : new Vector3(0.16f, 0.3f, 0.16f),
             mat, name);
        return p.transform;
    }

    Transform Part(PrimitiveType type, Transform parent, Vector3 pos,
                   Vector3 scale, Material mat, string name)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        var col = go.GetComponent<Collider>();
        if (col) Object.DestroyImmediate(col);
        return go.transform;
    }
}
