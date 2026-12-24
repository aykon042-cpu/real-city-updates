using System.Collections.Generic;
using UnityEngine;

// ============================================================================
// PROJECT FRONTIER — Animal (cavalos da fazenda)
// ----------------------------------------------------------------------------
// AUDITORIA 2026-12-23 (corrigido aqui):
//   * "Fuga" antiga somava velocidade NA DIREÇÃO do alvo aleatório e
//     disparava com o jogador parado a <6 m — cavalo nunca pastava perto
//     de ninguém e fugia para dentro da cerca/celeiro. Agora: foge para
//     longe da ameaça (carro rápido/buzina/jogador correndo/procurado),
//     em direção à segurança de home, com fôlego (galope -> trote).
//   * Alvo em quadrado home±radius atravessava celeiro/cerca/fardos.
//     Agora: disco, alvo dentro de obstáculo rejeitado, desvio físico
//     escalonado, fronteira macia do pasto (volta p/ dentro do raio).
//   * Sem rotina: andava igual às 3h e ao meio-dia. Agora rotina por
//     horário (FrontierGame.timeOfDay): madrugada descansa perto de casa,
//     manhã/fim de tarde pasta vagando, meio-dia sombra/descanso longo,
//     chuva busca abrigo perto de home. Coesão de manada: alvo puxado
//     p/ o centro do grupo + separação (não empilha nem se perde).
// INTEGRAÇÃO (preservada): home/radius/speed públicos; FrontierNpcAI e
// FrontierCombat modulam `speed` — fatores internos têm teto absoluto.
// PERFORMANCE: pensamento escalonado, probe ~4 Hz só perto, longe anda
// em 1/6 dos frames. Y fixo em home.y.
// ============================================================================
public class Animal : MonoBehaviour
{
    public Vector3 home; public float radius = 18f; public float speed = 1.1f;

    public static readonly List<Animal> All = new List<Animal>();
    void OnEnable() { if (!All.Contains(this)) All.Add(this); }
    void OnDisable() { All.Remove(this); }

    enum St { Graze, Walk, Rest, Flee }
    St state = St.Graze;
    Vector3 target, fleeFrom, avoidDir;
    float stateT, thinkT, probeT, avoidT, stamina = 1f, lookYaw;
    int frameSeed;
    Vector3 prevPp; float playerVelEst;

    void Start()
    {
        if (home == Vector3.zero) home = transform.position;
        frameSeed = Mathf.Abs(GetInstanceID()) % 6;
        thinkT = Random.Range(0f, 0.3f);
        stateT = Random.Range(1f, 5f); // startup escalonado
        Pick();
    }

    // Centro da manada (só quem está no mesmo pasto, raio de home próximo).
    Vector3 HerdCenter()
    {
        Vector3 sum = Vector3.zero; int n = 0;
        for (int i = 0; i < All.Count; i++)
        {
            var o = All[i];
            if (!o || o == this) continue;
            if (Vector3.Distance(o.home, home) > 45f) continue;
            sum += o.transform.position; n++;
        }
        return n > 0 ? sum / n : home;
    }

