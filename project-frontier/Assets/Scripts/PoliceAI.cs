using UnityEngine;

// ============================================================================
// PROJECT FRONTIER — Viatura policial
// ----------------------------------------------------------------------------
// AUDITORIA 2026-12-23 (o que estava injusto/quebrado e foi corrigido):
//   * ONISCIENTE: com wanted>0 sabia a posição exata do jogador em
//     qualquer lugar do mapa e ia em linha reta (atravessando prédios,
//     mar e carros) a até 26,5 m/s com aceleração instantânea.
//   * Prisão instantânea a <4,5 m, mesmo a 1 estrela, mesmo com o
//     jogador dirigindo rápido, mesmo através de parede — sem aviso.
//   * No carro, perseguia a posição PARADA do objeto do jogador (o corpo
//     real é o carBody): prendia num fantasma onde você entrou no carro.
//   * Ao zerar o wanted, TELEPORTAVA de onde estivesse para o arco de
//     patrulha. E a patrulha era na mesma faixa/sentido do trânsito
//     (raio 146) sem frear: atravessava os carros civis.
// NOVO COMPORTAMENTO:
//   * Despacho com atraso por nível (1★ demora, 5★ é imediato) até a
//     ÚLTIMA POSIÇÃO CONHECIDA (local do crime denunciado). Só atualiza
//     com contato visual (distância + campo de visão + linha de visão
//     física), barulho de carro rápido perto, ou novo crime denunciado.
//   * Perdeu de vista: vai até a última posição e BUSCA em espiral/
//     varredura por tempo proporcional ao nível; não achou, desiste e
//     VOLTA dirigindo p/ patrulha (sem teleporte). Esconder-se funciona.
//   * Resposta gradual: teto de velocidade, aceleração e tempo de busca
//     crescem com as estrelas. 1★ é abordagem lenta, não caçada.
//   * Prisão exige contato visual, proximidade e jogador (quase) parado,
//     com tempo de abordagem e aviso na tela; fugir interrompe o timer.
//   * Direção de carro: velocidade com aceleração/freio, curva limitada,
//     desvio de obstáculo (probe) e freio p/ trânsito/pedestre à frente.
// INTEGRAÇÃO (preservada): patrolSpeed/chaseSpeed públicos são TETOS —
// FrontierCombat reduz/zera p/ dano/destruição e continua mandando.
// FrontierVehicles (giroflex/heli/bloqueio) e FrontierAudio (sirene)
// leem wanted/posição como antes. Nota: o FrontierGame apaga 1 estrela
// a cada 25 s independente da polícia; a busca aqui respeita esse relógio.
// ============================================================================
public class PoliceAI : MonoBehaviour
{
    public float patrolSpeed = 9f, chaseSpeed = 19f;

    public static PoliceAI Instance { get; private set; }
    public float CurrentSpeed { get; private set; }
    // true quando está vendo o jogador agora (p/ HUD/áudio futuros).
    public bool HasVisualContact { get; private set; }

    enum St { Patrol, Respond, Chase, Search, Return }
    St state = St.Patrol;

    float angle;                 // ângulo no arco de patrulha
    Vector3 vel;                 // velocidade atual (direção de carro)
    Vector3 lastKnown;           // última posição conhecida do jogador
    bool hasLastKnown;
    float dispatchT;             // atraso até sair p/ ocorrência
    float lostT;                 // tempo sem ver o jogador
    float searchT;               // tempo restante de busca
    float searchPhase;           // fase da varredura em espiral
    float perceiveT, probeT, avoidT;
    Vector3 avoidDir;
    float arrestT;               // progresso da abordagem (0..1)
    bool warned;
    int lastWantedSeen;
    Vector3 prevPp; float footSpeedEst;

    void OnEnable() { Instance = this; }
    void OnDisable() { if (Instance == this) Instance = null; }

    void Start()
    {
        // Começa na patrulha a partir de onde a cena colocou a viatura,
        // sem salto: sincroniza o ângulo com a posição atual.
        angle = Mathf.Atan2(transform.position.x,
                            -(transform.position.z - 118f));
        lastKnown = transform.position;
    }

    // Teto por nível de procurado (resposta gradual).
    float LevelCap(int wanted)
    {
        float[] caps = { 0f, 11f, 13.5f, 16f, 18.5f, 23f };
        return Mathf.Min(caps[Mathf.Clamp(wanted, 0, 5)],
                         chaseSpeed * (wanted >= 5 ? 1.2f : 1f));
    }
    float DispatchDelay(int wanted)
    {
        float[] d = { 0f, 6f, 4f, 2.5f, 1.2f, 0.4f };
        return d[Mathf.Clamp(wanted, 0, 5)];
    }
    float SearchDuration(int wanted) => 14f + wanted * 9f; // 23s..59s

