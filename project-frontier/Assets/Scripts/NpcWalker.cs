using System.Collections.Generic;
using UnityEngine;

// ============================================================================
// PROJECT FRONTIER — Pedestre primitivo (16 moradores da orla)
// ----------------------------------------------------------------------------
// AUDITORIA 2026-12-23 (o que estava quebrado e foi corrigido aqui):
//   * "Fuga" antiga só somava velocidade NA DIREÇÃO do alvo aleatório —
//     fugia para dentro do carro/prédio. Agora foge para longe da ameaça,
//     com desvio lateral para sair da pista.
//   * Balanço somava sin() à posição a cada frame: deriva vertical
//     acumulada (NPC flutuando/afundando com o tempo). Y agora é fixo em
//     home.y (o balanço visual é do FrontierAnimation).
//   * Alvo em quadrado home±radius atravessava avenida, prédios e mar sem
//     olhar. Agora: disco (não quadrado), alvo dentro de prédio é
//     rejeitado, travessia de rua espera na calçada se vem carro, e há
//     desvio de obstáculo (probe físico escalonado) + separação dos pares.
//   * Reagia a qualquer jogador a <3 m (mesmo parado). Agora percebe:
//     carro rápido vindo, buzina (H), jogador correndo na direção dele e
//     jogador procurado perto. Parado ao lado = só desvia educadamente.
// INTEGRAÇÃO (preservada): campos públicos home/radius/speed. Quem modula
// `speed` (FrontierNpcAI: chuva/noite; FrontierCombat: fuga/dano) continua
// mandando na velocidade base — os fatores internos são multiplicadores com
// teto, então speed alto do combate não vira velocidade absurda.
// PERFORMANCE: pensamento escalonado por instância, probe físico a ~5 Hz só
// perto do jogador, longe (>130 m) anda em 1 de cada 6 frames.
// ============================================================================
public class NpcWalker : MonoBehaviour
{
    public Vector3 home; public float radius = 26f; public float speed = 1.4f;

    // Registro estático p/ separação e p/ o trânsito frear p/ pedestre
    // (sem FindObjects por frame em nenhum sistema).
    public static readonly List<NpcWalker> All = new List<NpcWalker>();
    void OnEnable() { if (!All.Contains(this)) All.Add(this); }
    void OnDisable() { All.Remove(this); }

    enum St { Walk, Idle, Flee, CurbWait }
    St state = St.Idle;
    Vector3 target, fleeFrom, avoidDir;
    float stateT, thinkT, probeT, stuckT, avoidT, lookYaw, curbT;
    Vector3 stuckPos;
    int frameSeed;
    Vector3 prevPp; float playerVelEst;

    void Start()
    {
        if (home == Vector3.zero) home = transform.position;
        frameSeed = Mathf.Abs(GetInstanceID()) % 6;
        thinkT = Random.Range(0f, 0.25f);
        stateT = Random.Range(0.2f, 2.2f); // startup escalonado
        stuckPos = transform.position;
        Pick();
    }

    void Pick()
    {
        // Disco (sqrt p/ distribuição uniforme), não quadrado: o canto do
        // quadrado antigo ficava a 37 m de casa, no meio da avenida/mar.
        for (int i = 0; i < 6; i++)
        {
            float a = Random.Range(0f, Mathf.PI * 2f);
            float r = Mathf.Sqrt(Random.value) * radius;
            Vector3 t = home + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            t.y = home.y;
            if (InsideObstacle(t)) continue;      // não mira dentro de prédio
            // Maioria dos passeios fica do mesmo lado da rua; atravessar é
            // ocasional e passa pelo CurbWait (olhar antes de cruzar).
            if (CrossesRoad(transform.position, t) && Random.value < 0.65f) continue;
            target = t;
            return;
        }
        target = home;
    }

