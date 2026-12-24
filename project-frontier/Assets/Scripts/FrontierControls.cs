using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using System;
using System.Collections.Generic;

// ============================================================================
// PROJECT FRONTIER — CONTROLES: touch / mobilador / gamepad / teclado-mouse
// (DeX). Unity 6000.3 URP, Android (Galaxy S20 FE) + DeX. Input LEGADO apenas.
//
// AUTOINSTALAÇÃO: RuntimeInitializeOnLoadMethod(AfterSceneLoad), idempotente,
// DontDestroyOnLoad. Init leve (só lê PlayerPrefs e cria 1 texto indicador);
// aguarda FrontierGame.I / hud / player por polling espaçado. Tudo em
// try/catch: se algo falhar aqui, o jogo e o toque continuam (componente se
// desativa após erros repetidos). Nenhum elemento nosso tem raycast — nunca
// bloqueia menu nem toque. Quem só usa touch não percebe mudança de
// comportamento (dispositivo inicial = Touch, nada é escrito sem gamepad).
//
// ORDEM DE EXECUÇÃO [DefaultExecutionOrder(500)] — proposital:
//   TouchControls.Update() zera TouchInput.LookDelta todo frame e
//   PlayerController/EnterExitCar consomem Jump/Action no Update (ordem 0).
//   Rodando depois (500), nosso LookDelta sobrevive até o CameraRig
//   (LateUpdate) e Action/Jump valem no frame seguinte (1 frame de latência,
//   consistente). No FixedUpdate rodamos depois do CarController p/ aplicar
//   o freio de mão (ver abaixo).
//
// ARBITRAGEM (quem escreve em TouchInput):
//   * Só escrevemos com gamepad sendo o ÚLTIMO dispositivo usado E sem
//     nenhum toque na tela (Input.touchCount == 0) E sem WASD/setas seguidos
//     E com o jogo em partida (hud.playing). Fora disso, liberamos apenas os
//     campos que NÓS escrevemos (flags de posse) — nunca apagamos valor do
//     TouchControls.
//   * Troca de dispositivo é por EVENTO: toque (began/arrasto), tecla/mouse,
//     botão de gamepad ou analógico saindo da zona morta. Segurar o analógico
//     e tocar na tela => touch assume; p/ gamepad reassumir, aperte um botão,
//     re-empurre o analógico ou segure-o ativo por 0,6 s sem toque/teclado.
//   * SEM DOBRAR O ANALÓGICO ESQUERDO: "Horizontal"/"Vertical" do
//     InputManager já incluem o analógico esquerdo, e Player/Car somam eixo +
//     TouchInput. Por isso escrevemos só o RESÍDUO (desejado - eixo atual):
//     total = desejado, com nossa zona morta/re-escala. Se um dia os eixos
//     joystick saírem do InputManager, o resíduo vira o valor cheio e
//     continua funcionando. Idem direção/acelerador no carro (resíduo sobre
//     GetAxis, que é o que o CarController lê).
//   * FREIO DE MÃO: TouchInput.Handbrake existe mas ninguém lê (CarController
//     só lê Espaço). Escrevemos o campo E aplicamos o efeito: no FixedUpdate,
//     carro com playerDriving recebe brakeTorque traseiro cheio e torque
//     traseiro zerado enquanto Handbrake estiver ativo.
//   * PULO: o eixo "Jump" já mapeia o botão 3 do gamepad. NÃO escrevemos
//     JumpPressed p/ esse botão (seria pulo duplo via coyote time).
//
// MAPEAMENTO GAMEPAD (layout Xbox; PlayStation equivalente entre parênteses):
//   Analógico esquerdo .... mover (a pé) / direção (carro); empurrar até o
//                           fim a pé = correr (igual joystick touch no talo)
//   Analógico direito ..... câmera via LookDelta — REQUER eixos no
//                           InputManager (ver abaixo); sem eles, LB/RB giram
//   A (Cross)  botão 0 .... AÇÃO entrar/sair do carro; no menu = JOGAR
//   B (Circle) botão 1 .... freio de mão (carro)
//   X (Square) botão 2 .... correr segurar (a pé) / freio de mão (carro)
//   Y (Triâng.) botão 3 ... pular (eixo Jump existente); no carro = sair
//   LB/RB botões 4/5 ...... câmera esq./dir. (fallback sem analógico direito)
//   LT/RT ................. frear/acelerar: eixos se existirem; no Android
//                           também botões digitais 6/7. Sem gatilho algum,
//                           analógico esquerdo p/ cima/baixo acelera/freia
//   L3 (Android 10, Win 8)  correr segurar (a pé)
//   Start (Android 9, Win 7) pausa (no menu = JOGAR)
//   Select/Back (And. 8, Win 6) mapa grande (no menu = ajuda F9)
//   B (Circle) botão 1 .... fecha mapa/pausa quando abertos
//   A (Cross) na pausa .... continuar; Start alterna a pausa de verdade
//                           (antes Start jogava direto p/ o menu)
//   Limitações honestas: interações que só leem tecla E (portas/loja),
//   armas (Q/R/1-3), buzina (H) e setas (Z/C/X) não têm API pública nem leem
//   TouchInput — sem gamepad até a frente dona expor isso.
//
// EIXOS QUE FALTAM NO InputManager (não posso editar ProjectSettings):
//   Hoje só existem Horizontal/Vertical (analógico esquerdo). P/ analógico
//   direito e gatilhos analógicos, adicionar (Type=Joystick Axis, JoyNum=0):
//     "RightHorizontal" axis 3, dead 0.15, invert 0
//     "RightVertical"   axis 4, dead 0.15, invert 0  (sinal tratado aqui)
//     "LeftTrigger"     axis 7, dead 0.05, invert 0  (Android: 0 solto..1)
//     "RightTrigger"    axis 8, dead 0.05, invert 0
//   Este código SONDA esses nomes (e aliases RightStickX/Y, CameraHorizontal/
//   Vertical, TriggerLeft/Right) uma vez, em try/catch — eixo inexistente
//   lança ArgumentException no Input legado, então a sondagem é segura e sem
//   spam. Achou, usa; não achou, usa os fallbacks acima. Conferir os índices
//   no aparelho: a ajuda F9 mostra nomes de joystick e eixos detectados.
//
// MOBILADOR (gatilhos de toque mapeados p/ controle físico):
//   Botões têm CENTRO FIXO (escala muda tamanho, nunca o centro), então o
//   mapeamento no app do mobilador continua válido em qualquer preset.
//   F8 mostra o overlay de referência com molduras e coordenadas % (x da
//   esquerda, y do topo) de cada centro. Posições (canvas 1920x1080):
//     Joystick   âncora (0,0) pos ( 185,430) tam 200  (arrastar; zona esq.)
//     AÇÃO (pé)  âncora (1,0) pos (-110,190) tam 120
//     PULO       âncora (1,0) pos (-250,110) tam 112
//     CORRER     âncora (1,0) pos (-110,330) tam 112
//     ACELERA    âncora (1,0) pos (-110,210) tam 140  (só no carro)
//     FREIO      âncora (1,0) pos (-270,120) tam 120  (só no carro)
//     AÇÃO (carro) âncora(1,0) pos (-110,370) tam 112  (só no carro)
//     ◀ / ▶      âncora (0,0) pos (110,430)/(240,430) tam 112 (só no carro)
//   Joystick é flutuante (nasce sob o polegar na metade esquerda); a casa
//   (185,430) é a referência visual. Preset escala botões E joystick.
//     Câmera     arrastar metade direita da tela
//   F7 alterna presets: Padrão (escala 1,0/opac. 1,0), Mobilador (1,3/0,85),
//   Mobilador XL (1,5/0,70) — botões grandes e previsíveis p/ gatilho.
//
// TECLAS (DeX/teclado): F9 ajuda · F8 overlay mobilador · F7 preset
//   mobilador · [ ] sensibilidade câmera · , . tamanho botões · ; '
//   opacidade botões · V vibração on/off · Enter no menu = JOGAR.
//   (F1–F6 são dos gráficos; não tocamos neles.)
//
// PlayerPrefs: frontier_sensitivity (1,0; 0,3–2,5 — aplicada em
//   CameraRig.sensitivity, vale p/ mouse/toque/gamepad), frontier_btn_scale
//   (1,0; 0,7–1,5), frontier_btn_alpha (1,0; 0,15–1,0, multiplicador sobre o
//   alfa original), frontier_vibrate (1; extra). Escala/opacidade são
//   aplicadas aos botões existentes achados por nome sob hud.touchRoot
//   (AÇÃO/PULO/CORRER/ACELERA/FREIO/◀/▶), guardando tamanho/cor originais;
//   com 1,0/1,0 nada é alterado.
// VIBRAÇÃO (Handheld.Vibrate, cooldown 0,9 s, só mobile e em partida):
//   impacto de carro (Δv brusca), dano (queda de vida), procurado subiu.
//   Outras frentes podem chamar FrontierControls.VibrateEvent("motivo").
// ============================================================================
[DefaultExecutionOrder(500)]
public class FrontierControls : MonoBehaviour
{
    public enum Device { Touch, KeyboardMouse, Gamepad }

