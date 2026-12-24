using System.Collections.Generic;
using UnityEngine;

// ============================================================================
// PROJECT FRONTIER — Trânsito em arco (avenida da orla)
// ----------------------------------------------------------------------------
// AUDITORIA 2026-12-23 (corrigido aqui):
//   * Freio instantâneo 11->0 se o jogador estivesse a <9 m em QUALQUER
//     direção (atrás, do lado, na calçada) e retomada instantânea. Agora
//     aceleração/freio suaves e só freia p/ obstáculo NA FRENTE.
//   * Carros na mesma faixa com velocidades diferentes (9/11,5/14)
//     atravessavam um pelo outro. Agora seguem o da frente mantendo
//     distância (fila de trânsito de verdade).
//   * Não via o carro do jogador (posição do player fica parada ao
//     dirigir): batia e atravessava. Agora usa carBody + velocidade.
//   * Atravessava pedestre/animal/viatura na pista. Agora freia p/
//     pedestre primitivo, morador novo, animal e viatura à frente, com
//     leve desvio lateral quando dá p/ passar sem bater.
//   * Buzina do jogador atrás: acelera um pouco e abre espaço (lateral).
// INTEGRAÇÃO (preservada): speed/laneRadius/angle/clockwise públicos.
// `speed` continua sendo a velocidade ALVO escrita por FrontierVehicles
// (semáforo) e FrontierCombat (dano/destruído=0) — nunca escrevemos nela;
// a velocidade real interna persegue o alvo com aceleração/freio.
// RISCO CONHECIDO (fora deste arquivo): FrontierVehicles reescreve
// speed=base*fator todo frame, o que pode "ressuscitar" carro destruído
// pelo combate. Correção pertence ao dono do FrontierVehicles.
// PERFORMANCE: percepção escalonada (~8 Hz), longe só integra o arco.
// ============================================================================
public class TrafficCar : MonoBehaviour
{
    public float speed = 11f; public float laneRadius = 150f; public float angle;
    public bool clockwise = true;

    public static readonly List<TrafficCar> All = new List<TrafficCar>();
    void OnEnable() { if (!All.Contains(this)) All.Add(this); }
    void OnDisable() { All.Remove(this); }

    // Velocidade real (m/s) — p/ pedestre decidir travessia e p/ fila.
    public float CurrentSpeed { get; private set; }

    float lateral;        // desvio radial temporário (passar/ abrir espaço)
    float lateralTarget;
    float thinkT, desiredCap = 99f;
    int frameSeed;
    bool started;

    void Start()
    {
        frameSeed = Mathf.Abs(GetInstanceID()) % 8;
        thinkT = frameSeed * 0.03f;   // startup/percepção escalonados
        CurrentSpeed = 0f;            // sai do repouso, sem tranco
        started = true;
    }

    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        var g = FrontierGame.I;
        Vector3 pos = transform.position;
        float distP = 999f;
        if (g && g.player)
            distP = Vector3.Distance(pos, NpcWalker.EffectivePlayerPos(g));

        // Percepção escalonada; longe do jogador confia no alvo público.
        thinkT -= dt;
        if (thinkT <= 0f)
        {
            thinkT = distP < 90f ? 0.12f : 0.5f;
            desiredCap = distP < 140f ? PerceiveCap(g, pos) : 99f;
        }

        float desired = Mathf.Min(Mathf.Max(speed, 0f), desiredCap);
        // Aceleração confortável / freio firme, sem tranco.
        float rate = desired > CurrentSpeed ? 3.2f : 7.5f;
        CurrentSpeed = Mathf.MoveTowards(CurrentSpeed, desired, rate * dt);
        if (!started) CurrentSpeed = 0f;

