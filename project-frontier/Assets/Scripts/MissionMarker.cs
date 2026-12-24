using UnityEngine;

// Marcador dos Cap. 1–3 (cena/Bootstrap). Auditoria de jogabilidade:
//  * posição EFETIVA: dirigindo, o objeto do jogador fica congelado onde
//    entrou no carro — antes era impossível concluir Cap. 2/3 de carro
//    (viagens de ~250 m), o marcador simplesmente nunca disparava.
//  * raio em XZ (ignora altura do cilindro) e maior de carro (5 m),
//    para não exigir precisão de estacionamento a 60 km/h.
//  * não conclui atrás do menu (hud.playing) nem duas vezes.
//  * Cap. 2 (fazenda) vinha serializado com wantedOnComplete=2: polícia
//    ATIRANDO (wanted>=2) durante todo o Cap. 3, logo no início do jogo,
//    por uma entrega — desproporcional. Limitado a 1 estrela aqui (a
//    cena continua como está; se o Bootstrap for regenerado com outro
//    valor, o teto só vale para este estágio inicial).
//  * texto final do Cap. 3 serializado ("novas missões em breve") está
//    desatualizado: o Cap. 4 existe (FrontierStory, posto da orla).
public class MissionMarker : MonoBehaviour
{
    public int stage; public int reward = 500; public string doneText = "";
    public int wantedOnComplete;
    bool done;
    Vector3 baseScale;

    void Awake() { baseScale = transform.localScale; }

    void Update()
    {
        transform.Rotate(0, 90f * Time.deltaTime, 0);
        float s = 1f + Mathf.Sin(Time.time * 3f) * 0.06f;
        transform.localScale = new Vector3(baseScale.x * s, baseScale.y, baseScale.z * s);
        var g = FrontierGame.I; if (!g || !g.player || done) return;
        if (g.hud && !g.hud.playing) return; // nada conclui atrás do menu
        if (g.missionStage != stage) { gameObject.SetActive(false); return; }

        bool inCar = g.hud && g.hud.inCar && g.hud.carBody;
        Vector3 p = inCar ? g.hud.carBody.position : g.player.position;
        float dx = p.x - transform.position.x, dz = p.z - transform.position.z;
        float radius = inCar ? 5f : 3.4f;
        if (dx * dx + dz * dz >= radius * radius) return;

        done = true;
        g.missionStage++;
        g.AddMoney(reward);
        int wanted = wantedOnComplete;
        if (stage == 1 && wanted > 1) wanted = 1; // ver cabeçalho (Cap. 2)
        if (wanted > 0) g.AddWanted(wanted);
        string text = doneText;
        if (stage == 2 && (string.IsNullOrEmpty(text) || text.Contains("em breve")))
            text = "Cap. 4 — A Dona Cida te espera no posto da orla, com uma entrega urgente.";
        if (!string.IsNullOrEmpty(text))
            g.SetObjective(text + "  (+$ " + reward.ToString("N0") + ")");
        g.Save(); // checkpoint imediato ao fim de capítulo
        gameObject.SetActive(false);
    }
}