    void Update()
    {
        var g = FrontierGame.I;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        Vector3 pos = transform.position;

        // LOD: longe do jogador, passo simplificado em 1/6 dos frames.
        float distP = 999f;
        Vector3 pp = pos;
        if (g && g.player)
        {
            pp = EffectivePlayerPos(g);
            distP = Vector3.Distance(pos, pp);
        }
        if (distP > 130f && ((Time.frameCount + frameSeed) % 6) != 0) return;
        if (distP > 130f) dt *= 6f;

        // --- percepção escalonada (~5 Hz perto, desligada longe) ---
        thinkT -= dt;
        if (thinkT <= 0f && distP < 60f)
        {
            thinkT = 0.2f;
            Perceive(g, pp, distP);
        }

        stateT -= dt;
        switch (state)
        {
            case St.Idle:
                // Olha em volta devagar (vida sem custo de animação).
                if (stateT <= 0f)
                {
                    if (Random.value < 0.75f) { Pick(); state = St.Walk; stuckT = 0f; stuckPos = pos; }
                    else { stateT = Random.Range(2f, 5f); lookYaw = transform.eulerAngles.y + Random.Range(-80f, 80f); }
                }
                else
                {
                    var want = Quaternion.Euler(0f, lookYaw, 0f);
                    transform.rotation = Quaternion.Slerp(transform.rotation, want, 1.8f * dt);
                }
                break;

            case St.CurbWait:
                // Na calçada, olhando para os dois lados antes de atravessar.
                curbT -= dt;
                float yaw = transform.eulerAngles.y;
                float scan = Mathf.Sin(Time.time * 1.6f + frameSeed) * 55f;
                transform.rotation = Quaternion.Slerp(transform.rotation,
                    Quaternion.Euler(0f, yaw + scan * dt * 2f, 0f), 3f * dt);
                if (!VehicleApproaching(pos) || curbT <= 0f)
                    state = St.Walk;
                break;

            case St.Flee:
            {
                Vector3 away = pos - fleeFrom; away.y = 0f;
                if (away.sqrMagnitude < 0.01f) away = transform.forward;
                away.Normalize();
                // Sai da pista: mistura direção p/ casa (lado da calçada).
                Vector3 toHome = home - pos; toHome.y = 0f;
                if (OnRoad(pos) && toHome.sqrMagnitude > 1f)
                    away = (away + toHome.normalized * 0.8f).normalized;
                Move(away, Mathf.Min(speed * 2.3f, 4.3f), dt, distP);
                if (stateT <= 0f && distP > 14f)
                { state = St.Idle; stateT = Random.Range(1.5f, 3.5f); lookYaw = transform.eulerAngles.y; }
                break;
            }

            default: // Walk
            {
                Vector3 d = target - pos; d.y = 0f;
                if (d.magnitude < 1.1f)
                { state = St.Idle; stateT = Random.Range(1.5f, 5f); lookYaw = transform.eulerAngles.y + Random.Range(-60f, 60f); break; }
                // Vai entrar na pista? Espera na calçada se vem veículo.
                Vector3 step = pos + d.normalized * 1.4f;
                if (!OnRoad(pos) && OnRoad(step) && VehicleApproaching(pos))
                { state = St.CurbWait; curbT = Random.Range(3f, 6f); break; }
                float sp = speed * (OnRoad(pos) ? 1.35f : 1f); // na pista, apressa
                Move(d.normalized, sp, dt, distP);
                // Anti-travamento: sem progresso, escolhe outro destino.
                stuckT += dt;
                if (stuckT > 2.5f)
                {
                    if (Vector3.Distance(pos, stuckPos) < 0.35f) { Pick(); }
                    stuckT = 0f; stuckPos = pos;
                }
                break;
            }
        }
    }

    void Perceive(FrontierGame g, Vector3 pp, float distP)
    {
        if (!g) return;
        if (prevPp != Vector3.zero)
        {
            Vector3 v = (pp - prevPp) / 0.2f; v.y = 0f;
            if (v.magnitude < 40f)
                playerVelEst = Mathf.Lerp(playerVelEst, v.magnitude, 0.4f);
        }
        prevPp = pp;
        bool inCar = g.hud && g.hud.inCar && g.hud.carBody;
        Vector3 toMe = transform.position - pp; toMe.y = 0f;

        if (inCar)
        {
            Vector3 vel = g.hud.carBody.linearVelocity; vel.y = 0f;
            float v = vel.magnitude;
            bool heading = v > 1f && toMe.sqrMagnitude > 0.01f &&
                           Vector3.Dot(vel.normalized, toMe.normalized) > 0.6f;
            bool honk = Input.GetKey(KeyCode.H);
            if ((v > 9f && heading && distP < 18f) || (honk && distP < 16f && heading))
            { StartFlee(pp); return; }
            if (v > 4f && heading && distP < 9f) { StartFlee(pp); return; }
        }
        else if (g.player)
        {
            if (g.wanted >= 2 && distP < 13f) { StartFlee(pp); return; }
            if (playerVelEst > 5f && distP < 7f) { StartFlee(pp); return; }
            if (distP < 1.6f && state == St.Walk)
            {
                // Desvio educado: passo lateral, sem pânico.
                Vector3 side = Vector3.Cross(Vector3.up, toMe.normalized);
                target = transform.position + side * 2f + transform.forward * 1.5f;
                target.y = home.y;
            }
        }
    }

    void StartFlee(Vector3 threat)
    {
        fleeFrom = threat;
        state = St.Flee;
        stateT = Random.Range(2.5f, 4f);
    }

