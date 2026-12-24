using UnityEngine;

// Atores vivos do Frontier County: pedestre com rotina, trânsito,
// polícia perseguidora, animal e marcador de missão.
public class NpcWalker : MonoBehaviour
{
    public Vector3 home; public float radius = 26f; public float speed = 1.4f;
    Vector3 target; float wait;
    void Start() { home = transform.position; Pick(); }
    void Pick() { target = home + new Vector3(Random.Range(-radius, radius), 0, Random.Range(-radius, radius)); }
    void Update()
    {
        if (wait > 0) { wait -= Time.deltaTime; return; }
        Vector3 d = target - transform.position; d.y = 0;
        // Foge de carro rápido / jogador correndo perto.
        var p = FrontierGame.I ? FrontierGame.I.player : null;
        float flee = 0f;
        if (p && Vector3.Distance(p.position, transform.position) < 3f) flee = 3.2f;
        if (d.magnitude < 1.2f) { wait = Random.Range(1f, 4f); Pick(); return; }
        transform.position += d.normalized * (speed + flee) * Time.deltaTime;
        transform.rotation = Quaternion.Slerp(transform.rotation,
            Quaternion.LookRotation(d.normalized), 6f * Time.deltaTime);
        // Balanço de caminhada simples.
        transform.position += Vector3.up * Mathf.Sin(Time.time * 7f + home.x) * 0.0015f;
    }
}

public class TrafficCar : MonoBehaviour
{
    public float speed = 11f; public float laneRadius = 150f; public float angle;
    public bool clockwise = true;
    void Update()
    {
        // Freia se o jogador estiver na frente/perto.
        float s = speed;
        var p = FrontierGame.I ? FrontierGame.I.player : null;
        if (p && Vector3.Distance(p.position, transform.position) < 9f) s = 0f;
        angle += (clockwise ? 1f : -1f) * s / laneRadius * Time.deltaTime;
        Vector3 pos = new Vector3(Mathf.Sin(angle) * laneRadius, 0.55f,
            -Mathf.Cos(angle) * laneRadius + 118f);
        Vector3 tangent = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * (clockwise ? 1f : -1f);
        transform.position = pos;
        if (tangent.sqrMagnitude > 0.01f)
            transform.rotation = Quaternion.LookRotation(tangent);
    }
}

public class PoliceAI : MonoBehaviour
{
    public float patrolSpeed = 9f, chaseSpeed = 19f;
    float angle;
    void Update()
    {
        var g = FrontierGame.I; if (!g || !g.player) return;
        if (g.wanted > 0)
        {
            Vector3 d = g.player.position - transform.position; d.y = 0;
            float dist = d.magnitude;
            float s = dist > 7f ? chaseSpeed + g.wanted * 1.5f : 0f; // não atropela de graça
            transform.position += d.normalized * s * Time.deltaTime;
            if (d.sqrMagnitude > 0.1f)
                transform.rotation = Quaternion.Slerp(transform.rotation,
                    Quaternion.LookRotation(d.normalized), 4f * Time.deltaTime);
            if (dist < 4.5f && g.wanted > 0)
            {
                // Preso: perde dinheiro e estrelas, volta ao spawn.
                g.AddMoney(-Mathf.Min(g.money, 250 * g.wanted));
                g.wanted = 0; g.RefreshHud();
                g.SetObjective("Você foi detido. Multa paga — vida que segue em Frontier County.");
            }
        }
        else
        {
            angle += patrolSpeed / 150f * Time.deltaTime;
            transform.position = new Vector3(Mathf.Sin(angle + 2f) * 146f, 0.55f,
                -Mathf.Cos(angle + 2f) * 146f + 118f);
            transform.rotation = Quaternion.LookRotation(
                new Vector3(Mathf.Cos(angle + 2f), 0, Mathf.Sin(angle + 2f)));
        }
    }
}

public class Animal : MonoBehaviour
{
    public Vector3 home; public float radius = 18f; public float speed = 1.1f;
    Vector3 target; float wait;
    void Start() { home = transform.position; Pick(); }
    void Pick() { target = home + new Vector3(Random.Range(-radius, radius), 0, Random.Range(-radius, radius)); }
    void Update()
    {
        if (wait > 0) { wait -= Time.deltaTime; return; } // pastando
        Vector3 d = target - transform.position; d.y = 0;
        var p = FrontierGame.I ? FrontierGame.I.player : null;
        float flee = (p && Vector3.Distance(p.position, transform.position) < 6f) ? 4.5f : 0f;
        if (d.magnitude < 1f) { wait = Random.Range(2f, 6f); Pick(); return; }
        transform.position += d.normalized * (speed + flee) * Time.deltaTime;
        transform.rotation = Quaternion.Slerp(transform.rotation,
            Quaternion.LookRotation(d.normalized), 5f * Time.deltaTime);
    }
}

public class MissionMarker : MonoBehaviour
{
    public int stage; public int reward = 500; public string doneText = "";
    public int wantedOnComplete;
    void Update()
    {
        transform.Rotate(0, 90f * Time.deltaTime, 0);
        var g = FrontierGame.I; if (!g || !g.player) return;
        if (g.missionStage != stage) { gameObject.SetActive(false); return; }
        if (Vector3.Distance(g.player.position, transform.position) < 3.2f)
        {
            g.missionStage++; g.AddMoney(reward);
            if (wantedOnComplete > 0) g.AddWanted(wantedOnComplete);
            g.SetObjective(doneText);
            g.Save();
            gameObject.SetActive(false);
        }
    }
}
