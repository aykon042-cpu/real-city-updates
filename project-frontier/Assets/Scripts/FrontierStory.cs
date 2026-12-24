using UnityEngine;
using UnityEngine.UI;

// PROJECT FRONTIER — História expandida (Cap. 4–8), empregos repetíveis e
// eventos aleatórios. 100% original, em português.
// Autoinstalação idempotente; só ativa marcadores a partir de missionStage>=3
// (os Cap. 1–3 pertencem aos MissionMarker da cena). Não edita outros sistemas:
// usa apenas a API pública de FrontierGame/GameHud.
//
// Auditoria de jogabilidade aplicada:
//  * sub-etapa do capítulo persiste (PlayerPrefs): fechar o jogo no meio do
//    Cap. 5/8 não apaga pistas investigadas nem a escolha do pacote.
//  * morte/prisão/teleporte durante capítulo cronometrado concede +30 s
//    (e +60 s em emprego/evento) em vez de punir com falha automática;
//    timeout da corrida volta UM checkpoint, não a corrida inteira.
//  * eventos: ponto sorteado entre os elegíveis (antes sempre o mais perto,
//    previsível), adiados com wanted>=3 (ajudar alguém sob tiro é injusto),
//    +25% de recompensa na chuva/noite, região nomeada no diálogo e um
//    tipo novo (caixa na pista). Táxi paga também o deslocamento até o
//    passageiro. Bônus do Cap. 4 limitado a $300 (era até $450 por uma
//    viagem de 137 m com 3 min de prazo — generoso demais).
public class FrontierStory : MonoBehaviour
{
    static FrontierStory instance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (instance != null) return;
        if (FindFirstObjectByType<FrontierStory>() != null) return;
        var go = new GameObject("FrontierStory");
        instance = go.AddComponent<FrontierStory>();
        DontDestroyOnLoad(go);
    }

    // ---------- Lugares do mapa (Frontier County) ----------
    static readonly Vector3 Posto = new Vector3(26f, 0f, -18f);
    static readonly Vector3 CasaSuburbio = new Vector3(-84f, 0f, 64f);
    static readonly Vector3 Fazenda = new Vector3(-55f, 0f, 225f);
    static readonly Vector3 Industrial = new Vector3(150f, 0f, 68f);
    static readonly Vector3 Galpao = new Vector3(105f, 0f, 30f);
    static readonly Vector3 Delegacia = new Vector3(30f, 0f, 120f);
    static readonly Vector3 Contato = new Vector3(165f, 0f, 85f);
    static readonly Vector3 Orla = new Vector3(0f, 0f, -32f);

    static readonly Vector3[] Pistas =
    {
        new Vector3(140f, 0f, 70f),   // galpão industrial
        new Vector3(0f, 0f, 110f),    // centro da metrópole
        new Vector3(-60f, 0f, -30f),  // orla oeste
    };
    static readonly string[] PistaTexto =
    {
        "Lívia: \"Pneu cortado e graxa fresca. Alguém saiu daqui às pressas.\"",
        "Lívia: \"A câmera da praça gravou uma van azul sem placa. Anotado.\"",
        "Lívia: \"Areia molhada e uma chave de fenda. O rastro termina no cais.\"",
    };
    static readonly Vector3[] Corrida =
    {
        Orla,
        new Vector3(0f, 0f, 60f),
        new Vector3(-30f, 0f, 160f),
        new Vector3(10f, 0f, 260f),
        new Vector3(0f, 0f, 350f),    // mirante norte
    };
    static readonly Vector3[] Casas =
    {
        new Vector3(-84f, 0f, 64f), new Vector3(-100f, 0f, 44f),
        new Vector3(-64f, 0f, 84f), new Vector3(-112f, 0f, 80f),
        new Vector3(-52f, 0f, 48f),
    };
    static readonly Vector3[] PontosTaxi =
    {
        new Vector3(0f, 0f, 90f), new Vector3(60f, 0f, 130f),
        new Vector3(-70f, 0f, 60f), new Vector3(20f, 0f, -28f),
        new Vector3(120f, 0f, 60f), new Vector3(-40f, 0f, 150f),
    };
    static readonly Vector3[] PontosRurais =
    {
        new Vector3(-70f, 0f, 240f), new Vector3(-38f, 0f, 238f),
        new Vector3(-62f, 0f, 208f), new Vector3(-30f, 0f, 262f),
    };
    // Pontos de estrada para eventos (orla, metrópole, subúrbio, industrial, norte).
    static readonly Vector3[] Estradas =
    {
        new Vector3(-40f, 0f, -30f), new Vector3(50f, 0f, -28f),
        new Vector3(0f, 0f, 50f), new Vector3(80f, 0f, 100f),
        new Vector3(-80f, 0f, 70f), new Vector3(130f, 0f, 55f),
        new Vector3(-20f, 0f, 180f), new Vector3(5f, 0f, 280f),
        new Vector3(-50f, 0f, 215f), new Vector3(100f, 0f, 140f),
    };

    enum Job { None, Entregador, Taxi, Mecanico }
    enum Evt { None, CarroQuebrado, Animal, Carona, Pacote, Caixa }

    // ---------- Estado ----------
    bool ready;
    bool firstStageSeen;
    int lastSavedStage = -999, lastSavedStep = -999;
    // Lido pelo FrontierMinigames: não iniciar corrida/manobras por cima de
    // um capítulo cronometrado (o relógio da história não espera).
    public static bool TimedChapterActive { get; private set; }
    int lastStage = -1;
    int step;                 // sub-etapa do capítulo atual
    float chapterTimer;       // cronômetro (entrega Cap.4 / corrida Cap.7)
    float storyDwell;              // tempo parado no marcador (investigar/reparar/ajudar)
    float integrity = 100f;   // carga frágil do Cap.6
    bool suppressStageBanner;

    Job job = Job.None;
    int jobStep;
    Vector3 jobTarget;
    float jobTimer, jobPayBase, jobDwell;
    readonly float[] jobCooldown = new float[3];
    float jobAcceptDwell;
    int jobHintShown = -1;
    float jobHintTimer;

    Evt evt = Evt.None;
    int evtStep;
    Vector3 evtTarget, evtDest;
    float evtTimer, evtReward, evtDwell;
    float nextEventIn = 45f;
    float fleeTimer;          // animal fugindo após ser enxotado

    Vector3 prevPos;
    float speedSmooth;
    float objectiveTimer;
    float bannerTimer, dialogueTimer;
    float propLinger;         // passageiro/carona visível após desembarque

    // ---------- Objetos ----------
    GameObject uiRoot;
    GameObject bannerPanel, dialoguePanel;
    Text bannerText, dialogueText;
    GameObject storyMarker, choicePolice, choiceContact, eventMarker;
    readonly GameObject[] jobMarkers = new GameObject[3];
    GameObject passenger, evtPerson, evtCar, evtAnimal, evtPackage;

    static readonly Vector3[] JobSpots =
    {
        new Vector3(32f, 0f, -24f),   // entregador: ao lado do posto
        new Vector3(6f, 0f, 86f),     // táxi: ponto na metrópole
        new Vector3(-48f, 0f, 218f),  // mecânico: entrada da fazenda
    };
    static readonly string[] JobNames = { "Entregador", "Táxi", "Mecânico rural" };

    FrontierGame G => FrontierGame.I;
    bool Playing => G != null && (G.hud == null || G.hud.playing);

    // No carro o objeto do jogador fica inativo/congelado: usa a posição do carro.
    Vector3 Pos
    {
        get
        {
            if (G.hud != null && G.hud.inCar && G.hud.carBody != null)
                return G.hud.carBody.position;
            return G.player.position;
        }
    }

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(gameObject); return; }
        instance = this;
    }

    void Update()
    {
        if (!ready)
        {
            if (G == null || G.player == null) return; // aguarda o jogo montar
            BuildAll();
            ready = true;
            prevPos = Pos;
        }
        if (uiRoot != null) uiRoot.SetActive(Playing);
        if (!Playing) { TimedChapterActive = false; return; }

        float dt = Time.deltaTime;
        Vector3 p = Pos;
        float inst = dt > 0f ? Vector3.Distance(p, prevPos) / dt : 0f;
        if (inst < 60f) speedSmooth = Mathf.Lerp(speedSmooth, inst, 0.25f);
        // Teleporte grande = morte/respawn, prisão ou interior. Não é
        // trapaça do jogador: concede fôlego aos relógios em vez de falhar.
        if (Vector3.Distance(p, prevPos) > 60f)
        {
            speedSmooth = 0f;
            if (TimedStep)
            {
                chapterTimer += 30f;
                ShowDialogue("Você se recompõe e retoma o fôlego: +30s no relógio.");
            }
            if (job != Job.None) jobTimer += 60f;
            if (evt != Evt.None) evtTimer += 60f;
        }
        prevPos = p;
        TimedChapterActive = TimedStep;
        // Só persiste depois da restauração inicial (senão gravaria step=0
        // por cima do checkpoint antes de lê-lo).
        if (firstStageSeen && G.missionStage >= 3 && G.missionStage <= 7 &&
            (G.missionStage != lastSavedStage || step != lastSavedStep))
        {
            lastSavedStage = G.missionStage; lastSavedStep = step;
            try
            {
                PlayerPrefs.SetInt("frontier_story_stage", G.missionStage);
                PlayerPrefs.SetInt("frontier_story_step", step);
                PlayerPrefs.Save();
            }
            catch { /* checkpoint de sub-etapa é bônus */ }
        }

        if (bannerTimer > 0f && (bannerTimer -= dt) <= 0f) bannerPanel.SetActive(false);
        if (dialogueTimer > 0f && (dialogueTimer -= dt) <= 0f) dialoguePanel.SetActive(false);
        if (propLinger > 0f && (propLinger -= dt) <= 0f)
        {
            if (passenger) passenger.SetActive(false);
            if (evtPerson && evt == Evt.None) evtPerson.SetActive(false);
        }
        for (int i = 0; i < 3; i++)
            if (jobCooldown[i] > 0f) jobCooldown[i] -= dt;
        if (jobHintTimer > 0f) jobHintTimer -= dt; else jobHintShown = -1;

        if (G.missionStage < 3)
        {
            lastStage = G.missionStage;
            HideAllMarkers();
            return; // Cap. 1–3 são dos marcadores existentes
        }
        if (G.missionStage != lastStage) OnStageChanged(G.missionStage);

        TickStory(dt);
        TickJob(dt);
        TickEvent(dt);
        UpdateMarkers(dt);

        objectiveTimer -= dt;
        if (objectiveTimer <= 0f)
        {
            objectiveTimer = 0.25f;
            RefreshObjective();
        }
    }

    // ================= HISTÓRIA (Cap. 4–8) =================

    void OnStageChanged(int stage)
    {
        lastStage = stage;
        step = 0; storyDwell = 0f; chapterTimer = 0f; integrity = 100f;
        if (!firstStageSeen)
        {
            firstStageSeen = true;
            // Retoma a sub-etapa salva (pistas do Cap. 5, escolha do Cap. 8).
            try
            {
                if (PlayerPrefs.GetInt("frontier_story_stage", -1) == stage)
                {
                    int maxStep = stage == 4 ? Pistas.Length - 1 :
                                  stage == 6 ? Corrida.Length - 1 : 1;
                    step = Mathf.Clamp(PlayerPrefs.GetInt("frontier_story_step", 0), 0, maxStep);
                    if (stage == 3 && step == 1) chapterTimer = 180f; // relógio novo, justo
                    if (stage == 6 && step >= 1) chapterTimer = 240f;
                    if (step > 0)
                        ShowDialogue("De volta a Frontier County — retomando de onde parou.");
                }
            }
            catch { step = 0; }
            if (stage >= 8) { RefreshObjective(); return; } // sem banner a cada abertura
        }
        if (suppressStageBanner) { suppressStageBanner = false; RefreshObjective(); return; }
        switch (stage)
        {
            case 3:
                ShowBanner("CAPÍTULO 4 — A ENTREGA DA ORLA");
                ShowDialogue("Dona Cida: \"Rafa, preciso dessa encomenda no subúrbio antes que esfrie o café. Corre!\"");
                break;
            case 4:
                ShowBanner("CAPÍTULO 5 — RASTROS NA CIDADE");
                ShowDialogue("Lívia: \"Sou jornalista. Três pistas e eu fecho a matéria. Topa investigar comigo?\"");
                break;
            case 5:
                ShowBanner("CAPÍTULO 6 — CARGA FRÁGIL");
                ShowDialogue("Seu Otávio: \"Leva essas mudas pro distrito industrial. Devagar nas curvas, hein?\"");
                break;
            case 6:
                ShowBanner("CAPÍTULO 7 — SUBIDA AO MIRANTE");
                ShowDialogue("Lívia: \"O clube de corrida largou. Chega ao mirante norte e o prêmio é seu.\"");
                break;
            case 7:
                ShowBanner("CAPÍTULO 8 — O PACOTE");
                ShowDialogue("Mensagem anônima: \"O pacote do galpão vale muito. Você decide pra quem entrega.\"");
                break;
            default:
                if (stage >= 8)
                {
                    ShowBanner("FRONTIER COUNTY — TEMPORADA 1 CONCLUÍDA");
                    ShowDialogue("A cidade respira. Trabalhos e eventos continuam — a estrada é sua, Rafa.");
                }
                break;
        }
        RefreshObjective();
    }

    bool TimedStep => G != null &&
        ((G.missionStage == 3 && step == 1) || (G.missionStage == 6 && step >= 1));

    void TickStory(float dt)
    {
        Vector3 p = Pos;
        switch (G.missionStage)
        {
            case 3: // Cap.4 — entrega cronometrada posto -> subúrbio
                if (step == 0)
                {
                    if (Near(p, Posto, 3.4f))
                    {
                        step = 1; chapterTimer = 180f;
                        ShowDialogue("Dona Cida: \"Três minutos, Rafa. A casa azul do subúrbio oeste. Vai!\"");
                        RefreshObjective();
                    }
                }
                else
                {
                    chapterTimer -= dt;
                    if (Near(p, CasaSuburbio, 4f))
                    {
                        int bonus = Mathf.RoundToInt(Mathf.Min(300f, Mathf.Max(0f, chapterTimer) * 2.5f));
                        CompleteChapter(900 + bonus,
                            "Dona Cida: \"Chegou quentinho! Você é o melhor entregador de Costa Dourada.\"");
                    }
                    else if (chapterTimer <= 0f)
                    {
                        step = 0;
                        ShowDialogue("Dona Cida: \"Esfriou tudo... Volta aqui no posto e tenta de novo, sem mágoa.\"");
                        RefreshObjective();
                    }
                }
                break;

            case 4: // Cap.5 — investigar 3 pistas (permanecer no ponto)
                if (step < Pistas.Length)
                {
                    if (Near(p, Pistas[step], 4f))
                    {
                        storyDwell += dt;
                        if (storyDwell >= 3f)
                        {
                            ShowDialogue(PistaTexto[step]);
                            step++; storyDwell = 0f;
                            if (step >= Pistas.Length)
                                CompleteChapter(1200,
                                    "Lívia: \"Matéria fechada e van apreendida. Frontier County te deve essa.\"");
                            else RefreshObjective();
                        }
                    }
                    else storyDwell = Mathf.Max(0f, storyDwell - dt);
                }
                break;

            case 5: // Cap.6 — carga frágil fazenda -> industrial
                if (step == 0)
                {
                    if (Near(p, Fazenda, 4f))
                    {
                        step = 1; integrity = 100f;
                        ShowDialogue("Seu Otávio: \"Carga amarrada. Acima de 90 km/h ela começa a quebrar.\"");
                        RefreshObjective();
                    }
                }
                else
                {
                    if (speedSmooth > 25f) // ~90 km/h
                        integrity = Mathf.Max(0f, integrity - (speedSmooth - 25f) * dt * 1.4f);
                    if (Near(p, Industrial, 4.5f))
                    {
                        int pay = 600 + Mathf.RoundToInt(1000f * integrity / 100f);
                        CompleteChapter(pay, integrity > 70f
                            ? "Capataz: \"Mudas inteiras! Seu Otávio vai ficar orgulhoso.\""
                            : "Capataz: \"Chegou meio amassado, mas chegou. Pagamento ajustado.\"");
                    }
                }
                break;

            case 6: // Cap.7 — corrida de checkpoints até o mirante norte
                if (step < Corrida.Length)
                {
                    if (step >= 1) chapterTimer -= dt;
                    if (Near(p, Corrida[step], 5f))
                    {
                        if (step == 0)
                        {
                            chapterTimer = 240f;
                            ShowDialogue("Largada! Siga os checkpoints até o mirante norte. 4 minutos!");
                        }
                        step++;
                        if (step >= Corrida.Length)
                        {
                            int bonus = Mathf.RoundToInt(Mathf.Min(600f, Mathf.Max(0f, chapterTimer) * 3f));
                            CompleteChapter(1800 + bonus,
                                "Lívia: \"Que subida! O mirante inteiro aplaudiu. Prêmio merecido.\"");
                        }
                        else RefreshObjective();
                    }
                    else if (step >= 1 && chapterTimer <= 0f)
                    {
                        // Recuperação justa: volta um checkpoint com tempo
                        // novo, em vez de refazer a subida inteira.
                        step = Mathf.Max(1, step - 1);
                        chapterTimer = 150f;
                        ShowDialogue("O tempo acabou — a organização te devolve ao checkpoint anterior. +2:30, vai!");
                        RefreshObjective();
                    }
                }
                break;

            case 7: // Cap.8 — o pacote e a escolha
                if (step == 0)
                {
                    if (Near(p, Galpao, 3.6f))
                    {
                        step = 1;
                        ShowBanner("A ESCOLHA É SUA");
                        ShowDialogue("Delegacia: $1.500 e ficha limpa. Vetor (industrial): $3.000, mas +2 estrelas. Você decide.");
                        RefreshObjective();
                    }
                }
                else
                {
                    if (Near(p, Delegacia, 4f))
                    {
                        G.wanted = 0; G.RefreshHud();
                        CompleteChapter(1500,
                            "Delegada Marta: \"Você fez a coisa certa, Rafa. Ficha limpa e recompensa paga.\"");
                    }
                    else if (Near(p, Contato, 4f))
                    {
                        CompleteChapter(3000,
                            "Vetor: \"Negócio fechado. Mas a polícia viu seu carro... some daqui.\"");
                        G.AddWanted(2);
                        G.Save();
                    }
                }
                break;
        }
    }

    void CompleteChapter(int reward, string dialogue)
    {
        int finished = G.missionStage + 1; // Cap. 4..8
        G.missionStage++;
        suppressStageBanner = true;
        lastStage = G.missionStage;
        step = 0; storyDwell = 0f; chapterTimer = 0f; integrity = 100f;
        G.AddMoney(reward); // já salva
        G.Save();
        ShowBanner("CAPÍTULO " + finished + " CONCLUÍDO  +$ " + reward.ToString("N0"));
        ShowDialogue(dialogue + NextChapterHint());
        RefreshObjective();
    }

    string NextChapterHint()
    {
        switch (G.missionStage)
        {
            case 4: return "  (Lívia te espera: investigue as pistas marcadas.)";
            case 5: return "  (Seu Otávio chamou na fazenda Boa Vista.)";
            case 6: return "  (A corrida ao mirante larga da orla.)";
            case 7: return "  (Um pacote te espera no galpão industrial.)";
            default: return "";
        }
    }

    string StoryObjective()
    {
        Vector3 p = Pos;
        switch (G.missionStage)
        {
            case 3:
                return step == 0
                    ? "Cap.4 — Pegue a encomenda no posto " + Dist(p, Posto)
                    : "Cap.4 — Entregue no subúrbio " + Dist(p, CasaSuburbio) + " • " + Clock(chapterTimer);
            case 4:
                return step < Pistas.Length
                    ? "Cap.5 — Investigue a pista " + (step + 1) + "/3 " + Dist(p, Pistas[step]) +
                      (storyDwell > 0.1f ? " • " + Mathf.RoundToInt(storyDwell / 3f * 100f) + "%" : "")
                    : "Cap.5 — Investigação concluída";
            case 5:
                return step == 0
                    ? "Cap.6 — Pegue a carga na fazenda " + Dist(p, Fazenda)
                    : "Cap.6 — Leve ao distrito industrial " + Dist(p, Industrial) +
                      " • carga " + Mathf.RoundToInt(integrity) + "%";
            case 6:
                if (step == 0) return "Cap.7 — Largada da corrida na orla " + Dist(p, Corrida[0]);
                if (step < Corrida.Length)
                    return "Cap.7 — Checkpoint " + step + "/" + (Corrida.Length - 1) + " " +
                           Dist(p, Corrida[step]) + " • " + Clock(chapterTimer);
                return "Cap.7 — Corrida concluída";
            case 7:
                return step == 0
                    ? "Cap.8 — Pegue o pacote no galpão " + Dist(p, Galpao)
                    : "Cap.8 — Delegacia $1.500 " + Dist(p, Delegacia) + " ou Vetor $3.000 " + Dist(p, Contato);
            default:
                return "Explore Frontier County — trabalhos e eventos ativos";
        }
    }

    // ================= EMPREGOS REPETÍVEIS =================

    void TickJob(float dt)
    {
        Vector3 p = Pos;
        if (job == Job.None)
        {
            if (evt != Evt.None || TimedStep) { jobAcceptDwell = 0f; return; }
            bool nearAny = false;
            for (int i = 0; i < 3; i++)
            {
                if (jobCooldown[i] > 0f) continue;
                float d = Vector3.Distance(p, JobSpots[i]);
                if (d < 7f && jobHintShown != i && jobHintTimer <= 0f)
                {
                    jobHintShown = i; jobHintTimer = 20f;
                    ShowDialogue("Trabalho: " + JobNames[i] + " — fique no marcador verde para aceitar.", 4f);
                }
                if (d < 3.4f)
                {
                    nearAny = true;
                    jobAcceptDwell += dt;
                    if (jobAcceptDwell >= 1.2f) { StartJob((Job)(i + 1)); break; }
                }
            }
            if (!nearAny) jobAcceptDwell = 0f;
            return;
        }

        if (TimedStep) return; // emprego pausa durante capítulo cronometrado
        jobTimer -= dt;
        if (Input.GetKeyDown(KeyCode.X)) { EndJob(false, "Trabalho cancelado. Sem multa — acontece."); return; }
        if (jobTimer <= 0f) { EndJob(false, "O cliente desistiu da espera. Trabalho encerrado, sem punição."); return; }

        switch (job)
        {
            case Job.Entregador:
                if (Near(p, jobTarget, 4f))
                    EndJob(true, "Entrega feita! O cliente deixou gorjeta e um \"valeu, Rafa!\".");
                break;
            case Job.Taxi:
                if (jobStep == 0)
                {
                    if (passenger) passenger.transform.position = jobTarget;
                    if (Near(p, jobTarget, 4f))
                    {
                        jobDwell += dt;
                        if (jobDwell >= 1f)
                        {
                            jobDwell = 0f; jobStep = 1;
                            jobTarget = pendingTaxiDest;
                            if (passenger) passenger.SetActive(false);
                            ShowDialogue("Passageiro: \"Obrigado! Me leva até o ponto marcado, por favor.\"");
                            RefreshObjective();
                        }
                    }
                    else jobDwell = Mathf.Max(0f, jobDwell - dt);
                }
                else if (Near(p, jobTarget, 4.5f))
                {
                    if (passenger)
                    {
                        passenger.SetActive(true);
                        passenger.transform.position = jobTarget + Vector3.right * 1.5f;
                        propLinger = 6f;
                    }
                    EndJob(true, "Passageiro: \"Viagem ótima! Cinco estrelas pra você.\"");
                }
                break;
            case Job.Mecanico:
                if (Near(p, jobTarget, 4f))
                {
                    jobDwell += dt;
                    if (jobDwell >= 5f)
                        EndJob(true, "Trator roncando de novo! Seu Otávio paga na hora, como sempre.");
                }
                else jobDwell = Mathf.Max(0f, jobDwell - dt);
                break;
        }
    }

    void StartJob(Job kind)
    {
        job = kind; jobStep = 0; jobDwell = 0f; jobTimer = 360f;
        Vector3 p = Pos;
        switch (kind)
        {
            case Job.Entregador:
                jobTarget = Casas[Random.Range(0, Casas.Length)];
                jobPayBase = 320f + Vector3.Distance(p, jobTarget) * 1.2f;
                ShowDialogue("Dona Cida: \"Encomenda a bordo! Casa marcada no subúrbio. (X cancela)\"");
                break;
            case Job.Taxi:
                jobTarget = PontosTaxi[Random.Range(0, PontosTaxi.Length)];
                Vector3 dest = jobTarget;
                for (int t = 0; t < 8 && Vector3.Distance(dest, jobTarget) < 60f; t++)
                    dest = PontosTaxi[Random.Range(0, PontosTaxi.Length)];
                jobPayBase = 380f + Vector3.Distance(jobTarget, dest) * 1.5f +
                    Mathf.Min(150f, Vector3.Distance(p, jobTarget) * 0.5f);
                if (passenger) { passenger.SetActive(true); passenger.transform.position = jobTarget; }
                // destino guardado e revelado no embarque
                pendingTaxiDest = dest;
                ShowDialogue("Central de táxi: \"Passageiro esperando no ponto marcado. (X cancela)\"");
                break;
            case Job.Mecanico:
                jobTarget = PontosRurais[Random.Range(0, PontosRurais.Length)];
                jobPayBase = 520f;
                ShowDialogue("Seu Otávio: \"Trator quebrou no campo. Fica junto dele pra consertar. (X cancela)\"");
                break;
        }
        ShowBanner("TRABALHO ACEITO — " + JobNames[(int)kind - 1].ToUpper());
        RefreshObjective();
    }

    Vector3 pendingTaxiDest;

    static readonly string[] JobFlavour =
    {
        "", "", " Frontier County reconhece quem trabalha bem.",
        " O rádio local cita seu nome, Rafa.", " Mais um dia honesto na estrada.",
    };

    void EndJob(bool paid, string dialogue)
    {
        int idx = (int)job - 1;
        if (paid)
        {
            int pay = Mathf.RoundToInt(jobPayBase / 10f) * 10;
            G.AddMoney(pay); // salva
            ShowBanner(JobNames[idx].ToUpper() + "  +$ " + pay.ToString("N0"));
            jobCooldown[idx] = idx == 0 ? 45f : idx == 1 ? 60f : 75f;
        }
        else jobCooldown[idx] = 15f;
        if (job == Job.Taxi && jobStep == 0 && passenger) passenger.SetActive(false);
        job = Job.None; jobStep = 0; jobDwell = 0f;
        ShowDialogue(paid ? dialogue + JobFlavour[Random.Range(0, JobFlavour.Length)] : dialogue);
        G.Save();
        RefreshObjective();
    }

    string JobObjective()
    {
        Vector3 p = Pos;
        switch (job)
        {
            case Job.Entregador: return "Entregador — entregue na casa " + Dist(p, jobTarget);
            case Job.Taxi:
                return jobStep == 0
                    ? "Táxi — busque o passageiro " + Dist(p, jobTarget)
                    : "Táxi — leve o passageiro " + Dist(p, pendingTaxiDest);
            case Job.Mecanico:
                return "Mecânico — conserte o trator " + Dist(p, jobTarget) +
                       (jobDwell > 0.1f ? " • " + Mathf.RoundToInt(jobDwell / 5f * 100f) + "%" : "");
            default: return "";
        }
    }

    // ================= EVENTOS ALEATÓRIOS =================

    void TickEvent(float dt)
    {
        Vector3 p = Pos;

        // Animal enxotado fugindo (animação simples, sem custo).
        if (fleeTimer > 0f && evtAnimal != null && evtAnimal.activeSelf)
        {
            fleeTimer -= dt;
            evtAnimal.transform.position += evtAnimal.transform.forward * 7f * dt;
            if (fleeTimer <= 0f) evtAnimal.SetActive(false);
        }

        if (evt == Evt.None)
        {
            if (TimedStep) return;
            nextEventIn -= dt;
            if (nextEventIn <= 0f)
            {
                // Sob perseguição pesada ninguém pede ajuda: adia o evento.
                if (G.wanted >= 3) nextEventIn = 15f;
                else SpawnEvent();
            }
            return;
        }
        if (TimedStep) return; // evento pausa durante capítulo cronometrado

        evtTimer -= dt;
        if (evtTimer <= 0f)
        {
            EndEvent(false, "O momento passou. Frontier County segue seu ritmo.");
            return;
        }

        switch (evt)
        {
            case Evt.CarroQuebrado:
                if (Near(p, evtTarget, 4.5f))
                {
                    evtDwell += dt;
                    if (evtDwell >= 4f)
                        EndEvent(true, "Motorista: \"Pegou! Você salvou meu dia, amigo.\"");
                }
                else evtDwell = Mathf.Max(0f, evtDwell - dt);
                break;
            case Evt.Animal:
                if (Near(p, evtTarget, 7f) && speedSmooth < 10f)
                {
                    evtDwell += dt;
                    if (evtDwell >= 3f)
                    {
                        if (evtAnimal)
                        {
                            Vector3 away = evtAnimal.transform.position - p; away.y = 0f;
                            if (away.sqrMagnitude > 0.1f)
                                evtAnimal.transform.rotation = Quaternion.LookRotation(away.normalized);
                        }
                        fleeTimer = 4f;
                        EndEvent(true, "O bicho voltou pro pasto. Estrada livre de novo.");
                    }
                }
                else evtDwell = Mathf.Max(0f, evtDwell - dt);
                break;
            case Evt.Carona:
                if (evtStep == 0)
                {
                    if (Near(p, evtTarget, 4f))
                    {
                        evtDwell += dt;
                        if (evtDwell >= 1f)
                        {
                            evtDwell = 0f; evtStep = 1;
                            if (evtPerson) evtPerson.SetActive(false);
                            ShowDialogue("Caroneira: \"Valeu demais! É logo ali no ponto marcado.\"");
                            RefreshObjective();
                        }
                    }
                    else evtDwell = Mathf.Max(0f, evtDwell - dt);
                }
                else if (Near(p, evtDest, 4.5f))
                {
                    if (evtPerson)
                    {
                        evtPerson.SetActive(true);
                        evtPerson.transform.position = evtDest + Vector3.right * 1.5f;
                        propLinger = 6f;
                    }
                    EndEvent(true, "Caroneira: \"Cheguei! Que Frontier County te pague em dobro.\"");
                }
                break;
            case Evt.Pacote:
                if (evtPackage) evtPackage.transform.Rotate(0f, 120f * dt, 0f);
                if (Near(p, evtTarget, 2.8f))
                    EndEvent(true, "Pacote perdido devolvido ao dono — recompensa paga na hora.");
                break;
            case Evt.Caixa:
                if (Near(p, evtTarget, 4f) && speedSmooth < 8f)
                {
                    evtDwell += dt;
                    if (evtDwell >= 3f)
                        EndEvent(true, "Caixa retirada da pista. Quem passa buzina em agradecimento.");
                }
                else evtDwell = Mathf.Max(0f, evtDwell - dt);
                break;
        }
    }

    void SpawnEvent()
    {
        Vector3 p = Pos;
        // Ponto de estrada a uma distância útil (35–110 m), sorteado entre
        // os elegíveis (antes era sempre o mais próximo: previsível).
        var spots = new System.Collections.Generic.List<Vector3>();
        for (int i = 0; i < Estradas.Length; i++)
        {
            float d = Vector3.Distance(p, Estradas[i]);
            if (d >= 35f && d <= 110f) spots.Add(Estradas[i]);
        }
        if (spots.Count == 0) { nextEventIn = 20f; return; }
        Vector3 spot = spots[Random.Range(0, spots.Count)];

        // Contexto: chuva/noite/região mudam o sorteio.
        bool night = G.timeOfDay < 6f || G.timeOfDay > 19f;
        var pool = new System.Collections.Generic.List<Evt>
            { Evt.CarroQuebrado, Evt.Animal, Evt.Carona, Evt.Pacote };
        if (G.raining) { pool.Add(Evt.Carona); pool.Add(Evt.CarroQuebrado); }
        if (night) pool.Add(Evt.Pacote);
        if (p.z > 170f) { pool.Add(Evt.Animal); pool.Add(Evt.Animal); }
        if (p.z < 0f) pool.Add(Evt.Pacote);
        if (night || G.raining) pool.Add(Evt.Caixa);      // visibilidade ruim
        if (spot.x > 100f) pool.Add(Evt.Caixa);           // carga industrial

        evt = pool[Random.Range(0, pool.Count)];
        evtStep = 0; evtDwell = 0f; evtTarget = spot;
        switch (evt)
        {
            case Evt.CarroQuebrado:
                evtTimer = 100f; evtReward = 300f;
                if (evtCar) { evtCar.SetActive(true); evtCar.transform.position = spot; }
                if (evtPerson) { evtPerson.SetActive(true); evtPerson.transform.position = spot + new Vector3(2f, 0f, 0f); }
                ShowDialogue("Alguém acena ao lado de um carro parado. Fique junto para ajudar.");
                break;
            case Evt.Animal:
                evtTimer = 90f; evtReward = 150f;
                if (evtAnimal) { evtAnimal.SetActive(true); evtAnimal.transform.position = spot; }
                ShowDialogue("Um animal bloqueia a estrada! Aproxime-se devagar para enxotá-lo.");
                break;
            case Evt.Carona:
                evtTimer = 150f; evtReward = 280f;
                evtDest = spot;
                for (int t = 0; t < 10 && Vector3.Distance(evtDest, spot) < 70f; t++)
                    evtDest = Estradas[Random.Range(0, Estradas.Length)];
                if (evtPerson) { evtPerson.SetActive(true); evtPerson.transform.position = spot; }
                ShowDialogue(G.raining
                    ? "Na chuva, alguém pede carona na beira da estrada."
                    : "Uma pessoa pede carona na beira da estrada.");
                break;
            case Evt.Pacote:
                evtTimer = 120f; evtReward = Random.Range(4, 11) * 50f; // $200–$500
                if (evtPackage) { evtPackage.SetActive(true); evtPackage.transform.position = spot + Vector3.up * 0.6f; }
                ShowDialogue("Dizem que um pacote perdido foi visto " + RegionName(spot) + ". Olho vivo!");
                break;
            case Evt.Caixa:
                evtTimer = 90f; evtReward = 200f;
                if (evtPackage) { evtPackage.SetActive(true); evtPackage.transform.position = spot + Vector3.up * 0.45f; }
                ShowDialogue("Uma caixa caiu de um caminhão e bloqueia a pista " + RegionName(spot) +
                             ". Pare junto dela para retirar.");
                break;
        }
        // Contexto paga mais: ajudar na chuva ou de noite vale +25%.
        if (G.raining || night) evtReward = Mathf.Round(evtReward * 1.25f / 10f) * 10f;
        RefreshObjective();
    }

    void EndEvent(bool paid, string dialogue)
    {
        if (paid)
        {
            G.AddMoney(Mathf.RoundToInt(evtReward)); // salva
            ShowBanner("EVENTO  +$ " + Mathf.RoundToInt(evtReward).ToString("N0"));
        }
        if (evtCar) evtCar.SetActive(false);
        if (evtPackage) evtPackage.SetActive(false);
        if (evtAnimal && fleeTimer <= 0f) evtAnimal.SetActive(false);
        if (evtPerson && propLinger <= 0f) evtPerson.SetActive(false);
        evt = Evt.None; evtStep = 0; evtDwell = 0f;
        nextEventIn = Random.Range(60f, 120f);
        ShowDialogue(paid ? dialogue + JobFlavour[Random.Range(0, JobFlavour.Length)] : dialogue);
        G.Save();
        RefreshObjective();
    }

    string EventObjective()
    {
        Vector3 p = Pos;
        string t = " • " + Clock(evtTimer);
        switch (evt)
        {
            case Evt.CarroQuebrado:
                return "Evento — ajude o motorista " + Dist(p, evtTarget) + t +
                       (evtDwell > 0.1f ? " • " + Mathf.RoundToInt(evtDwell / 4f * 100f) + "%" : "");
            case Evt.Animal:
                return "Evento — enxote o animal da estrada " + Dist(p, evtTarget) + t;
            case Evt.Carona:
                return evtStep == 0
                    ? "Evento — pegue a caroneira " + Dist(p, evtTarget) + t
                    : "Evento — deixe a caroneira " + Dist(p, evtDest) + t;
            case Evt.Pacote:
                return "Evento — ache o pacote perdido " + Dist(p, evtTarget) + t;
            case Evt.Caixa:
                return "Evento — retire a caixa da pista " + Dist(p, evtTarget) + t +
                       (evtDwell > 0.1f ? " • " + Mathf.RoundToInt(evtDwell / 3f * 100f) + "%" : "");
            default: return "";
        }
    }

    // ================= OBJETIVO / MARCADORES =================

    void RefreshObjective()
    {
        if (G == null) return;
        string text;
        if (TimedStep) text = StoryObjective();          // timer manda
        else if (evt != Evt.None) text = EventObjective();
        else if (job != Job.None) text = JobObjective();
        else text = StoryObjective();
        G.SetObjective(text);
    }

    void UpdateMarkers(float dt)
    {
        float spin = 90f * dt;
        Vector3? storyPos = null;
        switch (G.missionStage)
        {
            case 3: storyPos = step == 0 ? Posto : CasaSuburbio; break;
            case 4: if (step < Pistas.Length) storyPos = Pistas[step]; break;
            case 5: storyPos = step == 0 ? Fazenda : Industrial; break;
            case 6: if (step < Corrida.Length) storyPos = Corrida[step]; break;
            case 7: if (step == 0) storyPos = Galpao; break;
        }
        Place(storyMarker, storyPos, spin);

        bool choice = G.missionStage == 7 && step == 1;
        Place(choicePolice, choice ? Delegacia : (Vector3?)null, -spin);
        Place(choiceContact, choice ? Contato : (Vector3?)null, spin);

        for (int i = 0; i < 3; i++)
        {
            bool show = job == Job.None && jobCooldown[i] <= 0f;
            Place(jobMarkers[i], show ? JobSpots[i] : (Vector3?)null, spin * 0.7f);
        }

        Vector3? evPos = null;
        if (evt != Evt.None)
            evPos = (evt == Evt.Carona && evtStep == 1) ? evtDest : evtTarget;
        Place(eventMarker, evPos, -spin);
    }

    void Place(GameObject marker, Vector3? pos, float spin)
    {
        if (marker == null) return;
        if (pos == null) { if (marker.activeSelf) marker.SetActive(false); return; }
        if (!marker.activeSelf) marker.SetActive(true);
        marker.transform.position = pos.Value + Vector3.up * 1.6f;
        marker.transform.Rotate(0f, spin, 0f);
        float s = 1f + Mathf.Sin(Time.time * 3f) * 0.06f;
        marker.transform.localScale = new Vector3(2.4f * s, 1.6f, 2.4f * s);
    }

    void HideAllMarkers()
    {
        Place(storyMarker, null, 0f);
        Place(choicePolice, null, 0f);
        Place(choiceContact, null, 0f);
        Place(eventMarker, null, 0f);
        for (int i = 0; i < 3; i++) Place(jobMarkers[i], null, 0f);
    }

    // ================= CONSTRUÇÃO (UI + props) =================

    void BuildAll()
    {
        BuildUi();
        storyMarker = MakeMarker("StoryMarker", new Color(1f, 0.75f, 0.15f, 0.55f));   // dourado
        choicePolice = MakeMarker("ChoicePolice", new Color(0.25f, 0.55f, 1f, 0.6f)); // azul
        choiceContact = MakeMarker("ChoiceContact", new Color(1f, 0.25f, 0.2f, 0.6f));// vermelho
        eventMarker = MakeMarker("EventMarker", new Color(0.2f, 0.95f, 0.9f, 0.55f));// ciano
        for (int i = 0; i < 3; i++)
            jobMarkers[i] = MakeMarker("JobMarker" + i, new Color(0.35f, 0.95f, 0.4f, 0.5f)); // verde

        passenger = MakePerson("TaxiPassenger", new Color(0.85f, 0.45f, 0.15f));
        evtPerson = MakePerson("EventPerson", new Color(0.3f, 0.6f, 0.9f));
        evtCar = MakeCar("BrokenCar", new Color(0.55f, 0.2f, 0.2f));
        evtAnimal = MakeAnimal("RoadAnimal");
        evtPackage = MakePackage("LostPackage");
        passenger.SetActive(false); evtPerson.SetActive(false);
        evtCar.SetActive(false); evtAnimal.SetActive(false); evtPackage.SetActive(false);
        HideAllMarkers();
    }

    void BuildUi()
    {
        var canvasGo = new GameObject("FrontierStoryCanvas");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 30;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        uiRoot = canvasGo;

        // Banner de capítulo: topo-centro, abaixo do objetivo do HUD.
        bannerPanel = MakePanel(canvasGo.transform, new Vector2(0.5f, 1f),
            new Vector2(0f, -122f), new Vector2(980f, 58f), new Color(0f, 0f, 0f, 0.55f));
        bannerText = MakeText(bannerPanel.transform, 34, TextAnchor.MiddleCenter);
        bannerPanel.SetActive(false);

        // Caixa de diálogo: base-centro, entre minimapa e pedais.
        dialoguePanel = MakePanel(canvasGo.transform, new Vector2(0.5f, 0f),
            new Vector2(0f, 66f), new Vector2(780f, 88f), new Color(0f, 0f, 0f, 0.62f));
        dialogueText = MakeText(dialoguePanel.transform, 26, TextAnchor.MiddleCenter);
        dialoguePanel.SetActive(false);
    }

    GameObject MakePanel(Transform parent, Vector2 anchor, Vector2 pos, Vector2 size, Color c)
    {
        var go = new GameObject("Panel");
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = c; img.raycastTarget = false;
        var r = go.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = anchor;
        r.anchoredPosition = pos; r.sizeDelta = size;
        return go;
    }

    Text MakeText(Transform parent, int size, TextAnchor align)
    {
        var go = new GameObject("Text");
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = size; t.color = Color.white; t.alignment = align;
        t.raycastTarget = false;
        var r = t.rectTransform;
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = new Vector2(18f, 6f); r.offsetMax = new Vector2(-18f, -6f);
        var sh = go.AddComponent<Shadow>();
        sh.effectColor = new Color(0f, 0f, 0f, 0.8f);
        return t;
    }

    void ShowBanner(string text, float seconds = 4f)
    {
        if (bannerText == null) return;
        bannerText.text = text;
        bannerPanel.SetActive(true);
        bannerTimer = seconds;
    }

    void ShowDialogue(string text, float seconds = 6f)
    {
        if (dialogueText == null) return;
        dialogueText.text = text;
        dialoguePanel.SetActive(true);
        dialogueTimer = seconds;
    }

    // ---------- Materiais / primitivas (URP Lit, sem colliders) ----------

    static Material Mat(Color c, bool transparent = false)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(shader);
        m.SetColor("_BaseColor", c);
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

    GameObject MakeMarker(string name, Color c)
    {
        var m = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        m.name = name;
        m.transform.SetParent(transform, false);
        m.transform.localScale = new Vector3(2.4f, 1.6f, 2.4f);
        m.GetComponent<MeshRenderer>().sharedMaterial = Mat(c, true);
        Destroy(m.GetComponent<Collider>());
        return m;
    }

    GameObject Part(GameObject parent, PrimitiveType type, Vector3 pos, Vector3 scale, Color c)
    {
        var g = GameObject.CreatePrimitive(type);
        g.transform.SetParent(parent.transform, false);
        g.transform.localPosition = pos;
        g.transform.localScale = scale;
        g.GetComponent<MeshRenderer>().sharedMaterial = Mat(c);
        Destroy(g.GetComponent<Collider>());
        return g;
    }

    GameObject MakePerson(string name, Color shirt)
    {
        var root = new GameObject(name);
        root.transform.SetParent(transform, false);
        Part(root, PrimitiveType.Capsule, new Vector3(0f, 0.95f, 0f),
            new Vector3(0.52f, 0.62f, 0.36f), shirt);
        Part(root, PrimitiveType.Sphere, new Vector3(0f, 1.72f, 0f),
            Vector3.one * 0.34f, new Color(0.85f, 0.65f, 0.5f));
        Part(root, PrimitiveType.Cube, new Vector3(-0.14f, 0.32f, 0f),
            new Vector3(0.18f, 0.64f, 0.2f), new Color(0.2f, 0.22f, 0.3f));
        Part(root, PrimitiveType.Cube, new Vector3(0.14f, 0.32f, 0f),
            new Vector3(0.18f, 0.64f, 0.2f), new Color(0.2f, 0.22f, 0.3f));
        return root;
    }

    GameObject MakeCar(string name, Color body)
    {
        var root = new GameObject(name);
        root.transform.SetParent(transform, false);
        Part(root, PrimitiveType.Cube, new Vector3(0f, 0.55f, 0f),
            new Vector3(1.8f, 0.6f, 4.2f), body);
        Part(root, PrimitiveType.Cube, new Vector3(0f, 1.05f, -0.2f),
            new Vector3(1.6f, 0.55f, 2.1f), new Color(0.12f, 0.14f, 0.18f));
        // Capô aberto: sinal visual de carro quebrado.
        var hood = Part(root, PrimitiveType.Cube, new Vector3(0f, 1.0f, 1.9f),
            new Vector3(1.6f, 0.08f, 1.1f), body);
        hood.transform.localRotation = Quaternion.Euler(-38f, 0f, 0f);
        var wheel = new Color(0.08f, 0.08f, 0.08f);
        Part(root, PrimitiveType.Cylinder, new Vector3(-0.85f, 0.35f, 1.35f),
            new Vector3(0.7f, 0.25f, 0.7f), wheel).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        Part(root, PrimitiveType.Cylinder, new Vector3(0.85f, 0.35f, 1.35f),
            new Vector3(0.7f, 0.25f, 0.7f), wheel).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        Part(root, PrimitiveType.Cylinder, new Vector3(-0.85f, 0.35f, -1.35f),
            new Vector3(0.7f, 0.25f, 0.7f), wheel).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        Part(root, PrimitiveType.Cylinder, new Vector3(0.85f, 0.35f, -1.35f),
            new Vector3(0.7f, 0.25f, 0.7f), wheel).transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
        return root;
    }

    GameObject MakeAnimal(string name)
    {
        var root = new GameObject(name);
        root.transform.SetParent(transform, false);
        var hide = new Color(0.5f, 0.38f, 0.26f);
        Part(root, PrimitiveType.Cube, new Vector3(0f, 0.85f, 0f),
            new Vector3(0.65f, 0.7f, 1.5f), hide);
        Part(root, PrimitiveType.Cube, new Vector3(0f, 1.25f, 0.95f),
            new Vector3(0.38f, 0.42f, 0.55f), hide);
        for (int i = 0; i < 4; i++)
            Part(root, PrimitiveType.Cube,
                new Vector3(i % 2 == 0 ? -0.22f : 0.22f, 0.3f, i < 2 ? 0.55f : -0.55f),
                new Vector3(0.16f, 0.6f, 0.16f), hide);
        return root;
    }

    GameObject MakePackage(string name)
    {
        var root = new GameObject(name);
        root.transform.SetParent(transform, false);
        Part(root, PrimitiveType.Cube, Vector3.zero, Vector3.one * 0.7f,
            new Color(0.75f, 0.58f, 0.35f));
        Part(root, PrimitiveType.Cube, Vector3.zero, new Vector3(0.74f, 0.16f, 0.74f),
            new Color(1f, 0.8f, 0.2f));
        return root;
    }

    // ---------- Utilidades ----------

    static string RegionName(Vector3 v)
    {
        if (v.z < 0f) return "na orla";
        if (v.z > 170f) return "na estrada do interior";
        if (v.x > 100f) return "no distrito industrial";
        if (v.x < -50f) return "no subúrbio oeste";
        return "na metrópole";
    }

    static bool Near(Vector3 a, Vector3 b, float radius)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return dx * dx + dz * dz < radius * radius;
    }

    static string Dist(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return "• " + Mathf.RoundToInt(Mathf.Sqrt(dx * dx + dz * dz)) + "m";
    }

    static string Clock(float seconds)
    {
        int s = Mathf.Max(0, Mathf.CeilToInt(seconds));
        return (s / 60) + ":" + (s % 60).ToString("00");
    }
}