        angle += (clockwise ? 1f : -1f) * CurrentSpeed / laneRadius * dt;
        lateral = Mathf.MoveTowards(lateral, lateralTarget, 0.8f * dt);
        float r = laneRadius + lateral;
        Vector3 p = new Vector3(Mathf.Sin(angle) * r, 0.55f,
                                -Mathf.Cos(angle) * r + 118f);
        Vector3 tangent = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle))
                          * (clockwise ? 1f : -1f);
        transform.position = p;
        if (tangent.sqrMagnitude > 0.01f)
            transform.rotation = Quaternion.LookRotation(tangent);
    }

    // Teto de velocidade imposto pelo ambiente (fila, pedestre, jogador).
    float PerceiveCap(FrontierGame g, Vector3 pos)
    {
        float cap = 99f;
        lateralTarget = 0f;
        Vector3 fwd = transform.forward; fwd.y = 0f;
        if (fwd.sqrMagnitude < 0.01f) return cap;
        fwd.Normalize();

        // --- fila: carro da frente na mesma faixa/sentido ---
        for (int i = 0; i < All.Count; i++)
        {
            var o = All[i];
            if (!o || o == this || o.clockwise != clockwise) continue;
            if (Mathf.Abs(o.laneRadius - laneRadius) > 3f) continue;
            float gap = ArcGap(o); // metros até o carro da frente
            if (gap < 0f || gap > 20f) continue;
            // Mantém ~7 m de distância; iguala a velocidade dele.
            float follow = o.CurrentSpeed + Mathf.Clamp((gap - 7f) * 0.55f, -4f, 4f);
            if (gap < 5.2f) follow = 0f;
            cap = Mathf.Min(cap, Mathf.Max(follow, 0f));
        }

        // --- obstáculos vivos na frente (pedestre, animal, viatura) ---
        cap = Mathf.Min(cap, ObstacleCap(pos, fwd, PlayerObstacle(g, pos, fwd)));
        for (int i = 0; i < NpcWalker.All.Count; i++)
        {
            var w = NpcWalker.All[i];
            if (w) cap = Mathf.Min(cap, ObstacleCap(pos, fwd, w.transform.position));
        }
        for (int i = 0; i < Animal.All.Count; i++)
        {
            var a = Animal.All[i];
            if (a) cap = Mathf.Min(cap, ObstacleCap(pos, fwd, a.transform.position));
        }
        // Moradores novos (FrontierNpcAI) — registro estático do gerente.
        var npcs = FrontierNpcAI.All;
        for (int i = 0; i < npcs.Count; i++)
        {
            var n = npcs[i];
            if (n && !n.indoors)
                cap = Mathf.Min(cap, ObstacleCap(pos, fwd, n.transform.position));
        }
        var pol = PoliceAI.Instance;
        if (pol) cap = Mathf.Min(cap, ObstacleCap(pos, fwd, pol.transform.position, 3.2f));

        // --- buzina do jogador atrás: abre espaço e acelera um pouco ---
        if (g && g.hud && g.hud.inCar && g.hud.carBody && Input.GetKey(KeyCode.H))
        {
            Vector3 cp = g.hud.carBody.transform.position;
            Vector3 toPlayer = cp - pos; toPlayer.y = 0f;
            float d = toPlayer.magnitude;
            if (d > 3f && d < 14f &&
                Vector3.Dot(fwd, toPlayer.normalized) < -0.55f)
            {
                lateralTarget = clockwise ? 1.1f : -1.1f; // encosta p/ fora
                if (cap < 90f) // sem atropelar quem está na frente por buzina
                    cap = Mathf.Max(cap, Mathf.Min(speed * 1.25f, cap + 3f));
            }
        }
        return cap;
    }

    Vector3 PlayerObstacle(FrontierGame g, Vector3 pos, Vector3 fwd)
    {
        if (!g || !g.player) return pos - fwd * 50f; // atrás: ignorado
        return NpcWalker.EffectivePlayerPos(g);
    }

    // Freia proporcional à distância se o ponto está no corredor à frente.
    float ObstacleCap(Vector3 pos, Vector3 fwd, Vector3 obstacle, float halfWidth = 1.5f)
    {
        Vector3 to = obstacle - pos; to.y = 0f;
        float dist = to.magnitude;
        if (dist > 16f || dist < 0.01f) return 99f;
        float ahead = Vector3.Dot(fwd, to);
        if (ahead < 1.2f) return 99f;                    // atrás/do lado: ignora
        float side = Mathf.Abs(Vector3.Cross(fwd, to).y);
        if (side > halfWidth + 1.2f) return 99f;         // fora do corredor
        if (side > halfWidth)
        {
            // Dá p/ passar raspando: desvia um pouco e reduz a velocidade.
            lateralTarget = (Vector3.Cross(fwd, to).y > 0f ? -1f : 1f) * 0.9f;
            return Mathf.Max(speed * 0.45f, 2.5f);
        }
        // No meio da faixa: para antes (distância de frenagem suave).
        if (ahead < 4.6f) return 0f;
        return Mathf.Clamp((ahead - 4.6f) * 1.1f, 0f, 99f);
    }

    // Distância de arco até outro carro no mesmo sentido (negativo = atrás).
    float ArcGap(TrafficCar o)
    {
        float d = o.angle - angle;
        if (!clockwise) d = -d;
        d = Mathf.Repeat(d + Mathf.PI, Mathf.PI * 2f) - Mathf.PI;
        return d * laneRadius;
    }
}