    void Move(Vector3 dir, float sp, float dt, float distP)
    {
        Vector3 pos = transform.position;
        Vector3 d = dir;

        // Separação dos pares (só perto; lista curta).
        if (distP < 70f)
            for (int i = 0; i < All.Count; i++)
            {
                var o = All[i];
                if (!o || o == this) continue;
                Vector3 od = pos - o.transform.position; od.y = 0f;
                float m2 = od.sqrMagnitude;
                if (m2 > 0.001f && m2 < 1.1f)
                    d = (d + od.normalized * 0.7f).normalized;
            }

        // Desvio de obstáculo: probe físico escalonado (~5 Hz, só perto).
        // Se a frente está bloqueada, guarda um desvio tangencial que decai.
        probeT -= dt;
        if (probeT <= 0f && distP < 70f)
        {
            probeT = 0.2f;
            avoidDir = ProbeAvoid(pos, d);
            avoidT = avoidDir.sqrMagnitude > 0.01f ? 0.45f : 0f;
        }
        if (avoidT > 0f)
        {
            avoidT -= dt;
            d = (d + avoidDir * 1.1f).normalized;
        }

        pos += d * sp * dt;
        pos.y = home.y; // chão fixo da região; sem deriva vertical
        transform.position = pos;
        if (d.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.Slerp(transform.rotation,
                Quaternion.LookRotation(d), 6f * dt);
    }

    static Vector3 ProbeAvoid(Vector3 pos, Vector3 dir)
    {
        Vector3 origin = pos + Vector3.up * 0.1f;
        if (!Physics.Raycast(origin, dir, 2.0f, ~0, QueryTriggerInteraction.Ignore))
            return Vector3.zero;
        Vector3 left = Quaternion.Euler(0f, -40f, 0f) * dir;
        Vector3 right = Quaternion.Euler(0f, 40f, 0f) * dir;
        bool lFree = !Physics.Raycast(origin, left, 2.2f, ~0, QueryTriggerInteraction.Ignore);
        bool rFree = !Physics.Raycast(origin, right, 2.2f, ~0, QueryTriggerInteraction.Ignore);
        if (lFree && !rFree) return left;
        if (rFree && !lFree) return right;
        if (lFree && rFree) return (Random.value < 0.5f ? left : right);
        return -dir; // beco: volta
    }

    static bool InsideObstacle(Vector3 p)
    {
        // Esfera na altura do tronco; ignora chão (topo em y≈0) e triggers
        // (hitboxes do combate). Alvo dentro de prédio/poste é rejeitado.
        return Physics.CheckSphere(new Vector3(p.x, p.y + 0.1f, p.z), 0.45f,
                                   ~0, QueryTriggerInteraction.Ignore);
    }

    // ---- mapa de ruas (mesma malha do FrontierNpcAI/Bootstrap) ----
    // Ruas internas: x = 46k+23 (larg. 11), z = 2+48k (larg. 11);
    // avenida da orla: arco de raio ~150 em volta de (0,118), larg. ~13.
    internal static bool OnRoad(Vector3 p)
    {
        float rx = Mathf.Abs(Mathf.Repeat(p.x - 23f + 23f, 46f) - 23f);
        if (rx < 5.5f && p.z > -10f && p.z < 175f) return true;
        float rz = Mathf.Abs(Mathf.Repeat(p.z - 2f + 24f, 48f) - 24f);
        if (rz < 5.5f && p.x > -140f && p.x < 150f && p.z > -10f) return true;
        float dx = p.x, dz = p.z - 118f;
        float rad = Mathf.Sqrt(dx * dx + dz * dz);
        if (rad > 143f && rad < 157f && p.z < 40f) return true;
        return false;
    }

    static bool CrossesRoad(Vector3 a, Vector3 b)
    {
        for (int i = 1; i < 5; i++)
            if (OnRoad(Vector3.Lerp(a, b, i / 5f))) return true;
        return false;
    }

    bool VehicleApproaching(Vector3 pos)
    {
        // Trânsito + viatura + carro do jogador vindo na direção do ponto
        // de travessia a menos de ~16 m (tempo de atravessar com folga).
        for (int i = 0; i < TrafficCar.All.Count; i++)
        {
            var c = TrafficCar.All[i];
            if (!c) continue;
            Vector3 to = pos - c.transform.position; to.y = 0f;
            float dist = to.magnitude;
            if (dist < 16f && c.CurrentSpeed > 2f &&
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
        if (g && g.hud && g.hud.inCar && g.hud.carBody)
        {
            Vector3 cp = g.hud.carBody.transform.position;
            Vector3 vel = g.hud.carBody.linearVelocity; vel.y = 0f;
            Vector3 to = pos - cp; to.y = 0f;
            if (vel.magnitude > 3f && to.magnitude < 18f &&
                Vector3.Dot(vel.normalized, to.normalized) > 0.55f)
                return true;
        }
        return false;
    }

    internal static Vector3 EffectivePlayerPos(FrontierGame g)
    {
        // No carro o objeto do jogador fica parado/desativado: a posição
        // real é a do carro (mesma convenção do FrontierNpcAI).
        if (g.hud && g.hud.inCar && g.hud.carBody)
            return g.hud.carBody.transform.position;
        return g.player ? g.player.position : Vector3.zero;
    }
}