    public static FrontierControls Instance { get; private set; }
    public static Device LastDevice { get; private set; } = Device.Touch;
    public static bool GamepadConnected { get; private set; }
    public static float Sensitivity { get; private set; } = 1f;
    public static float ButtonScale { get; private set; } = 1f;
    public static float ButtonAlpha { get; private set; } = 1f;
    public static bool VibrateOn { get { return Instance != null ? Instance.vibrateOn : PlayerPrefs.GetInt(PrefVibrate, 1) != 0; } }
    public static string PresetName { get { return Instance != null ? PresetNames[Instance.presetIndex] : PresetNames[0]; } }
    public static event Action<Device> OnDeviceChanged;

    const string PrefSens = "frontier_sensitivity";
    const string PrefScale = "frontier_btn_scale";
    const string PrefAlpha = "frontier_btn_alpha";
    const string PrefVibrate = "frontier_vibrate";

    const float StickDead = 0.18f;      // zona morta analógico esquerdo
    const float RightDead = 0.18f;      // zona morta analógico direito
    const float EdgeThreshold = 0.35f;  // p/ detectar "empurrão" do analógico
    const float LookRate = 85f;         // LookDelta/s no talo (~120°/s, sens 1)
    const float BumperLookRate = 55f;   // LB/RB (~80°/s, sens 1)
    const float ReclaimSeconds = 0.6f;  // segurar gamepad ativo p/ reassumir
    const float VibrateCooldown = 0.9f;

    static bool sceneHooked;
    static readonly bool IsAndroid =
        Application.platform == RuntimePlatform.Android;

    // Referências do jogo (resolvidas por polling; podem trocar de cena).
    FrontierGame g;
    GameHud hud;
    CameraRig rig;
    float rigBaseSens = -1f;
    float resolveTimer, joyNameTimer, buttonScanTimer, overlayTimer;

    // Estado de entrada.
    bool vibrateOn = true;
    string axisRightX, axisRightY, axisTrigL, axisTrigR;
    string joystickNames = "";
    bool prevConnected;
    float prevStickMag, prevRightMag, prevTrigMag, reclaimTimer;
    float lastTouchAt = -99f, carSearchAt, helpRefreshAt;
    int suppressWriteFrame = -1; // A que fecha a pausa não vira AÇÃO
    bool ownsMove, ownsRun, ownsSteer, ownsThrottle, ownsHandbrake;
    CarController drivingCar;

    // Vibração / eventos detectáveis.
    float lastVibrateAt = -99f;
    float prevHealth = -1f;
    int prevWanted = -1;
    bool prevInCar;
    Vector3 prevCarVel;
    bool hasPrevCarVel;

    // UI (sem raycast, sempre).
    Font font;
    Text indicator;
    float indicatorUntil;
    GameObject helpRoot;
    Text helpText;
    GameObject mobiladorRoot;
    int mobiladorSig = int.MinValue;
    int presetIndex;
    int errorCount;

    class BtnEntry
    {
        public RectTransform rect;
        public Image img;
        public Text label;
        public Vector2 origSize;
        public Color origImgColor, origLabelColor;
        public int origFontSize;
        public bool applied;
    }
    readonly List<BtnEntry> buttons = new List<BtnEntry>();
    readonly List<BtnEntry> joyParts = new List<BtnEntry>(); // base + knob

    struct RefBtn
    {
        public string label; public Vector2 anchor, pos, size;
        public RefBtn(string l, float ax, float ay, float px, float py, float s)
        { label = l; anchor = new Vector2(ax, ay); pos = new Vector2(px, py); size = new Vector2(s, s); }
    }
    // Posições documentadas do TouchControls (fallback do overlay F8 quando
    // os botões ainda não foram criados — ex.: menu antes do 1º JOGAR).
    static readonly RefBtn[] RefLayout =
    {
        new RefBtn("JOYSTICK",     0f, 0f,  185f, 430f, 200f),
        new RefBtn("AÇÃO (pé)",    1f, 0f, -110f, 190f, 120f),
        new RefBtn("PULO",         1f, 0f, -250f, 110f, 112f),
        new RefBtn("CORRER",       1f, 0f, -110f, 330f, 112f),
        new RefBtn("ACELERA",      1f, 0f, -110f, 210f, 140f),
        new RefBtn("FREIO",        1f, 0f, -270f, 120f, 120f),
        new RefBtn("AÇÃO (carro)", 1f, 0f, -110f, 370f, 112f),
        new RefBtn("◀",            0f, 0f,  110f, 430f, 112f),
        new RefBtn("▶",            0f, 0f,  240f, 430f, 112f),
    };
    static readonly string[] PresetNames = { "Padrão", "Mobilador", "Mobilador XL" };
    static readonly float[] PresetScale = { 1f, 1.3f, 1.5f };
    static readonly float[] PresetAlpha = { 1f, 0.85f, 0.70f };