    void Update()
    {
        var g = FrontierGame.I;
        if (!g || !g.player) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        Vector3 pos = transform.position;
        Vector3 pp = NpcWalker.EffectivePlayerPos(g);
        bool inCar = g.hud && g.hud.inCar && g.hud.carBody;
        float playerSpeed = 0f;
        if (dt > 0.0001f && prevPp != Vector3.zero)
        {
            Vector3 fv = (pp - prevPp) / dt; fv.y = 0f;
            if (fv.magnitude < 40f)
                footSpeedEst = Mathf.Lerp(footSpeedEst, fv.magnitude, 0.25f);
        }
        prevPp = pp;
        if (inCar)
        {
            Vector3 v = g.hud.carBody.linearVelocity; v.y = 0f;
            playerSpeed = v.magnitude;
        }

        // --- novo crime denunciado: atualiza o local da ocorrência ---
        if (g.wanted > lastWantedSeen && g.wanted > 0)
        {
            lastKnown = pp; hasLastKnown = true;
            if (state == St.Patrol || state == St.Return)
            {
                dispatchT = DispatchDelay(g.wanted);
                state = St.Respond;
                warned = false;
            }
            else if (state == St.Search)
            {
                state = St.Respond; // denúncia nova redireciona a busca
                searchT = SearchDuration(g.wanted);
            }
        }
        lastWantedSeen = g.wanted;

        if (g.wanted <= 0)
        {
            HasVisualContact = false;
            arrestT = 0f;
            if (state != St.Patrol && state != St.Return) state = St.Return;
        }

        // --- percepção (5 Hz): visão real, não onisciência ---
        perceiveT -= dt;
        if (perceiveT <= 0f)
        {
            perceiveT = 0.2f;
            HasVisualContact = g.wanted > 0 && CanSee(g, pos, pp);
            if (HasVisualContact)
            {
                lastKnown = pp; hasLastKnown = true;
                lostT = 0f;
                if (state != St.Chase) // patrulha/busca/retorno: viu, persegue
                    state = St.Chase;
            }
            // Audição: carro do jogador rápido e perto denuncia a direção.
            else if (g.wanted > 0 && inCar && playerSpeed > 14f &&
                     Vector3.Distance(pos, pp) < 38f)
            {
                lastKnown = pp; hasLastKnown = true;
                if (state == St.Search) state = St.Respond;
            }
        }
        if (HasVisualContact) { lastKnown = pp; lostT = 0f; }
        else lostT += dt;

        // --- máquina de estados -> alvo + teto de velocidade ---
        Vector3 target = pos;
        float cap = patrolSpeed;
        bool useArc = false;

        switch (state)
        {
            case St.Patrol:
                useArc = true;
                cap = patrolSpeed;
                break;

            case St.Respond:
                if (dispatchT > 0f)
                {
                    dispatchT -= dt;
                    useArc = true; // ainda patrulhando até o despacho
                    cap = patrolSpeed;
                    break;
                }
                target = lastKnown;
                cap = LevelCap(g.wanted);
                if (HorizontalDist(pos, target) < 9f && !HasVisualContact)
                {
                    state = St.Search;
                    searchT = SearchDuration(g.wanted);
                    searchPhase = Random.Range(0f, 6.28f);
                }
                break;

            case St.Chase:
                target = HasVisualContact ? pp : lastKnown;
                cap = LevelCap(g.wanted);
                if (!HasVisualContact && lostT > 2.5f)
                {
                    // Perdeu de vista: vai conferir o último lugar e busca.
                    state = HorizontalDist(pos, lastKnown) < 10f
                        ? St.Search : St.Respond;
                    if (state == St.Search)
                    {
                        searchT = SearchDuration(g.wanted);
                        searchPhase = Random.Range(0f, 6.28f);
                    }
                }
                break;

            case St.Search:
            {
                searchT -= dt;
                searchPhase += dt * 0.55f;
                float r = 8f + Mathf.Min(26f, (SearchDuration(g.wanted) - searchT) * 0.9f);
                target = lastKnown + new Vector3(
                    Mathf.Cos(searchPhase) * r, 0f, Mathf.Sin(searchPhase) * r);
                cap = Mathf.Min(LevelCap(g.wanted), 8.5f); // varredura calma
                if (searchT <= 0f)
                {
                    // Não achou: desiste da caçada e volta à patrulha.
                    // (As estrelas continuam; novo crime/contato reativa.)
                    state = St.Return;
                    hasLastKnown = false;
                    g.SetObjective("A polícia perdeu seu rastro. Mantenha distância.");
                }
                break;
            }

            case St.Return:
            {
                // Dirige de volta ao arco (raio 150, entre as faixas do
                // trânsito 146/154) e só então retoma a patrulha.
                float a = Mathf.Atan2(pos.x, -(pos.z - 118f));
                Vector3 arcPoint = ArcPos(a + 0.06f, 150f);
                target = arcPoint;
                cap = Mathf.Max(patrolSpeed, 10f);
                if (HorizontalDist(pos, arcPoint) < 6f)
                {
                    angle = a;
                    state = St.Patrol;
                }
                break;
            }
        }

        // --- prisão: abordagem com tempo, aviso e jogador parado ---
        UpdateArrest(g, pos, pp, playerSpeed, inCar, dt);

        // --- movimento ---
        if (useArc) DriveArc(dt);
        else DriveTo(target, cap, dt, pos);
        CurrentSpeed = vel.magnitude;
    }

