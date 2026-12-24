using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// PROJECT FRONTIER — QA de runtime: captura de exceções, log em arquivo,
// watchdog de startup e modo seguro pós-crash.
//
// Motivação: a v1.0.0 fechava sozinha ao abrir no Galaxy S20 FE, sem deixar
// rastro. Este sistema existe para que NENHUMA abertura futura seja um crash
// silencioso: ele se instala antes da cena carregar, registra marcos de
// startup, persiste contadores em PlayerPrefs (sobrevivem ao crash) e, se a
// abertura falhar repetidamente, entra em modo seguro (resolução baixa, sem
// sombras) avisando o jogador de forma discreta.
//
// CONTRATO DE DEFESA (este é o código mais defensivo do projeto):
//  - Instalador com try/catch total: se ele falhar, o jogo abre sem QA.
//  - Inicialização escalonada por frames (nada pesado no Awake).
//  - Nenhum Find/FindObjects no Awake/Start; contagens só por timer e só
//    com o overlay de diagnóstico aberto (tecla F10).
//  - Todo método público e todo callback têm try/catch: logar e seguir.
//  - Overlay e aviso com raycastTarget=false e CanvasGroup sem raycast:
//    nunca bloqueiam toque no menu/HUD.
//  - Handler de log é thread-safe (logMessageReceivedThreaded + fila com
//    lock) e nunca chama API da Unity fora da main thread.
//
// Teclas: F10 = overlay de diagnóstico, F9 = copiar resumo (clipboard).
//
// AUDITORIA 2026-12-23: (1) boot OK também confirma por janela de startup
// limpa (25 s com FrontierGame e sem exceções) — se a referência do menu
// quebrar um dia, o jogador não fica preso em modo seguro eterno por um
// marco que nunca fecha; (2) flush do log em erro é limitado (antes cada
// exceção fazia Flush em disco: spam de exceção = jank de IO); (3) stack
// trace é cortado antes de formatar; (4) overlay F10 reconstrói o texto
// 2x/s (antes: StringBuilder novo todo frame) e as contagens pesadas
// rodam uma por vez, em rodízio; (5) lowMemory repetido entra em modo
// seguro; (6) resumo inclui bateria/refresh/memória/preset/clima.
// Log: <persistentDataPath>/frontier_qa.log (rotação em 256 KB, mantém
// frontier_qa.old.log). Resumo copiável também via FrontierQa.CopySummary().
[DefaultExecutionOrder(-1000)]
public class FrontierQa : MonoBehaviour
{
    public static FrontierQa Instance { get; private set; }

    // Estado público (somente leitura) para outros sistemas/HUD.
    public bool SafeModeActive { get; private set; }
    public bool BootCompleted { get; private set; }
    public int FailedBoots { get; private set; }
    public int StartupErrorsThisSession { get; private set; }
    public int TotalErrorsThisSession { get; private set; }
    public string LogFilePath { get; private set; }

    // ---- Constantes / PlayerPrefs ----
    const string PrefPendingBoot   = "FrontierQa_PendingBoot";   // 1 = abertura não confirmou OK
    const string PrefFailedBoots   = "FrontierQa_FailedBoots";   // aberturas seguidas sem OK
    const string PrefStartupErrors = "FrontierQa_StartupErrors"; // erros na janela de startup (última sessão)
    const string PrefSafeMode      = "FrontierQa_SafeMode";      // 1 = próxima abertura em modo seguro
    const string PrefVersion       = "FrontierQa_Version";       // versão que gravou os contadores

    const int   FailedBootsForSafeMode = 2;    // 2 aberturas mortas seguidas => modo seguro
    const int   StartupErrorsForSafeMode = 3;  // 3 exceções na abertura => modo seguro ao vivo
    const float StartupWindowSeconds = 20f;    // janela considerada "abertura"
    const float MenuVisibleStableSeconds = 2f; // menu visível por X s => boot OK
    const float SafeRenderScale = 0.55f;
    const long  MaxLogBytes = 256 * 1024;
    const int   MaxQueuedLines = 500;
    const int   MaxLastErrors = 8;
    const int   MaxLineChars = 600;

    // ---- Marcos do watchdog ----
    // Ordem esperada: Instalador -> CenaCarregada -> PrimeiroFrame ->
    // FrontierGame -> MenuVisivel -> Jogar. Cada um guarda o tempo
    // (realtimeSinceStartup) em que foi atingido; -1 = ainda não.
    float tInstall = -1f, tScene = -1f, tFirstFrame = -1f;
    float tGame = -1f, tMenu = -1f, tPlay = -1f;
    string sceneName = "(nenhuma)";
    bool watchdogWarnedGame, watchdogWarnedMenu;

    // ---- Fila de log (thread-safe) ----
    readonly object queueLock = new object();
    readonly Queue<string> pendingLines = new Queue<string>();
    readonly Queue<int> pendingKinds = new Queue<int>(); // 0 info, 1 warn, 2 erro
    int droppedLines;