    // ------------------------------------------------------------------ boot
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        try
        {
            if (!sceneHooked)
            {
                sceneHooked = true;
                SceneManager.sceneLoaded += (scene, mode) => Install();
            }
            if (Instance != null) return;
            if (FindFirstObjectByType<FrontierControls>() != null) return;
            var go = new GameObject("FrontierControls");
            DontDestroyOnLoad(go);
            go.AddComponent<FrontierControls>();
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_CONTROLS_INSTALL_FAIL " + e.Message); }
    }

    void Awake()
    {
        try
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);

            Sensitivity = Mathf.Clamp(PlayerPrefs.GetFloat(PrefSens, 1f), 0.3f, 2.5f);
            ButtonScale = Mathf.Clamp(PlayerPrefs.GetFloat(PrefScale, 1f), 0.7f, 1.5f);
            ButtonAlpha = Mathf.Clamp(PlayerPrefs.GetFloat(PrefAlpha, 1f), 0.15f, 1f);
            vibrateOn = PlayerPrefs.GetInt(PrefVibrate, 1) != 0;
            for (int i = 0; i < PresetNames.Length; i++)
                if (Mathf.Approximately(ButtonScale, PresetScale[i]) &&
                    Mathf.Approximately(ButtonAlpha, PresetAlpha[i]))
                    presetIndex = i;

            axisRightX = ProbeAxis("RightHorizontal", "RightStickX", "CameraHorizontal");
            axisRightY = ProbeAxis("RightVertical", "RightStickY", "CameraVertical");
            axisTrigL = ProbeAxis("LeftTrigger", "TriggerLeft");
            axisTrigR = ProbeAxis("RightTrigger", "TriggerRight");

