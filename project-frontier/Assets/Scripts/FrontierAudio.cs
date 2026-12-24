using UnityEngine;
using UnityEngine.UI;

// ============================================================================
// PROJECT FRONTIER - Audio espacial completo, 100% sintetizado por codigo.
// Nenhum arquivo de audio externo: todos os clips sao gerados na inicializacao
// com AudioClip.Create (senoides, harmonicos, ruido filtrado e envelopes).
//
// Autoinstalacao via RuntimeInitializeOnLoadMethod (AfterSceneLoad),
// idempotente. Nao precisa ser colocado em nenhuma cena nem prefab.
// A camera principal ja possui o AudioListener; aqui so criamos fontes.
//
// Fontes (13 no total):
//   8 dedicadas em loop: vento, mar, chuva, passaros, grilos, cidade,
//                        motor do jogador (2D) e sirene (3D, segue a viatura)
//   5 de pool para one-shots: passos, porta, dinheiro, missao, trovao,
//                        buzina (loop enquanto H), passaro/animal/transito 3D
//
// Teclas (input legado):
//   M        alterna mudo
//   H        buzina (segurar, somente dentro do carro)
//   7 / 8    volume do ambiente - / +
//   9 / 0    volume do motor - / +
//   - / =    volume dos efeitos - / +
// Volumes e mudo persistem em PlayerPrefs.
//
// AUDITORIA 2026-12-23:
//  - STARTUP: BuildClips() sintetizava ~37 s de audio (~820 mil amostras,
//    milhoes de sin/pow) num unico Awake, junto dos outros 15 sistemas —
//    hitch de dezenas a centenas de ms na abertura. Agora a sintese e
//    escalonada: essenciais primeiro (passos/porta/motor/buzina), um clip
//    de ambiente a cada ~0,12 s, UI por ultimo. Fontes nascem sem clip e
//    recebem o clip quando ele fica pronto; tudo que toca som ja tolera
//    clip nulo.
//  - BUG do pool: GrabVoice roubava a voz MENOS importante... invertido:
//    escolhia o menor priority (o som MAIS importante, ex. missao) p/
//    matar. Agora rouba a menos importante/mais antiga e, se todas as
//    vozes forem mais importantes que o som novo, o som novo e descartado.
//  - Motor lia so Input.GetAxis("Vertical"): no celular (pedais touch) o
//    giro nao respondia ao acelerador. Agora soma TouchInput.Throttle.
//  - Mixagem: headroom no master (0,92), ducking do ambiente sob motor/
//    sirene, chuva/vento pela intensidade real do FrontierWeather (antes
//    binario), trovao sincronizado ao relampago (atraso pela distancia),
//    partida do motor ao entrar no carro, derrapagem, baque de colisao,
//    passos por superficie (areia/asfalto/grama/molhado).
// ============================================================================
[DefaultExecutionOrder(800)]
public class FrontierAudio : MonoBehaviour
{
    static FrontierAudio instance;

    const int SampleRate = 22050;          // suficiente p/ sintese, metade da memoria
    const int PoolSize = 5;
    const string PrefAmbient = "FrontierAudio_Ambient";
    const string PrefEngine  = "FrontierAudio_Engine";
    const string PrefSfx     = "FrontierAudio_Sfx";
    const string PrefMuted   = "FrontierAudio_Muted";

    // ---------------- clips sintetizados ----------------
    AudioClip clipWind, clipSea, clipRain, clipBirds, clipCrickets, clipCity;
    AudioClip clipEngine, clipSiren, clipHorn;
    AudioClip clipDoor, clipMoney, clipMission, clipThunder;
    AudioClip clipStarter, clipSkid;
    AudioClip clipChirp, clipMoo, clipWhoosh;
    AudioClip[] clipSteps;                 // 3 variantes de passo

    // ---------------- fontes dedicadas ----------------
    AudioSource srcWind, srcSea, srcRain, srcBirds, srcCrickets, srcCity;
    AudioSource srcEngine, srcSiren, srcSkid;
    AudioLowPassFilter engineFilter;
    AudioDistortionFilter engineDistortion;
    int buildStep;                 // sintese escalonada (ver TickBuild)
    float buildTimer = 0.25f;      // respiro inicial p/ a abertura
    float engineLevel, sirenLevel; // p/ ducking do ambiente
    float prevFlash; float thunderAt = -1f, thunderVol;
    float collisionCooldown;

    // ---------------- pool de one-shots ----------------
    AudioSource[] pool;
    Vector3[] poolVelocity;                // p/ fontes 3D em movimento (transito)
    float[] poolStartedAt;
    int hornVoice = -1;                    // indice do pool reservado p/ buzina

    // ---------------- referencias do jogo (cacheadas) ----------------
    FrontierGame game;
    Transform player;
    PlayerController playerCtrl;
    CharacterController playerCC;
    CarController car;
    Rigidbody carRb;
    PoliceAI police;
    float searchTimer;                     // re-busca referencias ausentes a cada 1s

    // ---------------- estado / volumes ----------------
    float volAmbient = 0.9f, volEngine = 0.9f, volSfx = 1f;
    bool muted;
    float master = 1f;                     // 0 quando mudo (suavizado)
    bool stateSynced;                      // evita sons falsos ao sincronizar 1a vez
    int prevMoney, prevMission;
    bool prevInCar;
    float prevHealth = 100f, hurtCooldown;

    // motor
    float enginePitch = 0.72f, prevCarSpeed, smoothedAccel;
    // passos
    float stepDistance;
    int stepVariant;
    bool wasGrounded = true;
    float airTime;
    Vector3 prevPlayerPos;
    // eventos ocasionais
    float thunderTimer = 6f, chirpTimer = 3f, mooTimer = 9f, trafficTimer = 5f;
    // UI minima
    Text uiText;
    float uiTimer;
    string uiMessage = "";

    // RNG proprio (xorshift): nao perturba o Random do gameplay.
    uint rngState = 0x9E3779B9u;
    float Next01()
    {
        rngState ^= rngState << 13; rngState ^= rngState >> 17; rngState ^= rngState << 5;
        return (rngState & 0xFFFFFF) / 16777216f;
    }
    float NextNoise() { return Next01() * 2f - 1f; }
    float Rand(float a, float b) { return a + (b - a) * Next01(); }