    bool CanSee(FrontierGame g, Vector3 pos, Vector3 pp)
    {
        Vector3 to = pp - pos; to.y = 0f;
        float dist = to.magnitude;
        float range = 42f + g.wanted * 7f;      // 1★:49m ... 5★:77m
        if (dist > range) return false;
        if (dist > 11f)
        {
            Vector3 fwd = transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude > 0.01f &&
                Vector3.Angle(fwd, to) > 62f)
                return false;                    // fora do campo de visão
        }
        // Linha de visão física: prédio/parede bloqueia (triggers ignorados,
        // então hitbox do combate não tapa a visão).
        Vector3 from = pos + Vector3.up * 0.9f;
        Vector3 dest = pp + Vector3.up * 0.6f;
        Vector3 dir = dest - from;
        float d = dir.magnitude;
        if (d < 1.5f) return true;
        if (Physics.Raycast(from, dir / d, out RaycastHit hit, d - 1.2f,
                            ~0, QueryTriggerInteraction.Ignore))
        {
            // O próprio carro do jogador é o alvo, não um bloqueio.
            if (g.hud && g.hud.carBody &&
                hit.transform.IsChildOf(g.hud.carBody.transform))
                return true;
            return false;
        }
        return true;
    }

    void UpdateArrest(FrontierGame g, Vector3 pos, Vector3 pp,
                      float playerSpeed, bool inCar, float dt)
    {
        bool canArrest = g.wanted > 0 && HasVisualContact &&
                         HorizontalDist(pos, pp) < 5.5f &&
                         (inCar ? playerSpeed < 1.6f : footSpeedEst < 2.6f);
        if (!canArrest)
        {
            arrestT = Mathf.Max(0f, arrestT - dt * 0.7f);
            return;
        }
        if (!warned)
        {
            warned = true;
            g.SetObjective("Polícia: pare! Você está sendo abordado — fuja ou seja detido.");
        }
        // Nível alto = abordagem mais cautelosa (dá tempo de fugir).
        float need = 1.1f + g.wanted * 0.35f;
        arrestT += dt / need;
        if (arrestT < 1f) return;

        arrestT = 0f;
        warned = false;
        g.AddMoney(-Mathf.Min(g.money, 250 * g.wanted));
        g.wanted = 0; g.RefreshHud();
        g.SetObjective("Você foi detido. Multa paga — vida que segue em Frontier County.");
        state = St.Return;
    }

    // Patrulha no arco central (raio 150) freando p/ trânsito à frente.
    void DriveArc(float dt)
    {
        float cap = patrolSpeed;
        Vector3 pos = transform.position;
        Vector3 fwd = transform.forward;
        for (int i = 0; i < TrafficCar.All.Count; i++)
        {
            var c = TrafficCar.All[i];
            if (!c) continue;
            Vector3 to = c.transform.position - pos; to.y = 0f;
            float ahead = Vector3.Dot(fwd, to);
            float side = Mathf.Abs(Vector3.Cross(fwd, to).y);
            if (ahead > 1f && ahead < 13f && side < 2.2f)
                cap = Mathf.Min(cap, ahead < 5f ? 0f
                    : c.CurrentSpeed + (ahead - 5f) * 0.5f);
        }
        float sp = Mathf.MoveTowards(CurrentSpeed, Mathf.Max(cap, 0f),
                                     (cap > CurrentSpeed ? 3f : 7f) * dt);
        angle += sp / 150f * dt;
        Vector3 p = ArcPos(angle, 150f);
        vel = dt > 0.0001f ? (p - pos) / dt : Vector3.zero;
        transform.position = p;
        Vector3 tangent = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
        transform.rotation = Quaternion.Slerp(transform.rotation,
            Quaternion.LookRotation(tangent), 4f * dt);
    }

    // Direção livre com aceleração, curva limitada e desvio de obstáculo.
    void DriveTo(Vector3 target, float cap, float dt, Vector3 pos)
    {
        Vector3 to = target - pos; to.y = 0f;
        float dist = to.magnitude;
        Vector3 dir = dist > 0.01f ? to / dist : transform.forward;

        // Chegando: reduz p/ não orbitar o alvo / não atropelar na abordagem.
        float desired = cap;
        if (state == St.Chase && HasVisualContact)
            desired = dist > 8f ? cap : Mathf.Max(0f, (dist - 4.2f) * 1.4f);
        else if (dist < 12f)
            desired = Mathf.Min(cap, Mathf.Max(2.2f, dist * 0.7f));

        // Freio p/ trânsito/pedestre bem na frente (não atravessa ninguém).
        desired = Mathf.Min(desired, FrontObstacleCap(pos));

        // Desvio: probe físico escalonado; tangencial que decai.
        probeT -= dt;
        if (probeT <= 0f && dist > 9f) // perto do alvo não orbita o carro dele
        {
            probeT = 0.15f;
            avoidDir = ProbeAvoid(pos, dir);
            avoidT = avoidDir.sqrMagnitude > 0.01f ? 0.5f : 0f;
        }
        Vector3 steer = dir;
        if (avoidT > 0f)
        {
            avoidT -= dt;
            steer = (dir + avoidDir * 1.15f).normalized;
            desired = Mathf.Min(desired, Mathf.Max(cap * 0.55f, 4f));
        }

        // Velocidade vetorial: acelera/freia e curva como carro.
        Vector3 wantVel = steer * desired;
        float accel = desired > vel.magnitude ? 5.5f + LevelCap(5) * 0.12f : 9f;
        vel = Vector3.MoveTowards(vel, wantVel, accel * dt);
        vel.y = 0f;
        Vector3 p = pos + vel * dt;
        p.y = 0.55f;
        transform.position = p;
        if (vel.sqrMagnitude > 0.25f)
            transform.rotation = Quaternion.Slerp(transform.rotation,
                Quaternion.LookRotation(vel.normalized), 3.2f * dt);
        else if (dist > 1f)
            transform.rotation = Quaternion.Slerp(transform.rotation,
                Quaternion.LookRotation(dir), 2.5f * dt);
    }

    float FrontObstacleCap(Vector3 pos)
    {
        float cap = 99f;
        Vector3 fwd = transform.forward; fwd.y = 0f;
        if (fwd.sqrMagnitude < 0.01f) return cap;
        fwd.Normalize();
        for (int i = 0; i < TrafficCar.All.Count; i++)
        {
            var c = TrafficCar.All[i];
            if (!c) continue;
            Vector3 to = c.transform.position - pos; to.y = 0f;
            float ahead = Vector3.Dot(fwd, to);
            float side = Mathf.Abs(Vector3.Cross(fwd, to).y);
            if (ahead > 1f && ahead < 14f && side < 2.0f)
                cap = Mathf.Min(cap, ahead < 5.4f ? 0f
                    : c.CurrentSpeed + (ahead - 5.4f) * 0.6f);
        }
        for (int i = 0; i < NpcWalker.All.Count; i++)
        {
            var w = NpcWalker.All[i];
            if (!w) continue;
            Vector3 to = w.transform.position - pos; to.y = 0f;
            float ahead = Vector3.Dot(fwd, to);
            float side = Mathf.Abs(Vector3.Cross(fwd, to).y);
            if (ahead > 0.5f && ahead < 9f && side < 1.6f)
                cap = Mathf.Min(cap, ahead < 4f ? 0f : (ahead - 4f) * 1.2f);
        }
        return cap;
    }

    static Vector3 ProbeAvoid(Vector3 pos, Vector3 dir)
    {
        Vector3 origin = pos + Vector3.up * 0.35f;
        // Ignora o chão: raio horizontal na altura do capô.
        if (!Physics.Raycast(origin, dir, 5.5f, ~0, QueryTriggerInteraction.Ignore))
            return Vector3.zero;
        Vector3 left = Quaternion.Euler(0f, -38f, 0f) * dir;
        Vector3 right = Quaternion.Euler(0f, 38f, 0f) * dir;
        bool lFree = !Physics.Raycast(origin, left, 6f, ~0, QueryTriggerInteraction.Ignore);
        bool rFree = !Physics.Raycast(origin, right, 6f, ~0, QueryTriggerInteraction.Ignore);
        if (lFree && !rFree) return left;
        if (rFree && !lFree) return right;
        if (lFree && rFree) return Random.value < 0.5f ? left : right;
        return Vector3.Cross(Vector3.up, dir); // beco: contorna pelo lado
    }

    static Vector3 ArcPos(float a, float r) =>
        new Vector3(Mathf.Sin(a) * r, 0.55f, -Mathf.Cos(a) * r + 118f);

    static float HorizontalDist(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
}