    void Pick()
    {
        var g = FrontierGame.I;
        float hour = g ? g.timeOfDay : 10f;
        bool night = hour >= 22f || hour < 5.5f;
        // À noite/chuva o pasto encolhe p/ perto de casa (abrigo).
        float rMax = radius * (night ? 0.35f : (g && g.raining ? 0.5f : 1f));
        Vector3 center = Vector3.Lerp(home, HerdCenter(), 0.35f);
        for (int i = 0; i < 6; i++)
        {
            float a = Random.Range(0f, Mathf.PI * 2f);
            float r = Mathf.Sqrt(Random.value) * rMax;
            Vector3 t = center + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            t.y = home.y;
            if (Vector3.Distance(t, home) > radius) continue;
            if (Physics.CheckSphere(new Vector3(t.x, t.y + 0.2f, t.z), 0.7f,
                                    ~0, QueryTriggerInteraction.Ignore))
                continue; // dentro do celeiro/fardo/cerca, não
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
        float distP = 999f; Vector3 pp = pos;
        if (g && g.player)
        {
            pp = NpcWalker.EffectivePlayerPos(g);
            distP = Vector3.Distance(pos, pp);
        }
        if (distP > 130f && ((Time.frameCount + frameSeed) % 6) != 0) return;
        if (distP > 130f) dt *= 6f;

        thinkT -= dt;
        if (thinkT <= 0f && distP < 55f)
        {
            thinkT = 0.25f;
            Perceive(g, pp, distP);
        }

        stateT -= dt;
        switch (state)
        {
            case St.Graze:
            case St.Rest:
            {
                // Pastando/descansando: olha em volta devagar; a pose de
                // cabeça baixa é do FrontierAnimation (velocidade ~0).
                transform.rotation = Quaternion.Slerp(transform.rotation,
                    Quaternion.Euler(0f, lookYaw, 0f), 1.2f * dt);
                if (stateT <= 0f) NextActivity(g);
                break;
            }
            case St.Flee:
            {
                stamina = Mathf.Max(0f, stamina - dt * 0.16f);
                Vector3 away = pos - fleeFrom; away.y = 0f;
                if (away.sqrMagnitude < 0.01f) away = transform.forward;
                away.Normalize();
                Vector3 toHome = home - pos; toHome.y = 0f;
                if (toHome.magnitude > radius * 0.7f)
                    away = (away + toHome.normalized * 0.9f).normalized;
                float sp = Mathf.Min(speed * (stamina > 0.05f ? 4.2f : 2.2f), 6.2f);
                Move(away, sp, dt, distP);
                if (stateT <= 0f && distP > 16f)
                { state = St.Graze; stateT = Random.Range(3f, 7f); lookYaw = transform.eulerAngles.y; }
                break;
            }
            default: // Walk — trote ocasional entre pastos
            {
                Vector3 d = target - pos; d.y = 0f;
                if (d.magnitude < 1.2f || stateT <= 0f) { NextActivity(g); break; }
                float trot = (stateT > 6f && Random.value < 0.002f) ? 1.8f : 1f;
                Move(d.normalized, Mathf.Min(speed * trot, 3.2f), dt, distP);
                break;
            }
        }
        if (state != St.Flee)
            stamina = Mathf.Min(1f, stamina + dt * 0.05f);
    }

    void NextActivity(FrontierGame g)
    {
        float hour = g ? g.timeOfDay : 10f;
        bool night = hour >= 22f || hour < 5.5f;
        bool midday = hour >= 11.5f && hour < 14.5f;
        float roll = Random.value;
        if (night)
        {
            // Madrugada: descanso longo perto de casa, passeio raro e curto.
            if (roll < 0.8f) { state = St.Rest; stateT = Random.Range(14f, 30f); }
            else { Pick(); state = St.Walk; stateT = 20f; }
        }
        else if (midday || (g && g.raining))
        {
            if (roll < 0.55f) { state = St.Rest; stateT = Random.Range(10f, 22f); }
            else if (roll < 0.85f) { state = St.Graze; stateT = Random.Range(6f, 14f); }
            else { Pick(); state = St.Walk; stateT = 25f; }
        }
        else
        {
            // Manhã/fim de tarde: pasta e vaga (horário ativo do cavalo).
            if (roll < 0.45f) { state = St.Graze; stateT = Random.Range(5f, 12f); }
            else { Pick(); state = St.Walk; stateT = Random.Range(18f, 35f); }
        }
        lookYaw = transform.eulerAngles.y + Random.Range(-70f, 70f);
    }

    void Perceive(FrontierGame g, Vector3 pp, float distP)
    {
        if (!g || state == St.Flee) return;
        if (prevPp != Vector3.zero)
        {
            Vector3 v = (pp - prevPp) / 0.25f; v.y = 0f;
            if (v.magnitude < 40f)
                playerVelEst = Mathf.Lerp(playerVelEst, v.magnitude, 0.4f);
        }
        prevPp = pp;
        bool inCar = g.hud && g.hud.inCar && g.hud.carBody;
        Vector3 toMe = transform.position - pp; toMe.y = 0f;
        bool threat = false;
        if (inCar)
        {
            Vector3 vel = g.hud.carBody.linearVelocity; vel.y = 0f;
            bool heading = vel.magnitude > 1f && toMe.sqrMagnitude > 0.01f &&
                           Vector3.Dot(vel.normalized, toMe.normalized) > 0.55f;
            threat = heading && ((vel.magnitude > 8f && distP < 20f) ||
                                 (Input.GetKey(KeyCode.H) && distP < 17f));
        }
        else
        {
            // A pé: só assusta procurado colado ou encostando de repente.
            // Jogador parado/chegando devagar pode observar o cavalo.
            threat = (g.wanted >= 2 && distP < 11f) || distP < 1.8f ||
                     (playerVelEst > 5.5f && distP < 8f);
        }
        if (threat)
        {
            fleeFrom = pp;
            state = St.Flee;
            stateT = Random.Range(3f, 5f);
        }
    }

    void Move(Vector3 dir, float sp, float dt, float distP)
    {
        Vector3 pos = transform.position;
        Vector3 d = dir;

        // Separação da manada (não empilha no mesmo fardo).
        if (distP < 80f)
            for (int i = 0; i < All.Count; i++)
            {
                var o = All[i];
                if (!o || o == this) continue;
                Vector3 od = pos - o.transform.position; od.y = 0f;
                float m2 = od.sqrMagnitude;
                if (m2 > 0.001f && m2 < 4.5f)
                    d = (d + od.normalized * 0.8f).normalized;
            }

        // Fronteira macia do pasto: fora do raio, curva de volta.
        Vector3 fromHome = pos - home; fromHome.y = 0f;
        if (fromHome.magnitude > radius)
            d = (d - fromHome.normalized * 1.2f).normalized;

        probeT -= dt;
        if (probeT <= 0f && distP < 80f)
        {
            probeT = 0.25f;
            avoidDir = ProbeAvoid(pos, d);
            avoidT = avoidDir.sqrMagnitude > 0.01f ? 0.5f : 0f;
        }
        if (avoidT > 0f)
        {
            avoidT -= dt;
            d = (d + avoidDir * 1.2f).normalized;
        }

        pos += d * sp * dt;
        pos.y = home.y;
        transform.position = pos;
        if (d.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.Slerp(transform.rotation,
                Quaternion.LookRotation(d), 4.5f * dt);
    }

    static Vector3 ProbeAvoid(Vector3 pos, Vector3 dir)
    {
        Vector3 origin = pos + Vector3.up * 0.3f;
        if (!Physics.Raycast(origin, dir, 2.6f, ~0, QueryTriggerInteraction.Ignore))
            return Vector3.zero;
        Vector3 left = Quaternion.Euler(0f, -45f, 0f) * dir;
        Vector3 right = Quaternion.Euler(0f, 45f, 0f) * dir;
        bool lFree = !Physics.Raycast(origin, left, 2.8f, ~0, QueryTriggerInteraction.Ignore);
        bool rFree = !Physics.Raycast(origin, right, 2.8f, ~0, QueryTriggerInteraction.Ignore);
        if (lFree && !rFree) return left;
        if (rFree && !lFree) return right;
        if (lFree && rFree) return Random.value < 0.5f ? left : right;
        return -dir;
    }
}