            BuildIndicator();
            Debug.Log("FRONTIER_CONTROLS ok sens=" + Sensitivity.ToString("0.00") +
                " btnScale=" + ButtonScale.ToString("0.00") +
                " btnAlpha=" + ButtonAlpha.ToString("0.00") +
                " eixoDir=" + (axisRightX ?? "ausente(LB/RB)") +
                " gatilhos=" + (axisTrigR ?? "ausente(botões/analógico)") +
                " (F9 ajuda, F8 mobilador, F7 preset)");
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_CONTROLS_AWAKE_FAIL " + e.Message); }
    }

    void OnDestroy()
    {
        ReleaseOwned();
        if (Instance == this) Instance = null;
    }

    void OnDisable() { ReleaseOwned(); }

    // Eixo legado inexistente lança ArgumentException: sondar 1x é seguro.
    static string ProbeAxis(params string[] names)
    {
        foreach (var n in names)
        {
            try { Input.GetAxisRaw(n); return n; }
            catch { /* não configurado no InputManager */ }
        }
        return null;
    }

    // ------------------------------------------------------------------ loop
    void Update()
    {
        try { Tick(); }
        catch (Exception e)
        {
            ReleaseOwned();
            if (++errorCount == 1)
                Debug.LogWarning("FRONTIER_CONTROLS_FAIL " + e.Message);
            if (errorCount >= 10) { enabled = false; Debug.LogWarning("FRONTIER_CONTROLS_OFF erros repetidos"); }
        }
    }

    void Tick()
    {
        float dt = Time.deltaTime;
        ResolveRefs(dt);
        PollJoystickNames(dt);

        bool playing = hud != null && hud.playing;
        bool inCar = hud != null && hud.inCar;

        // --- leitura bruta -------------------------------------------------
        bool moveKeysHeld = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.A) ||
            Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.D) ||
            Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.DownArrow) ||
            Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.RightArrow);
        Vector2 axisVec = new Vector2(Input.GetAxisRaw("Horizontal"),
                                      Input.GetAxisRaw("Vertical"));
        // Horizontal/Vertical também vêm do teclado: só é analógico se
        // nenhuma tecla de movimento estiver segurada.
        Vector2 stick = moveKeysHeld ? Vector2.zero : axisVec;
        Vector2 rightStick = ReadRightStick();
        float trigL = ReadTrigger(axisTrigL, IsAndroid && Btn(6));
        float trigR = ReadTrigger(axisTrigR, IsAndroid && Btn(7));
        bool anyPadButtonDown = false, anyPadButtonHeld = false;
        for (int i = 0; i < 20; i++)
        {
            if (BtnDown(i)) anyPadButtonDown = true;
            if (i < 12 && Btn(i)) anyPadButtonHeld = true;
        }
        float stickMag = stick.magnitude, rightMag = rightStick.magnitude;
        float trigMag = Mathf.Max(trigL, trigR);
        bool padActive = stickMag > EdgeThreshold || rightMag > EdgeThreshold ||
                         trigMag > 0.35f || anyPadButtonHeld;
        bool padEvent = anyPadButtonDown ||
            (prevStickMag <= EdgeThreshold && stickMag > EdgeThreshold) ||
            (prevRightMag <= EdgeThreshold && rightMag > EdgeThreshold) ||
            (prevTrigMag <= 0.35f && trigMag > 0.35f);
        prevStickMag = stickMag; prevRightMag = rightMag; prevTrigMag = trigMag;

        bool touchEvent = false;
        if (Input.touchCount > 0) lastTouchAt = Time.time;
        for (int i = 0; i < Input.touchCount; i++)
        {
            var t = Input.GetTouch(i);
            if (t.phase == TouchPhase.Began ||
                (t.phase == TouchPhase.Moved && t.deltaPosition.sqrMagnitude > 4f))
                touchEvent = true;
        }
        // Guarda pós-toque: toque emula mouse (simulateMouseWithTouches) e o
        // resíduo não pode virar "teclado/mouse" p/ quem só usa touch.
        bool mouseEvent = Input.touchCount == 0 &&
            Time.time - lastTouchAt > 0.35f &&
            (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) ||
             Input.GetMouseButtonDown(2) ||
             Mathf.Abs(Input.GetAxis("Mouse X")) > 0.02f ||
             Mathf.Abs(Input.GetAxis("Mouse Y")) > 0.02f);
        bool keyEvent = AnyGameKeyDown();

        // --- último dispositivo (prioridade: toque > gamepad > teclado) ---
        if (touchEvent) SetDevice(Device.Touch);
        else if (padEvent) SetDevice(Device.Gamepad);
        else if (keyEvent || mouseEvent) SetDevice(Device.KeyboardMouse);

        // Reassumir segurando o gamepad ativo (ex.: tocou na tela sem querer).
        if (padActive && Input.touchCount == 0 && !moveKeysHeld &&
            !keyEvent && !mouseEvent && LastDevice != Device.Gamepad)
        {
            reclaimTimer += dt;
            if (reclaimTimer >= ReclaimSeconds) { SetDevice(Device.Gamepad); reclaimTimer = 0f; }
        }
        else reclaimTimer = 0f;

        HandleGlobalKeys(playing);

        // --- escrita no TouchInput (arbitragem no cabeçalho) ---------------
        // Com mapa/pausa abertos nada é escrito: antes, apertar A na pausa
        // engatilhava AÇÃO p/ quando o jogo voltasse (sair do carro sozinho).
        bool canWrite = playing && LastDevice == Device.Gamepad &&
                        Input.touchCount == 0 && !moveKeysHeld &&
                        !FrontierUi.OverlayOpen &&
                        Time.frameCount != suppressWriteFrame;
        if (canWrite)
            WriteGamepad(inCar, stick, axisVec, rightStick, trigL, trigR, dt);
        else
            ReleaseOwned();

        DetectVibrationEvents(playing, inCar);
        RefreshUi(dt);
    }

    void WriteGamepad(bool inCar, Vector2 stick, Vector2 axisVec,
                      Vector2 rightStick, float trigL, float trigR, float dt)
    {
        if (!inCar)
        {
            ReleaseCarFields();
            Vector2 desired = Rescale(stick, StickDead);
            // Resíduo: o eixo já entra somado no PlayerController.
            TouchInput.Move = Vector2.ClampMagnitude(desired - axisVec, 1f);
            ownsMove = true;
            TouchInput.RunHeld = Btn(2) || Btn(IsAndroid ? 10 : 8) ||
                                 desired.magnitude > 0.92f;
            ownsRun = true;
            if (BtnDown(0)) TouchInput.ActionPressed = true; // A: entrar/interagir
            // Y (botão 3) pula pelo eixo Jump existente — não duplicar.
        }
        else
        {
            ReleaseFootFields();
            float desiredSteer = Rescale1D(stick.x, 0.15f);
            TouchInput.Steer = Mathf.Clamp(
                desiredSteer - Input.GetAxis("Horizontal"), -1f, 1f);
            ownsSteer = true;

            float desiredThrottle;
            bool hasTriggers = axisTrigL != null || axisTrigR != null ||
                               (IsAndroid && (Btn(6) || Btn(7)));
            if (hasTriggers)
                desiredThrottle = Mathf.Clamp(trigR - trigL, -1f, 1f);
            else
                desiredThrottle = Rescale1D(stick.y, 0.15f); // fallback analógico
            // Resíduo cancela o Y do analógico que o CarController soma;
            // com gatilho, empurrar o analógico p/ cima NÃO acelera.
            TouchInput.Throttle = Mathf.Clamp(
                desiredThrottle - Input.GetAxis("Vertical"), -1f, 1f);
            ownsThrottle = true;

            TouchInput.Handbrake = Btn(1) || Btn(2); // B ou X
            ownsHandbrake = true;
            if (BtnDown(0) || BtnDown(3)) TouchInput.ActionPressed = true; // sair
        }

        // Câmera: analógico direito, senão LB/RB. Somamos ao LookDelta (o
        // TouchControls já zerou neste frame; rodamos depois dele).
        float sensFactor = rig != null ? 1f : Sensitivity; // rig já aplica a sens.
        if (rightStick.magnitude > RightDead)
        {
            Vector2 look = Rescale(rightStick, RightDead);
            // Eixo Y cru: empurrar p/ cima = negativo; LookDelta.y positivo
            // = olhar p/ cima (convenção do arrasto touch no CameraRig).
            TouchInput.LookDelta += new Vector2(look.x, -look.y) *
                                    (LookRate * dt * sensFactor);
        }
        else if (Btn(4) || Btn(5))
        {
            float dir = (Btn(5) ? 1f : 0f) - (Btn(4) ? 1f : 0f);
            TouchInput.LookDelta += new Vector2(dir * BumperLookRate * dt * sensFactor, 0f);
        }
    }

    // Freio de mão de verdade (ninguém lê TouchInput.Handbrake): depois do
    // CarController no FixedUpdate, trava as rodas traseiras do carro ativo.
    void FixedUpdate()
    {
        try
        {
            if (!TouchInput.Handbrake || hud == null || !hud.playing || !hud.inCar)
                return;
            if (drivingCar == null || !drivingCar.playerDriving)
            {
                if (Time.time < carSearchAt) return;
                carSearchAt = Time.time + 0.5f;
                drivingCar = null;
                foreach (var c in FindObjectsByType<CarController>(FindObjectsSortMode.None))
                    if (c != null && c.playerDriving) { drivingCar = c; break; }
                if (drivingCar == null) return;
            }
            if (drivingCar.rl != null)
            {
                drivingCar.rl.brakeTorque = Mathf.Max(
                    drivingCar.rl.brakeTorque, drivingCar.brakeTorque);
                drivingCar.rl.motorTorque = 0f;
            }
            if (drivingCar.rr != null)
            {
                drivingCar.rr.brakeTorque = Mathf.Max(
                    drivingCar.rr.brakeTorque, drivingCar.brakeTorque);
                drivingCar.rr.motorTorque = 0f;
            }
        }
        catch { drivingCar = null; }
    }

    // ---------------------------------------------------------------- teclas
    void HandleGlobalKeys(bool playing)
    {
        int startBtn = IsAndroid ? 9 : 7;
        int selectBtn = IsAndroid ? 8 : 6;

        if (Input.GetKeyDown(KeyCode.F9)) ToggleHelp();
        if (BtnDown(selectBtn))
        {
            // Select = mapa em partida (gamepad não tinha como abrir o mapa);
            // no menu, continua sendo a ajuda.
            if (!playing || !FrontierUi.ToggleMapFromOutside()) ToggleHelp();
        }
        if (playing && FrontierUi.OverlayOpen)
        {
            if (BtnDown(1)) FrontierUi.CloseOverlays();          // B fecha
            else if (FrontierUi.IsPauseOpen && BtnDown(0))       // A continua
            {
                FrontierUi.CloseOverlays();
                suppressWriteFrame = Time.frameCount;
            }
        }
        if (Input.GetKeyDown(KeyCode.F8)) ToggleMobilador();
        if (Input.GetKeyDown(KeyCode.F7)) CyclePreset();
        if (Input.GetKeyDown(KeyCode.V)) ToggleVibrateValue(true);
        if (Input.GetKeyDown(KeyCode.LeftBracket)) AdjustSensitivity(-0.1f);
        if (Input.GetKeyDown(KeyCode.RightBracket)) AdjustSensitivity(0.1f);
        if (Input.GetKeyDown(KeyCode.Comma)) AdjustButtonScale(-0.05f);
        if (Input.GetKeyDown(KeyCode.Period)) AdjustButtonScale(0.05f);
        if (Input.GetKeyDown(KeyCode.Semicolon)) AdjustButtonAlpha(-0.05f);
        if (Input.GetKeyDown(KeyCode.Quote)) AdjustButtonAlpha(0.05f);

        if (hud == null) return;
        if (!playing)
        {
            // Menu jogável sem toque: Enter, Start ou A.
            if (Input.GetKeyDown(KeyCode.Return) ||
                Input.GetKeyDown(KeyCode.KeypadEnter) ||
                BtnDown(startBtn) || BtnDown(0))
            {
                hud.Play();
                ReleaseOwned();
                prevStickMag = prevRightMag = prevTrigMag = 0f; // re-empurrão conta
            }
        }
        else if (BtnDown(startBtn))
        {
            // Start alterna a PAUSA (com configurações/salvar/mapa/menu);
            // se a UI ainda não existe, cai no menu como antes.
            if (FrontierUi.OverlayOpen) FrontierUi.CloseOverlays();
            else if (!FrontierUi.OpenPause()) hud.ShowMenu();
            ReleaseOwned();
        }
    }

    static readonly KeyCode[] GameKeys =
    {
        KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D,
        KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.LeftArrow, KeyCode.RightArrow,
        KeyCode.Space, KeyCode.LeftShift, KeyCode.RightShift,
        KeyCode.E, KeyCode.Q, KeyCode.R, KeyCode.Z, KeyCode.C, KeyCode.X,
        KeyCode.H, KeyCode.K, KeyCode.L, KeyCode.M, KeyCode.G,
        KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3,
        KeyCode.Return, KeyCode.Escape,
        KeyCode.F7, KeyCode.F8, KeyCode.F9, KeyCode.V,
        KeyCode.LeftBracket, KeyCode.RightBracket,
        KeyCode.Comma, KeyCode.Period, KeyCode.Semicolon, KeyCode.Quote,
    };

    static bool AnyGameKeyDown()
    {
        foreach (var k in GameKeys)
            if (Input.GetKeyDown(k)) return true;
        return false;
    }

    // ------------------------------------------------------------- ajustes
    // API pública p/ a pausa touch (FrontierUi): aplica na hora (câmera,
    // botões) e persiste. Sem instância, grava só o PlayerPrefs.
    public static float SetSensitivityValue(float value, bool announce)
    {
        float v = Mathf.Clamp(Mathf.Round(value * 10f) / 10f, 0.3f, 2.5f);
        if (Instance != null) Instance.ApplySensitivityValue(v, announce);
        else { Sensitivity = v; PlayerPrefs.SetFloat(PrefSens, v); PlayerPrefs.Save(); }
        return v;
    }
    public static void SetButtonScaleValue(float value, bool announce)
    {
        if (Instance != null) Instance.ApplyButtonScaleValue(value, announce);
        else
        {
            ButtonScale = Mathf.Clamp(value, 0.7f, 1.5f);
            PlayerPrefs.SetFloat(PrefScale, ButtonScale); PlayerPrefs.Save();
        }
    }
    public static void SetButtonAlphaValue(float value, bool announce)
    {
        if (Instance != null) Instance.ApplyButtonAlphaValue(value, announce);
        else
        {
            ButtonAlpha = Mathf.Clamp(value, 0.15f, 1f);
            PlayerPrefs.SetFloat(PrefAlpha, ButtonAlpha); PlayerPrefs.Save();
        }
    }
    public static bool ToggleVibrateValue(bool announce)
    {
        if (Instance != null) return Instance.ApplyToggleVibrate(announce);
        bool on = PlayerPrefs.GetInt(PrefVibrate, 1) == 0;
        PlayerPrefs.SetInt(PrefVibrate, on ? 1 : 0); PlayerPrefs.Save();
        return on;
    }
    public static string CyclePresetValue(bool announce)
    {
        if (Instance != null) return Instance.ApplyCyclePreset(announce);
        return PresetNames[0];
    }

    void AdjustSensitivity(float delta) { ApplySensitivityValue(Sensitivity + delta, true); }
    void AdjustButtonScale(float delta) { ApplyButtonScaleValue(ButtonScale + delta, true); }
    void AdjustButtonAlpha(float delta) { ApplyButtonAlphaValue(ButtonAlpha + delta, true); }
    void CyclePreset() { ApplyCyclePreset(true); }

    void ApplySensitivityValue(float value, bool announce)
    {
        Sensitivity = Mathf.Clamp(Mathf.Round(value * 10f) / 10f, 0.3f, 2.5f);
        PlayerPrefs.SetFloat(PrefSens, Sensitivity);
        PlayerPrefs.Save();
        ApplySensitivity();
        if (announce) Toast("Sensibilidade da câmera: " + Sensitivity.ToString("0.0") + "x");
    }

    void ApplySensitivity()
    {
        if (rig != null && rigBaseSens > 0f)
            rig.sensitivity = rigBaseSens * Sensitivity;
    }

    void ApplyButtonScaleValue(float value, bool announce)
    {
        ButtonScale = Mathf.Clamp(Mathf.Round(value * 20f) / 20f, 0.7f, 1.5f);
        PlayerPrefs.SetFloat(PrefScale, ButtonScale);
        PlayerPrefs.Save();
        ApplyButtons();
        mobiladorSig = int.MinValue;
        if (announce) Toast("Tamanho dos botões: " + ButtonScale.ToString("0.00") + "x");
    }

    void ApplyButtonAlphaValue(float value, bool announce)
    {
        ButtonAlpha = Mathf.Clamp(Mathf.Round(value * 20f) / 20f, 0.15f, 1f);
        PlayerPrefs.SetFloat(PrefAlpha, ButtonAlpha);
        PlayerPrefs.Save();
        ApplyButtons();
        if (announce) Toast("Opacidade dos botões: " + Mathf.RoundToInt(ButtonAlpha * 100f) + "%");
    }

    bool ApplyToggleVibrate(bool announce)
    {
        vibrateOn = !vibrateOn;
        PlayerPrefs.SetInt(PrefVibrate, vibrateOn ? 1 : 0);
        PlayerPrefs.Save();
        if (announce) Toast("Vibração " + (vibrateOn ? "ligada" : "desligada"));
        return vibrateOn;
    }

    string ApplyCyclePreset(bool announce)
    {
        presetIndex = (presetIndex + 1) % PresetNames.Length;
        ButtonScale = PresetScale[presetIndex];
        ButtonAlpha = PresetAlpha[presetIndex];
        PlayerPrefs.SetFloat(PrefScale, ButtonScale);
        PlayerPrefs.SetFloat(PrefAlpha, ButtonAlpha);
        PlayerPrefs.Save();
        ApplyButtons();
        mobiladorSig = int.MinValue;
        if (announce) Toast("Preset " + PresetNames[presetIndex] +
              " (botões " + ButtonScale.ToString("0.00") + "x, opacidade " +
              Mathf.RoundToInt(ButtonAlpha * 100f) + "%) — F8 mostra as posições");
        return PresetNames[presetIndex];
    }

    // Botões existentes por nome sob hud.touchRoot (inclui inativos: no menu
    // o touchRoot está desligado). Guarda originais; 1,0/1,0 não altera nada.
    void ScanButtons()
    {
        // TouchControls pode estar sob o touchRoot ou ao lado dele: varre os
        // dois (dedupe por instância abaixo).
        if (hud != null && hud.touchRoot != null)
            ScanButtonRoot(hud.touchRoot.transform);
        var tc = FindFirstObjectByType<TouchControls>(FindObjectsInactive.Include);
        if (tc != null) ScanButtonRoot(tc.transform);
        buttons.RemoveAll(b => b.rect == null);
        joyParts.RemoveAll(b => b.rect == null);
        ApplyButtons();
    }

    void ScanButtonRoot(Transform root)
    {
        foreach (var rt in root.GetComponentsInChildren<RectTransform>(true))
        {
            string n = rt.name;
            bool isButton = n == "AÇÃO" || n == "PULO" || n == "CORRER" ||
                n == "ACELERA" || n == "FREIO" || n == "◀" || n == "▶";
            bool isJoy = n == "Joy"; // base e knob do joystick flutuante
            if (!isButton && !isJoy) continue;
            var list = isButton ? buttons : joyParts;
            bool known = false;
            foreach (var b in list) if (b.rect == rt) { known = true; break; }
            if (known) continue;
            var img = rt.GetComponent<Image>();
            var label = isButton ? rt.GetComponentInChildren<Text>(true) : null;
            list.Add(new BtnEntry
            {
                rect = rt,
                img = img,
                label = label,
                origSize = rt.sizeDelta,
                // Joystick pode ser capturado aceso (alfa de uso): fixa o base.
                origImgColor = img != null
                    ? (isJoy ? new Color(1f, 1f, 1f, rt.sizeDelta.x > 150f ? 0.10f : 0.28f)
                             : img.color)
                    : Color.white,
                origLabelColor = label != null ? label.color : Color.white,
                origFontSize = label != null ? label.fontSize : 0,
            });
        }
    }

    void ApplyButtons()
    {
        bool neutral = Mathf.Approximately(ButtonScale, 1f) &&
                       Mathf.Approximately(ButtonAlpha, 1f);
        ApplyEntries(buttons, neutral, true);
        ApplyEntries(joyParts, neutral, false); // preset também escala o joystick
    }

    void ApplyEntries(List<BtnEntry> list, bool neutral, bool scaleFont)
    {
        foreach (var b in list)
        {
            if (b.rect == null) continue;
            if (neutral && !b.applied) continue; // nunca tocamos: não tocar
            b.rect.sizeDelta = b.origSize * ButtonScale; // centro fixo (mobilador)
            if (b.img != null)
            {
                // Joystick acende ao usar (TouchControls mexe no alfa): aqui
                // só o preset de opacidade multiplica a cor original.
                var c = b.origImgColor; c.a *= ButtonAlpha; b.img.color = c;
            }
            if (b.label != null)
            {
                var c = b.origLabelColor; c.a *= ButtonAlpha; b.label.color = c;
                if (scaleFont && b.origFontSize > 0)
                    b.label.fontSize = Mathf.Max(14,
                        Mathf.RoundToInt(b.origFontSize * ButtonScale));
            }
            b.applied = !neutral;
        }
    }

    // ------------------------------------------------------------- vibração
    public static void VibrateEvent(string reason)
    {
        if (Instance != null) Instance.Vibrate(reason);
    }

    void Vibrate(string reason)
    {
        if (!vibrateOn || !Application.isMobilePlatform) return;
        if (Time.realtimeSinceStartup - lastVibrateAt < VibrateCooldown) return;
        lastVibrateAt = Time.realtimeSinceStartup;
        try { Handheld.Vibrate(); } catch { /* sem vibrador: ignora */ }
    }

    void DetectVibrationEvents(bool playing, bool inCar)
    {
        if (!playing || g == null) { hasPrevCarVel = false; return; }

        if (prevHealth >= 0f && g.health <= prevHealth - 4f) Vibrate("dano");
        prevHealth = g.health;
        if (prevWanted >= 0 && g.wanted > prevWanted) Vibrate("procurado");
        prevWanted = g.wanted;

        if (inCar != prevInCar) { hasPrevCarVel = false; prevInCar = inCar; }
        if (inCar && hud != null && hud.carBody != null)
        {
            Vector3 vel = hud.carBody.linearVelocity;
            if (hasPrevCarVel && prevCarVel.magnitude > 8f &&
                (prevCarVel - vel).magnitude > 6f)
                Vibrate("impacto");
            prevCarVel = vel;
            hasPrevCarVel = true;
        }
        else hasPrevCarVel = false;
    }

    // ------------------------------------------------------------ referências
    void ResolveRefs(float dt)
    {
        resolveTimer -= dt;
        if (resolveTimer > 0f && hud != null && rig != null) return;
        resolveTimer = 0.5f;

        if (g == null) g = FrontierGame.I; // aguarda o gerenciador central
        if (g != null && hud == null) hud = g.hud;
        if (hud == null) hud = FindFirstObjectByType<GameHud>();
        if (rig == null)
        {
            rig = FindFirstObjectByType<CameraRig>();
            if (rig != null)
            {
                rigBaseSens = rig.sensitivity;
                ApplySensitivity();
            }
        }
    }

    void PollJoystickNames(float dt)
    {
        joyNameTimer -= dt;
        if (joyNameTimer > 0f) return;
        joyNameTimer = 1f;
        try
        {
            var names = new List<string>();
            foreach (var n in Input.GetJoystickNames())
                if (!string.IsNullOrEmpty(n)) names.Add(n);
            GamepadConnected = names.Count > 0;
            joystickNames = string.Join(", ", names);
        }
        catch { GamepadConnected = false; joystickNames = ""; }

        if (GamepadConnected && !prevConnected)
            Toast("Gamepad conectado — F9 mostra os comandos");
        else if (!GamepadConnected && prevConnected)
        {
            Toast("Gamepad desconectado");
            if (LastDevice == Device.Gamepad) SetDevice(Device.Touch);
            ReleaseOwned();
        }
        prevConnected = GamepadConnected;
    }

    // ---------------------------------------------------------------- posse
    void ReleaseOwned()
    {
        ReleaseFootFields();
        ReleaseCarFields();
    }

    void ReleaseFootFields()
    {
        if (ownsMove) { TouchInput.Move = Vector2.zero; ownsMove = false; }
        if (ownsRun) { TouchInput.RunHeld = false; ownsRun = false; }
    }

    void ReleaseCarFields()
    {
        if (ownsSteer) { TouchInput.Steer = 0f; ownsSteer = false; }
        if (ownsThrottle) { TouchInput.Throttle = 0f; ownsThrottle = false; }
        if (ownsHandbrake) { TouchInput.Handbrake = false; ownsHandbrake = false; }
    }

    void SetDevice(Device d)
    {
        if (LastDevice == d) return;
        LastDevice = d;
        if (d != Device.Gamepad) ReleaseOwned();
        Toast(d == Device.Touch ? "Controle: TOQUE" :
              d == Device.Gamepad ? "Controle: GAMEPAD" : "Controle: TECLADO/MOUSE");
        try { OnDeviceChanged?.Invoke(d); } catch { }
    }

    // ---------------------------------------------------------------- helpers
    static bool Btn(int i) { return Input.GetKey(KeyCode.JoystickButton0 + i); }
    static bool BtnDown(int i) { return Input.GetKeyDown(KeyCode.JoystickButton0 + i); }

    Vector2 ReadRightStick()
    {
        if (axisRightX == null && axisRightY == null) return Vector2.zero;
        float x = axisRightX != null ? Input.GetAxisRaw(axisRightX) : 0f;
        float y = axisRightY != null ? Input.GetAxisRaw(axisRightY) : 0f;
        return Vector2.ClampMagnitude(new Vector2(x, y), 1f);
    }

    static float ReadTrigger(string axis, bool digitalButton)
    {
        float v = 0f;
        if (axis != null) v = Mathf.Clamp01(Input.GetAxisRaw(axis));
        if (digitalButton) v = Mathf.Max(v, 1f);
        return v < 0.12f ? 0f : (v - 0.12f) / 0.88f;
    }

    static Vector2 Rescale(Vector2 v, float dead)
    {
        float m = v.magnitude;
        if (m <= dead) return Vector2.zero;
        return v / m * Mathf.Clamp01((m - dead) / (1f - dead));
    }

    static float Rescale1D(float v, float dead)
    {
        float a = Mathf.Abs(v);
        if (a <= dead) return 0f;
        return Mathf.Sign(v) * Mathf.Clamp01((a - dead) / (1f - dead));
    }

    // --------------------------------------------------------------------- UI
    Canvas BuildCanvas(string name, int order)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = order;
        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        // Sem GraphicRaycaster de propósito: nada aqui bloqueia toque/menu.
        return canvas;
    }

    Text MkText(Transform parent, string text, int size, Color color,
                TextAnchor anchor)
    {
        if (font == null)
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var go = new GameObject("T");
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<Text>();
        t.font = font;
        t.fontSize = size;
        t.color = color;
        t.alignment = anchor;
        t.text = text;
        t.raycastTarget = false;
        var shadow = go.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.8f);
        shadow.effectDistance = new Vector2(2f, -2f);
        return t;
    }

    void BuildIndicator()
    {
        try
        {
            var canvas = BuildCanvas("FrontierControlsOverlay", 70);
            indicator = MkText(canvas.transform, "", 26,
                new Color(1f, 1f, 1f, 0.85f), TextAnchor.MiddleLeft);
            var r = indicator.rectTransform;
            // Acima do minimapa, fora da zona de prompts/diálogo centro-baixo.
            r.anchorMin = r.anchorMax = Vector2.zero;
            r.pivot = Vector2.zero;
            r.anchoredPosition = new Vector2(24f, 286f);
            r.sizeDelta = new Vector2(760f, 40f);
            indicator.gameObject.SetActive(false);
        }
        catch { indicator = null; }
    }

    void Toast(string msg)
    {
        if (indicator == null) return;
        indicator.text = msg;
        indicator.gameObject.SetActive(true);
        indicatorUntil = Time.realtimeSinceStartup + 2.5f;
    }

    void RefreshUi(float dt)
    {
        if (indicator != null && indicator.gameObject.activeSelf &&
            Time.realtimeSinceStartup > indicatorUntil)
            indicator.gameObject.SetActive(false);

        buttonScanTimer -= dt;
        if (buttonScanTimer <= 0f)
        {
            buttonScanTimer = 2f;
            ScanButtons(); // botões podem nascer depois (1º JOGAR) ou trocar de cena
        }

        if (mobiladorRoot != null && mobiladorRoot.activeSelf)
        {
            overlayTimer -= dt;
            if (overlayTimer <= 0f)
            {
                overlayTimer = 0.5f;
                RefreshMobilador();
            }
        }
        if (helpRoot != null && helpRoot.activeSelf && helpText != null &&
            Time.realtimeSinceStartup > helpRefreshAt)
        {
            helpRefreshAt = Time.realtimeSinceStartup + 0.25f;
            helpText.text = HelpText(); // dispositivo/eixos ao vivo
        }
    }

    void ToggleHelp()
    {
        try
        {
            if (helpRoot == null)
            {
                var canvas = BuildCanvas("FrontierControlsHelp", 71);
                var panel = new GameObject("Panel");
                panel.transform.SetParent(canvas.transform, false);
                var img = panel.AddComponent<Image>();
                img.color = new Color(0.02f, 0.03f, 0.05f, 0.88f);
                img.raycastTarget = false;
                var pr = panel.GetComponent<RectTransform>();
                pr.anchorMin = pr.anchorMax = new Vector2(0.5f, 0.5f);
                pr.anchoredPosition = Vector2.zero;
                pr.sizeDelta = new Vector2(1120f, 900f);
                helpText = MkText(panel.transform, "", 25, Color.white,
                                  TextAnchor.UpperLeft);
                var tr = helpText.rectTransform;
                tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
                tr.offsetMin = new Vector2(36f, 24f);
                tr.offsetMax = new Vector2(-36f, -24f);
                helpRoot = canvas.gameObject;
            }
            helpRoot.SetActive(!helpRoot.activeSelf);
            if (helpRoot.activeSelf) helpText.text = HelpText();
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_CONTROLS_HELP_FAIL " + e.Message); }
    }

    string HelpText()
    {
        string dev = LastDevice == Device.Touch ? "TOQUE" :
                     LastDevice == Device.Gamepad ? "GAMEPAD" : "TECLADO/MOUSE";
        return
        "CONTROLES — PROJECT FRONTIER (F9 fecha)\n" +
        "Dispositivo atual: " + dev +
        "   Gamepad: " + (GamepadConnected ? joystickNames : "não conectado") + "\n" +
        "Eixos: analógico direito " + (axisRightX != null ? "OK (" + axisRightX + ")" : "ausente — LB/RB giram a câmera") +
        " · gatilhos " + (axisTrigR != null ? "OK (" + axisTrigR + ")" : "ausentes — botões/analógico") + "\n\n" +
        "A PÉ: WASD/setas ou analógico esq. mover · Shift/X/L3 correr (ou\n" +
        "analógico no talo) · Espaço/Y pular · E/A entrar no carro/interagir\n" +
        "CARRO: W/S ou RT/LT acelerar/frear · A/D ou analógico dirigir ·\n" +
        "Espaço ou B/X freio de mão · E/A/Y sair · H buzina · Z/C setas · X alerta\n" +
        "CÂMERA: arrastar mouse/toque (metade direita) · analógico dir. · LB/RB\n" +
        "GERAL: Start/P pausa · Select/Tab mapa (toque no minimapa também) ·\n" +
        "B/Esc fecha mapa/pausa · Enter/Start/A no menu joga · Q troca arma ·\n" +
        "1/2/3 armas · R recarregar · K clima · L hora · M mudo · F1–F6 gráficos\n\n" +
        "AJUSTES: [ ] sensibilidade câmera (" + Sensitivity.ToString("0.0") + "x) · " +
        ", . tamanho botões (" + ButtonScale.ToString("0.00") + "x)\n" +
        "; ' opacidade botões (" + Mathf.RoundToInt(ButtonAlpha * 100f) + "%) · " +
        "F7 preset mobilador · F8 posições mobilador\n" +
        "V vibração (" + (vibrateOn ? "ligada" : "desligada") + ") · tudo isso também está na pausa (toque)";
    }

    void ToggleMobilador()
    {
        try
        {
            if (mobiladorRoot == null)
            {
                var canvas = BuildCanvas("FrontierControlsMobilador", 72);
                mobiladorRoot = canvas.gameObject;
                var title = MkText(canvas.transform,
                    "MOBILADOR (F8 fecha) — mapear cada gatilho no CENTRO da moldura; " +
                    "% = x da esquerda · y do topo. Centros não mudam com o preset (F7).",
                    26, new Color(0.4f, 1f, 1f, 0.95f), TextAnchor.MiddleCenter);
                var r = title.rectTransform;
                r.anchorMin = r.anchorMax = new Vector2(0.5f, 1f);
                r.anchoredPosition = new Vector2(0f, -40f);
                r.sizeDelta = new Vector2(1800f, 44f);
                var frames = new GameObject("Frames");
                frames.transform.SetParent(canvas.transform, false);
                var fr = frames.AddComponent<RectTransform>();
                fr.anchorMin = Vector2.zero; fr.anchorMax = Vector2.one;
                fr.offsetMin = fr.offsetMax = Vector2.zero;
            }
            mobiladorRoot.SetActive(!mobiladorRoot.activeSelf);
            mobiladorSig = int.MinValue;
            if (mobiladorRoot.activeSelf) RefreshMobilador();
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_CONTROLS_MOBILADOR_FAIL " + e.Message); }
    }

    void RefreshMobilador()
    {
        if (mobiladorRoot == null) return;
        var frames = mobiladorRoot.transform.Find("Frames");
        if (frames == null) return;

        // Molduras a partir dos botões reais (se já existirem) + joystick;
        // senão, layout documentado. Assinatura evita reconstruir à toa.
        var items = new List<RefBtn>();
        foreach (var b in buttons)
        {
            if (b.rect == null) continue;
            string parent = b.rect.parent != null ? b.rect.parent.name : "";
            string suffix = parent == "Pedals" ? " (carro)" :
                            parent == "FootButtons" ? " (pé)" : "";
            items.Add(new RefBtn(b.rect.name + suffix,
                b.rect.anchorMin.x, b.rect.anchorMin.y,
                b.rect.anchoredPosition.x, b.rect.anchoredPosition.y,
                b.rect.sizeDelta.x));
        }
        if (items.Count == 0) items.AddRange(RefLayout);
        else items.Insert(0, RefLayout[0]); // joystick (centro fixo documentado)

        int sig = items.Count * 100000 + Screen.width * 10 + Screen.height +
                  Mathf.RoundToInt(ButtonScale * 100f);
        foreach (var it in items) sig += Mathf.RoundToInt(it.pos.x + it.pos.y);
        if (sig == mobiladorSig) return;
        mobiladorSig = sig;

        for (int i = frames.childCount - 1; i >= 0; i--)
            Destroy(frames.GetChild(i).gameObject);

        // Área de câmera: metade direita.
        MkFrame(frames, "CÂMERA (arrastar)", new Vector2(0.5f, 0f),
                new Vector2(480f, 540f), new Vector2(960f, 1080f),
                new Color(1f, 1f, 0.4f, 0.05f));
        foreach (var it in items)
        {
            float cx = it.anchor.x * 1920f + it.pos.x;
            float cyTop = 1080f - (it.anchor.y * 1080f + it.pos.y);
            string label = it.label + "\n" +
                Mathf.RoundToInt(cx / 1920f * 100f) + "% · " +
                Mathf.RoundToInt(cyTop / 1080f * 100f) + "%";
            MkFrame(frames, label, it.anchor, it.pos, it.size,
                    new Color(0.2f, 1f, 1f, 0.13f));
        }
    }

    void MkFrame(Transform parent, string label, Vector2 anchor, Vector2 pos,
                 Vector2 size, Color fill)
    {
        var go = new GameObject("Frame");
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = fill;
        img.raycastTarget = false;
        var outline = go.AddComponent<Outline>();
        outline.effectColor = new Color(fill.r, fill.g, fill.b, 0.9f);
        outline.effectDistance = new Vector2(3f, -3f);
        var r = go.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = anchor;
        r.anchoredPosition = pos;
        r.sizeDelta = size;
        var t = MkText(go.transform, label, 24,
            new Color(1f, 1f, 1f, 0.95f), TextAnchor.MiddleCenter);
        var tr = t.rectTransform;
        tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
        tr.offsetMin = tr.offsetMax = Vector2.zero;
    }
}
