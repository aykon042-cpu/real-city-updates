using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// PROJECT FRONTIER — Missões secundárias e minigames (atividades opcionais
// repetíveis com placar/recorde; não duplica história/empregos/eventos do
// FrontierStory). 100% original, em português.
//
//   1) CORRIDA DA ORLA   — checkpoints contra o relógio (orla -> cidade ->
//                          orla), medalhas ouro/prata/bronze, recorde salvo.
//   2) ESTRELAS-DO-MAR   — 20 colecionáveis espalhados pelo mapa, contador
//                          permanente (bitmask em PlayerPrefs), bônus por
//                          marcos 5/10/15/20.
//   3) PESCA NA PRAIA    — minigame de timing com barra (acerte a zona
//                          verde), peixes com valores diferentes.
//   4) TIRO NAS LATAS    — estande rural na fazenda: toque/clique nas latas
//                          (raycast próprio da câmera, sem depender do
//                          sistema de combate), 45s, placar + bônus de tempo.
//   5) MANOBRAS          — drift / tempo no ar / velocidade detectados via
//                          hud.carBody, combo multiplicador, pagamento por
//                          pontos em sessão de 90s.
//
// Autoinstalação idempotente (AfterSceneLoad), aguarda FrontierGame.I/hud/
// player. Init leve e protegido por try/catch: minigame nenhum pode derrubar
// o jogo. UI própria (sortingOrder 35); painéis sem raycast — só os botões
// do minigame capturam toque. Cancelar nunca pune: o que já foi ganho fica.
// Posição efetiva do jogador: no carro usa carBody.position.
//
// Balanceamento (auditoria): sem retorno decrescente, repetir a corrida
// (ouro $900 em ~50 s) ou manobras (até $1.500/90 s) pagava 3–4x um
// emprego da história e tornava a casa de $9.000 trivial por grind de
// um botão só. Repetir a MESMA atividade em menos de 3 min paga 40%
// (recordes/medalhas intactos); pesca paga metade após $400 na sessão.
// Variar de atividade continua pagando cheio — é o comportamento que a
// economia quer recompensar. Timeout da corrida paga $10/checkpoint.
public class FrontierMinigames : MonoBehaviour
{
    static FrontierMinigames instance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        try
        {
            if (instance != null) return;
            if (FindFirstObjectByType<FrontierMinigames>() != null) return;
            var go = new GameObject("FrontierMinigames");
            instance = go.AddComponent<FrontierMinigames>();
            DontDestroyOnLoad(go);
        }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_MG_INSTALL_FAIL " + e.Message); }
    }

    // ---------------- Lugares (Frontier County) ----------------
    // Orla: arco r=150 centro (0,118); sul em (0,-32), praia z -32..-70.
    static readonly Vector3 RaceStart = new Vector3(-58f, 0f, -20f);   // orla oeste
    static readonly Vector3 FishSpot = new Vector3(14f, 0f, -54f);     // praia/píer
    static readonly Vector3 CansSpot = new Vector3(-18f, 0f, 215f);    // fazenda
    static readonly Vector3 CansStand = new Vector3(-18f, 0f, 224f);   // estande
    static readonly Vector3 StuntSpot = new Vector3(124f, 0f, 60f);    // industrial

    // Circuito: orla -> avenida leste -> metrópole -> oeste -> orla.
    static readonly Vector3[] RaceRoute =
    {
        new Vector3(0f, 0f, -32f), new Vector3(58f, 0f, -20f),
        new Vector3(69f, 0f, -8f), new Vector3(69f, 0f, 50f),
        new Vector3(69f, 0f, 98f), new Vector3(23f, 0f, 98f),
        new Vector3(-23f, 0f, 98f), new Vector3(-23f, 0f, 50f),
        new Vector3(-69f, 0f, 50f), new Vector3(-69f, 0f, 2f),
        new Vector3(-69f, 0f, -8f), new Vector3(-58f, 0f, -20f), // chegada
    };
    const float GoldTime = 50f, SilverTime = 65f, BronzeTime = 90f;
    const float RaceTimeout = 180f;

    // 20 estrelas-do-mar: praia, orla, metrópole, subúrbios, industrial,
    // fazenda, lago, cachoeira, mirante e estrada de terra norte.
    static readonly Vector3[] StarSpots =
    {
        new Vector3(-70f, 0.8f, -48f), new Vector3(-35f, 0.8f, -58f),
        new Vector3(5f, 0.8f, -44f),   new Vector3(40f, 0.8f, -56f),
        new Vector3(24f, 0.8f, -62f),  new Vector3(14f, 0.8f, -10f),
        new Vector3(-6f, 0.8f, 70f),   new Vector3(17f, 0.8f, 92f),
        new Vector3(109f, 0.8f, 140f), new Vector3(-63f, 0.8f, 140f),
        new Vector3(-95f, 0.8f, 55f),  new Vector3(-60f, 0.8f, 90f),
        new Vector3(160f, 0.8f, 80f),  new Vector3(130f, 0.8f, 120f),
        new Vector3(-45f, 0.8f, 232f), new Vector3(-78f, 0.8f, 205f),
        new Vector3(-70f, 0.8f, 258f), new Vector3(74f, 0.8f, 292f),
        new Vector3(65f, 13.4f, 312f), new Vector3(8f, 8.6f, 330f),
    };
    static readonly int[] StarMilestones = { 5, 10, 15, 20 };
    static readonly int[] StarBonuses = { 250, 500, 1000, 2500 };

    enum Activity { None, Race, Fishing, Cans, Stunts }
    Activity activity = Activity.None;
    // Último pagamento por atividade (corrida, pesca, latas, manobras).
    readonly float[] lastPaidAt = { -999f, -999f, -999f, -999f };
    float RepeatFactor(int i) => Time.time - lastPaidAt[i] < 180f ? 0.4f : 1f;
    bool ready, errorLogged;
    float toastTimer, statusTimer, animTime;

    // ---------------- Recordes (PlayerPrefs) ----------------
    float raceBest;        // segundos (0 = sem recorde)
    int raceMedal;         // 0 nenhuma, 1 bronze, 2 prata, 3 ouro
    int starMask;          // bitmask das 20 estrelas
    int fishBest, fishCount;
    int cansBest;          // pontos
    int stuntBest;         // pontos

    // ---------------- Estado: corrida ----------------
    int raceCp;
    float raceTime, raceCountdown;
    GameObject cpMarker;

    // ---------------- Estado: pesca ----------------
    int fishPhase;         // 0 esperando fisgar, 1 barra de timing
    float fishWait, fishBarTime, fishZoneCenter, fishZoneWidth, fishBarSpeed;
    int fishValue, fishSession, fishCaughtSession;
    string fishName = "";

    // ---------------- Estado: latas ----------------
    const int CanCount = 10;
    readonly GameObject[] cans = new GameObject[CanCount];
    readonly bool[] canDown = new bool[CanCount];
    readonly float[] canFall = new float[CanCount]; // 0 em pé .. 1 caída
    int cansHit;
    float cansTime, cansCooldown;

    // ---------------- Estado: manobras ----------------
    float stuntTime, stuntPoints, stuntCombo, stuntIdle, airTime;
    string stuntTrick = "";
    readonly RaycastHit[] groundHits = new RaycastHit[8];

    // ---------------- Objetos / UI ----------------
    readonly GameObject[] startMarkers = new GameObject[4];
    readonly TextMesh[] startLabels = new TextMesh[4];
    readonly GameObject[] stars = new GameObject[20];
    int promptIndex = -1;  // qual marcador está no alcance (-1 nenhum)

    Canvas canvas;
    GameObject promptPanel, statusPanel, toastPanel, fishBarPanel;
    Text promptText, statusText, toastText, starText, fishBarText;
    Button actionBtn, cancelBtn;
    Text actionBtnText;
    RectTransform fishZoneRect, fishNeedleRect;

    FrontierGame G => FrontierGame.I;
    Vector3 PlayerPos
    {
        get
        {
            var hud = G != null ? G.hud : null;
            if (hud != null && hud.inCar && hud.carBody != null) return hud.carBody.position;
            return G != null && G.player != null ? G.player.position : Vector3.zero;
        }
    }
    bool InCar => G != null && G.hud != null && G.hud.inCar && G.hud.carBody != null;

    IEnumerator Start()
    {
        float waited = 0f;
        while ((FrontierGame.I == null || FrontierGame.I.hud == null ||
                FrontierGame.I.player == null) && waited < 15f)
        {
            waited += Time.deltaTime;
            yield return null;
        }
        try
        {
            LoadRecords();
            BuildUi();
            BuildMarkers();
            BuildStars();
            BuildCans();
            ready = true;
            Debug.Log("FRONTIER_MG_READY stars=" + StarCount() + "/20");
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("FRONTIER_MG_BUILD_FAIL " + e.Message);
        }
    }

    void LoadRecords()
    {
        raceBest = PlayerPrefs.GetFloat("frontier_mg_race_best", 0f);
        raceMedal = PlayerPrefs.GetInt("frontier_mg_race_medal", 0);
        starMask = PlayerPrefs.GetInt("frontier_mg_stars", 0);
        fishBest = PlayerPrefs.GetInt("frontier_mg_fish_best", 0);
        fishCount = PlayerPrefs.GetInt("frontier_mg_fish_count", 0);
        cansBest = PlayerPrefs.GetInt("frontier_mg_cans_best", 0);
        stuntBest = PlayerPrefs.GetInt("frontier_mg_stunt_best", 0);
    }

    void SaveRecords()
    {
        try
        {
            PlayerPrefs.SetFloat("frontier_mg_race_best", raceBest);
            PlayerPrefs.SetInt("frontier_mg_race_medal", raceMedal);
            PlayerPrefs.SetInt("frontier_mg_stars", starMask);
            PlayerPrefs.SetInt("frontier_mg_fish_best", fishBest);
            PlayerPrefs.SetInt("frontier_mg_fish_count", fishCount);
            PlayerPrefs.SetInt("frontier_mg_cans_best", cansBest);
            PlayerPrefs.SetInt("frontier_mg_stunt_best", stuntBest);
            PlayerPrefs.Save();
        }
        catch { /* recorde é bônus; nunca derruba o jogo */ }
    }

    int StarCount()
    {
        int n = 0;
        for (int i = 0; i < 20; i++) if ((starMask & (1 << i)) != 0) n++;
        return n;
    }

    // ================= LOOP =================

    void Update()
    {
        if (!ready) return;
        try { Tick(); }
        catch (System.Exception e)
        {
            if (!errorLogged)
            {
                errorLogged = true;
                Debug.LogWarning("FRONTIER_MG_TICK_FAIL " + e.Message);
            }
        }
    }

    void Tick()
    {
        if (G == null || G.hud == null) return;
        bool playing = G.hud.playing;
        if (canvas != null && canvas.enabled != playing) canvas.enabled = playing;
        if (!playing) return;

        animTime += Time.deltaTime;
        AnimateProps();
        UpdateStars();
        if (toastTimer > 0f)
        {
            toastTimer -= Time.deltaTime;
            if (toastTimer <= 0f && toastPanel != null) toastPanel.SetActive(false);
        }

        if (Input.GetKeyDown(KeyCode.Q) && activity != Activity.None) CancelActivity();
        if (Input.GetKeyDown(KeyCode.E)) OnActionButton();

        switch (activity)
        {
            case Activity.None: UpdatePrompt(); break;
            case Activity.Race: UpdateRace(); break;
            case Activity.Fishing: UpdateFishing(); break;
            case Activity.Cans: UpdateCans(); break;
            case Activity.Stunts: UpdateStunts(); break;
        }
    }

    // ================= PROMPT / INÍCIO =================

    static readonly Vector3[] MarkerSpots = { RaceStart, FishSpot, CansSpot, StuntSpot };
    static readonly float[] MarkerRadius = { 14f, 6f, 6f, 14f };

    void UpdatePrompt()
    {
        Vector3 p = PlayerPos;
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < 4; i++)
        {
            float d = DistXZ(p, MarkerSpots[i]);
            if (d < MarkerRadius[i] && d < bestD) { bestD = d; best = i; }
        }
        promptIndex = best;
        if (best < 0)
        {
            if (promptPanel.activeSelf) promptPanel.SetActive(false);
            if (actionBtn.gameObject.activeSelf) actionBtn.gameObject.SetActive(false);
            return;
        }
        bool canStart = CanStart(best);
        promptText.text = PromptText(best, canStart);
        if (!promptPanel.activeSelf) promptPanel.SetActive(true);
        actionBtnText.text = "INICIAR (E)";
        if (actionBtn.gameObject.activeSelf != canStart)
            actionBtn.gameObject.SetActive(canStart);
    }

    bool CanStart(int i)
    {
        if (FrontierStory.TimedChapterActive) return false; // relógio da história manda
        if (i == 0 || i == 3) return InCar;   // corrida e manobras: no carro
        return !InCar;                        // pesca e latas: a pé
    }

    string PromptText(int i, bool canStart)
    {
        string need = canStart ? "" :
            FrontierStory.TimedChapterActive ? "\nCapítulo cronometrado em andamento — termine-o primeiro." :
            (i == 0 || i == 3) ? "\nEntre num carro para começar." :
                                 "\nSaia do carro para começar.";
        if (RepeatFactor(i) < 1f && i != 1)
            need += "\nRepetição recente: paga 40% (varie de atividade p/ valor cheio).";
        switch (i)
        {
            case 0:
                return "CORRIDA DA ORLA — 12 checkpoints contra o relógio\n" +
                    "Ouro " + Clock(GoldTime) + " ($900) • Prata " + Clock(SilverTime) +
                    " ($600) • Bronze " + Clock(BronzeTime) + " ($350)" +
                    (raceBest > 0f ? " • Recorde: " + Clock(raceBest) + " " + MedalName(raceMedal) : "") + need;
            case 1:
                return "PESCA NA PRAIA — jogue a isca e acerte a zona verde\n" +
                    "Peixes de $2 a $220" +
                    (fishBest > 0 ? " • Maior peixe: $" + fishBest + " • Total pescado: " + fishCount : "") + need;
            case 2:
                return "TIRO NAS LATAS — derrube as 10 latas em 45s tocando nelas\n" +
                    "100 pts por lata + bônus de tempo" +
                    (cansBest > 0 ? " • Recorde: " + cansBest + " pts" : "") + need;
            default:
                return "MANOBRAS — drift, saltos e velocidade por 90s\n" +
                    "Combo até x5 • pontos viram dinheiro" +
                    (stuntBest > 0 ? " • Recorde: " + stuntBest + " pts" : "") + need;
        }
    }

    void OnActionButton()
    {
        if (!ready || G == null || G.hud == null || !G.hud.playing) return;
        try
        {
            if (activity == Activity.Fishing) { FishingPress(); return; }
            if (activity != Activity.None || promptIndex < 0 || !CanStart(promptIndex)) return;
            switch (promptIndex)
            {
                case 0: StartRace(); break;
                case 1: StartFishing(); break;
                case 2: StartCans(); break;
                case 3: StartStunts(); break;
            }
        }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_MG_ACTION_FAIL " + e.Message); }
    }

    void BeginActivity(Activity a)
    {
        activity = a;
        promptPanel.SetActive(false);
        statusPanel.SetActive(true);
        cancelBtn.gameObject.SetActive(true);
        statusTimer = 0f;
    }

    void EndActivity()
    {
        activity = Activity.None;
        statusPanel.SetActive(false);
        cancelBtn.gameObject.SetActive(false);
        actionBtn.gameObject.SetActive(false);
        fishBarPanel.SetActive(false);
        if (cpMarker != null) cpMarker.SetActive(false);
        promptIndex = -1;
    }

    // Cancelar nunca pune: mantém o que já foi ganho na sessão.
    void CancelActivity()
    {
        switch (activity)
        {
            case Activity.Race:
                Toast("Corrida cancelada. Sem punição — tente quando quiser.");
                break;
            case Activity.Fishing:
                Toast(fishSession > 0
                    ? "Pesca encerrada: +" + Money(fishSession) + " nesta sessão."
                    : "Pesca encerrada.");
                break;
            case Activity.Cans:
                FinishCans(true);
                return;
            case Activity.Stunts:
                FinishStunts(true);
                return;
        }
        EndActivity();
    }

    // ================= 1) CORRIDA =================

    void StartRace()
    {
        BeginActivity(Activity.Race);
        actionBtn.gameObject.SetActive(false);
        raceCp = 0;
        raceTime = 0f;
        raceCountdown = 3.2f;
        ShowCheckpoint();
        Toast("CORRIDA DA ORLA — siga os checkpoints laranja!");
    }

    void ShowCheckpoint()
    {
        if (cpMarker == null || raceCp >= RaceRoute.Length) return;
        var t = RaceRoute[raceCp];
        cpMarker.transform.position = new Vector3(t.x, 3f, t.z);
        cpMarker.SetActive(true);
    }

    void UpdateRace()
    {
        if (raceCountdown > 0f)
        {
            raceCountdown -= Time.deltaTime;
            SetStatus(raceCountdown > 0.2f
                ? "CORRIDA DA ORLA — " + Mathf.CeilToInt(raceCountdown - 0.2f) + "..."
                : "VAI!");
            return;
        }
        raceTime += Time.deltaTime;
        if (raceTime > RaceTimeout)
        {
            int partial = raceCp * 10; // esforço reconhecido, sem farm de cancelamento
            if (partial > 0) G.AddMoney(partial);
            Toast("Tempo esgotado na corrida." +
                  (partial > 0 ? " +" + Money(partial) + " pelos checkpoints." : " Tente de novo!"));
            EndActivity();
            return;
        }
        Vector3 p = PlayerPos;
        Vector3 target = RaceRoute[raceCp];
        float d = DistXZ(p, target);
        if (d < 10f)
        {
            raceCp++;
            if (raceCp >= RaceRoute.Length) { FinishRace(); return; }
            ShowCheckpoint();
            Toast("Checkpoint " + raceCp + "/" + RaceRoute.Length + " — " + Clock(raceTime));
            target = RaceRoute[raceCp];
            d = DistXZ(p, target);
        }
        string pace = raceTime <= GoldTime ? "ritmo de OURO" :
                      raceTime <= SilverTime ? "ritmo de PRATA" :
                      raceTime <= BronzeTime ? "ritmo de BRONZE" : "complete para $200";
        SetStatus("CORRIDA  " + Clock(raceTime) + "  •  Checkpoint " + (raceCp + 1) +
                  "/" + RaceRoute.Length + "  •  " + Mathf.RoundToInt(d) + "m  •  " + pace);
    }

    void FinishRace()
    {
        int medal = raceTime <= GoldTime ? 3 : raceTime <= SilverTime ? 2 :
                    raceTime <= BronzeTime ? 1 : 0;
        int pay = medal == 3 ? 900 : medal == 2 ? 600 : medal == 1 ? 350 : 200;
        float factor = RepeatFactor(0);
        pay = Mathf.RoundToInt(pay * factor);
        lastPaidAt[0] = Time.time;
        bool record = raceBest <= 0f || raceTime < raceBest;
        if (record) raceBest = raceTime;
        if (medal > raceMedal) raceMedal = medal;
        SaveRecords();
        G.AddMoney(pay);
        Toast("CHEGADA! " + Clock(raceTime) + (medal > 0 ? " — medalha de " + MedalName(medal) : "") +
              "  +" + Money(pay) + (factor < 1f ? " (repetição: 40%)" : "") +
              (record ? "  NOVO RECORDE!" : "  (recorde " + Clock(raceBest) + ")"));
        EndActivity();
    }

    static string MedalName(int m) =>
        m == 3 ? "OURO" : m == 2 ? "PRATA" : m == 1 ? "BRONZE" : "";

    // ================= 2) ESTRELAS-DO-MAR =================

    void UpdateStars()
    {
        Vector3 p = PlayerPos;
        float radius = InCar ? 3.4f : 2.4f;
        for (int i = 0; i < 20; i++)
        {
            if (stars[i] == null || !stars[i].activeSelf) continue;
            Vector3 s = StarSpots[i];
            if (Mathf.Abs(p.y - s.y) > 4f) continue;
            if (DistXZ(p, s) > radius) continue;
            starMask |= (1 << i);
            stars[i].SetActive(false);
            int count = StarCount();
            RefreshStarText();
            int bonus = 0;
            for (int m = 0; m < StarMilestones.Length; m++)
                if (count == StarMilestones[m]) bonus = StarBonuses[m];
            if (bonus > 0)
            {
                G.AddMoney(bonus);
                Toast("ESTRELA-DO-MAR " + count + "/20 — marco alcançado! +" + Money(bonus));
            }
            else Toast("ESTRELA-DO-MAR " + count + "/20 coletada!");
            SaveRecords();
        }
    }

    void RefreshStarText()
    {
        if (starText != null) starText.text = "★ " + StarCount() + "/20";
    }

    // ================= 3) PESCA =================

    // nome, valor, peso
    static readonly string[] FishNames = { "Bota velha", "Sardinha", "Tainha", "Robalo", "Dourado" };
    static readonly int[] FishValues = { 2, 20, 45, 90, 220 };
    static readonly int[] FishWeights = { 8, 38, 28, 17, 9 };

    void StartFishing()
    {
        BeginActivity(Activity.Fishing);
        fishSession = 0;
        fishCaughtSession = 0;
        actionBtnText.text = "PESCAR! (E)";
        actionBtn.gameObject.SetActive(true);
        CastLine();
        Toast("PESCA NA PRAIA — espere fisgar e acerte a zona verde!");
    }

    void CastLine()
    {
        fishPhase = 0;
        fishWait = Random.Range(1.5f, 4f);
        fishBarPanel.SetActive(false);
        SetStatus("PESCA  •  Esperando fisgar...  •  Sessão: " + Money(fishSession) +
                  " (" + fishCaughtSession + " peixes)", true);
    }

    void Bite()
    {
        int total = 0;
        for (int i = 0; i < FishWeights.Length; i++) total += FishWeights[i];
        int roll = Random.Range(0, total), idx = 0;
        while (roll >= FishWeights[idx]) { roll -= FishWeights[idx]; idx++; }
        fishName = FishNames[idx];
        fishValue = FishValues[idx];
        // Peixe mais valioso = zona menor e barra mais rápida.
        fishZoneWidth = Mathf.Lerp(0.20f, 0.09f, idx / 4f);
        fishBarSpeed = Mathf.Lerp(0.85f, 1.5f, idx / 4f);
        fishZoneCenter = Random.Range(0.2f, 0.8f);
        fishBarTime = 0f;
        fishPhase = 1;
        fishBarPanel.SetActive(true);
        fishZoneRect.anchorMin = new Vector2(fishZoneCenter - fishZoneWidth * 0.5f, 0.15f);
        fishZoneRect.anchorMax = new Vector2(fishZoneCenter + fishZoneWidth * 0.5f, 0.85f);
        fishZoneRect.offsetMin = fishZoneRect.offsetMax = Vector2.zero;
        fishBarText.text = "FISGOU! Aperte PESCAR na zona verde!";
        SetStatus("PESCA  •  Algo fisgou a isca...", true);
    }

    void UpdateFishing()
    {
        if (InCar || DistXZ(PlayerPos, FishSpot) > 10f)
        {
            Toast(fishSession > 0
                ? "Pesca encerrada: +" + Money(fishSession) + " nesta sessão."
                : "Pesca encerrada.");
            EndActivity();
            return;
        }
        if (fishPhase == 0)
        {
            fishWait -= Time.deltaTime;
            if (fishWait <= 0f) Bite();
            return;
        }
        fishBarTime += Time.deltaTime;
        float needle = Mathf.PingPong(fishBarTime * fishBarSpeed, 1f);
        fishNeedleRect.anchorMin = new Vector2(needle, 0f);
        fishNeedleRect.anchorMax = new Vector2(needle, 1f);
        fishNeedleRect.offsetMin = new Vector2(-5f, 0f);
        fishNeedleRect.offsetMax = new Vector2(5f, 0f);
        if (fishBarTime > 7f) // demorou: escapou
        {
            Toast("O peixe escapou... Jogue a isca de novo.");
            CastLine();
        }
    }

    void FishingPress()
    {
        if (fishPhase == 0)
        {
            Toast("Calma... ainda não fisgou.");
            return;
        }
        float needle = Mathf.PingPong(fishBarTime * fishBarSpeed, 1f);
        float err = Mathf.Abs(needle - fishZoneCenter);
        if (err <= fishZoneWidth * 0.5f)
        {
            bool perfect = err <= 0.025f;
            int pay = perfect ? Mathf.RoundToInt(fishValue * 1.5f) : fishValue;
            bool capped = fishSession >= 400; // sessão longa rende metade
            if (capped) pay = Mathf.Max(1, pay / 2);
            fishSession += pay;
            fishCaughtSession++;
            fishCount++;
            bool record = pay > fishBest;
            if (record) fishBest = pay;
            SaveRecords();
            G.AddMoney(pay);
            Toast((perfect ? "PERFEITO! " : "") + "Você pescou: " + fishName +
                  "  +" + Money(pay) + (capped ? " (sessão longa: metade)" : "") +
                  (record ? "  MAIOR PEIXE!" : ""));
        }
        else Toast("Escapou! Era um(a) " + fishName + "... tente de novo.");
        CastLine();
    }

    // ================= 4) TIRO NAS LATAS =================

    void StartCans()
    {
        BeginActivity(Activity.Cans);
        actionBtn.gameObject.SetActive(false);
        cansHit = 0;
        cansTime = 45f;
        cansCooldown = 0.3f;
        for (int i = 0; i < CanCount; i++)
        {
            canDown[i] = false;
            canFall[i] = 0f;
            if (cans[i] != null)
            {
                cans[i].SetActive(true);
                cans[i].transform.localRotation = Quaternion.identity;
                cans[i].transform.localPosition = CanHome(i);
            }
        }
        Toast("TIRO NAS LATAS — toque nas latas para derrubá-las!");
    }

    static Vector3 CanHome(int i)
    {
        int row = i / 5, col = i % 5;
        return new Vector3(-2.9f + col * 1.45f, (row == 0 ? 1.35f : 2.25f), 0f);
    }

    void UpdateCans()
    {
        cansTime -= Time.deltaTime;
        cansCooldown -= Time.deltaTime;
        // Animação de queda das latas atingidas.
        for (int i = 0; i < CanCount; i++)
        {
            if (!canDown[i] || canFall[i] >= 1f || cans[i] == null) continue;
            canFall[i] = Mathf.Min(1f, canFall[i] + Time.deltaTime * 3.5f);
            float t = canFall[i];
            cans[i].transform.localRotation = Quaternion.Euler(-95f * t, 0f, 0f);
            var home = CanHome(i);
            cans[i].transform.localPosition =
                new Vector3(home.x, home.y - 0.55f * t * t, home.z + 0.45f * t);
        }
        if (cansTime <= 0f || cansHit >= CanCount) { FinishCans(false); return; }
        if (DistXZ(PlayerPos, CansSpot) > 26f) { FinishCans(true); return; }

        if (cansCooldown <= 0f && Input.GetMouseButtonDown(0) && !PointerOverUi())
            ShootCan(Input.mousePosition);

        SetStatus("LATAS  " + cansHit + "/" + CanCount + "  •  " + Clock(cansTime) +
                  "  •  " + (cansHit * 100) + " pts");
    }

    bool PointerOverUi()
    {
        try
        {
            var es = EventSystem.current;
            if (es == null) return false;
            if (Input.touchCount > 0)
                return es.IsPointerOverGameObject(Input.GetTouch(0).fingerId);
            return es.IsPointerOverGameObject();
        }
        catch { return false; }
    }

    void ShootCan(Vector3 screenPos)
    {
        var cam = Camera.main;
        if (cam == null) return;
        cansCooldown = 0.35f;
        Ray ray = cam.ScreenPointToRay(screenPos);
        // Raycast próprio, generoso (esfera), só contra as latas do estande.
        var hits = Physics.SphereCastAll(ray, 0.4f, 60f, ~0, QueryTriggerInteraction.Collide);
        int bestIdx = -1;
        float bestDist = float.MaxValue;
        foreach (var h in hits)
        {
            for (int i = 0; i < CanCount; i++)
            {
                if (canDown[i] || cans[i] == null) continue;
                if (h.collider != null && h.collider.gameObject == cans[i] && h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestIdx = i;
                }
            }
        }
        if (bestIdx >= 0)
        {
            canDown[bestIdx] = true;
            cansHit++;
            if (cansHit == CanCount / 2) Toast("Metade das latas! Continue!");
            statusTimer = 0f; // placar atualiza na hora
        }
    }

    void FinishCans(bool cancelled)
    {
        int timeBonus = (!cancelled && cansHit >= CanCount)
            ? Mathf.RoundToInt(Mathf.Max(0f, cansTime)) * 10 : 0;
        int points = cansHit * 100 + timeBonus;
        float factor = RepeatFactor(2);
        int pay = Mathf.RoundToInt(points / 2f * factor);
        if (pay > 0) lastPaidAt[2] = Time.time;
        bool record = points > cansBest;
        if (record) cansBest = points;
        SaveRecords();
        if (pay > 0) G.AddMoney(pay);
        Toast(cancelled
            ? "Estande encerrado: " + cansHit + "/" + CanCount + " latas, " + points +
              " pts  +" + Money(pay)
            : (cansHit >= CanCount ? "TODAS AS LATAS! " : "Fim do tempo! ") +
              points + " pts  +" + Money(pay) + (factor < 1f ? " (repetição: 40%)" : "") +
              (record ? "  NOVO RECORDE!" : ""));
        EndActivity();
    }

    // ================= 5) MANOBRAS =================

    void StartStunts()
    {
        BeginActivity(Activity.Stunts);
        actionBtn.gameObject.SetActive(false);
        stuntTime = 90f;
        stuntPoints = 0f;
        stuntCombo = 1f;
        stuntIdle = 0f;
        airTime = 0f;
        stuntTrick = "";
        Toast("MANOBRAS — drift, saltos e velocidade! Combo até x5.");
    }

    bool CarGrounded(Rigidbody body)
    {
        Vector3 origin = body.position + Vector3.up * 1.0f;
        int n = Physics.RaycastNonAlloc(origin, Vector3.down, groundHits, 2.3f,
                                         ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var col = groundHits[i].collider;
            if (col == null) continue;
            if (col.attachedRigidbody == body) continue;              // o próprio carro
            if (col.transform.IsChildOf(body.transform)) continue;
            return true;
        }
        return false;
    }

    void UpdateStunts()
    {
        var body = G.hud.carBody;
        if (!InCar || body == null) { FinishStunts(true); return; }
        stuntTime -= Time.deltaTime;
        if (stuntTime <= 0f) { FinishStunts(false); return; }

        Vector3 vel = body.linearVelocity;
        Vector3 planar = new Vector3(vel.x, 0f, vel.z);
        float speed = planar.magnitude;
        Vector3 fwd = body.transform.forward;
        fwd.y = 0f;
        bool grounded = CarGrounded(body);
        if (!grounded) airTime += Time.deltaTime; else airTime = 0f;

        bool drifting = grounded && speed > 9f && fwd.sqrMagnitude > 0.01f &&
            Vector3.Angle(planar, fwd.normalized) > 28f;
        bool airborne = !grounded && airTime > 0.35f;
        bool fast = speed > 33f; // ~119 km/h

        float rate = 0f;
        stuntTrick = "";
        if (airborne) { rate += 150f; stuntTrick = "NO AR!"; }
        if (drifting) { rate += 60f; if (stuntTrick == "") stuntTrick = "DRIFT!"; }
        if (fast) { rate += 40f; if (stuntTrick == "") stuntTrick = "VELOCIDADE!"; }

        if (rate > 0f)
        {
            stuntCombo = Mathf.Min(5f, stuntCombo + Time.deltaTime * 0.5f);
            stuntIdle = 0f;
            stuntPoints += rate * stuntCombo * Time.deltaTime;
        }
        else
        {
            stuntIdle += Time.deltaTime;
            if (stuntIdle > 3.5f)
                stuntCombo = Mathf.Max(1f, stuntCombo - Time.deltaTime * 1.5f);
        }

        SetStatus("MANOBRAS  " + Clock(stuntTime) + "  •  " +
                  Mathf.RoundToInt(stuntPoints) + " pts  •  combo x" +
                  stuntCombo.ToString("0.0") +
                  (stuntTrick != "" ? "  •  " + stuntTrick : ""));
    }

    void FinishStunts(bool cancelled)
    {
        int points = Mathf.RoundToInt(stuntPoints);
        float factor = RepeatFactor(3);
        int pay = Mathf.RoundToInt(Mathf.Min(1500, points / 10) * factor);
        if (pay > 0) lastPaidAt[3] = Time.time;
        bool record = points > stuntBest;
        if (record) stuntBest = points;
        SaveRecords();
        if (pay > 0) G.AddMoney(pay);
        Toast((cancelled ? "Manobras encerradas: " : "Fim da sessão de manobras: ") +
              points + " pts  +" + Money(pay) + (factor < 1f ? " (repetição: 40%)" : "") +
              (record && points > 0 ? "  NOVO RECORDE!" : ""));
        EndActivity();
    }

    // ================= PROPS / ANIMAÇÃO =================

    void AnimateProps()
    {
        var cam = Camera.main;
        for (int i = 0; i < 4; i++)
        {
            if (startMarkers[i] == null) continue;
            float s = 1f + Mathf.Sin(animTime * 2.4f + i) * 0.08f;
            startMarkers[i].transform.localScale = new Vector3(2.6f * s, 1.5f, 2.6f * s);
            if (startLabels[i] != null && cam != null)
            {
                var lp = startLabels[i].transform;
                lp.position = MarkerSpots[i] + Vector3.up * (3.1f + Mathf.Sin(animTime * 2f + i) * 0.15f);
                lp.rotation = cam.transform.rotation;
            }
        }
        for (int i = 0; i < 20; i++)
        {
            if (stars[i] == null || !stars[i].activeSelf) continue;
            stars[i].transform.Rotate(0f, 90f * Time.deltaTime, 0f, Space.World);
            var p = StarSpots[i];
            stars[i].transform.position =
                new Vector3(p.x, p.y + Mathf.Sin(animTime * 2.2f + i * 1.3f) * 0.18f, p.z);
        }
        if (cpMarker != null && cpMarker.activeSelf)
        {
            float s = 1f + Mathf.Sin(animTime * 3.2f) * 0.1f;
            cpMarker.transform.localScale = new Vector3(9f * s, 6f, 9f * s);
            cpMarker.transform.Rotate(0f, 40f * Time.deltaTime, 0f, Space.World);
        }
    }

    // ================= CONSTRUÇÃO =================

    void BuildMarkers()
    {
        string[] names = { "CORRIDA", "PESCA", "LATAS", "MANOBRAS" };
        Color[] colors =
        {
            new Color(1f, 0.5f, 0.1f, 0.55f),   // laranja
            new Color(0.15f, 0.75f, 1f, 0.55f), // azul
            new Color(1f, 0.25f, 0.25f, 0.55f), // vermelho
            new Color(0.7f, 0.35f, 1f, 0.55f),  // roxo
        };
        for (int i = 0; i < 4; i++)
        {
            var m = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            m.name = "MinigameMarker_" + names[i];
            m.transform.SetParent(transform, false);
            m.transform.position = MarkerSpots[i] + Vector3.up * 0.75f;
            m.transform.localScale = new Vector3(2.6f, 1.5f, 2.6f);
            m.GetComponent<MeshRenderer>().sharedMaterial = Mat(colors[i], true);
            Destroy(m.GetComponent<Collider>());
            startMarkers[i] = m;

            var labelGo = new GameObject("MinigameLabel_" + names[i]);
            labelGo.transform.SetParent(transform, false);
            var tm = labelGo.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font != null)
            {
                tm.font = font;
                var mr = labelGo.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterial = font.material;
            }
            tm.text = names[i];
            tm.fontSize = 64;
            tm.characterSize = 0.07f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = Color.white;
            startLabels[i] = tm;
        }
        // Checkpoint da corrida (só o próximo aparece).
        cpMarker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        cpMarker.name = "RaceCheckpoint";
        cpMarker.transform.SetParent(transform, false);
        cpMarker.transform.localScale = new Vector3(9f, 6f, 9f);
        cpMarker.GetComponent<MeshRenderer>().sharedMaterial =
            Mat(new Color(1f, 0.55f, 0.1f, 0.35f), true);
        Destroy(cpMarker.GetComponent<Collider>());
        cpMarker.SetActive(false);
    }

    void BuildStars()
    {
        var mat = Mat(new Color(1f, 0.62f, 0.15f));
        var matCore = Mat(new Color(1f, 0.85f, 0.3f));
        for (int i = 0; i < 20; i++)
        {
            var root = new GameObject("EstrelaDoMar_" + i);
            root.transform.SetParent(transform, false);
            root.transform.position = StarSpots[i];
            // Corpo achatado + miolo: lê como estrela-do-mar girando.
            var body = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            body.transform.SetParent(root.transform, false);
            body.transform.localScale = new Vector3(0.95f, 0.28f, 0.95f);
            body.GetComponent<MeshRenderer>().sharedMaterial = mat;
            Destroy(body.GetComponent<Collider>());
            var core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            core.transform.SetParent(root.transform, false);
            core.transform.localPosition = new Vector3(0f, 0.1f, 0f);
            core.transform.localScale = new Vector3(0.42f, 0.3f, 0.42f);
            core.GetComponent<MeshRenderer>().sharedMaterial = matCore;
            Destroy(core.GetComponent<Collider>());
            root.SetActive((starMask & (1 << i)) == 0);
            stars[i] = root;
        }
        RefreshStarText();
    }

    void BuildCans()
    {
        var root = new GameObject("EstandeLatas");
        root.transform.SetParent(transform, false);
        root.transform.position = CansStand;
        var wood = Mat(new Color(0.45f, 0.32f, 0.2f));
        var woodDark = Mat(new Color(0.32f, 0.22f, 0.14f));
        // Fundo, prateleiras e postes (sem collider: não bloqueia ninguém).
        Part(root, PrimitiveType.Cube, new Vector3(0f, 1.6f, 0.55f),
             new Vector3(7.6f, 3.2f, 0.18f), woodDark);
        Part(root, PrimitiveType.Cube, new Vector3(0f, 1.02f, 0f),
             new Vector3(7.2f, 0.14f, 0.7f), wood);
        Part(root, PrimitiveType.Cube, new Vector3(0f, 1.92f, 0f),
             new Vector3(7.2f, 0.14f, 0.7f), wood);
        Part(root, PrimitiveType.Cube, new Vector3(-3.6f, 1.6f, 0.3f),
             new Vector3(0.22f, 3.2f, 0.22f), woodDark);
        Part(root, PrimitiveType.Cube, new Vector3(3.6f, 1.6f, 0.3f),
             new Vector3(0.22f, 3.2f, 0.22f), woodDark);
        Part(root, PrimitiveType.Cube, new Vector3(0f, 3.35f, 0.3f),
             new Vector3(7.6f, 0.18f, 1.1f), wood); // telhadinho
        // Latas: mantêm collider (trigger) para o raycast próprio.
        var red = Mat(new Color(0.85f, 0.15f, 0.15f));
        var white = Mat(new Color(0.92f, 0.92f, 0.9f));
        for (int i = 0; i < CanCount; i++)
        {
            var can = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            can.name = "Lata_" + i;
            can.transform.SetParent(root.transform, false);
            can.transform.localPosition = CanHome(i);
            can.transform.localScale = new Vector3(0.34f, 0.26f, 0.34f);
            can.GetComponent<MeshRenderer>().sharedMaterial = i % 2 == 0 ? red : white;
            var col = can.GetComponent<Collider>();
            if (col != null) col.isTrigger = true;
            cans[i] = can;
        }
    }

    GameObject Part(GameObject parent, PrimitiveType type, Vector3 pos, Vector3 scale, Material mat)
    {
        var g = GameObject.CreatePrimitive(type);
        g.transform.SetParent(parent.transform, false);
        g.transform.localPosition = pos;
        g.transform.localScale = scale;
        g.GetComponent<MeshRenderer>().sharedMaterial = mat;
        Destroy(g.GetComponent<Collider>());
        return g;
    }

    static Material Mat(Color c, bool transparent = false)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        var m = new Material(shader);
        m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        m.SetFloat("_Smoothness", 0.35f);
        if (transparent)
        {
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        }
        return m;
    }

    // ================= UI (sortingOrder 35) =================

    void BuildUi()
    {
        if (FindFirstObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }
        var canvasGo = new GameObject("FrontierMinigamesCanvas");
        canvasGo.transform.SetParent(transform, false);
        canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 35;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        canvasGo.AddComponent<GraphicRaycaster>();

        // Contador de estrelas (canto superior esquerdo, discreto).
        var starPanel = MakePanel(canvasGo.transform, new Vector2(0f, 1f),
            new Vector2(150f, -128f), new Vector2(260f, 54f), new Color(0f, 0f, 0f, 0.45f));
        starText = MakeText(starPanel.transform, 30, TextAnchor.MiddleCenter);
        starText.color = new Color(1f, 0.8f, 0.35f);

        // Placar/timer da atividade (topo-centro, abaixo do banner da história).
        statusPanel = MakePanel(canvasGo.transform, new Vector2(0.5f, 1f),
            new Vector2(0f, -196f), new Vector2(1020f, 62f), new Color(0f, 0f, 0f, 0.55f));
        statusText = MakeText(statusPanel.transform, 32, TextAnchor.MiddleCenter);
        statusPanel.SetActive(false);

        // Aviso rápido (centro, acima do meio da tela).
        toastPanel = MakePanel(canvasGo.transform, new Vector2(0.5f, 0.5f),
            new Vector2(0f, 150f), new Vector2(1060f, 70f), new Color(0f, 0f, 0f, 0.6f));
        toastText = MakeText(toastPanel.transform, 32, TextAnchor.MiddleCenter);
        toastPanel.SetActive(false);

        // Convite ao chegar num marcador (base-centro, acima do diálogo).
        promptPanel = MakePanel(canvasGo.transform, new Vector2(0.5f, 0f),
            new Vector2(0f, 196f), new Vector2(1040f, 96f), new Color(0f, 0f, 0f, 0.6f));
        promptText = MakeText(promptPanel.transform, 28, TextAnchor.MiddleCenter);
        promptPanel.SetActive(false);

        // Barra de timing da pesca (centro).
        fishBarPanel = MakePanel(canvasGo.transform, new Vector2(0.5f, 0.5f),
            new Vector2(0f, -30f), new Vector2(920f, 130f), new Color(0f, 0f, 0f, 0.6f));
        fishBarText = MakeText(fishBarPanel.transform, 30, TextAnchor.UpperCenter);
        var barBg = MakePanel(fishBarPanel.transform, new Vector2(0.5f, 0.5f),
            new Vector2(0f, -26f), new Vector2(820f, 44f), new Color(0.15f, 0.2f, 0.3f, 0.95f));
        var zone = MakePanel(barBg.transform, new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(100f, 40f), new Color(0.2f, 0.9f, 0.35f, 0.9f));
        fishZoneRect = zone.GetComponent<RectTransform>();
        var needle = MakePanel(barBg.transform, new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(10f, 52f), new Color(1f, 0.9f, 0.2f, 1f));
        fishNeedleRect = needle.GetComponent<RectTransform>();
        fishBarPanel.SetActive(false);

        // Botões: só eles capturam toque (painéis têm raycastTarget=false).
        actionBtn = MakeButton(canvasGo.transform, new Vector2(1f, 0.5f),
            new Vector2(-200f, -170f), new Vector2(340f, 104f),
            new Color(0.1f, 0.55f, 0.25f, 0.92f), "INICIAR (E)", out actionBtnText);
        actionBtn.onClick.AddListener(OnActionButton);
        actionBtn.gameObject.SetActive(false);

        cancelBtn = MakeButton(canvasGo.transform, new Vector2(1f, 0.5f),
            new Vector2(-200f, -296f), new Vector2(340f, 76f),
            new Color(0.55f, 0.16f, 0.16f, 0.88f), "CANCELAR (Q)", out _);
        cancelBtn.onClick.AddListener(() =>
        {
            try { if (activity != Activity.None) CancelActivity(); }
            catch (System.Exception e) { Debug.LogWarning("FRONTIER_MG_CANCEL_FAIL " + e.Message); }
        });
        cancelBtn.gameObject.SetActive(false);
    }

    GameObject MakePanel(Transform parent, Vector2 anchor, Vector2 pos, Vector2 size, Color c)
    {
        var go = new GameObject("Panel");
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = c;
        img.raycastTarget = false; // nunca bloqueia o toque do jogo
        var r = go.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = anchor;
        r.anchoredPosition = pos;
        r.sizeDelta = size;
        return go;
    }

    Text MakeText(Transform parent, int size, TextAnchor align)
    {
        var go = new GameObject("Text");
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = size;
        t.color = Color.white;
        t.alignment = align;
        t.raycastTarget = false;
        var r = t.rectTransform;
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = new Vector2(16f, 4f);
        r.offsetMax = new Vector2(-16f, -4f);
        var sh = go.AddComponent<Shadow>();
        sh.effectColor = new Color(0f, 0f, 0f, 0.85f);
        return t;
    }

    Button MakeButton(Transform parent, Vector2 anchor, Vector2 pos, Vector2 size,
                      Color c, string label, out Text labelText)
    {
        var go = new GameObject("Button");
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = c;
        img.raycastTarget = true;
        var r = go.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = anchor;
        r.anchoredPosition = pos;
        r.sizeDelta = size;
        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        labelText = MakeText(go.transform, 34, TextAnchor.MiddleCenter);
        labelText.text = label;
        return btn;
    }

    void Toast(string text)
    {
        if (toastText == null) return;
        toastText.text = text;
        toastPanel.SetActive(true);
        toastTimer = 3.6f;
    }

    void SetStatus(string text, bool force = false)
    {
        if (statusText == null) return;
        if (!force)
        {
            statusTimer -= Time.deltaTime;
            if (statusTimer > 0f) return;
            statusTimer = 0.1f;
        }
        if (statusText.text != text) statusText.text = text;
    }

    // ================= UTILIDADES =================

    static float DistXZ(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    static string Clock(float seconds)
    {
        int s = Mathf.Max(0, Mathf.CeilToInt(seconds));
        return (s / 60) + ":" + (s % 60).ToString("00");
    }

    static string Money(int v) => "$" + v.ToString("N0");
}