    readonly List<string> lastErrors = new List<string>();
    StreamWriter writer;
    bool logOpenTried;
    int stage;                 // inicialização escalonada
    int frameCount;
    float sessionStartRealtime;
    float menuVisibleSince = -1f;
    float nextWatchdogCheck;
    float nextSafeReassert;
    float nextFlush;
    int prefsSavesThisSession;
    bool subscribed;
    bool quittingClean;
    int lowMemoryCount;
    float lastErrorFlushRealtime = -10f;
    float nextOverlayTextAt;
    int countRotation;

    // ---- Overlay / aviso ----
    GameObject overlayRoot;
    Text overlayText;
    bool overlayVisible;
    GameObject noticeRoot;
    Text noticeText;
    float noticeHideAt = -1f;
    float fpsEma = 60f;
    float nextCountAt;
    int countObjects = -1, countRenderers = -1, countColliders = -1;
    UniversalRenderPipelineAsset urpCached;

    // ==================================================================
    // Instalação — antes da cena, para capturar até exceções de Awake
    // dos objetos da cena. Try/catch total: QA nunca derruba a abertura.
    // ==================================================================
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Install()
    {
        try
        {
            if (Instance != null) return;
            var go = new GameObject("FrontierQa");
            DontDestroyOnLoad(go);
            go.AddComponent<FrontierQa>();
        }
        catch (Exception e)
        {
            // Sem QA o jogo ainda abre. Debug.Log direto (sem arquivo ainda).
            try { Debug.LogWarning("FRONTIER_QA install falhou (seguindo sem QA): " + e.Message); }
            catch { /* nem logar deu: silêncio é melhor que crash */ }
        }
    }