    // ========================================================================
    // Autoinstalacao
    // ========================================================================
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        // Sem FindFirstObjectByType: varria a cena na abertura; a guarda
        // de instancia no Awake resolve duplicata colocada na cena.
        if (instance != null) return;
        var go = new GameObject("FrontierAudio");
        DontDestroyOnLoad(go);
        go.AddComponent<FrontierAudio>();
    }

    void Awake()
    {
        if (instance != null && instance != this) { Destroy(gameObject); return; }
        instance = this;

        volAmbient = PlayerPrefs.GetFloat(PrefAmbient, 0.9f);
        volEngine  = PlayerPrefs.GetFloat(PrefEngine, 0.9f);
        volSfx     = PlayerPrefs.GetFloat(PrefSfx, 1f);
        muted      = PlayerPrefs.GetInt(PrefMuted, 0) == 1;
        master     = muted ? 0f : 0.92f;

        // Fontes primeiro (barato, sem clip); sintese e UI sao
        // escalonadas no Update (TickBuild) p/ nao travar a abertura.
        BuildSources();
    }

    // Sintese escalonada: 1 passo a cada ~0,12 s, essenciais primeiro.
    // Cada clip de ambiente leva alguns ms de CPU; isolados durante o
    // menu sao imperceptiveis, todos juntos no Awake eram o hitch.
    void TickBuild(float dt)
    {
        if (buildStep > 12) return;
        buildTimer -= dt;
        if (buildTimer > 0f) return;
        buildTimer = 0.12f;
        switch (buildStep)
        {
            case 0:
                clipSteps = new AudioClip[] { MakeStep(0), MakeStep(1), MakeStep(2) };
                clipDoor = MakeDoor();
                break;
            case 1:
                clipEngine = MakeEngine(); Assign(srcEngine, clipEngine);
                clipHorn = MakeHorn();
                break;
            case 2:
                clipMoney = MakeMoney();
                clipMission = MakeMission();
                clipChirp = MakeChirp();
                break;
            case 3: clipWind = MakeWind(); Assign(srcWind, clipWind); break;
            case 4: clipSea = MakeSea(); Assign(srcSea, clipSea); break;
            case 5: clipRain = MakeRain(); Assign(srcRain, clipRain); break;
            case 6: clipBirds = MakeBirdsLoop(); Assign(srcBirds, clipBirds); break;
            case 7: clipCrickets = MakeCrickets(); Assign(srcCrickets, clipCrickets); break;
            case 8: clipCity = MakeCity(); Assign(srcCity, clipCity); break;
            case 9: clipSiren = MakeSiren(); Assign(srcSiren, clipSiren); break;
            case 10: clipThunder = MakeThunder(); break;
            case 11:
                clipMoo = MakeMoo();
                clipWhoosh = MakeWhoosh();
                clipStarter = MakeStarter();
                clipSkid = MakeSkid(); Assign(srcSkid, clipSkid);
                break;
            case 12: BuildUi(); break;
        }
        buildStep++;
    }

    static void Assign(AudioSource src, AudioClip clip)
    {
        if (src != null && src.clip == null) src.clip = clip;
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    // ========================================================================
    // Construcao das fontes
    // ========================================================================
    AudioSource MakeSource(string name, AudioClip clip, bool loop, float spatial, int priority)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var src = go.AddComponent<AudioSource>();
        src.clip = clip;
        src.loop = loop;
        src.playOnAwake = false;
        src.volume = 0f;
        src.spatialBlend = spatial;
        src.priority = priority;
        src.reverbZoneMix = 0f;
        if (spatial > 0f)
        {
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            src.minDistance = 6f;
            src.maxDistance = 160f;
            src.dopplerLevel = 0.6f;
        }
        return src;
    }

    void BuildSources()
    {
        // Ambiente e motor do jogador: 2D (spatialBlend 0). Clips chegam
        // depois, pela sintese escalonada (Assign no TickBuild).
        srcWind     = MakeSource("Amb_Wind",     null, true, 0f, 160);
        srcSea      = MakeSource("Amb_Sea",      null, true, 0f, 150);
        srcRain     = MakeSource("Amb_Rain",     null, true, 0f, 140);
        srcBirds    = MakeSource("Amb_Birds",    null, true, 0f, 170);
        srcCrickets = MakeSource("Amb_Crickets", null, true, 0f, 170);
        srcCity     = MakeSource("Amb_City",     null, true, 0f, 165);
        srcEngine   = MakeSource("Engine",       null, true, 0f, 90);
        engineFilter = srcEngine.gameObject.AddComponent<AudioLowPassFilter>();
        engineFilter.cutoffFrequency = 700f;
        engineDistortion = srcEngine.gameObject.AddComponent<AudioDistortionFilter>();
        engineDistortion.distortionLevel = 0.08f;
        srcSkid     = MakeSource("TireSkid",     null, true, 0f, 110);
        // Sirene: 3D, segue a viatura.
        srcSiren    = MakeSource("Siren3D",      null, true, 1f, 60);
        srcSiren.minDistance = 10f;
        srcSiren.maxDistance = 220f;

        pool = new AudioSource[PoolSize];
        poolVelocity = new Vector3[PoolSize];
        poolStartedAt = new float[PoolSize];
        for (int i = 0; i < PoolSize; i++)
            pool[i] = MakeSource("Pool_" + i, null, false, 0f, 128);
    }

    void BuildUi()
    {
        var canvasGo = new GameObject("FrontierAudioUI");
        canvasGo.transform.SetParent(transform, false);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 20;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        var textGo = new GameObject("AudioIndicator");
        textGo.transform.SetParent(canvasGo.transform, false);
        uiText = textGo.AddComponent<Text>();
        uiText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        uiText.fontSize = 30;
        uiText.alignment = TextAnchor.UpperRight;
        uiText.color = Color.white;
        uiText.raycastTarget = false;
        var shadow = textGo.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.7f);
        shadow.effectDistance = new Vector2(2f, -2f);
        var rt = uiText.rectTransform;
        rt.anchorMin = new Vector2(1f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(1f, 1f);
        rt.anchoredPosition = new Vector2(-28f, -22f);
        rt.sizeDelta = new Vector2(520f, 48f);
        uiText.text = "";
        uiText.enabled = false;
    }

    void ShowUi(string message, float seconds)
    {
        uiMessage = message;
        uiTimer = seconds;
    }

    // ========================================================================
    // Loop principal (sem alocacao por frame: sem LINQ, sem strings novas
    // fora de eventos de tecla, referencias cacheadas, buscas com timer)
    // ========================================================================
    void Update()
    {
        float dt = Time.deltaTime;
        TickBuild(Time.unscaledDeltaTime);
        if (dt <= 0f)
        {
            // Pausa (timeScale 0): sem isto os loops continuavam tocando
            // por cima do menu de pausa para sempre.
            if (Time.timeScale <= 0f && pool != null)
                FadeAllLoopsToZero(Time.unscaledDeltaTime);
            return;
        }

        HandleKeys();
        master = Mathf.MoveTowards(master, muted ? 0f : 0.92f, 4f * dt);
        UpdateUi(dt);
        UpdatePoolMotion(dt);

        // Aguarda o jogo e o jogador existirem.
        if (!RefreshReferences(dt))
        {
            FadeAllLoopsToZero(dt);
            return;
        }

        bool playing = game.hud == null || game.hud.playing;
        bool inCar = game.hud != null ? game.hud.inCar
                                      : (car != null && car.playerDriving);
        bool driving = playing && inCar && (car == null || car.playerDriving);

        if (!stateSynced)
        {
            prevMoney = game.money;
            prevMission = game.missionStage;
            prevInCar = inCar;
            prevHealth = game.health;
            prevPlayerPos = player.position;
            stateSynced = true;
        }

        DetectStateChanges(inCar);
        UpdateEngine(dt, driving);
        UpdateSkid(dt, driving);
        UpdateFootsteps(dt, playing, inCar);
        UpdateAmbience(dt, playing, driving);
        UpdateSiren(dt, playing);
        UpdateHorn(dt, driving);
        UpdateOccasionalEvents(dt, playing, inCar);
    }

    bool RefreshReferences(float dt)
    {
        if (game == null) game = FrontierGame.I;
        if (game == null) return false;
        if (player == null) player = game.player;
        if (player == null) return false;

        if (playerCtrl == null)
        {
            playerCtrl = player.GetComponent<PlayerController>();
            playerCC = player.GetComponent<CharacterController>();
        }

        searchTimer -= dt;
        if (searchTimer <= 0f)
        {
            searchTimer = 2f; // Find varre a cena: 1x/s era exagero
            if (car == null || !car.isActiveAndEnabled)
            {
                car = FindFirstObjectByType<CarController>();
                carRb = car != null ? car.GetComponent<Rigidbody>() : null;
            }
            if ((police == null || !police.isActiveAndEnabled) && game.wanted > 0)
                police = FindFirstObjectByType<PoliceAI>();
        }
        return true;
    }

    // ---------------- teclas / volumes ----------------
    void HandleKeys()
    {
        if (Input.GetKeyDown(KeyCode.M))
        {
            muted = !muted;
            PlayerPrefs.SetInt(PrefMuted, muted ? 1 : 0);
            PlayerPrefs.Save();
            ShowUi(muted ? "MUDO (M)" : "SOM LIGADO (M)", muted ? 9999f : 1.6f);
        }
        if (Input.GetKeyDown(KeyCode.Alpha7)) AdjustVolume(0, -0.1f);
        if (Input.GetKeyDown(KeyCode.Alpha8)) AdjustVolume(0,  0.1f);
        if (Input.GetKeyDown(KeyCode.Alpha9)) AdjustVolume(1, -0.1f);
        if (Input.GetKeyDown(KeyCode.Alpha0)) AdjustVolume(1,  0.1f);
        if (Input.GetKeyDown(KeyCode.Minus))  AdjustVolume(2, -0.1f);
        if (Input.GetKeyDown(KeyCode.Equals)) AdjustVolume(2,  0.1f);
    }

    void AdjustVolume(int channel, float delta)
    {
        string label;
        if (channel == 0)
        {
            volAmbient = Mathf.Clamp01(volAmbient + delta);
            PlayerPrefs.SetFloat(PrefAmbient, volAmbient);
            label = "AMBIENTE " + Mathf.RoundToInt(volAmbient * 100f) + "%";
        }
        else if (channel == 1)
        {
            volEngine = Mathf.Clamp01(volEngine + delta);
            PlayerPrefs.SetFloat(PrefEngine, volEngine);
            label = "MOTOR " + Mathf.RoundToInt(volEngine * 100f) + "%";
        }
        else
        {
            volSfx = Mathf.Clamp01(volSfx + delta);
            PlayerPrefs.SetFloat(PrefSfx, volSfx);
            label = "EFEITOS " + Mathf.RoundToInt(volSfx * 100f) + "%";
        }
        PlayerPrefs.Save();
        ShowUi(label, 1.6f);
    }

    void UpdateUi(float dt)
    {
        if (uiText == null) return;
        if (muted)
        {
            if (!uiText.enabled || uiText.text != "MUDO (M)")
            {
                uiText.text = "MUDO (M)";
                uiText.enabled = true;
            }
            return;
        }
        if (uiTimer > 0f)
        {
            uiTimer -= dt;
            if (!uiText.enabled || uiText.text != uiMessage)
            {
                uiText.text = uiMessage;
                uiText.enabled = true;
            }
        }
        else if (uiText.enabled)
        {
            uiText.enabled = false;
        }
    }

    // ---------------- mudancas de estado do jogo ----------------
    void DetectStateChanges(bool inCar)
    {
        // Porta do carro ao entrar/sair.
        if (inCar != prevInCar)
        {
            prevInCar = inCar;
            PlayOneShot(clipDoor, 0.85f, inCar ? 0.95f : 1.05f, 0f,
                        player.position, Vector3.zero, 100);
            // Partida do motor ao entrar (o loop do motor sobe por cima).
            if (inCar)
                PlayOneShot(clipStarter, 0.7f, Rand(0.97f, 1.03f), 0f,
                            player.position, Vector3.zero, 85);
            stepDistance = 0f;
        }

        // Missao tem prioridade; se ela mudou, o dinheiro do mesmo frame
        // nao toca junto (evita dois jingles sobrepostos).
        if (game.missionStage != prevMission)
        {
            prevMission = game.missionStage;
            prevMoney = game.money;
            PlayOneShot(clipMission, 0.8f, 1f, 0f, player.position, Vector3.zero, 70);
        }
        else if (game.money != prevMoney)
        {
            bool gained = game.money > prevMoney;
            prevMoney = game.money;
            PlayOneShot(clipMoney, 0.65f, gained ? 1f : 0.68f, 0f,
                        player.position, Vector3.zero, 90);
        }

        // Dano: baque grave discreto, com cooldown.
        hurtCooldown -= Time.deltaTime;
        if (game.health < prevHealth - 4f && hurtCooldown <= 0f && clipSteps != null)
        {
            hurtCooldown = 0.6f;
            PlayOneShot(clipSteps[0], 0.9f, 0.55f, 0f, player.position, Vector3.zero, 95);
        }
        prevHealth = game.health;
    }

    // ---------------- motor ----------------
    void UpdateEngine(float dt, bool driving)
    {
        float speed = (carRb != null) ? carRb.linearVelocity.magnitude : 0f;
        float speedDrop = prevCarSpeed - speed; // antes de sobrescrever
        float accel = dt > 0f ? (speed - prevCarSpeed) / dt : 0f;
        prevCarSpeed = speed;
        smoothedAccel = Mathf.Lerp(smoothedAccel, accel, 1f - Mathf.Exp(-5f * dt));

        // Teclado/gamepad (eixo) + pedais touch: sem o TouchInput o giro
        // nao respondia ao acelerador no celular.
        float throttle = driving
            ? Mathf.Abs(Mathf.Clamp(
                Input.GetAxis("Vertical") + TouchInput.Throttle, -1f, 1f))
            : 0f;

        // Marchas simuladas: o giro sobe dentro da marcha e cai na troca,
        // como num carro de verdade. Marcha a cada ~13 m/s.
        float gearSpan = 13f;
        float inGear = Mathf.Repeat(speed, gearSpan) / gearSpan;
        float rpm01 = Mathf.Clamp01(0.16f + inGear * 0.62f
                                    + throttle * 0.22f
                                    + Mathf.Clamp(smoothedAccel, -2f, 6f) * 0.02f);
        if (speed < 0.5f) rpm01 = Mathf.Clamp01(0.14f + throttle * 0.3f); // marcha lenta / acelerando parado

        float targetPitch = Mathf.Lerp(0.68f, 2.45f, rpm01);
        // Sobe rapido ao acelerar, desce mais devagar (inercia do motor);
        // MoveTowards linear soava como sirene na troca de marcha.
        float rate = targetPitch > enginePitch ? 7f : 4f;
        enginePitch = Mathf.Lerp(enginePitch, targetPitch, 1f - Mathf.Exp(-rate * dt));
        srcEngine.pitch = enginePitch;
        engineFilter.cutoffFrequency = Mathf.Lerp(500f, 2800f, rpm01);
        if (engineDistortion != null)
            engineDistortion.distortionLevel = 0.06f + 0.22f * rpm01 * throttle
                                             + 0.08f * rpm01;

        float targetVol = driving
            ? (0.28f + 0.40f * rpm01) * volEngine * master
            : 0f;
        engineLevel = Mathf.Lerp(engineLevel, targetVol, 1f - Mathf.Exp(-3f * dt));
        SetLoop(srcEngine, targetVol, dt, driving ? 2.5f : 1.6f);

        // Baque de colisao: queda brusca de velocidade dirigindo.
        collisionCooldown -= dt;
        if (driving && collisionCooldown <= 0f && speedDrop > 5.5f
            && clipDoor != null)
        {
            collisionCooldown = 0.8f;
            float strength = Mathf.Clamp01(speedDrop / 14f);
            PlayOneShot(clipDoor, 0.5f + 0.5f * strength, 0.5f, 0f,
                        player.position, Vector3.zero, 80);
        }
    }

    // Derrapagem: curva forte em velocidade ou frenagem brusca.
    void UpdateSkid(float dt, bool driving)
    {
        float target = 0f;
        if (driving && carRb != null)
        {
            float speed = carRb.linearVelocity.magnitude;
            float steer = Mathf.Abs(Mathf.Clamp(
                Input.GetAxis("Horizontal") + TouchInput.Steer, -1f, 1f));
            float lateral = steer * Mathf.Clamp01((speed - 11f) / 18f);
            float braking = Mathf.Clamp01((-smoothedAccel - 7f) / 8f)
                          * Mathf.Clamp01(speed / 16f);
            target = Mathf.Max(lateral, braking) * 0.38f * volSfx * master;
        }
        SetLoop(srcSkid, target, dt, target > 0f ? 3.5f : 2.5f);
    }

    // ---------------- passos e aterrissagem ----------------
    void UpdateFootsteps(float dt, bool playing, bool inCar)
    {
        Vector3 pos = player.position;
        float speed;
        bool grounded;
        if (playerCC != null)
        {
            Vector3 v = playerCC.velocity;
            speed = Mathf.Sqrt(v.x * v.x + v.z * v.z);
            grounded = playerCC.isGrounded;
        }
        else
        {
            Vector3 d = pos - prevPlayerPos;
            speed = dt > 0f ? Mathf.Sqrt(d.x * d.x + d.z * d.z) / dt : 0f;
            grounded = true;
        }
        prevPlayerPos = pos;

        if (!playing || inCar)
        {
            stepDistance = 0f;
            wasGrounded = grounded;
            airTime = 0f;
            return;
        }

        // Aterrissagem apos pulo/queda.
        if (!grounded) airTime += dt;
        if (grounded && !wasGrounded && airTime > 0.32f && clipSteps != null)
            PlayOneShot(clipSteps[stepVariant], 0.95f, 0.72f, 0f, pos, Vector3.zero, 110);
        if (grounded) airTime = 0f;
        wasGrounded = grounded;

        if (!grounded || speed < 0.45f)
        {
            // Mantem o proximo passo "quase pronto" ao retomar o movimento.
            stepDistance = Mathf.Min(stepDistance, 0.9f);
            return;
        }

        // Distancia por passada cresce com a velocidade (andar -> correr).
        float stride = Mathf.Lerp(1.45f, 2.75f, Mathf.InverseLerp(1f, 7f, speed));
        stepDistance += speed * dt;
        if (stepDistance >= stride && clipSteps != null)
        {
            stepDistance = 0f;
            stepVariant = (stepVariant + 1) % clipSteps.Length;
            float vol = Mathf.Lerp(0.32f, 0.62f, Mathf.InverseLerp(1f, 7f, speed));
            float pitch = (stepVariant % 2 == 0) ? 0.94f : 1.06f; // pe esquerdo/direito
            // Superficie pela regiao: areia da orla (grave/abafado), grama
            // do interior, asfalto na cidade; molhado espirra (agudo).
            if (pos.z < -20f) { pitch *= 0.78f; vol *= 0.85f; }
            else if (pos.z > 190f) { pitch *= 0.88f; }
            var wx = FrontierWeather.I;
            if (wx != null && wx.Wetness > 0.35f) pitch *= 1.18f;
            PlayOneShot(clipSteps[stepVariant], vol, pitch, 0f, pos, Vector3.zero, 120);
        }
    }

    // ---------------- ambiente por regiao / horario / clima ----------------
    static float Smooth01(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    void UpdateAmbience(float dt, bool playing, bool driving)
    {
        Vector3 pos = player.position;
        float hour = Mathf.Repeat(game.timeOfDay, 24f);
        // Luz do dia: 0 a noite, 1 com sol alto (6h-18h, suave no amanhecer/entardecer).
        float sun = Mathf.Sin((hour - 6f) / 12f * Mathf.PI);
        float daylight = Smooth01(0.02f, 0.38f, sun);
        float night = 1f - daylight;
        bool raining = game.raining;
        // Intensidade real do clima (chuva leve != tempestade); sem o
        // sistema de clima, cai no binario antigo.
        var wx = FrontierWeather.I;
        float rain01 = wx != null ? wx.RainIntensity : (raining ? 0.6f : 0f);
        float wind01 = wx != null ? wx.WindStrength : 0.3f;

        // Regioes do mapa: orla z<-20, metropole z 0..170, interior z>190,
        // industrial x>90. Transicoes suaves nas bordas (crossfade natural).
        float seaFactor = 1f - Smooth01(-38f, 28f, pos.z);            // spawn (0,1,-32) = orla forte
        float cityFactor = Smooth01(-14f, 22f, pos.z)
                         * (1f - Smooth01(148f, 186f, pos.z))
                         * (1f - Smooth01(72f, 104f, pos.x))
                         * Smooth01(-190f, -130f, pos.x);
        float farmFactor = Smooth01(172f, 212f, pos.z);
        float industrialFactor = Smooth01(76f, 108f, pos.x)
                               * Smooth01(-20f, 20f, pos.z)
                               * (1f - Smooth01(170f, 210f, pos.z));
        float openCountry = Mathf.Max(farmFactor, seaFactor * 0.7f);

        float menuDuck = playing ? 1f : 0.35f;
        // Ducking: ambiente recua sob motor/sirene em vez de somar tudo
        // ate clipar (Unity nao tem limiter; quem limita e a mixagem).
        float duck = 1f - Mathf.Clamp01(engineLevel * 0.45f + sirenLevel * 0.5f);
        float amb = volAmbient * master * menuDuck * duck;
        float carSpeed = (driving && carRb != null) ? carRb.linearVelocity.magnitude : 0f;

        // Vento: base sempre presente, mais forte no campo/orla, na chuva,
        // em altitude e como "vento no carro" em velocidade.
        float windTarget = (0.06f + 0.16f * wind01 + 0.10f * openCountry
                            + Mathf.Clamp01(pos.y / 60f) * 0.10f
                            + Mathf.Clamp01(carSpeed / 45f) * 0.22f) * amb;
        SetLoop(srcWind, windTarget, dt, 0.30f);

        // Mar: volume pela proximidade da praia (z baixo).
        float seaTarget = 0.52f * Mathf.Pow(seaFactor, 1.4f)
                        * (1f - 0.3f * rain01) * (0.8f + 0.35f * wind01) * amb;
        SetLoop(srcSea, seaTarget, dt, 0.28f);

        // Chuva proporcional a intensidade, pitch sobe na tempestade.
        srcRain.pitch = 0.92f + 0.18f * rain01;
        SetLoop(srcRain, 0.58f * rain01 * amb, dt, 0.45f);

        // Passaros de dia (interior/fazenda e orla), somem na chuva/noite.
        float birdsTarget = 0.34f * daylight
                          * Mathf.Max(farmFactor, seaFactor * 0.55f)
                          * (1f - 0.92f * rain01) * amb;
        // Deriva lenta de pitch mascara o loop de 5 s.
        srcBirds.pitch = 1f + 0.04f * Mathf.Sin(Time.time * 0.07f);
        SetLoop(srcBirds, birdsTarget, dt, 0.25f);

        // Grilos a noite, mais no campo; fracos na cidade.
        float cricketsTarget = 0.30f * night
                             * Mathf.Clamp01(0.25f + farmFactor + seaFactor * 0.5f
                                             - cityFactor * 0.45f)
                             * (1f - 0.85f * rain01) * amb;
        srcCrickets.pitch = 1f + 0.03f * Mathf.Sin(Time.time * 0.05f + 2f);
        SetLoop(srcCrickets, cricketsTarget, dt, 0.25f);

        // Zumbido urbano / industrial: ronco grave, pitch mais baixo no
        // distrito industrial; cidade mais viva de dia.
        float cityTarget = (0.20f * cityFactor * (0.55f + 0.45f * daylight)
                            + 0.24f * industrialFactor) * amb;
        srcCity.pitch = Mathf.Lerp(0.92f, 0.58f, industrialFactor);
        SetLoop(srcCity, cityTarget, dt, 0.28f);

        // Trovao sincronizado ao relampago do FrontierWeather: o clarao
        // agenda o trovao com atraso = distancia/velocidade do som
        // (70-170 m => 0,2-0,5 s) e volume pela distancia. Sem clima,
        // volta o trovao aleatorio durante a chuva.
        if (wx != null)
        {
            float flash = wx.LightningFlash;
            if (flash > 0.6f && prevFlash <= 0.6f && playing)
            {
                thunderAt = Time.time + wx.LastStrikeDistance / 343f;
                thunderVol = Mathf.Lerp(0.9f, 0.4f,
                    Mathf.Clamp01((wx.LastStrikeDistance - 70f) / 100f));
            }
            prevFlash = flash;
            if (thunderAt > 0f && Time.time >= thunderAt)
            {
                thunderAt = -1f;
                PlayOneShot(clipThunder, thunderVol, Rand(0.88f, 1.02f),
                            0f, pos, Vector3.zero, 75);
            }
        }
        else if (raining && playing)
        {
            thunderTimer -= dt;
            if (thunderTimer <= 0f)
            {
                thunderTimer = Rand(7f, 19f);
                PlayOneShot(clipThunder, Rand(0.45f, 0.85f), Rand(0.85f, 1.05f),
                            0f, pos, Vector3.zero, 75);
            }
        }
        else if (thunderTimer < 3f) thunderTimer = Rand(4f, 10f);
    }

    // ---------------- sirene espacial ----------------
    void UpdateSiren(float dt, bool playing)
    {
        bool active = playing && game.wanted > 0;
        if (active)
        {
            if (police != null)
            {
                srcSiren.transform.position = police.transform.position + Vector3.up * 1.2f;
            }
            else
            {
                // Sem viatura na cena: fonte 3D orbitando atras do jogador,
                // para a sirene continuar espacial e audivel.
                float a = Time.time * 0.35f;
                srcSiren.transform.position = player.position
                    + new Vector3(Mathf.Sin(a), 0.15f, Mathf.Cos(a)) * 34f;
            }
            float target = Mathf.Min(0.85f, 0.42f + 0.09f * game.wanted)
                         * volSfx * master;
            // Procurado alto = sirene mais aguda/urgente (yelp).
            srcSiren.pitch = game.wanted >= 4 ? 1.55f : 1f;
            sirenLevel = Mathf.Lerp(sirenLevel, target, 1f - Mathf.Exp(-3f * dt));
            SetLoop(srcSiren, target, dt, 1.1f);
        }
        else
        {
            sirenLevel = Mathf.Lerp(sirenLevel, 0f, 1f - Mathf.Exp(-3f * dt));
            SetLoop(srcSiren, 0f, dt, 1.4f);
        }
    }

    // ---------------- buzina (H) ----------------
    void UpdateHorn(float dt, bool driving)
    {
        bool honking = driving && Input.GetKey(KeyCode.H) && clipHorn != null;
        if (honking)
        {
            if (hornVoice < 0)
            {
                hornVoice = GrabVoice(65);
                if (hornVoice < 0) return; // todas as vozes mais importantes
                AudioSource src = pool[hornVoice];
                src.clip = clipHorn;
                src.loop = true;
                src.spatialBlend = 0f;
                src.priority = 65;
                src.pitch = 1f;
                src.volume = 0f;
                poolVelocity[hornVoice] = Vector3.zero;
                src.Play();
            }
            AudioSource horn = pool[hornVoice];
            horn.volume = Mathf.MoveTowards(horn.volume, 0.75f * volSfx * master, 7f * dt);
        }
        else if (hornVoice >= 0)
        {
            AudioSource horn = pool[hornVoice];
            horn.volume = Mathf.MoveTowards(horn.volume, 0f, 9f * dt);
            if (horn.volume <= 0.001f)
            {
                horn.Stop();
                horn.loop = false;
                hornVoice = -1;
            }
        }
    }

    // ---------------- eventos espaciais ocasionais ----------------
    void UpdateOccasionalEvents(float dt, bool playing, bool inCar)
    {
        if (!playing) return;
        Vector3 pos = player.position;
        float hour = Mathf.Repeat(game.timeOfDay, 24f);
        float sun = Mathf.Sin((hour - 6f) / 12f * Mathf.PI);
        float daylight = Smooth01(0.02f, 0.38f, sun);
        float farmFactor = Smooth01(172f, 212f, pos.z);
        float seaFactor = 1f - Smooth01(-38f, 28f, pos.z);
        float cityFactor = Smooth01(-14f, 22f, pos.z)
                         * (1f - Smooth01(148f, 186f, pos.z))
                         * (1f - Smooth01(72f, 104f, pos.x));

        // Passaro proximo (3D) de dia no campo/orla.
        chirpTimer -= dt;
        if (chirpTimer <= 0f)
        {
            chirpTimer = Rand(4f, 10f);
            if (daylight > 0.4f && !game.raining
                && Mathf.Max(farmFactor, seaFactor) > 0.35f)
            {
                Vector3 at = pos + new Vector3(Rand(-18f, 18f), Rand(3f, 7f), Rand(-18f, 18f));
                PlayOneShot(clipChirp, 0.5f, Rand(0.9f, 1.15f), 1f, at, Vector3.zero, 150);
            }
        }

        // Animal na fazenda/interior (3D, distante).
        mooTimer -= dt;
        if (mooTimer <= 0f)
        {
            mooTimer = Rand(12f, 26f);
            if (farmFactor > 0.4f && daylight > 0.15f)
            {
                float ang = Rand(0f, Mathf.PI * 2f);
                float dist = Rand(16f, 38f);
                Vector3 at = pos + new Vector3(Mathf.Sin(ang) * dist, 1f, Mathf.Cos(ang) * dist);
                PlayOneShot(clipMoo, 0.65f, Rand(0.9f, 1.08f), 1f, at, Vector3.zero, 145);
            }
        }

        // Carro de transito passando perto (3D, fonte em movimento).
        trafficTimer -= dt;
        if (trafficTimer <= 0f)
        {
            trafficTimer = Rand(6f, 14f);
            if (cityFactor > 0.35f)
            {
                float side = Next01() < 0.5f ? -1f : 1f;
                Vector3 right = player.right; right.y = 0f; right.Normalize();
                Vector3 fwd = player.forward; fwd.y = 0f; fwd.Normalize();
                Vector3 start = pos + right * (side * 38f) + fwd * Rand(-6f, 10f) + Vector3.up * 0.6f;
                Vector3 vel = right * (-side * Rand(11f, 16f));
                PlayOneShot(clipWhoosh, 0.55f, Rand(0.92f, 1.08f), 1f, start, vel, 140);
            }
        }
    }

    // ========================================================================
    // Pool de one-shots
    // ========================================================================
    // priority: menor = mais importante (convencao da Unity).
    // Retorna -1 se nao houver voz livre nem vitima aceitavel.
    int GrabVoice(int priority)
    {
        // 1) voz livre; 2) rouba a MENOS importante (maior priority) e,
        //    em empate, a mais antiga. Nunca a buzina ativa.
        //    (Antes escolhia o menor score = matava justamente o som
        //    mais importante do pool, ex. o jingle de missao.)
        int best = -1;
        float bestScore = float.MinValue;
        for (int i = 0; i < PoolSize; i++)
        {
            if (i == hornVoice) continue;
            if (!pool[i].isPlaying) return i;
            float age = Mathf.Min(Time.time - poolStartedAt[i], 10f);
            float score = pool[i].priority * 1000f + age;
            if (score > bestScore) { bestScore = score; best = i; }
        }
        if (best < 0) return -1;
        // Som novo menos importante que todas as vozes ocupadas: descarta
        // o novo em vez de matar missao/dinheiro por um passaro.
        if (priority > pool[best].priority + 20) return -1;
        pool[best].Stop();
        return best;
    }

    void PlayOneShot(AudioClip clip, float volume, float pitch, float spatial,
                     Vector3 position, Vector3 velocity, int priority)
    {
        if (clip == null || master <= 0.001f || pool == null) return;
        int i = GrabVoice(priority);
        if (i < 0) return;
        AudioSource src = pool[i];
        src.clip = clip;
        src.loop = false;
        src.spatialBlend = spatial;
        src.priority = priority;
        src.pitch = pitch;
        src.volume = volume * volSfx * master;
        if (spatial > 0f)
        {
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            src.minDistance = 5f;
            src.maxDistance = 140f;
            src.dopplerLevel = 0.7f;
        }
        src.transform.position = position;
        poolVelocity[i] = velocity;
        poolStartedAt[i] = Time.time;
        src.Play();
    }

    void UpdatePoolMotion(float dt)
    {
        for (int i = 0; i < PoolSize; i++)
        {
            if (poolVelocity[i] != Vector3.zero && pool[i].isPlaying)
                pool[i].transform.position += poolVelocity[i] * dt;
            else if (!pool[i].isPlaying)
                poolVelocity[i] = Vector3.zero;
        }
    }

    // Loop com crossfade: sobe/desce o volume suavemente, liga a fonte so
    // quando audivel e desliga quando o fade termina (economia de CPU).
    void SetLoop(AudioSource src, float target, float dt, float rate)
    {
        if (src == null || src.clip == null) return; // clip ainda sintetizando
        if (target > 0.001f && !src.isPlaying)
        {
            src.volume = 0f;
            src.Play();
        }
        src.volume = Mathf.MoveTowards(src.volume, target, rate * dt);
        if (target <= 0.001f && src.volume <= 0.001f && src.isPlaying)
            src.Stop();
    }

    void FadeAllLoopsToZero(float dt)
    {
        SetLoop(srcWind, 0f, dt, 0.6f);
        SetLoop(srcSea, 0f, dt, 0.6f);
        SetLoop(srcRain, 0f, dt, 0.6f);
        SetLoop(srcBirds, 0f, dt, 0.6f);
        SetLoop(srcCrickets, 0f, dt, 0.6f);
        SetLoop(srcCity, 0f, dt, 0.6f);
        SetLoop(srcEngine, 0f, dt, 1.6f);
        SetLoop(srcSiren, 0f, dt, 1.4f);
        SetLoop(srcSkid, 0f, dt, 2.5f);
    }

    // ========================================================================
    // Sintese dos clips
    // ========================================================================
    // (A sintese vive no TickBuild, escalonada — nao voltar a gerar tudo
    // de uma vez no Awake.)

    AudioClip ToClip(string name, float[] data)
    {
        var clip = AudioClip.Create(name, data.Length, 1, SampleRate, false);
        clip.SetData(data, 0);
        return clip;
    }

    float[] Buffer(float seconds) { return new float[Mathf.RoundToInt(seconds * SampleRate)]; }

    // Ruido branco deterministico.
    float[] Noise(int n)
    {
        var a = new float[n];
        for (int i = 0; i < n; i++) a[i] = NextNoise();
        return a;
    }

    // Passa-baixas de 1 polo CIRCULAR: o filtro "da a volta" no buffer,
    // entao o loop nao tem clique na emenda. Repetir = corte mais fechado.
    void CircularLowPass(float[] a, float alpha, int passes)
    {
        for (int p = 0; p < passes; p++)
        {
            float prev = a[a.Length - 1];
            for (int i = 0; i < a.Length; i++)
            {
                prev += alpha * (a[i] - prev);
                a[i] = prev;
            }
        }
    }

    void Normalize(float[] a, float peak)
    {
        float max = 0.0001f;
        for (int i = 0; i < a.Length; i++)
            max = Mathf.Max(max, Mathf.Abs(a[i]));
        float gain = peak / max;
        for (int i = 0; i < a.Length; i++) a[i] *= gain;
    }

    // Modulacao de amplitude com ciclos inteiros no buffer (loop perfeito).
    void AmCycles(float[] a, float cycles, float depth, float phase)
    {
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / a.Length;
            a[i] *= 1f - depth + depth * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * cycles * t + phase));
        }
    }

    // ---------------- ambientes em loop ----------------
    AudioClip MakeWind()
    {
        float[] a = Noise(Buffer(4f).Length);
        CircularLowPass(a, 0.045f, 3);
        AmCycles(a, 2f, 0.55f, 0f);
        AmCycles(a, 5f, 0.30f, 1.7f);
        Normalize(a, 0.75f);
        return ToClip("Frontier_Wind", a);
    }

    AudioClip MakeSea()
    {
        int n = Buffer(6f).Length;
        float[] low = Noise(n);
        CircularLowPass(low, 0.03f, 3);
        float[] hiss = Noise(n);
        CircularLowPass(hiss, 0.22f, 2);
        var a = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = (float)i / n;
            // Onda de ~6s: avanca (espuma) e recua, 1 ciclo inteiro no loop.
            float swell = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * t - Mathf.PI * 0.5f);
            float foam = Mathf.Pow(swell, 2.2f);
            a[i] = low[i] * (0.45f + 0.75f * swell) + hiss[i] * 0.35f * foam;
        }
        Normalize(a, 0.85f);
        return ToClip("Frontier_Sea", a);
    }

    AudioClip MakeRain()
    {
        int n = Buffer(3f).Length;
        float[] raw = Noise(n);
        float[] low = (float[])raw.Clone();
        CircularLowPass(low, 0.16f, 2);
        float[] rumble = Noise(n);
        CircularLowPass(rumble, 0.02f, 3);
        var a = new float[n];
        for (int i = 0; i < n; i++)
        {
            float patter = raw[i] - low[i];        // passa-altas: gotas
            a[i] = patter * 0.85f + rumble[i] * 0.55f;
        }
        Normalize(a, 0.7f);
        return ToClip("Frontier_Rain", a);
    }

    // Canto de passaro: varredura de frequencia com envelope suave.
    void AddChirp(float[] a, float startSec, float durSec, float f0, float f1, float amp)
    {
        int start = Mathf.RoundToInt(startSec * SampleRate);
        int count = Mathf.RoundToInt(durSec * SampleRate);
        float phase = 0f;
        for (int i = 0; i < count; i++)
        {
            int idx = start + i;
            if (idx < 0 || idx >= a.Length) continue;
            float t = (float)i / count;
            float freq = Mathf.Lerp(f0, f1, t) * (1f + 0.06f * Mathf.Sin(t * 40f));
            phase += 2f * Mathf.PI * freq / SampleRate;
            float env = Mathf.Sin(Mathf.PI * t);
            env *= env;
            a[idx] += amp * env * (Mathf.Sin(phase) + 0.25f * Mathf.Sin(phase * 2f));
        }
    }

    AudioClip MakeBirdsLoop()
    {
        float[] a = Buffer(5f);
        // Frases esparsas de passaros diferentes, silencio entre elas.
        AddChirp(a, 0.15f, 0.16f, 3400f, 4600f, 0.30f);
        AddChirp(a, 0.38f, 0.13f, 4200f, 3100f, 0.26f);
        AddChirp(a, 0.58f, 0.18f, 3600f, 4900f, 0.28f);
        AddChirp(a, 1.55f, 0.22f, 2600f, 3400f, 0.22f);
        AddChirp(a, 1.85f, 0.15f, 3000f, 2400f, 0.20f);
        AddChirp(a, 2.80f, 0.12f, 4800f, 5600f, 0.20f);
        AddChirp(a, 2.98f, 0.12f, 5200f, 4300f, 0.18f);
        AddChirp(a, 3.16f, 0.14f, 4600f, 5800f, 0.20f);
        AddChirp(a, 4.20f, 0.20f, 3100f, 3900f, 0.24f);
        AddChirp(a, 4.48f, 0.16f, 3700f, 2900f, 0.20f);
        Normalize(a, 0.8f);
        return ToClip("Frontier_Birds", a);
    }

    AudioClip MakeCrickets()
    {
        float[] a = Buffer(3f);
        // Tres grilos: seno agudo pulsado. Pulsos com ciclos inteiros no
        // buffer (13/17/11 Hz x 3s) = loop sem clique.
        AddCricket(a, 4300f, 13f, 0f, 0.20f);
        AddCricket(a, 4750f, 17f, 2.1f, 0.14f);
        AddCricket(a, 3950f, 11f, 4.0f, 0.11f);
        Normalize(a, 0.65f);
        return ToClip("Frontier_Crickets", a);
    }

    void AddCricket(float[] a, float freq, float pulseHz, float phase, float amp)
    {
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            float gate = Mathf.Max(0f, Mathf.Sin(2f * Mathf.PI * pulseHz * t + phase));
            gate = Mathf.Pow(gate, 6f);
            a[i] += amp * gate * Mathf.Sin(2f * Mathf.PI * freq * t + phase);
        }
    }

    AudioClip MakeCity()
    {
        int n = Buffer(4f).Length;
        float[] a = Noise(n);
        CircularLowPass(a, 0.018f, 3);              // ronco grave de transito
        AmCycles(a, 1f, 0.35f, 0.6f);
        AmCycles(a, 3f, 0.20f, 2.2f);
        for (int i = 0; i < n; i++)
        {
            float t = (float)i / SampleRate;
            a[i] += 0.10f * Mathf.Sin(2f * Mathf.PI * 50f * t)    // zumbido eletrico
                  + 0.05f * Mathf.Sin(2f * Mathf.PI * 100f * t);
        }
        Normalize(a, 0.8f);
        return ToClip("Frontier_City", a);
    }

    // ---------------- motor / sirene / buzina ----------------
    AudioClip MakeEngine()
    {
        // Fundamental de 60 Hz em 0,5s = 30 ciclos inteiros: loop perfeito.
        // Harmonicos decrescentes dao o timbre de motor; o pitch da fonte
        // simula o giro (0,68 marcha lenta -> 2,45 giro alto).
        float[] a = Buffer(0.5f);
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            float s = 0f;
            for (int k = 1; k <= 9; k++)
            {
                float amp = 1f / Mathf.Pow(k, 1.25f);
                if (k % 2 == 0) amp *= 0.55f;       // impares mais fortes
                s += amp * Mathf.Sin(2f * Mathf.PI * 60f * k * t + k * 0.7f);
            }
            // Pulsacao de combustao (30 Hz, ciclos inteiros no buffer).
            s *= 0.78f + 0.22f * Mathf.Sin(2f * Mathf.PI * 30f * t);
            a[i] = s;
        }
        Normalize(a, 0.85f);
        return ToClip("Frontier_Engine", a);
    }

    AudioClip MakeSiren()
    {
        // Wail classico 700<->1400 Hz em 2s. Frequencia media 1050 Hz x 2s =
        // 2100 ciclos inteiros: a fase fecha exata no loop.
        float[] a = Buffer(2f);
        float phase = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / a.Length;
            float tri = 1f - Mathf.Abs(2f * t - 1f);          // 0->1->0
            float freq = Mathf.Lerp(700f, 1400f, tri);
            phase += 2f * Mathf.PI * freq / SampleRate;
            a[i] = Mathf.Sin(phase) + 0.18f * Mathf.Sin(phase * 2f);
        }
        Normalize(a, 0.8f);
        return ToClip("Frontier_Siren", a);
    }

    AudioClip MakeHorn()
    {
        // Dois tons (392 + 494 Hz) com harmonicos, 1s = ciclos inteiros.
        float[] a = Buffer(1f);
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            a[i] = 0.55f * Mathf.Sin(2f * Mathf.PI * 392f * t)
                 + 0.45f * Mathf.Sin(2f * Mathf.PI * 494f * t)
                 + 0.20f * Mathf.Sin(2f * Mathf.PI * 784f * t)
                 + 0.14f * Mathf.Sin(2f * Mathf.PI * 988f * t);
        }
        Normalize(a, 0.85f);
        return ToClip("Frontier_Horn", a);
    }

    // ---------------- one-shots ----------------
    AudioClip MakeStep(int variant)
    {
        float[] a = Buffer(0.18f);
        float cutoff = 0.16f + variant * 0.07f;     // cada variante um "chao"
        float thumpFreq = 72f + variant * 11f;
        float prev = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            prev += cutoff * (NextNoise() - prev);
            float env = Mathf.Exp(-t * 34f);
            float thump = Mathf.Sin(2f * Mathf.PI * thumpFreq * t) * Mathf.Exp(-t * 30f);
            a[i] = prev * 1.6f * env + thump * 0.55f;
        }
        Normalize(a, 0.8f);
        return ToClip("Frontier_Step" + variant, a);
    }

    AudioClip MakeDoor()
    {
        float[] a = Buffer(0.38f);
        float prev = 0f, phase = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            prev += 0.10f * (NextNoise() - prev);
            float freq = Mathf.Lerp(125f, 58f, Mathf.Clamp01(t / 0.22f));
            phase += 2f * Mathf.PI * freq / SampleRate;
            float thump = Mathf.Sin(phase) * Mathf.Exp(-t * 16f);
            float latch = (t > 0.09f && t < 0.13f)
                ? NextNoise() * 0.5f * Mathf.Exp(-(t - 0.09f) * 90f) : 0f;
            a[i] = thump * 0.9f + prev * 1.3f * Mathf.Exp(-t * 26f) + latch;
        }
        Normalize(a, 0.9f);
        return ToClip("Frontier_Door", a);
    }

    void AddNote(float[] a, float startSec, float durSec, float freq, float amp)
    {
        int start = Mathf.RoundToInt(startSec * SampleRate);
        int count = Mathf.RoundToInt(durSec * SampleRate);
        for (int i = 0; i < count; i++)
        {
            int idx = start + i;
            if (idx < 0 || idx >= a.Length) continue;
            float t = (float)i / SampleRate;
            float env = Mathf.Exp(-t * 7f) * Mathf.Clamp01(t * 220f);
            a[idx] += amp * env * (Mathf.Sin(2f * Mathf.PI * freq * t)
                                   + 0.30f * Mathf.Sin(2f * Mathf.PI * freq * 2f * t)
                                   + 0.10f * Mathf.Sin(2f * Mathf.PI * freq * 3f * t));
        }
    }

    AudioClip MakeMoney()
    {
        float[] a = Buffer(0.5f);
        AddNote(a, 0.00f, 0.32f, 1318.5f, 0.42f);   // Mi6
        AddNote(a, 0.09f, 0.38f, 1760.0f, 0.46f);   // La6 - "cha-ching"
        Normalize(a, 0.85f);
        return ToClip("Frontier_Money", a);
    }

    AudioClip MakeMission()
    {
        float[] a = Buffer(1.0f);
        AddNote(a, 0.00f, 0.55f, 523.25f, 0.40f);   // Do5
        AddNote(a, 0.14f, 0.55f, 659.25f, 0.40f);   // Mi5
        AddNote(a, 0.28f, 0.60f, 783.99f, 0.42f);   // Sol5
        AddNote(a, 0.44f, 0.56f, 1046.5f, 0.46f);   // Do6
        Normalize(a, 0.9f);
        return ToClip("Frontier_Mission", a);
    }

    AudioClip MakeThunder()
    {
        float[] a = Buffer(2.6f);
        float prev = 0f, prev2 = 0f;
        // Pontos de controle p/ o ronco "rolar" de forma irregular.
        float[] ctrl = new float[14];
        for (int i = 0; i < ctrl.Length; i++) ctrl[i] = Rand(0.35f, 1f);
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            float noise = NextNoise();
            prev += 0.035f * (noise - prev);
            prev2 += 0.012f * (prev - prev2);
            float ct = t / 2.6f * (ctrl.Length - 1);
            int ci = Mathf.Min(ctrl.Length - 2, (int)ct);
            float roll = Mathf.Lerp(ctrl[ci], ctrl[ci + 1], ct - ci);
            float env = Mathf.Clamp01(t * 14f) * Mathf.Exp(-t * 1.55f);
            float crack = (t < 0.10f) ? noise * 0.55f * Mathf.Exp(-t * 42f) : 0f;
            a[i] = prev2 * 3.2f * roll * env + crack;
        }
        Normalize(a, 0.95f);
        return ToClip("Frontier_Thunder", a);
    }

    AudioClip MakeChirp()
    {
        float[] a = Buffer(0.55f);
        AddChirp(a, 0.02f, 0.14f, 3300f, 4700f, 0.5f);
        AddChirp(a, 0.22f, 0.12f, 4400f, 3400f, 0.45f);
        AddChirp(a, 0.38f, 0.15f, 3700f, 5100f, 0.42f);
        Normalize(a, 0.85f);
        return ToClip("Frontier_Chirp", a);
    }

    AudioClip MakeMoo()
    {
        float[] a = Buffer(1.25f);
        float phase = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            float u = t / 1.25f;
            float freq = Mathf.Lerp(118f, 84f, u)
                       * (1f + 0.03f * Mathf.Sin(2f * Mathf.PI * 5.5f * t));
            phase += 2f * Mathf.PI * freq / SampleRate;
            float env = Mathf.Sin(Mathf.PI * Mathf.Pow(u, 0.8f));
            float s = Mathf.Sin(phase)
                    + 0.55f * Mathf.Sin(phase * 2f)
                    + 0.30f * Mathf.Sin(phase * 3f)
                    + 0.14f * Mathf.Sin(phase * 4f);
            a[i] = s * env * env;
        }
        Normalize(a, 0.85f);
        return ToClip("Frontier_Moo", a);
    }

    AudioClip MakeWhoosh()
    {
        float[] a = Buffer(2.0f);
        float prev = 0f, prev2 = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            float u = t / 2.0f;
            float noise = NextNoise();
            prev += 0.14f * (noise - prev);
            prev2 += 0.045f * (noise - prev2);
            float env = Mathf.Sin(Mathf.PI * u);
            a[i] = (prev - prev2 * 0.7f) * env * env;   // banda media = pneu/vento
        }
        Normalize(a, 0.85f);
        return ToClip("Frontier_Whoosh", a);
    }

    AudioClip MakeStarter()
    {
        // Motor de arranque: giro irregular ~0,55 s que "pega" no fim.
        float[] a = Buffer(0.75f);
        float phase = 0f, prev = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            float t = (float)i / SampleRate;
            float crank = t < 0.55f
                ? 42f + 9f * Mathf.Sin(2f * Mathf.PI * 6.5f * t)
                : Mathf.Lerp(58f, 95f, (t - 0.55f) / 0.2f); // pegou
            phase += 2f * Mathf.PI * crank / SampleRate;
            prev += 0.08f * (NextNoise() - prev);
            float env = Mathf.Clamp01(t * 30f)
                      * (t < 0.55f ? 1f : Mathf.Exp(-(t - 0.55f) * 9f));
            a[i] = (Mathf.Sin(phase) + 0.6f * Mathf.Sin(phase * 2f)
                    + 0.35f * Mathf.Sin(phase * 3f) + prev * 1.4f) * env;
        }
        Normalize(a, 0.85f);
        return ToClip("Frontier_Starter", a);
    }

    AudioClip MakeSkid()
    {
        // Derrapagem em loop: ruido de banda media com tremulacao de
        // borracha (ciclos inteiros no buffer = emenda sem clique).
        int n = Buffer(1.5f).Length;
        float[] raw = Noise(n);
        float[] low = (float[])raw.Clone();
        CircularLowPass(low, 0.10f, 2);
        float[] lower = (float[])raw.Clone();
        CircularLowPass(lower, 0.03f, 2);
        var a = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = (float)i / n;
            float band = low[i] - lower[i];
            float tremble = 0.75f + 0.25f * Mathf.Sin(2f * Mathf.PI * 21f * t);
            a[i] = band * tremble;
        }
        Normalize(a, 0.7f);
        return ToClip("Frontier_Skid", a);
    }
}