    // Awake mínimo: só assinaturas e leitura de PlayerPrefs (barato).
    // Nenhum Find, nenhum IO de arquivo, nenhuma criação de UI aqui.
    void Awake()
    {
        try
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            sessionStartRealtime = Time.realtimeSinceStartup;
            tInstall = 0f;

            EvaluatePreviousBoot(); // decide modo seguro a partir do histórico

            Application.logMessageReceivedThreaded += OnLogThreaded;
            Application.lowMemory += OnLowMemory;
            SceneManager.sceneLoaded += OnSceneLoaded;
            subscribed = true;

            Enqueue(0, "FRONTIER_QA boot versao=" + Safe(() => Application.version) +
                       " unity=" + Safe(() => Application.unityVersion) +
                       " aparelho=" + Safe(() => SystemInfo.deviceModel) +
                       " gpu=" + Safe(() => SystemInfo.graphicsDeviceName) +
                       " failedBoots=" + FailedBoots +
                       " safeMode=" + SafeModeActive);
        }
        catch (Exception e)
        {
            try { Debug.LogWarning("FRONTIER_QA Awake falhou (seguindo): " + e.Message); } catch { }
        }
    }

    // Lê o rastro da sessão anterior. Se a abertura anterior não confirmou
    // "boot OK" (crash/kill antes do menu estável), conta como falha e já
    // marca ESTA abertura como pendente — se ela também morrer, o contador
    // sobe na próxima. Troca de versão zera o histórico (build nova merece
    // chance limpa; modo seguro de build velha não pune a nova).
    void EvaluatePreviousBoot()
    {
        try
        {
            string version = Application.version ?? "";
            string storedVersion = PlayerPrefs.GetString(PrefVersion, "");
            if (!string.Equals(storedVersion, version, StringComparison.Ordinal))
            {
                FailedBoots = 0;
                SafeModeActive = false;
                PlayerPrefs.SetString(PrefVersion, version);
                PlayerPrefs.SetInt(PrefFailedBoots, 0);
                PlayerPrefs.SetInt(PrefStartupErrors, 0);
                PlayerPrefs.SetInt(PrefSafeMode, 0);
            }
            else
            {
                FailedBoots = Mathf.Max(0, PlayerPrefs.GetInt(PrefFailedBoots, 0));
                int prevStartupErrors = PlayerPrefs.GetInt(PrefStartupErrors, 0);
                bool prevPending = PlayerPrefs.GetInt(PrefPendingBoot, 0) == 1;
                if (prevPending)
                {
                    FailedBoots++;
                    PlayerPrefs.SetInt(PrefFailedBoots, FailedBoots);
                }
                SafeModeActive = PlayerPrefs.GetInt(PrefSafeMode, 0) == 1
                                 || FailedBoots >= FailedBootsForSafeMode
                                 || prevStartupErrors >= StartupErrorsForSafeMode;
            }
            // Marca pendente JÁ e salva: é este Save que sobrevive ao crash.
            PlayerPrefs.SetInt(PrefPendingBoot, 1);
            PlayerPrefs.SetInt(PrefStartupErrors, 0);
            PlayerPrefs.Save();
        }
        catch (Exception e)
        {
            Enqueue(1, "FRONTIER_QA EvaluatePreviousBoot falhou: " + e.Message);
        }
    }

    // ==================================================================
    // Callbacks (nunca lançam)
    // ==================================================================
    void OnLogThreaded(string condition, string stackTrace, LogType type)
    {
        // Pode vir de outra thread: aqui SÓ formata e enfileira.
        try
        {
            if (type == LogType.Log) return; // info do jogo não vai p/ arquivo
            string msg = condition ?? "";
            if (msg.StartsWith("FRONTIER_QA", StringComparison.Ordinal)) return; // anti-recursão
            int kind = (type == LogType.Error || type == LogType.Exception ||
                        type == LogType.Assert) ? 2 : 1;
            string line = "[" + type + "] " + msg;
            if (kind == 2 && !string.IsNullOrEmpty(stackTrace))
            {
                // Corta ANTES de formatar: stack gigante em spam de exceção
                // alocava strings enormes na thread que logou.
                string raw = stackTrace.Length > 400
                    ? stackTrace.Substring(0, 400) : stackTrace;
                string st = raw.Replace("\r", " ").Replace("\n", " | ");
                line += " @ " + st;
            }
            Enqueue(kind, line);
        }
        catch { /* handler de log jamais pode lançar */ }
    }

    void OnLowMemory()
    {
        try
        {
            lowMemoryCount++;
            Enqueue(1, "FRONTIER_QA lowMemory do sistema x" + lowMemoryCount +
                       " (risco de kill pelo Android)");
            // Uma vez pode ser outro app; repetido durante a abertura é o
            // Android avisando que vai matar — modo seguro reduz o pico
            // de GPU/textura e dá chance de a próxima abertura sobreviver.
            if (lowMemoryCount >= 2 && !BootCompleted)
                EnterSafeModeLive("memória baixa repetida na abertura");
            else if (lowMemoryCount >= 2)
            {
                PlayerPrefs.SetInt(PrefSafeMode, 1);
                PlayerPrefs.Save();
            }
        }
        catch { }
    }

    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        try
        {
            if (tScene < 0f) tScene = Time.realtimeSinceStartup - sessionStartRealtime;
            sceneName = scene.name;
            Enqueue(0, "FRONTIER_QA marco cenaCarregada=" + scene.name +
                       " t=" + Fmt(tScene) + "s modo=" + mode);
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA OnSceneLoaded: " + e.Message); }
    }

    void OnApplicationPause(bool paused)
    {
        try { Enqueue(0, "FRONTIER_QA pause=" + paused + " t=" + Fmt(Elapsed()) + "s"); FlushLog(); }
        catch { }
    }

    void OnApplicationFocus(bool focused)
    {
        try { Enqueue(0, "FRONTIER_QA focus=" + focused + " t=" + Fmt(Elapsed()) + "s"); }
        catch { }
    }

    void OnApplicationQuit()
    {
        // Saída limpa não é crash: limpa o pendente para não contar falha.
        try
        {
            quittingClean = true;
            PlayerPrefs.SetInt(PrefPendingBoot, 0);
            PlayerPrefs.Save();
            Enqueue(0, "FRONTIER_QA quit limpo t=" + Fmt(Elapsed()) + "s bootOk=" + BootCompleted);
            DrainQueue(int.MaxValue);
            FlushLog();
        }
        catch { }
    }

    void OnDestroy()
    {
        try
        {
            if (subscribed)
            {
                Application.logMessageReceivedThreaded -= OnLogThreaded;
                Application.lowMemory -= OnLowMemory;
                SceneManager.sceneLoaded -= OnSceneLoaded;
                subscribed = false;
            }
            if (writer != null) { writer.Flush(); writer.Dispose(); writer = null; }
            if (Instance == this) Instance = null;
        }
        catch { }
    }

    // ==================================================================
    // Update: inicialização escalonada + watchdog por timer (sem Find)
    // ==================================================================
    void Update()
    {
        try
        {
            frameCount++;
            float dt = Time.unscaledDeltaTime;
            if (dt > 0.0001f) fpsEma = Mathf.Lerp(fpsEma, 1f / dt, 0.05f);

            if (tFirstFrame < 0f)
            {
                tFirstFrame = Elapsed();
                Enqueue(0, "FRONTIER_QA marco primeiroFrame t=" + Fmt(tFirstFrame) + "s");
            }

            // --- Escalonamento: um passo por frame, nenhum passo pesado ---
            if (stage == 0 && frameCount >= 1) { stage = 1; OpenLogFile(); }
            else if (stage == 1 && frameCount >= 3)
            {
                stage = 2;
                if (SafeModeActive) ApplySafeMode("historico de abertura");
            }
            else if (stage == 2 && frameCount >= 10)
            {
                stage = 3;
                if (SafeModeActive)
                    ShowNotice("Modo seguro ativado (aberturas anteriores falharam). " +
                               "Qualidade reduzida só nesta abertura; a próxima volta ao normal. " +
                               "F10 = diagnóstico, F9 = copiar resumo.", 12f);
            }

            DrainQueue(60); // orçamento por frame: log nunca trava o jogo

            float now = Time.realtimeSinceStartup;
            if (now >= nextWatchdogCheck)
            {
                nextWatchdogCheck = now + 0.5f;
                WatchdogTick();
            }
            if (SafeModeActive && now >= nextSafeReassert)
            {
                nextSafeReassert = now + 2f;
                ReassertSafeMode();
            }
            if (writer != null && now >= nextFlush)
            {
                nextFlush = now + 2f;
                FlushLog();
            }
            if (noticeRoot != null && noticeRoot.activeSelf &&
                noticeHideAt > 0f && now >= noticeHideAt)
                noticeRoot.SetActive(false);

            HandleKeys();
            if (overlayVisible) RefreshOverlay(now);
        }
        catch (Exception e)
        {
            // Update do QA nunca pode derrubar o frame do jogo.
            try { Enqueue(1, "FRONTIER_QA Update: " + e.Message); } catch { }
        }
    }

    // Marcos via referências estáticas baratas (FrontierGame.I / hud).
    // Nenhum Find: se o FrontierGame não existir, o marco simplesmente
    // não fecha e o watchdog avisa no tempo limite.
    void WatchdogTick()
    {
        try
        {
            float t = Elapsed();
            var game = FrontierGame.I;
            if (game != null && tGame < 0f)
            {
                tGame = t;
                Enqueue(0, "FRONTIER_QA marco frontierGame t=" + Fmt(t) + "s");
            }
            var hud = game != null ? game.hud : null;
            bool menuVisible = hud != null && hud.menuPanel != null &&
                               hud.menuPanel.activeInHierarchy;
            if (menuVisible && tMenu < 0f)
            {
                tMenu = t;
                menuVisibleSince = Time.realtimeSinceStartup;
                Enqueue(0, "FRONTIER_QA marco menuVisivel t=" + Fmt(t) + "s");
            }
            if (hud != null && hud.playing && tPlay < 0f)
            {
                tPlay = t;
                Enqueue(0, "FRONTIER_QA marco jogar t=" + Fmt(t) + "s");
                ConfirmBootOk("jogar");
            }
            // Boot OK: menu visível e estável por alguns segundos já prova
            // que a abertura sobreviveu (crash de abertura acontece antes).
            if (!BootCompleted && tMenu >= 0f && menuVisibleSince > 0f &&
                Time.realtimeSinceStartup - menuVisibleSince >= MenuVisibleStableSeconds)
                ConfirmBootOk("menu estavel");

            // Justiça do modo seguro: se a janela de startup passou limpa
            // (jogo existe, sem exceções), a abertura sobreviveu — mesmo
            // que a referência do menu tenha quebrado e o marco nunca
            // feche. Sem isto, um hud.menuPanel renomeado prenderia o
            // jogador em modo seguro para sempre.
            if (!BootCompleted && tGame >= 0f && t > StartupWindowSeconds + 5f
                && StartupErrorsThisSession < StartupErrorsForSafeMode)
                ConfirmBootOk("janela de startup limpa");

            // Avisos de marco atrasado (uma vez cada): sintoma clássico de
            // cena/script quebrado sem exceção — fica registrado no log.
            if (!watchdogWarnedGame && tGame < 0f && t > 10f)
            {
                watchdogWarnedGame = true;
                Enqueue(2, "FRONTIER_QA_WATCHDOG FrontierGame nao apareceu em 10s cena=" + sceneName);
                RememberError("Watchdog: FrontierGame ausente apos 10s");
            }
            if (!watchdogWarnedMenu && tMenu < 0f && t > 15f)
            {
                watchdogWarnedMenu = true;
                Enqueue(2, "FRONTIER_QA_WATCHDOG menu nao ficou visivel em 15s cena=" + sceneName +
                           " frontierGame=" + (tGame >= 0f));
                RememberError("Watchdog: menu nao visivel apos 15s");
                ShowNotice("A abertura demorou mais que o normal. F10 = diagnóstico, " +
                           "F9 = copiar resumo para enviar ao suporte.", 12f);
            }
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA WatchdogTick: " + e.Message); }
    }

    void ConfirmBootOk(string motivo)
    {
        try
        {
            if (BootCompleted) return;
            BootCompleted = true;
            PlayerPrefs.SetInt(PrefPendingBoot, 0);
            PlayerPrefs.SetInt(PrefFailedBoots, 0);
            // Modo seguro só desliga depois de um boot OK completo; a
            // PRÓXIMA abertura volta ao normal (esta segue reduzida).
            if (SafeModeActive) PlayerPrefs.SetInt(PrefSafeMode, 0);
            PlayerPrefs.Save();
            FailedBoots = 0;
            Enqueue(0, "FRONTIER_QA marco bootOk motivo=" + motivo +
                       " t=" + Fmt(Elapsed()) + "s safeMode=" + SafeModeActive);
            FlushLog();
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA ConfirmBootOk: " + e.Message); }
    }

    // Marco manual para outros sistemas (ex.: botão JOGAR, fim de loading).
    // Estático e defensivo: pode ser chamado mesmo se o QA não instalou.
    public static void MarkMilestone(string name)
    {
        try
        {
            if (Instance == null) return;
            Instance.Enqueue(0, "FRONTIER_QA marco manual=" + (name ?? "?") +
                                " t=" + Fmt(Instance.Elapsed()) + "s");
        }
        catch { }
    }

    // ==================================================================
    // Modo seguro
    // ==================================================================
    void EnterSafeModeLive(string motivo)
    {
        try
        {
            if (SafeModeActive) return;
            SafeModeActive = true;
            PlayerPrefs.SetInt(PrefSafeMode, 1);
            PlayerPrefs.Save();
            ApplySafeMode(motivo);
            ShowNotice("Modo seguro ativado (" + motivo + "). Qualidade reduzida " +
                       "para manter o jogo aberto. F10 = diagnóstico.", 12f);
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA EnterSafeModeLive: " + e.Message); }
    }

    // Saída manual do modo seguro (ex.: botão nas opções). O caminho
    // normal continua sendo automático: boot OK => próxima abertura
    // normal. Aqui só limpa o estado/prefs; quem restaura preset/escala
    // é o FrontierPerformance no próximo ajuste do jogador (F1-F5/G).
    public void ExitSafeMode()
    {
        try
        {
            if (!SafeModeActive) return;
            SafeModeActive = false;
            PlayerPrefs.SetInt(PrefSafeMode, 0);
            PlayerPrefs.Save();
            Enqueue(0, "FRONTIER_QA MODO_SEGURO desligado manualmente");
            ShowNotice("Modo seguro desligado. Ajuste a qualidade com F1-F5/G.", 6f);
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA ExitSafeMode: " + e.Message); }
    }

    void ApplySafeMode(string motivo)
    {
        try
        {
            Enqueue(1, "FRONTIER_QA MODO_SEGURO ativando motivo=" + motivo);
            var urp = ResolveUrp();
            if (urp != null)
            {
                urp.renderScale = SafeRenderScale;
                try { urp.shadowDistance = Mathf.Min(urp.shadowDistance, 30f); } catch { }
                try { urp.msaaSampleCount = 1; } catch { }
            }
            try { QualitySettings.shadows = UnityEngine.ShadowQuality.Disable; } catch { }
            try { QualitySettings.shadowDistance = 0f; } catch { }
            try { QualitySettings.lodBias = Mathf.Min(QualitySettings.lodBias, 0.8f); } catch { }
            try { QualitySettings.masterTextureLimit =
                      Mathf.Max(QualitySettings.masterTextureLimit, 1); } catch { }
            Light sun = null;
            try { if (FrontierGame.I != null) sun = FrontierGame.I.sun; } catch { }
            if (sun == null) { try { sun = RenderSettings.sun; } catch { } }
            if (sun != null) { try { sun.shadows = LightShadows.None; } catch { } }
            try { if (Application.targetFrameRate < 0 || Application.targetFrameRate > 30)
                      Application.targetFrameRate = 30; } catch { }
            Enqueue(1, "FRONTIER_QA MODO_SEGURO aplicado renderScale=" + SafeRenderScale +
                       " sombras=off fpsCap=30 urp=" + (urp != null));
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA ApplySafeMode: " + e.Message); }
    }

    // O FrontierPerformance (resolução dinâmica) pode tentar subir o
    // renderScale de volta; no modo seguro o QA tem precedência e
    // reafirma o teto a cada 2 s (barato, sem alocar).
    void ReassertSafeMode()
    {
        try
        {
            var urp = ResolveUrp();
            if (urp != null)
            {
                if (urp.renderScale > SafeRenderScale + 0.01f)
                    urp.renderScale = SafeRenderScale;
                if (urp.msaaSampleCount > 1) urp.msaaSampleCount = 1;
                if (urp.shadowDistance > 0.01f) urp.shadowDistance = 0f;
            }
            if (QualitySettings.shadows != UnityEngine.ShadowQuality.Disable)
                QualitySettings.shadows = UnityEngine.ShadowQuality.Disable;
            if (Application.targetFrameRate < 0 || Application.targetFrameRate > 30)
                Application.targetFrameRate = 30;
        }
        catch { /* reafirmar é best-effort */ }
    }

    UniversalRenderPipelineAsset ResolveUrp()
    {
        try
        {
            if (urpCached != null) return urpCached;
            urpCached = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urpCached == null)
                urpCached = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            return urpCached;
        }
        catch { return null; }
    }

    // ==================================================================
    // Log em arquivo com rotação
    // ==================================================================
    void OpenLogFile()
    {
        if (logOpenTried) return;
        logOpenTried = true;
        try
        {
            string dir = Application.persistentDataPath;
            LogFilePath = Path.Combine(dir, "frontier_qa.log");
            var info = new FileInfo(LogFilePath);
            if (info.Exists && info.Length > MaxLogBytes)
            {
                string old = Path.Combine(dir, "frontier_qa.old.log");
                try { if (File.Exists(old)) File.Delete(old); } catch { }
                try { File.Move(LogFilePath, old); } catch { }
            }
            writer = new StreamWriter(LogFilePath, true, Encoding.UTF8);
            writer.WriteLine("---- sessao " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                             " versao=" + Application.version +
                             " aparelho=" + SystemInfo.deviceModel + " ----");
            writer.Flush();
            DrainQueue(int.MaxValue);
        }
        catch (Exception e)
        {
            writer = null;
            try { Debug.LogWarning("FRONTIER_QA log em arquivo indisponivel: " + e.Message); }
            catch { }
        }
    }

    void Enqueue(int kind, string line)
    {
        try
        {
            if (line == null) line = "";
            if (line.Length > MaxLineChars) line = line.Substring(0, MaxLineChars) + "...";
            string stamped = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + line;
            lock (queueLock)
            {
                if (pendingLines.Count >= MaxQueuedLines) { droppedLines++; return; }
                pendingLines.Enqueue(stamped);
                pendingKinds.Enqueue(kind);
            }
        }
        catch { /* enfileirar nunca lança */ }
    }

    // Drena a fila na main thread: escreve no arquivo, conta erros de
    // startup (persistindo em PlayerPrefs) e alimenta "últimos erros".
    void DrainQueue(int budget)
    {
        try
        {
            int done = 0;
            while (done < budget)
            {
                string line; int kind;
                lock (queueLock)
                {
                    if (pendingLines.Count == 0) break;
                    line = pendingLines.Dequeue();
                    kind = pendingKinds.Dequeue();
                }
                done++;
                if (writer != null)
                {
                    try { writer.WriteLine(line); } catch { writer = null; }
                }
                if (kind == 2)
                {
                    TotalErrorsThisSession++;
                    RememberError(line);
                    if (!BootCompleted && Elapsed() <= StartupWindowSeconds)
                    {
                        StartupErrorsThisSession++;
                        PersistStartupErrors();
                        if (StartupErrorsThisSession >= StartupErrorsForSafeMode)
                            EnterSafeModeLive(StartupErrorsThisSession + " excecoes na abertura");
                    }
                    // Flush imediato nos primeiros erros (podem ser o
                    // último suspiro antes do crash); depois no máximo
                    // 1x/s — spam de exceção não pode virar jank de disco.
                    float nowRt = Time.realtimeSinceStartup;
                    if (TotalErrorsThisSession <= 3
                        || nowRt - lastErrorFlushRealtime > 1f)
                    {
                        lastErrorFlushRealtime = nowRt;
                        FlushLog();
                    }
                }
            }
            if (droppedLines > 0 && writer != null)
            {
                try { writer.WriteLine("[qa] linhas descartadas (fila cheia): " + droppedLines); }
                catch { writer = null; }
                droppedLines = 0;
            }
        }
        catch { /* drenar nunca lança */ }
    }

    void PersistStartupErrors()
    {
        try
        {
            PlayerPrefs.SetInt(PrefStartupErrors, StartupErrorsThisSession);
            // Save imediato só nas primeiras vezes (crash pode vir já);
            // depois limita para não martelar o disco em spam de exceção.
            if (prefsSavesThisSession < 5)
            {
                prefsSavesThisSession++;
                PlayerPrefs.Save();
            }
        }
        catch { }
    }

    void RememberError(string line)
    {
        try
        {
            string shortLine = line.Length > 220 ? line.Substring(0, 220) + "..." : line;
            if (lastErrors.Count > 0 && lastErrors[lastErrors.Count - 1] == shortLine) return;
            lastErrors.Add(shortLine);
            while (lastErrors.Count > MaxLastErrors) lastErrors.RemoveAt(0);
        }
        catch { }
    }

    void FlushLog()
    {
        try { if (writer != null) writer.Flush(); }
        catch { writer = null; }
    }

    // ==================================================================
    // Overlay de diagnóstico (F10) e aviso discreto — criados sob demanda,
    // nunca no Awake, e sempre sem bloquear toque.
    // ==================================================================
    void HandleKeys()
    {
        try
        {
            if (Input.GetKeyDown(KeyCode.F10)) ToggleOverlay();
            if (Input.GetKeyDown(KeyCode.F9)) CopySummaryToClipboard();
        }
        catch { }
    }

    public void ToggleOverlay()
    {
        try
        {
            overlayVisible = !overlayVisible;
            if (overlayVisible)
            {
                EnsureOverlay();
                nextCountAt = 0f; // força contagem imediata ao abrir
                if (overlayRoot != null) overlayRoot.SetActive(true);
            }
            else if (overlayRoot != null) overlayRoot.SetActive(false);
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA ToggleOverlay: " + e.Message); }
    }

    void EnsureOverlay()
    {
        if (overlayRoot != null) return;
        overlayRoot = BuildPanel("FrontierQaOverlay", 999,
            new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(8f, -8f),
            new Vector2(560f, 430f), new Color(0f, 0f, 0f, 0.72f), 15,
            TextAnchor.UpperLeft, out overlayText);
    }

    void ShowNotice(string message, float seconds)
    {
        try
        {
            if (noticeRoot == null)
                noticeRoot = BuildPanel("FrontierQaNotice", 998,
                    new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -10f),
                    new Vector2(640f, 64f), new Color(0.08f, 0.08f, 0.08f, 0.78f), 16,
                    TextAnchor.MiddleCenter, out noticeText);
            if (noticeRoot == null || noticeText == null) return;
            noticeText.text = message;
            noticeRoot.SetActive(true);
            noticeHideAt = Time.realtimeSinceStartup + seconds;
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA ShowNotice: " + e.Message); }
    }

    // Canvas próprio (ScreenSpaceOverlay) + fundo + texto. Tudo com
    // raycastTarget=false e CanvasGroup sem interação: toque atravessa.
    GameObject BuildPanel(string name, int sortingOrder, Vector2 anchorMin,
        Vector2 anchorMax, Vector2 anchoredPos, Vector2 size, Color bg,
        int fontSize, TextAnchor align, out Text text)
    {
        text = null;
        try
        {
            var root = new GameObject(name);
            DontDestroyOnLoad(root);
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            var group = root.AddComponent<CanvasGroup>();
            group.interactable = false;
            group.blocksRaycasts = false;

            var panel = new GameObject("Panel");
            panel.transform.SetParent(root.transform, false);
            var prt = panel.AddComponent<RectTransform>();
            prt.anchorMin = anchorMin;
            prt.anchorMax = anchorMax;
            prt.pivot = new Vector2(anchorMin.x, anchorMin.y);
            prt.anchoredPosition = anchoredPos;
            prt.sizeDelta = size;
            var img = panel.AddComponent<Image>();
            img.color = bg;
            img.raycastTarget = false;

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(panel.transform, false);
            var trt = textGo.AddComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(10f, 8f);
            trt.offsetMax = new Vector2(-10f, -8f);
            text = textGo.AddComponent<Text>();
            text.font = LoadFont();
            text.fontSize = fontSize;
            text.alignment = align;
            text.color = Color.white;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            root.SetActive(false);
            return root;
        }
        catch (Exception e)
        {
            Enqueue(1, "FRONTIER_QA BuildPanel " + name + ": " + e.Message);
            return null;
        }
    }

    static Font LoadFont()
    {
        try
        {
            var f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f != null) return f;
        }
        catch { }
        try { return Resources.GetBuiltinResource<Font>("Arial.ttf"); }
        catch { return null; }
    }

    void RefreshOverlay(float now)
    {
        try
        {
            if (overlayText == null) return;
            // Contagens pesadas só por timer, só com overlay aberto e UMA
            // por vez em rodízio (antes: 3 varreduras da cena no mesmo
            // frame a cada 2 s = hitch visível justamente no diagnóstico).
            if (now >= nextCountAt)
            {
                nextCountAt = now + 2f;
                countRotation = (countRotation + 1) % 3;
                try
                {
                    if (countRotation == 0)
                        countObjects = FindObjectsByType<Transform>(FindObjectsSortMode.None).Length;
                    else if (countRotation == 1)
                        countRenderers = FindObjectsByType<Renderer>(FindObjectsSortMode.None).Length;
                    else
                        countColliders = FindObjectsByType<Collider>(FindObjectsSortMode.None).Length;
                }
                catch { /* contagem é diagnóstico, nunca essencial */ }
            }
            // Texto 2x/s: reconstruir o resumo todo frame alocava
            // StringBuilder+strings a 60 Hz com o F10 aberto.
            if (now >= nextOverlayTextAt)
            {
                nextOverlayTextAt = now + 0.5f;
                overlayText.text = BuildSummary(forOverlay: true);
            }
        }
        catch { }
    }

    // ==================================================================
    // Resumo copiável (F9) — o que o jogador manda para o suporte
    // ==================================================================
    public static void CopySummary()
    {
        try { if (Instance != null) Instance.CopySummaryToClipboard(); } catch { }
    }

    public void CopySummaryToClipboard()
    {
        try
        {
            GUIUtility.systemCopyBuffer = BuildSummary(forOverlay: false);
            Enqueue(0, "FRONTIER_QA resumo copiado para a area de transferencia");
            ShowNotice("Resumo de diagnóstico copiado. Cole na conversa de suporte.", 4f);
        }
        catch (Exception e) { Enqueue(1, "FRONTIER_QA CopySummary: " + e.Message); }
    }

    public string BuildSummary(bool forOverlay)
    {
        var sb = new StringBuilder(1024);
        try
        {
            sb.AppendLine("PROJECT FRONTIER — diagnóstico QA");
            sb.AppendLine("versao=" + Safe(() => Application.version) +
                          " unity=" + Safe(() => Application.unityVersion) +
                          " plataforma=" + Safe(() => Application.platform.ToString()));
            sb.AppendLine("aparelho=" + Safe(() => SystemInfo.deviceModel) +
                          " so=" + Safe(() => SystemInfo.operatingSystem));
            sb.AppendLine("gpu=" + Safe(() => SystemInfo.graphicsDeviceName) +
                          " vramMB=" + Safe(() => SystemInfo.graphicsMemorySize.ToString()) +
                          " ramMB=" + Safe(() => SystemInfo.systemMemorySize.ToString()) +
                          " cpu=" + Safe(() => SystemInfo.processorType));
            sb.AppendLine("tela=" + Screen.width + "x" + Screen.height +
                          " fps=" + fpsEma.ToString("0") +
                          " alvoFps=" + Application.targetFrameRate);
            long mem = 0;
            try { mem = Profiler.GetTotalAllocatedMemoryLong(); } catch { }
            sb.AppendLine("memoriaAlocadaMB=" + (mem / (1024 * 1024)) +
                          " objetos=" + countObjects +
                          " renderers=" + countRenderers +
                          " colliders=" + countColliders);
            var urp = ResolveUrp();
            sb.AppendLine("modoSeguro=" + SafeModeActive +
                          " bootOk=" + BootCompleted +
                          " failedBoots=" + FailedBoots +
                          " errosStartup=" + StartupErrorsThisSession +
                          " errosTotal=" + TotalErrorsThisSession +
                          " renderScale=" + (urp != null ? urp.renderScale.ToString("0.00") : "?"));
            sb.AppendLine("marcos(s) cena=" + Fmt(tScene) + " frame=" + Fmt(tFirstFrame) +
                          " game=" + Fmt(tGame) + " menu=" + Fmt(tMenu) +
                          " jogar=" + Fmt(tPlay) + " cenaAtual=" + sceneName);
            sb.AppendLine("bateria=" + Safe(() =>
                              SystemInfo.batteryLevel >= 0f
                                  ? Mathf.RoundToInt(SystemInfo.batteryLevel * 100f) + "% "
                                    + SystemInfo.batteryStatus
                                  : "?") +
                          " refreshHz=" + Safe(() =>
                              Screen.currentResolution.refreshRateRatio.value.ToString("0")) +
                          " uptimeS=" + Elapsed().ToString("0") +
                          " lowMemory=" + lowMemoryCount +
                          " linhasDescartadas=" + droppedLines);
            long reserved = 0;
            try { reserved = Profiler.GetTotalReservedMemoryLong(); } catch { }
            sb.AppendLine("memoriaReservadaMB=" + (reserved / (1024 * 1024)) +
                          " gcMB=" + (GC.GetTotalMemory(false) / (1024 * 1024)));
            var perf = FrontierPerformance.Instance;
            if (perf != null)
                sb.AppendLine("preset=" + perf.PresetName +
                              " escala=" + perf.RenderScale.ToString("0.00") +
                              " piorFrameMs=" + perf.WorstFrameMs.ToString("0") +
                              " framesLentos=" + Mathf.RoundToInt(perf.SlowFrameRatio * 100f) + "%" +
                              " cull=" + perf.CulledCount +
                              " autoQualidade=" + perf.AutoQualityChanges);
            var wx = FrontierWeather.I;
            if (wx != null)
                sb.AppendLine("clima=" + wx.WeatherName +
                              " chuva=" + wx.RainIntensity.ToString("0.00") +
                              " vento=" + wx.WindStrength.ToString("0.00") +
                              " molhado=" + wx.Wetness.ToString("0.00") +
                              " tempC=" + wx.Temperature.ToString("0"));
            sb.AppendLine("log=" + (LogFilePath ?? "(indisponivel)"));
            if (lastErrors.Count == 0) sb.AppendLine("ultimosErros: nenhum");
            else
            {
                sb.AppendLine("ultimosErros:");
                int max = forOverlay ? 4 : lastErrors.Count;
                for (int i = Math.Max(0, lastErrors.Count - max); i < lastErrors.Count; i++)
                    sb.AppendLine(" - " + lastErrors[i]);
            }
            if (forOverlay) sb.AppendLine("[F10 fecha] [F9 copia resumo]");
        }
        catch (Exception e)
        {
            sb.AppendLine("(resumo parcial: " + e.Message + ")");
        }
        return sb.ToString();
    }

    // ==================================================================
    // Utilidades
    // ==================================================================
    float Elapsed() { return Time.realtimeSinceStartup - sessionStartRealtime; }
    static string Fmt(float t) { return t < 0f ? "-" : t.ToString("0.0"); }

    static string Safe(Func<string> f)
    {
        try { return f() ?? "?"; } catch { return "?"; }
    }
}
