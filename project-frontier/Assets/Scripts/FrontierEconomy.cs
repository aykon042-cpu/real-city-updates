using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// PROJECT FRONTIER — ECONOMIA, LOJAS E CUSTOMIZAÇÃO DE VEÍCULOS (frente autônoma).
//
// O que esta frente é dona (sem duplicar a frente Interiors, que já tem
// loja 24H de lanche/munição, oficina de REPARO e casa comprável):
//   1) TUNING VALE (industrial leste, 163,16): pintura, rodas (cor/tamanho
//      visual), performance em níveis (motor/freio/direção nos campos
//      públicos do CarController), nitro (Shift no carro / botão NITRO,
//      medidor, recarga por drift e tempo) e placa fictícia personalizável.
//      Prompt centro-baixo a pé ou no carro; tecla T.
//   2) BANCO / caixa eletrônico (metrópole, 31,26): depositar/sacar,
//      juros de 1% por dia de jogo (teto $300/dia). Tecla B perto.
//   3) ROUPAS VALE (metrópole, -31,74): cor da camisa do jogador
//      (guarda-roupa persistido), colete e lanche embalado. Tecla V.
//   4) MOCHILA (tecla I ou botão ITENS): inventário simples — lanche
//      (+vida, tecla 4), kit de reparo (endireita/destrava o carro,
//      tecla 5) e colete (absorve 40% do dano via health, com desgaste).
//   5) Preços dinâmicos: índice de mercado por dia de jogo e categoria
//      (0,86x–1,24x), mostrado nos painéis. Nada de dinheiro grátis:
//      a única renda é o juro sobre o que foi depositado.
//
// Autoinstalação idempotente (AfterSceneLoad), aguarda FrontierGame.I /
// hud / player, construção escalonada em estágios (1 por frame) e
// try/catch em tudo: crash é a prioridade. UI própria sortingOrder 42,
// botões grandes mobile, fechar no X/FECHAR ou na mesma tecla (Esc é do
// GameHud e NÃO é tocado aqui). Persistência em PlayerPrefs (prefixo fe_).
// Customização é por veículo (chave pelo nome do carro) e reaplicada ao
// abrir a oficina e na varredura periódica de carros.

public static class FrontierEconomyBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Init()
    {
        try
        {
            if (UnityEngine.Object.FindFirstObjectByType<FrontierEconomy>() != null) return;
            var go = new GameObject("FrontierEconomy");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<FrontierEconomy>();
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ECONOMY_BOOT_FAIL " + e.Message); }
    }
}

public class FrontierEconomy : MonoBehaviour
{
    // ---------- lugares (mapa conhecido) ----------
    static readonly Vector3 TuningPos  = new Vector3(163f, 0f, 16f);   // industrial leste
    static readonly Vector3 AtmPos     = new Vector3(31f, 0f, 26f);    // metrópole
    static readonly Vector3 ClothesPos = new Vector3(-30.5f, 0f, 74f);// metrópole oeste

    // ---------- preços base (antes do índice de mercado) ----------
    const int PriceWheelColor = 300;
    const int PriceNitroInstall = 1400;
    const int PriceNitroRefill = 160;
    const int PricePlate = 180;
    const int PriceRepairKit = 240;
    const int PriceSnack = 35;
    const int PriceSnackPack = 90;   // 3 lanches
    const int PriceVest = 700;
    static readonly int[] PriceMotor = { 900, 1600, 2600 };
    static readonly int[] PriceBrake = { 600, 1100, 1800 };
    static readonly int[] PriceSteer = { 500, 950, 1500 };
    const float BankRatePerDay = 0.01f;
    const int BankInterestCap = 300;
    const int MaxSnacks = 5, MaxKits = 3;

    // ---------- PlayerPrefs ----------
    const string PrefBank = "fe_bank";
    const string PrefDay = "fe_day";            // dias de jogo acumulados (float)
    const string PrefSnack = "fe_inv_snack";
    const string PrefKit = "fe_inv_kit";
    const string PrefVest = "fe_inv_vest";      // durabilidade 0..100
    const string PrefShirt = "fe_shirt";        // índice da camisa vestida (-1 = original)
    const string PrefShirtOwned = "fe_shirt_owned"; // bitmask do guarda-roupa
    const string PrefHintSeen = "fe_hint_seen";
    const string PrefInterestT = "fe_interest_t"; // segundos jogados p/ o próximo juro
    const float InterestPeriodSec = 720f;         // 1 dia de jogo = 12 min reais

    struct PaintDef { public string name; public Color color; public int price; }
    static readonly PaintDef[] Paints =
    {
        new PaintDef { name = "Vermelho Vale",  color = new Color(0.72f, 0.08f, 0.10f), price = 450 },
        new PaintDef { name = "Azul Maré",      color = new Color(0.08f, 0.32f, 0.78f), price = 450 },
        new PaintDef { name = "Verde Serra",    color = new Color(0.10f, 0.48f, 0.24f), price = 450 },
        new PaintDef { name = "Amarelo Sol",    color = new Color(0.95f, 0.72f, 0.08f), price = 500 },
        new PaintDef { name = "Preto Fosco",    color = new Color(0.07f, 0.07f, 0.09f), price = 550 },
        new PaintDef { name = "Branco Gelo",    color = new Color(0.92f, 0.94f, 0.96f), price = 450 },
        new PaintDef { name = "Roxo Neon",      color = new Color(0.48f, 0.14f, 0.78f), price = 650 },
        new PaintDef { name = "Dourado",        color = new Color(0.85f, 0.62f, 0.16f), price = 800 },
    };
    static readonly PaintDef[] WheelColors =
    {
        new PaintDef { name = "Grafite",     color = new Color(0.22f, 0.23f, 0.26f), price = PriceWheelColor },
        new PaintDef { name = "Prata",       color = new Color(0.78f, 0.80f, 0.84f), price = PriceWheelColor },
        new PaintDef { name = "Preto Fosco", color = new Color(0.06f, 0.06f, 0.07f), price = PriceWheelColor },
        new PaintDef { name = "Dourado",     color = new Color(0.85f, 0.62f, 0.16f), price = 420 },
        new PaintDef { name = "Branco",      color = new Color(0.93f, 0.93f, 0.95f), price = PriceWheelColor },
        new PaintDef { name = "Vermelho",    color = new Color(0.75f, 0.10f, 0.12f), price = 380 },
    };
    struct WheelSizeDef { public string name; public float factor; public int price; }
    static readonly WheelSizeDef[] WheelSizes =
    {
        new WheelSizeDef { name = "Original",  factor = 1.00f, price = 120 },
        new WheelSizeDef { name = "Baixa",     factor = 0.92f, price = 480 },
        new WheelSizeDef { name = "Esportiva", factor = 1.12f, price = 620 },
        new WheelSizeDef { name = "Off-road",  factor = 1.22f, price = 780 },
    };
    static readonly PaintDef[] Shirts =
    {
        new PaintDef { name = "Camisa Vermelha", color = new Color(0.72f, 0.12f, 0.14f), price = 140 },
        new PaintDef { name = "Camisa Azul",     color = new Color(0.12f, 0.34f, 0.80f), price = 140 },
        new PaintDef { name = "Camisa Verde",    color = new Color(0.14f, 0.52f, 0.28f), price = 140 },
        new PaintDef { name = "Camisa Amarela",  color = new Color(0.95f, 0.74f, 0.12f), price = 160 },
        new PaintDef { name = "Camisa Preta",    color = new Color(0.09f, 0.09f, 0.11f), price = 180 },
        new PaintDef { name = "Camisa Branca",   color = new Color(0.94f, 0.94f, 0.96f), price = 140 },
        new PaintDef { name = "Camisa Roxa",     color = new Color(0.50f, 0.18f, 0.80f), price = 220 },
        new PaintDef { name = "Camisa Laranja",  color = new Color(0.92f, 0.45f, 0.10f), price = 160 },
    };
    static readonly PaintDef[] NeonColors =
    {
        new PaintDef { name = "Neon Ciano",    color = new Color(0.15f, 0.85f, 1f),    price = 600 },
        new PaintDef { name = "Neon Rosa",     color = new Color(1f, 0.25f, 0.75f),    price = 600 },
        new PaintDef { name = "Neon Verde",    color = new Color(0.25f, 1f, 0.4f),     price = 600 },
        new PaintDef { name = "Neon Roxo",     color = new Color(0.6f, 0.3f, 1f),      price = 650 },
        new PaintDef { name = "Neon Âmbar",    color = new Color(1f, 0.65f, 0.15f),    price = 600 },
        new PaintDef { name = "Neon Dourado",  color = new Color(1f, 0.85f, 0.3f),     price = 750 },
    };
    const int PriceTint = 350;
    const int PriceSpoiler = 700;
    static readonly string[] PlatePresets = { "FRT-7K26", "VALE-01", "TURBO-9", "SOL-2026" };

    enum Shop { None, Tuning, Bank, Clothes, Bag }

    class TuneState
    {
        public string carName;
        public int paint = -1, wheelColor = -1, wheelSize = 0;
        public int motor, brake, steer;
        public bool nitro;
        public int neon = -1, tint, spoiler;
        public float tank = 100f;
        public string plate = "";
        public int version; // sobe a cada compra; força reaplicação
    }

    class CarBase { public float motor, brake, steer; public int appliedVersion = -1; public float lastMotorSet; }

    FrontierGame G => FrontierGame.I;

    // estado
    int stage;                 // construção escalonada
    bool ready;
    int bank, snacks, kits, vest, shirtIdx = -1, shirtOwned;
    float dayFloat, prevTod = -1f, daySaveTimer;
    float interestTimer;
    bool hintShown;
    float lastHealth = -1f;
    float scanTimer, torqueTimer, balanceTimer;
    float toastTimer, errLogTimer;
    Shop openShop = Shop.None;
    int openTab, openPage;
    CarController targetCar;   // carro travado enquanto a oficina está aberta
    bool nitroTouchHeld, nitroActive, nitroWasActive;
    CarController flameCar;
    readonly List<CarController> cars = new List<CarController>();
    readonly Dictionary<string, TuneState> tuneByCar = new Dictionary<string, TuneState>();
    readonly Dictionary<int, CarBase> baseByCar = new Dictionary<int, CarBase>();
    readonly Dictionary<string, Material> matCache = new Dictionary<string, Material>();
    readonly Dictionary<string, Material> cloneCache = new Dictionary<string, Material>();
    readonly Dictionary<string, Color> origColorCache = new Dictionary<string, Color>();
    readonly Dictionary<int, Vector3> origScaleCache = new Dictionary<int, Vector3>();
    readonly List<Transform> markers = new List<Transform>();
    GameObject shirtOverlay;
    Renderer mannequinShirt;

    // UI
    Font font;
    Canvas canvas;
    Button promptButton; Text promptText;
    Text toastText;
    GameObject panel; Text panelTitle, panelSub, pageText;
    Transform tabsRoot, gridRoot;
    InputField plateInput;
    GameObject bagButton, nitroButton, nitroMeter, nitroFill;
    Text nitroLabel;
    string promptShop = "";    // "", "tuning", "bank", "clothes"

    // ================= ciclo =================

    void Update()
    {
        try { Tick(); }
        catch (Exception e)
        {
            errLogTimer -= Time.deltaTime;
            if (errLogTimer <= 0f) { errLogTimer = 5f; Debug.LogWarning("FRONTIER_ECONOMY_ERR " + e.Message); }
        }
    }

    void Tick()
    {
        if (G == null || G.hud == null || G.player == null) return; // aguarda o jogo montar
        if (!ready) { BuildStage(); return; }                       // 1 estágio por frame

        float dt = Time.deltaTime;
        bool playing = G.hud.playing;

        if (!playing)
        {
            if (openShop != Shop.None) ClosePanel();
            SetActive(promptButton, false); SetActive(bagButton, false);
            SetActive(nitroButton, false); SetActive(nitroMeter, false);
            prevTod = G.timeOfDay; lastHealth = G.health;
            return;
        }
        if (!hintShown)
        {
            hintShown = true;
            if (PlayerPrefs.GetInt(PrefHintSeen, 0) == 0)
            {
                PlayerPrefs.SetInt(PrefHintSeen, 1); PlayerPrefs.Save();
                Toast("Tuning na industrial (T)  •  Banco (B)  •  Roupas (V)  •  Mochila (I)");
            }
        }

        UpdateDayAndInterest(dt);
        UpdateVest(dt);
        UpdateNitro(dt);
        UpdateMarkers(dt);
        UpdatePromptAndKeys();
        UpdatePanelWatchdog(dt);

        scanTimer -= dt;
        if (scanTimer <= 0f) { scanTimer = 2.5f; ScanCars(); ApplyShirt(); }
        torqueTimer -= dt;
        if (torqueTimer <= 0f) { torqueTimer = 0.75f; CorrectMotorTorque(); }

        if (toastTimer > 0f && toastText != null)
        {
            toastTimer -= dt;
            var c = toastText.color; c.a = Mathf.Clamp01(toastTimer / 0.6f); toastText.color = c;
            if (toastTimer <= 0f) toastText.gameObject.SetActive(false);
        }
        SetActive(bagButton, openShop == Shop.None);
    }

    void BuildStage()
    {
        try
        {
            switch (stage)
            {
                case 0: LoadState(); break;
                case 1: BuildUi(); break;
                case 2: BuildPlaces(); break;
                case 3: ScanCars(); ApplyShirt(); break;
                default:
                    ready = true;
                    Debug.Log("FRONTIER_ECONOMY_OK banco=" + bank + " dia=" + Mathf.FloorToInt(dayFloat) +
                              " mercado=" + MarketMult(0).ToString("F2"));
                    return;
            }
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ECONOMY_STAGE" + stage + "_FAIL " + e.Message); }
        stage++;
    }

    void LoadState()
    {
        bank = Mathf.Max(0, PlayerPrefs.GetInt(PrefBank, 0));
        snacks = Mathf.Clamp(PlayerPrefs.GetInt(PrefSnack, 0), 0, MaxSnacks);
        kits = Mathf.Clamp(PlayerPrefs.GetInt(PrefKit, 0), 0, MaxKits);
        vest = Mathf.Clamp(PlayerPrefs.GetInt(PrefVest, 0), 0, 100);
        shirtIdx = PlayerPrefs.GetInt(PrefShirt, -1);
        shirtOwned = PlayerPrefs.GetInt(PrefShirtOwned, 0);
        dayFloat = Mathf.Max(0f, PlayerPrefs.GetFloat(PrefDay, 0f));
        interestTimer = Mathf.Clamp(PlayerPrefs.GetFloat(PrefInterestT, 0f), 0f, InterestPeriodSec);
        prevTod = G.timeOfDay;
        lastHealth = G.health;
    }

    void SaveState()
    {
        PlayerPrefs.SetInt(PrefBank, bank);
        PlayerPrefs.SetInt(PrefSnack, snacks);
        PlayerPrefs.SetInt(PrefKit, kits);
        PlayerPrefs.SetInt(PrefVest, vest);
        PlayerPrefs.SetInt(PrefShirt, shirtIdx);
        PlayerPrefs.SetInt(PrefShirtOwned, shirtOwned);
        PlayerPrefs.SetFloat(PrefDay, dayFloat);
        PlayerPrefs.SetFloat(PrefInterestT, interestTimer);
        PlayerPrefs.Save();
    }

    // ================= economia viva =================

    // Índice de mercado do dia: determinístico por dia+categoria, 0,86x–1,24x.
    float MarketMult(int category)
    {
        int day = Mathf.FloorToInt(dayFloat);
        float h = Mathf.Sin(day * 12.9898f + category * 78.233f) * 43758.5453f;
        float frac = h - Mathf.Floor(h);
        return 0.86f + frac * 0.38f;
    }

    int Price(int basePrice, int category)
    {
        int p = Mathf.RoundToInt(basePrice * MarketMult(category) / 5f) * 5;
        return Mathf.Max(5, p);
    }

    string MarketText(int category)
    {
        float m = MarketMult(category);
        int pct = Mathf.RoundToInt((m - 1f) * 100f);
        return "mercado hoje " + (pct >= 0 ? "+" : "") + pct + "%";
    }

    void UpdateDayAndInterest(float dt)
    {
        // AUDITORIA (exploit): o juro era pago por virada de dia no relógio
        // do jogo — dormir em loop (ou a tecla L) rendia até $300 a cada
        // poucos segundos. Agora o dia do relógio só move o índice de
        // mercado; o juro (1%, teto $300) é pago por tempo REAL jogado:
        // 12 min = 1 dia de jogo. Dormir não rende juros.
        if (prevTod < 0f) { prevTod = G.timeOfDay; return; }
        float deltaH = G.timeOfDay - prevTod;
        if (deltaH < 0f) deltaH += 24f;          // virou a meia-noite (ou dormiu)
        prevTod = G.timeOfDay;
        if (deltaH > 0f && deltaH <= 24f) dayFloat += deltaH / 24f;

        interestTimer += dt;
        if (interestTimer >= InterestPeriodSec)
        {
            interestTimer -= InterestPeriodSec;
            int gain = Mathf.Min(BankInterestCap, Mathf.FloorToInt(bank * BankRatePerDay));
            if (gain > 0)
            {
                bank += gain;
                Toast("Banco: +" + Money(gain) + " de juros do dia. Saldo " + Money(bank) + ".");
                if (openShop != Shop.None) RefreshPanel();
            }
            SaveState();
        }
        daySaveTimer -= dt;
        if (daySaveTimer <= 0f)
        {
            daySaveTimer = 15f;
            PlayerPrefs.SetFloat(PrefDay, dayFloat);
            PlayerPrefs.SetFloat(PrefInterestT, interestTimer);
            PlayerPrefs.Save();
        }
    }

    bool Spend(int price, string what)
    {
        if (G.money < price)
        {
            Toast("Sem saldo: " + what + " custa " + Money(price) + " e você tem " + Money(G.money) + ".");
            return false;
        }
        G.AddMoney(-price); // já atualiza HUD e salva
        return true;
    }

    static string Money(int v) => "$ " + v.ToString("N0");

    // Colete: observa quedas de health e devolve 40% (absorção), com desgaste.
    void UpdateVest(float dt)
    {
        if (lastHealth < 0f) { lastHealth = G.health; return; }
        float drop = lastHealth - G.health;
        if (drop > 0.5f && vest > 0 && G.health > 0f && drop < 80f)
        {
            float absorb = Mathf.Min(drop * 0.4f, vest * 0.66f);
            if (absorb > 0.1f)
            {
                G.health = Mathf.Min(100f, G.health + absorb);
                vest = Mathf.Max(0, vest - Mathf.CeilToInt(absorb * 1.5f));
                SaveState();
                G.RefreshHud();
                if (vest <= 0) Toast("Seu colete arrebentou. Compre outro na Roupas Vale (V).");
            }
        }
        lastHealth = G.health;
    }

    // ================= lugares / marcadores =================

    Material Mat(Color c, bool emissive = false)
    {
        string key = c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") + (emissive ? "|e" : "");
        if (matCache.TryGetValue(key, out var m) && m != null) return m;
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (!sh) sh = Shader.Find("Standard");
        m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", emissive ? 0.3f : 0.45f);
        if (emissive)
        {
            m.EnableKeyword("_EMISSION");
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", c * 1.5f);
        }
        matCache[key] = m;
        return m;
    }

    GameObject Prim(Transform parent, string name, PrimitiveType type, Vector3 pos, Vector3 scale,
                    Color color, bool collider = false, bool emissive = false, float rotY = 0f)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(0f, rotY, 0f);
        go.transform.localScale = scale;
        var r = go.GetComponent<Renderer>();
        if (r) r.sharedMaterial = Mat(color, emissive);
        if (!collider)
        {
            var c = go.GetComponent<Collider>();
            if (c) Destroy(c);
        }
        return go;
    }

    void Sign(Transform parent, Vector3 pos, string text, Color color, float size = 0.5f)
    {
        for (int i = 0; i < 2; i++) // frente e verso
        {
            var go = new GameObject("FE_Sign");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(0f, i * 180f, 0f);
            var tm = go.AddComponent<TextMesh>();
            tm.font = font;
            tm.text = text;
            tm.fontSize = 64;
            tm.characterSize = size * 10f / 64f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = color;
            var r = go.GetComponent<MeshRenderer>();
            if (r && font) { r.sharedMaterial = font.material; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; }
        }
    }

    void Marker(Transform parent, Vector3 pos, Color color)
    {
        var disc = Prim(parent, "FE_MarkerDisc", PrimitiveType.Cylinder,
            new Vector3(pos.x, 0.06f, pos.z), new Vector3(3.4f, 0.05f, 3.4f), color, false, true);
        disc.transform.SetParent(transform, true);
        var diamond = Prim(parent, "FE_Marker", PrimitiveType.Cube,
            new Vector3(pos.x, 1.6f, pos.z), Vector3.one * 0.55f, color, false, true);
        diamond.transform.SetParent(transform, true);
        diamond.transform.rotation = Quaternion.Euler(45f, 45f, 0f);
        markers.Add(diamond.transform);
    }

    void BuildPlaces()
    {
        // --- TUNING VALE: cobertura aberta na industrial (não é a oficina de reparo) ---
        var t = new GameObject("FE_TuningVale").transform;
        t.SetParent(transform, false); t.position = TuningPos;
        var roofC = new Color(0.16f, 0.18f, 0.24f);
        var accent = new Color(0.95f, 0.45f, 0.10f);
        Prim(t, "Pad", PrimitiveType.Cube, new Vector3(1.5f, 0.05f, 0f), new Vector3(11f, 0.1f, 9f),
            new Color(0.23f, 0.24f, 0.27f));
        for (int sx = -1; sx <= 1; sx += 2)
        for (int sz = -1; sz <= 1; sz += 2)
            Prim(t, "Post", PrimitiveType.Cylinder, new Vector3(1.5f + sx * 5f, 2.1f, sz * 4f),
                new Vector3(0.28f, 2.1f, 0.28f), roofC, true);
        Prim(t, "Roof", PrimitiveType.Cube, new Vector3(1.5f, 4.35f, 0f), new Vector3(11.6f, 0.28f, 9.6f), roofC);
        Prim(t, "RoofStripe", PrimitiveType.Cube, new Vector3(1.5f, 4.05f, -4.85f), new Vector3(11.6f, 0.5f, 0.12f),
            accent, false, true);
        Sign(t, new Vector3(1.5f, 5.1f, -4.6f), "TUNING VALE", new Color(1f, 0.75f, 0.35f), 0.62f);
        Prim(t, "Toolbox", PrimitiveType.Cube, new Vector3(6.2f, 0.55f, 3.2f), new Vector3(1.5f, 1.1f, 0.8f),
            new Color(0.75f, 0.12f, 0.12f), true);
        for (int i = 0; i < 3; i++)
            Prim(t, "TireStack", PrimitiveType.Cylinder, new Vector3(6.4f, 0.28f + i * 0.52f, -3.4f),
                new Vector3(1.05f, 0.26f, 1.05f), new Color(0.06f, 0.06f, 0.07f), i == 0);
        Prim(t, "NitroTank", PrimitiveType.Capsule, new Vector3(-3.6f, 0.85f, 3.6f),
            new Vector3(0.55f, 0.85f, 0.55f), new Color(0.10f, 0.55f, 0.85f), true, true);
        Marker(t, new Vector3(-1.5f, 0f, 0f), accent);

        // --- BANCO VALE: caixa eletrônico encostado no prédio da metrópole ---
        var b = new GameObject("FE_BancoVale").transform;
        b.SetParent(transform, false); b.position = AtmPos;
        Prim(b, "AtmBody", PrimitiveType.Cube, new Vector3(2.2f, 1.05f, 0f), new Vector3(1.1f, 2.1f, 1.5f),
            new Color(0.14f, 0.30f, 0.55f), true);
        Prim(b, "AtmScreen", PrimitiveType.Cube, new Vector3(1.62f, 1.45f, 0f), new Vector3(0.08f, 0.75f, 1.0f),
            new Color(0.35f, 0.95f, 0.75f), false, true);
        Prim(b, "AtmSlot", PrimitiveType.Cube, new Vector3(1.62f, 0.75f, 0f), new Vector3(0.08f, 0.14f, 0.8f),
            new Color(0.05f, 0.05f, 0.06f));
        Sign(b, new Vector3(1.4f, 2.75f, 0f), "BANCO VALE  $", new Color(0.55f, 1f, 0.8f), 0.5f);
        Marker(b, Vector3.zero, new Color(0.25f, 0.95f, 0.60f));

        // --- ROUPAS VALE: toldo + manequim com a camisa atual ---
        var c = new GameObject("FE_RoupasVale").transform;
        c.SetParent(transform, false); c.position = ClothesPos;
        Prim(c, "Awning", PrimitiveType.Cube, new Vector3(-1.6f, 3.0f, 0f), new Vector3(3.4f, 0.16f, 7.5f),
            new Color(0.55f, 0.16f, 0.45f));
        for (int sz = -1; sz <= 1; sz += 2)
            Prim(c, "AwningPost", PrimitiveType.Cylinder, new Vector3(-0.2f, 1.5f, sz * 3.5f),
                new Vector3(0.16f, 1.5f, 0.16f), new Color(0.25f, 0.25f, 0.28f), true);
        Sign(c, new Vector3(-1.6f, 3.75f, 0f), "ROUPAS VALE", new Color(1f, 0.70f, 0.95f), 0.55f);
        Prim(c, "MannequinLegs", PrimitiveType.Capsule, new Vector3(-2.4f, 0.55f, 1.8f),
            new Vector3(0.42f, 0.55f, 0.34f), new Color(0.16f, 0.18f, 0.30f), true);
        var torso = Prim(c, "MannequinShirt", PrimitiveType.Capsule, new Vector3(-2.4f, 1.35f, 1.8f),
            new Vector3(0.58f, 0.42f, 0.40f), new Color(0.85f, 0.85f, 0.88f));
        mannequinShirt = torso.GetComponent<Renderer>();
        Prim(c, "MannequinHead", PrimitiveType.Sphere, new Vector3(-2.4f, 1.95f, 1.8f),
            Vector3.one * 0.34f, new Color(0.88f, 0.80f, 0.72f));
        for (int i = 0; i < 4; i++)
            Prim(c, "RackShirt" + i, PrimitiveType.Cube, new Vector3(-2.6f, 1.25f, -2.6f + i * 0.85f),
                new Vector3(0.14f, 1.1f, 0.62f), Shirts[i * 2].color);
        Marker(c, Vector3.zero, new Color(0.95f, 0.45f, 0.85f));
    }

    void UpdateMarkers(float dt)
    {
        for (int i = markers.Count - 1; i >= 0; i--)
        {
            var m = markers[i];
            if (m == null) { markers.RemoveAt(i); continue; }
            m.Rotate(0f, 110f * dt, 0f, Space.World);
            var p = m.position;
            p.y = 1.6f + Mathf.Sin(Time.time * 2.4f + i * 1.7f) * 0.16f;
            m.position = p;
        }
    }

    // ================= foco / carros =================

    CarController DrivenCar()
    {
        for (int i = 0; i < cars.Count; i++)
            if (cars[i] != null && cars[i].playerDriving) return cars[i];
        return null;
    }

    Vector3 FocusPos()
    {
        var d = DrivenCar();
        if (d != null) return d.transform.position;
        return G.player != null ? G.player.position : Vector3.zero;
    }

    float DistXZ(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    void ScanCars()
    {
        try
        {
            var found = FindObjectsByType<CarController>(FindObjectsSortMode.None);
            cars.Clear();
            foreach (var car in found)
            {
                if (car == null) continue;
                cars.Add(car);
                int id = car.GetInstanceID();
                if (!baseByCar.ContainsKey(id))
                {
                    // Captura a base ANTES de aplicar tuning salvo (sem compor).
                    baseByCar[id] = new CarBase
                    {
                        motor = Mathf.Max(100f, car.motorTorque),
                        brake = Mathf.Max(100f, car.brakeTorque),
                        steer = Mathf.Max(5f, car.maxSteer),
                        lastMotorSet = car.motorTorque
                    };
                }
                var st = LoadTune(car.name, false);
                if (st != null && baseByCar[id].appliedVersion != st.version)
                    ApplyTune(car, st);
            }
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ECONOMY_SCAN_FAIL " + e.Message); }
    }

    // A frente de veículos reduz motorTorque com dano a partir da base
    // original dela. Se o torque foi resetado para <= base, reaplica o
    // tuning proporcional ao dano inferido — sem brigar com o reparo.
    void CorrectMotorTorque()
    {
        foreach (var car in cars)
        {
            if (car == null) continue;
            var st = LoadTune(car.name, false);
            if (st == null || st.motor <= 0) continue;
            if (!baseByCar.TryGetValue(car.GetInstanceID(), out var cb)) continue;
            float expected = cb.motor * (1f + 0.18f * st.motor);
            float cur = car.motorTorque;
            if (Mathf.Abs(cur - cb.lastMotorSet) > Mathf.Max(30f, cb.lastMotorSet * 0.03f)
                && cur > 0f && cur <= cb.motor * 1.02f)
            {
                float factor = Mathf.Clamp(cur / cb.motor, 0.5f, 1f);
                car.motorTorque = expected * factor;
                cb.lastMotorSet = car.motorTorque;
            }
        }
    }

    CarController ResolveTuningCar()
    {
        var d = DrivenCar();
        if (d != null) return d;
        CarController best = null; float bestD = 18f;
        foreach (var car in cars)
        {
            if (car == null) continue;
            float dist = DistXZ(car.transform.position, TuningPos);
            if (dist < bestD) { bestD = dist; best = car; }
        }
        if (best != null) return best;
        // Reserva (varredura ainda não achou): só se o carro principal
        // estiver de fato perto da oficina — nada de customizar à distância.
        var enter = FindFirstObjectByType<EnterExitCar>();
        if (enter != null && enter.car != null &&
            DistXZ(enter.car.transform.position, TuningPos) <= 25f)
            return enter.car;
        return null;
    }

    // ================= tuning: estado =================

    static string TuneKey(string carName, string field)
    {
        var chars = carName.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (!char.IsLetterOrDigit(chars[i])) chars[i] = '_';
        return "fe_tune_" + new string(chars) + "_" + field;
    }

    TuneState LoadTune(string carName, bool create)
    {
        if (tuneByCar.TryGetValue(carName, out var st)) return st;
        if (!create && PlayerPrefs.GetInt(TuneKey(carName, "has"), 0) == 0) return null;
        st = new TuneState
        {
            carName = carName,
            paint = PlayerPrefs.GetInt(TuneKey(carName, "paint"), -1),
            wheelColor = PlayerPrefs.GetInt(TuneKey(carName, "wcolor"), -1),
            wheelSize = Mathf.Clamp(PlayerPrefs.GetInt(TuneKey(carName, "wsize"), 0), 0, WheelSizes.Length - 1),
            motor = Mathf.Clamp(PlayerPrefs.GetInt(TuneKey(carName, "motor"), 0), 0, 3),
            brake = Mathf.Clamp(PlayerPrefs.GetInt(TuneKey(carName, "brake"), 0), 0, 3),
            steer = Mathf.Clamp(PlayerPrefs.GetInt(TuneKey(carName, "steer"), 0), 0, 3),
            nitro = PlayerPrefs.GetInt(TuneKey(carName, "nitro"), 0) == 1,
            neon = PlayerPrefs.GetInt(TuneKey(carName, "neon"), -1),
            tint = PlayerPrefs.GetInt(TuneKey(carName, "tint"), 0),
            spoiler = PlayerPrefs.GetInt(TuneKey(carName, "spoiler"), 0),
            tank = Mathf.Clamp(PlayerPrefs.GetFloat(TuneKey(carName, "tank"), 100f), 0f, 100f),
            plate = PlayerPrefs.GetString(TuneKey(carName, "plate"), "")
        };
        tuneByCar[carName] = st;
        return st;
    }

    void SaveTune(TuneState st)
    {
        string n = st.carName;
        PlayerPrefs.SetInt(TuneKey(n, "has"), 1);
        PlayerPrefs.SetInt(TuneKey(n, "paint"), st.paint);
        PlayerPrefs.SetInt(TuneKey(n, "wcolor"), st.wheelColor);
        PlayerPrefs.SetInt(TuneKey(n, "wsize"), st.wheelSize);
        PlayerPrefs.SetInt(TuneKey(n, "motor"), st.motor);
        PlayerPrefs.SetInt(TuneKey(n, "brake"), st.brake);
        PlayerPrefs.SetInt(TuneKey(n, "steer"), st.steer);
        PlayerPrefs.SetInt(TuneKey(n, "nitro"), st.nitro ? 1 : 0);
        PlayerPrefs.SetInt(TuneKey(n, "neon"), st.neon);
        PlayerPrefs.SetInt(TuneKey(n, "tint"), st.tint);
        PlayerPrefs.SetInt(TuneKey(n, "spoiler"), st.spoiler);
        PlayerPrefs.SetFloat(TuneKey(n, "tank"), st.tank);
        PlayerPrefs.SetString(TuneKey(n, "plate"), st.plate ?? "");
        PlayerPrefs.Save();
        st.version++;
    }

    void ApplyTune(CarController car, TuneState st)
    {
        if (car == null || st == null) return;
        try
        {
            if (st.paint >= 0 && st.paint < Paints.Length) ApplyPaint(car, Paints[st.paint].color);
            if (st.wheelColor >= 0 || st.wheelSize != 0) ApplyWheels(car, st);
            // Só mexe nos campos com upgrade comprado: abrir a oficina não
            // pode "reparar" de graça um motor danificado (isso é da
            // oficina de reparos / kit).
            if (st.motor > 0 || st.brake > 0 || st.steer > 0) ApplyPerformance(car, st);
            if (!string.IsNullOrEmpty(st.plate)) ApplyPlate(car, st.plate);
            ApplyExtras(car, st);
            if (baseByCar.TryGetValue(car.GetInstanceID(), out var cb)) cb.appliedVersion = st.version;
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ECONOMY_APPLY_FAIL " + e.Message); }
    }

    void ApplyPerformance(CarController car, TuneState st)
    {
        if (!baseByCar.TryGetValue(car.GetInstanceID(), out var cb)) return;
        // AUDITORIA: reaplicar o tuning (abrir a oficina) resetava o torque
        // cheio = reparo de motor grátis. Preserva a fração de dano atual.
        float damageFactor = 1f;
        if (cb.lastMotorSet > 0f && car.motorTorque > 0f && car.motorTorque < cb.lastMotorSet * 0.97f)
            damageFactor = Mathf.Clamp(car.motorTorque / cb.lastMotorSet, 0.5f, 1f);
        if (st.motor > 0) car.motorTorque = cb.motor * (1f + 0.18f * st.motor) * damageFactor;
        if (st.brake > 0) car.brakeTorque = cb.brake * (1f + 0.22f * st.brake);
        if (st.steer > 0) car.maxSteer = Mathf.Min(44f, cb.steer + 3f * st.steer);
        cb.lastMotorSet = car.motorTorque;
    }

    static Color MatColor(Material m)
    {
        if (m == null) return Color.white;
        if (m.HasProperty("_BaseColor")) return m.GetColor("_BaseColor");
        if (m.HasProperty("_Color")) return m.GetColor("_Color");
        return Color.white;
    }

    static void SetMatColor(Material m, Color c)
    {
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
    }

    static float Lum(Color c) => 0.299f * c.r + 0.587f * c.g + 0.114f * c.b;

    static bool NameHas(string n, params string[] parts)
    {
        foreach (var p in parts) if (n.Contains(p)) return true;
        return false;
    }

    bool IsUnderWheel(CarController car, Transform t)
    {
        var meshes = new[] { car.flMesh, car.frMesh, car.rlMesh, car.rrMesh };
        foreach (var mesh in meshes)
        {
            if (mesh == null) continue;
            var cur = t;
            while (cur != null) { if (cur == mesh) return true; cur = cur.parent; }
        }
        return false;
    }

    // Pintura: clona o material de cada renderer da carroceria (nunca mexe
    // no material compartilhado), preservando vidros/rodas/faróis/placa/
    // cromados/escuros por heurística de nome+material. Peças "paintDark"
    // mantêm o tom mais escuro via razão de luminância original.
    void ApplyPaint(CarController car, Color paint)
    {
        var renderers = car.GetComponentsInChildren<Renderer>(true);
        float mainLum = 0f;
        foreach (var r in renderers)
        {
            if (r == null) continue;
            string n = r.gameObject.name.ToLowerInvariant();
            if (n == "body" || n == "tank" || n == "fairing")
            {
                string key = r.GetInstanceID() + ":0";
                if (!origColorCache.TryGetValue(key, out var oc))
                {
                    oc = r.sharedMaterials.Length > 0 ? MatColor(r.sharedMaterials[0]) : Color.white;
                    origColorCache[key] = oc;
                }
                mainLum = Mathf.Max(0.05f, Lum(oc));
                break;
            }
        }

        foreach (var r in renderers)
        {
            if (r == null || r.GetComponent<TextMesh>() != null) continue;
            if (IsUnderWheel(car, r.transform)) continue;
            string n = r.gameObject.name.ToLowerInvariant();
            if (NameHas(n, "glass", "window", "windshield", "vidro", "headlight", "taillight",
                        "blink", "plate", "placa", "tire", "rim", "spoke", "hub", "exhaust",
                        "grille", "lightbar", "giroflex", "visor", "seat", "engine", "fe_nitro",
                        "fv_head", "fv_tail", "wheel", "rider", "helmet"))
                continue;
            var mats = r.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;
            var newMats = (Material[])mats.Clone();
            bool changed = false;
            for (int s = 0; s < mats.Length; s++)
            {
                var orig = mats[s];
                if (orig == null) continue;
                string key = r.GetInstanceID() + ":" + s;
                if (!origColorCache.TryGetValue(key, out var oc))
                {
                    oc = MatColor(orig);
                    origColorCache[key] = oc;
                }
                // preserva: muito escuro (pneu/trim), cromado, emissivo, transparente
                if (Lum(oc) < 0.10f || oc.a < 0.9f) continue;
                if (orig.HasProperty("_Metallic") && orig.GetFloat("_Metallic") > 0.55f) continue;
                if (orig.HasProperty("_EmissionColor") && Lum(orig.GetColor("_EmissionColor")) > 0.25f) continue;
                if (!cloneCache.TryGetValue(key, out var clone) || clone == null)
                {
                    clone = new Material(orig) { name = "FE_Paint" };
                    cloneCache[key] = clone;
                }
                float ratio = mainLum > 0f ? Mathf.Clamp(Lum(oc) / mainLum, 0.55f, 1.05f) : 1f;
                var c = paint * ratio; c.a = oc.a;
                SetMatColor(clone, c);
                if (clone.HasProperty("_Smoothness"))
                    clone.SetFloat("_Smoothness", Mathf.Max(clone.GetFloat("_Smoothness"), 0.8f));
                newMats[s] = clone;
                changed = true;
            }
            if (changed) r.sharedMaterials = newMats;
        }
    }

    void ApplyWheels(CarController car, TuneState st)
    {
        var meshes = new[] { car.flMesh, car.frMesh, car.rlMesh, car.rrMesh };
        float factor = WheelSizes[Mathf.Clamp(st.wheelSize, 0, WheelSizes.Length - 1)].factor;
        foreach (var mesh in meshes)
        {
            if (mesh == null) continue;
            int id = mesh.GetInstanceID();
            if (!origScaleCache.TryGetValue(id, out var origScale))
            {
                origScale = mesh.localScale;
                origScaleCache[id] = origScale;
            }
            mesh.localScale = origScale * factor; // só visual; colisor intacto
            if (st.wheelColor < 0 || st.wheelColor >= WheelColors.Length) continue;
            Color wc = WheelColors[st.wheelColor].color;
            foreach (var r in mesh.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                string n = r.gameObject.name.ToLowerInvariant();
                bool isRimPart = NameHas(n, "rim", "hub", "spoke");
                bool isWholeWheel = r.transform == mesh; // carro principal: mesh único
                if (!isRimPart && !isWholeWheel) continue; // pneu preservado
                var mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0 || mats[0] == null) continue;
                string key = "wheel:" + r.GetInstanceID();
                if (!cloneCache.TryGetValue(key, out var clone) || clone == null)
                {
                    clone = new Material(mats[0]) { name = "FE_Wheel" };
                    cloneCache[key] = clone;
                }
                SetMatColor(clone, isWholeWheel && !isRimPart ? wc * 0.8f : wc);
                if (clone.HasProperty("_Metallic")) clone.SetFloat("_Metallic", 0.6f);
                if (clone.HasProperty("_Smoothness")) clone.SetFloat("_Smoothness", 0.75f);
                var newMats = (Material[])mats.Clone();
                newMats[0] = clone;
                r.sharedMaterials = newMats;
            }
        }
    }

    float CarHalfLength(CarController car)
    {
        var col = car.GetComponent<BoxCollider>();
        if (col != null) return Mathf.Max(1.2f, col.size.z * 0.5f);
        return 2.4f;
    }

    // Extras visíveis: neon sob o carro (só emissivo, sem PointLight),
    // aerofólio traseiro e vidro fumê. Persistidos por carro.
    void ApplyExtras(CarController car, TuneState st)
    {
        var col = car.GetComponent<BoxCollider>();
        float width = col != null ? col.size.x : 1.8f;
        float length = col != null ? col.size.z : 4.6f;
        // neon
        var neon = car.transform.Find("FE_Neon");
        if (st.neon >= 0 && st.neon < NeonColors.Length)
        {
            if (neon == null)
                neon = Prim(car.transform, "FE_Neon", PrimitiveType.Cylinder,
                    new Vector3(0f, -0.34f, 0f),
                    new Vector3(width * 1.02f, 0.03f, length * 0.96f),
                    NeonColors[st.neon].color, false, true).transform;
            else
            {
                neon.gameObject.SetActive(true);
                var nr = neon.GetComponent<Renderer>();
                if (nr != null) nr.sharedMaterial = Mat(NeonColors[st.neon].color, true);
            }
        }
        else if (neon != null) neon.gameObject.SetActive(false);
        // aerofólio
        var spoiler = car.transform.Find("FE_Spoiler");
        if (st.spoiler == 1)
        {
            if (spoiler == null)
            {
                var root = new GameObject("FE_Spoiler").transform;
                root.SetParent(car.transform, false);
                root.localPosition = new Vector3(0f, 0f, -length * 0.5f + 0.28f);
                var dark = new Color(0.08f, 0.08f, 0.1f);
                Prim(root, "Wing", PrimitiveType.Cube, new Vector3(0f, 1.02f, 0f),
                    new Vector3(width * 0.98f, 0.07f, 0.42f), dark);
                Prim(root, "WingLip", PrimitiveType.Cube, new Vector3(0f, 1.1f, -0.2f),
                    new Vector3(width * 0.98f, 0.16f, 0.05f), dark);
                foreach (float sx in new[] { -0.32f, 0.32f })
                    Prim(root, "Post", PrimitiveType.Cube, new Vector3(sx * width, 0.78f, 0f),
                        new Vector3(0.09f, 0.45f, 0.16f), dark);
                spoiler = root;
            }
            else spoiler.gameObject.SetActive(true);
        }
        else if (spoiler != null) spoiler.gameObject.SetActive(false);
        // vidro fumê
        if (st.tint == 1)
        {
            foreach (var r in car.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                string n = r.gameObject.name.ToLowerInvariant();
                if (!NameHas(n, "glass", "window", "windshield", "vidro", "visor")) continue;
                var mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0 || mats[0] == null) continue;
                string key = "tint:" + r.GetInstanceID();
                if (!cloneCache.TryGetValue(key, out var clone) || clone == null)
                {
                    clone = new Material(mats[0]) { name = "FE_Tint" };
                    cloneCache[key] = clone;
                }
                SetMatColor(clone, new Color(0.05f, 0.07f, 0.1f));
                if (clone.HasProperty("_Smoothness")) clone.SetFloat("_Smoothness", 0.95f);
                var newMats = (Material[])mats.Clone();
                newMats[0] = clone;
                r.sharedMaterials = newMats;
            }
        }
    }

    void ApplyPlate(CarController car, string plate)
    {
        bool found = false;
        foreach (var tm in car.GetComponentsInChildren<TextMesh>(true))
        {
            if (tm == null) continue;
            string n = tm.gameObject.name.ToLowerInvariant();
            if (n.Contains("plate") || n.Contains("placa") || n.Contains("fe_platetext") ||
                (tm.text != null && tm.text.Contains("-") && tm.text.Length >= 5 && tm.text.Length <= 9))
            {
                tm.text = plate;
                found = true;
            }
        }
        if (found) return;
        // Carro sem placa (ex.: modelo FBX): cria placa traseira própria.
        var existing = car.transform.Find("FE_Plate");
        GameObject plateGo;
        if (existing != null) plateGo = existing.gameObject;
        else
        {
            float half = CarHalfLength(car);
            plateGo = Prim(car.transform, "FE_Plate", PrimitiveType.Cube,
                new Vector3(0f, 0.12f, -half - 0.07f), new Vector3(0.54f, 0.16f, 0.03f),
                new Color(0.93f, 0.94f, 0.96f));
            var txt = new GameObject("FE_PlateText");
            txt.transform.SetParent(plateGo.transform, false);
            txt.transform.localPosition = new Vector3(0f, 0f, -0.6f);
            txt.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            txt.transform.localScale = new Vector3(1.6f, 5.2f, 1f); // compensa a escala da placa
            var tm = txt.AddComponent<TextMesh>();
            tm.font = font;
            tm.fontSize = 64;
            tm.characterSize = 0.11f * 10f / 64f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = new Color(0.10f, 0.12f, 0.35f);
            var r = txt.GetComponent<MeshRenderer>();
            if (r && font) r.sharedMaterial = font.material;
        }
        var text = plateGo.GetComponentInChildren<TextMesh>(true);
        if (text != null) text.text = plate;
    }

    static string SanitizePlate(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var chars = new List<char>();
        foreach (char ch in raw.ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch == '-') chars.Add(ch);
            if (chars.Count >= 8) break;
        }
        return new string(chars.ToArray()).Trim('-');
    }

    // ================= nitro =================

    void UpdateNitro(float dt)
    {
        if (nitroTouchHeld && Input.touchCount == 0 && !Input.GetMouseButton(0))
            nitroTouchHeld = false; // soltou fora do botão
        var car = DrivenCar();
        var st = car != null ? LoadTune(car.name, false) : null;
        bool hasNitro = car != null && st != null && st.nitro;
        nitroActive = false;
        if (hasNitro)
        {
            var rb = car.GetComponent<Rigidbody>();
            bool want = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) || nitroTouchHeld;
            float fwdSpeed = rb != null ? Vector3.Dot(rb.linearVelocity, car.transform.forward) : 0f;
            if (want && st.tank > 0.5f && rb != null && fwdSpeed > 1.5f)
            {
                nitroActive = true;
                st.tank = Mathf.Max(0f, st.tank - 28f * dt);
                rb.AddForce(car.transform.forward * rb.mass * 6.5f, ForceMode.Force);
                if (st.tank <= 0f) { SaveTune(st); Toast("Nitro vazio! Recarregue no Tuning Vale ou faça drift."); }
            }
            else if (rb != null)
            {
                float lat = Mathf.Abs(Vector3.Dot(rb.linearVelocity, car.transform.right));
                float speed = rb.linearVelocity.magnitude;
                float refill = (lat > 3f && speed > 7f) ? 12f : 0.35f; // drift rápido; passivo lento (recarga paga vale)
                if (st.tank < 100f) st.tank = Mathf.Min(100f, st.tank + refill * dt);
            }
            UpdateFlame(car, nitroActive);
            flameCar = car;
            if (nitroWasActive && !nitroActive) SaveTune(st); // persiste o tanque ao soltar
            nitroWasActive = nitroActive;
        }
        else
        {
            if (flameCar != null) { UpdateFlame(flameCar, false); flameCar = null; }
            nitroWasActive = false;
        }
        SetActive(nitroButton, hasNitro && openShop == Shop.None);
        SetActive(nitroMeter, hasNitro);
        if (hasNitro && nitroFill != null)
        {
            var rt = nitroFill.GetComponent<RectTransform>();
            rt.anchorMax = new Vector2(Mathf.Clamp01(st.tank / 100f), 1f);
            nitroFill.GetComponent<Image>().color = nitroActive
                ? new Color(0.45f, 0.95f, 1f) : new Color(0.15f, 0.65f, 0.95f);
            if (nitroLabel != null)
                nitroLabel.text = "NITRO " + Mathf.RoundToInt(st.tank) + "%" + (nitroActive ? " !" : "  (Shift)");
        }
    }

    void UpdateFlame(CarController car, bool on)
    {
        var flame = car.transform.Find("FE_NitroFlame");
        if (flame == null)
        {
            if (!on) return;
            float half = CarHalfLength(car);
            var go = Prim(car.transform, "FE_NitroFlame", PrimitiveType.Sphere,
                new Vector3(0f, -0.05f, -half - 0.55f), new Vector3(0.30f, 0.30f, 1.15f),
                new Color(0.35f, 0.85f, 1f), false, true);
            flame = go.transform;
        }
        if (flame.gameObject.activeSelf != on) flame.gameObject.SetActive(on);
        if (on)
        {
            float pulse = 1.05f + Mathf.Sin(Time.time * 42f) * 0.22f;
            flame.localScale = new Vector3(0.30f, 0.30f, 1.15f * pulse);
        }
    }

    // ================= camisa do jogador =================

    void ApplyShirt()
    {
        try
        {
            if (mannequinShirt != null && shirtIdx >= 0 && shirtIdx < Shirts.Length)
                mannequinShirt.sharedMaterial = Mat(Shirts[shirtIdx].color);
            if (G == null || G.player == null || shirtIdx < 0 || shirtIdx >= Shirts.Length) return;
            Color color = Shirts[shirtIdx].color;
            // 1) renderer de tronco/camisa nomeado: tinge clone do material.
            foreach (var r in G.player.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                string n = r.gameObject.name.ToLowerInvariant();
                if (NameHas(n, "torso", "shirt", "camisa", "chest") && !n.Contains("fe_"))
                {
                    var mats = r.sharedMaterials;
                    if (mats == null || mats.Length == 0 || mats[0] == null) continue;
                    string key = "shirt:" + r.GetInstanceID();
                    if (!cloneCache.TryGetValue(key, out var clone) || clone == null)
                    {
                        clone = new Material(mats[0]) { name = "FE_ShirtMat" };
                        cloneCache[key] = clone;
                    }
                    SetMatColor(clone, color);
                    var newMats = (Material[])mats.Clone();
                    newMats[0] = clone;
                    r.sharedMaterials = newMats;
                    if (shirtOverlay != null) shirtOverlay.SetActive(false);
                    return;
                }
            }
            // 2) modelo único texturizado: camiseta sobreposta ao tronco.
            if (shirtOverlay == null)
            {
                shirtOverlay = Prim(G.player, "FE_ShirtOverlay", PrimitiveType.Capsule,
                    new Vector3(0f, 0.24f, 0f), new Vector3(0.57f, 0.40f, 0.39f), color);
            }
            else
            {
                if (shirtOverlay.transform.parent != G.player)
                    shirtOverlay.transform.SetParent(G.player, false);
                var r = shirtOverlay.GetComponent<Renderer>();
                if (r != null) r.sharedMaterial = Mat(color);
            }
            shirtOverlay.SetActive(true);
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ECONOMY_SHIRT_FAIL " + e.Message); }
    }

    // ================= prompt / teclas =================

    void UpdatePromptAndKeys()
    {
        Vector3 focus = FocusPos();
        bool inCar = DrivenCar() != null || G.hud.inCar;
        promptShop = "";
        string label = "";
        float dTune = DistXZ(focus, TuningPos);
        float dAtm = DistXZ(focus, AtmPos);
        float dCloth = DistXZ(focus, ClothesPos);
        if (openShop == Shop.None)
        {
            if (dTune <= (inCar ? 10f : 5f)) { promptShop = "tuning"; label = "[T]  TUNING VALE — customizar carro"; }
            else if (dAtm <= (inCar ? 7f : 4f)) { promptShop = "bank"; label = "[B]  BANCO VALE — caixa eletrônico"; }
            else if (dCloth <= (inCar ? 7f : 4.5f)) { promptShop = "clothes"; label = "[V]  ROUPAS VALE — camisas e itens"; }
        }
        if (promptButton != null)
        {
            bool show = promptShop != "";
            if (promptButton.gameObject.activeSelf != show) promptButton.gameObject.SetActive(show);
            if (show && promptText != null) promptText.text = label;
        }

        // Digitando a placa: teclas vão para o campo, não para os atalhos.
        if (plateInput != null && plateInput.isFocused) return;

        // Teclas (E é entrar/sair do carro e interiores; Esc é do menu).
        if (Input.GetKeyDown(KeyCode.T))
        {
            if (openShop == Shop.Tuning) ClosePanel();
            else if (dTune <= (inCar ? 10f : 5f)) OpenShop(Shop.Tuning);
            else Toast("Tuning Vale fica na zona industrial leste.");
        }
        if (Input.GetKeyDown(KeyCode.B))
        {
            if (openShop == Shop.Bank) ClosePanel();
            else if (dAtm <= (inCar ? 7f : 4f)) OpenShop(Shop.Bank);
            else Toast("O caixa do Banco Vale fica na metrópole.");
        }
        if (Input.GetKeyDown(KeyCode.V))
        {
            if (openShop == Shop.Clothes) ClosePanel();
            else if (dCloth <= (inCar ? 7f : 4.5f)) OpenShop(Shop.Clothes);
            else Toast("A Roupas Vale fica na metrópole, lado oeste.");
        }
        if (Input.GetKeyDown(KeyCode.I))
        {
            if (openShop == Shop.Bag) ClosePanel(); else OpenShop(Shop.Bag);
        }
        if (openShop == Shop.None)
        {
            if (Input.GetKeyDown(KeyCode.Alpha4)) UseSnack();
            if (Input.GetKeyDown(KeyCode.Alpha5)) UseKit();
        }
    }

    void UpdatePanelWatchdog(float dt)
    {
        if (openShop == Shop.None) return;
        Vector3 focus = FocusPos();
        float limit = openShop == Shop.Tuning ? 16f : openShop == Shop.Bag ? 9999f : 11f;
        Vector3 anchor = openShop == Shop.Tuning ? TuningPos : openShop == Shop.Bank ? AtmPos : ClothesPos;
        if (openShop != Shop.Bag && DistXZ(focus, anchor) > limit)
        {
            ClosePanel();
            Toast("Você se afastou — atendimento encerrado.");
            return;
        }
        balanceTimer -= dt;
        if (balanceTimer <= 0f) { balanceTimer = 0.6f; RefreshHeader(); }
    }

    // ================= inventário =================

    void UseSnack()
    {
        if (snacks <= 0) { Toast("Sem lanche na mochila. Compre na Roupas Vale (V)."); return; }
        if (G.health >= 100f) { Toast("Sua vida já está cheia."); return; }
        snacks--;
        G.health = Mathf.Min(100f, G.health + 35f);
        lastHealth = G.health;
        SaveState(); G.RefreshHud();
        Toast("Lanche usado: +35 de vida. Restam " + snacks + ".");
        if (openShop != Shop.None) RefreshPanel();
    }

    void UseKit()
    {
        if (kits <= 0) { Toast("Sem kit de reparo. Compre no Tuning Vale (T)."); return; }
        var car = DrivenCar();
        if (car == null)
        {
            float bestD = 7f;
            foreach (var c in cars)
            {
                if (c == null) continue;
                float d = DistXZ(c.transform.position, FocusPos());
                if (d < bestD) { bestD = d; car = c; }
            }
        }
        if (car == null) { Toast("Chegue perto de um carro para usar o kit."); return; }
        var rb = car.GetComponent<Rigidbody>();
        bool flipped = car.transform.up.y < 0.35f;
        var st = LoadTune(car.name, false);
        bool torqueHurt = false;
        float expectedMotor = car.motorTorque;
        if (baseByCar.TryGetValue(car.GetInstanceID(), out var cb))
        {
            expectedMotor = cb.motor * (1f + 0.18f * (st != null ? st.motor : 0));
            torqueHurt = car.motorTorque < expectedMotor * 0.97f;
        }
        if (!flipped && !torqueHurt)
        {
            Toast("O carro não precisa do kit agora (sem dano de motor nem capotado).");
            return;
        }
        if (flipped)
        {
            float yaw = car.transform.eulerAngles.y;
            car.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            car.transform.position += Vector3.up * 0.7f;
        }
        if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        if (torqueHurt)
        {
            car.motorTorque = expectedMotor;
            if (baseByCar.TryGetValue(car.GetInstanceID(), out var cb2)) cb2.lastMotorSet = expectedMotor;
        }
        kits--;
        SaveState();
        Toast("Kit usado: carro endireitado e motor destravado. Restam " + kits + ".");
        if (openShop != Shop.None) RefreshPanel();
    }

    // ================= UI =================

    static void SetActive(Component c, bool on)
    {
        if (c != null && c.gameObject.activeSelf != on) c.gameObject.SetActive(on);
    }
    static void SetActive(GameObject go, bool on)
    {
        if (go != null && go.activeSelf != on) go.SetActive(on);
    }

    Text MkText(Transform parent, string text, Vector2 anchor, Vector2 pos, Vector2 size,
                int fontSize, Color color, TextAnchor align = TextAnchor.MiddleCenter, bool bold = false)
    {
        var go = new GameObject("FE_Text");
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<Text>();
        t.font = font; t.text = text; t.fontSize = fontSize; t.color = color;
        t.alignment = align; t.raycastTarget = false;
        if (bold) t.fontStyle = FontStyle.Bold;
        var rt = t.rectTransform;
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        return t;
    }

    Button MkButton(Transform parent, Vector2 anchor, Vector2 pos, Vector2 size, string label,
                    Action onClick, Color bg, int fontSize = 34, Color? swatch = null)
    {
        var go = new GameObject("FE_Button");
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = bg;
        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        var colors = btn.colors;
        colors.highlightedColor = bg * 1.35f;
        colors.pressedColor = new Color(0.12f, 0.5f, 0.3f, 0.97f);
        colors.disabledColor = new Color(0.16f, 0.17f, 0.20f, 0.75f);
        btn.colors = colors;
        if (onClick != null) btn.onClick.AddListener(() => { try { onClick(); } catch (Exception e) { Debug.LogWarning("FRONTIER_ECONOMY_UI_ERR " + e.Message); } });
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        if (swatch.HasValue)
        {
            var sw = new GameObject("Swatch");
            sw.transform.SetParent(go.transform, false);
            var swImg = sw.AddComponent<Image>();
            swImg.color = swatch.Value; swImg.raycastTarget = false;
            var swRt = sw.GetComponent<RectTransform>();
            swRt.anchorMin = swRt.anchorMax = new Vector2(0f, 0.5f);
            swRt.pivot = new Vector2(0.5f, 0.5f);
            swRt.anchoredPosition = new Vector2(46f, 0f);
            swRt.sizeDelta = new Vector2(56f, 56f);
        }
        var t = MkText(go.transform, label, new Vector2(0.5f, 0.5f),
            new Vector2(swatch.HasValue ? 34f : 0f, 0f), size - new Vector2(swatch.HasValue ? 90f : 24f, 8f),
            fontSize, Color.white);
        t.resizeTextForBestFit = true;
        t.resizeTextMinSize = 20;
        t.resizeTextMaxSize = fontSize;
        return btn;
    }

    void BuildUi()
    {
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (!font) font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        if (FindFirstObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("FE_EventSystem");
            es.transform.SetParent(transform, false);
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }

        var go = new GameObject("FrontierEconomyCanvas");
        go.transform.SetParent(transform, false);
        canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 42;
        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        go.AddComponent<GraphicRaycaster>();

        // Prompt centro-baixo (toque abre; tecla também).
        promptButton = MkButton(go.transform, new Vector2(0.5f, 0f), new Vector2(0f, 180f),
            new Vector2(700f, 92f), "", () =>
            {
                if (promptShop == "tuning") OpenShop(Shop.Tuning);
                else if (promptShop == "bank") OpenShop(Shop.Bank);
                else if (promptShop == "clothes") OpenShop(Shop.Clothes);
            }, new Color(0.05f, 0.08f, 0.12f, 0.88f), 36);
        promptText = promptButton.GetComponentInChildren<Text>();
        promptButton.gameObject.SetActive(false);

        // Botão MOCHILA (mobile) — borda direita, meio da tela.
        var bag = MkButton(go.transform, new Vector2(1f, 0.5f), new Vector2(-82f, 330f),
            new Vector2(140f, 76f), "ITENS", () => OpenShop(Shop.Bag),
            new Color(0.05f, 0.08f, 0.12f, 0.72f), 32);
        bagButton = bag.gameObject;

        // Botão NITRO (segurar) + medidor, acima dos pedais.
        var nitro = MkButton(go.transform, new Vector2(1f, 0f), new Vector2(-285f, 560f),
            new Vector2(170f, 88f), "NITRO", null, new Color(0.08f, 0.35f, 0.65f, 0.85f), 34);
        nitroButton = nitro.gameObject;
        var trig = nitroButton.AddComponent<EventTrigger>();
        var down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
        down.callback.AddListener(_ => nitroTouchHeld = true);
        trig.triggers.Add(down);
        var up = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
        up.callback.AddListener(_ => nitroTouchHeld = false);
        trig.triggers.Add(up);
        nitroButton.SetActive(false);

        nitroMeter = new GameObject("FE_NitroMeter");
        nitroMeter.transform.SetParent(go.transform, false);
        var meterBg = nitroMeter.AddComponent<Image>();
        meterBg.color = new Color(0f, 0f, 0f, 0.62f);
        meterBg.raycastTarget = false;
        var mrt = nitroMeter.GetComponent<RectTransform>();
        mrt.anchorMin = mrt.anchorMax = new Vector2(1f, 0f);
        mrt.pivot = new Vector2(0.5f, 0.5f);
        mrt.anchoredPosition = new Vector2(-285f, 478f);
        mrt.sizeDelta = new Vector2(330f, 40f);
        nitroFill = new GameObject("Fill");
        nitroFill.transform.SetParent(nitroMeter.transform, false);
        var fillImg = nitroFill.AddComponent<Image>();
        fillImg.color = new Color(0.15f, 0.65f, 0.95f);
        fillImg.raycastTarget = false;
        var frt = nitroFill.GetComponent<RectTransform>();
        frt.anchorMin = Vector2.zero; frt.anchorMax = new Vector2(1f, 1f);
        frt.offsetMin = new Vector2(3f, 3f); frt.offsetMax = new Vector2(-3f, -3f);
        nitroLabel = MkText(nitroMeter.transform, "NITRO", new Vector2(0.5f, 0.5f), Vector2.zero,
            new Vector2(330f, 40f), 26, Color.white, TextAnchor.MiddleCenter, true);
        nitroMeter.SetActive(false);

        BuildPanel(go.transform);

        // Toast no topo (acima do painel por ser o último filho).
        toastText = MkText(go.transform, "", new Vector2(0.5f, 1f), new Vector2(0f, -64f),
            new Vector2(1500f, 64f), 34, new Color(1f, 0.95f, 0.75f), TextAnchor.MiddleCenter, true);
        var shadow = toastText.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        shadow.effectDistance = new Vector2(2f, -2f);
        toastText.gameObject.SetActive(false);
    }

    void BuildPanel(Transform canvasRoot)
    {
        panel = new GameObject("FE_Panel");
        panel.transform.SetParent(canvasRoot, false);
        var bg = panel.AddComponent<Image>();
        bg.color = new Color(0.045f, 0.06f, 0.09f, 0.94f);
        var rt = panel.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = new Vector2(1260f, 900f);

        panelTitle = MkText(panel.transform, "", new Vector2(0.5f, 0.5f), new Vector2(-190f, 392f),
            new Vector2(820f, 70f), 46, Color.white, TextAnchor.MiddleLeft, true);
        panelSub = MkText(panel.transform, "", new Vector2(0.5f, 0.5f), new Vector2(0f, 332f),
            new Vector2(1180f, 48f), 30, new Color(0.75f, 0.85f, 0.95f));
        MkButton(panel.transform, new Vector2(0.5f, 0.5f), new Vector2(565f, 392f),
            new Vector2(96f, 84f), "X", ClosePanel, new Color(0.55f, 0.14f, 0.14f, 0.95f), 40);

        tabsRoot = new GameObject("Tabs").transform;
        tabsRoot.SetParent(panel.transform, false);
        gridRoot = new GameObject("Grid").transform;
        gridRoot.SetParent(panel.transform, false);

        // Campo da placa (só na aba Placa do tuning).
        var inputGo = new GameObject("FE_PlateInput");
        inputGo.transform.SetParent(panel.transform, false);
        var inputBg = inputGo.AddComponent<Image>();
        inputBg.color = new Color(0.92f, 0.93f, 0.95f, 1f);
        var irt = inputGo.GetComponent<RectTransform>();
        irt.anchorMin = irt.anchorMax = new Vector2(0.5f, 0.5f);
        irt.pivot = new Vector2(0.5f, 0.5f);
        irt.anchoredPosition = new Vector2(0f, 168f);
        irt.sizeDelta = new Vector2(620f, 92f);
        plateInput = inputGo.AddComponent<InputField>();
        plateInput.characterLimit = 8;
        var inputText = MkText(inputGo.transform, "", new Vector2(0.5f, 0.5f), Vector2.zero,
            new Vector2(580f, 84f), 44, new Color(0.10f, 0.12f, 0.35f), TextAnchor.MiddleCenter, true);
        var placeholder = MkText(inputGo.transform, "ABC-1234", new Vector2(0.5f, 0.5f), Vector2.zero,
            new Vector2(580f, 84f), 40, new Color(0.45f, 0.48f, 0.55f));
        plateInput.textComponent = inputText;
        plateInput.placeholder = placeholder;
        inputGo.SetActive(false);

        MkButton(panel.transform, new Vector2(0.5f, 0.5f), new Vector2(-470f, -388f),
            new Vector2(220f, 84f), "◀ ANTES", () => { if (openPage > 0) { openPage--; RefreshPanel(); } },
            new Color(0.14f, 0.20f, 0.30f, 0.95f), 32);
        pageText = MkText(panel.transform, "", new Vector2(0.5f, 0.5f), new Vector2(-250f, -388f),
            new Vector2(200f, 60f), 30, Color.white);
        MkButton(panel.transform, new Vector2(0.5f, 0.5f), new Vector2(-30f, -388f),
            new Vector2(220f, 84f), "DEPOIS ▶", () => { openPage++; RefreshPanel(); },
            new Color(0.14f, 0.20f, 0.30f, 0.95f), 32);
        MkButton(panel.transform, new Vector2(0.5f, 0.5f), new Vector2(400f, -388f),
            new Vector2(360f, 84f), "FECHAR", ClosePanel, new Color(0.55f, 0.14f, 0.14f, 0.95f), 36);

        panel.SetActive(false);
    }

    void Toast(string msg)
    {
        if (toastText == null) { Debug.Log("FRONTIER_ECONOMY " + msg); return; }
        toastText.text = msg;
        var c = toastText.color; c.a = 1f; toastText.color = c;
        toastText.gameObject.SetActive(true);
        toastTimer = 3.8f;
    }

    // ================= painel: abertura/conteúdo =================

    void OpenShop(Shop shop)
    {
        try
        {
            if (shop == Shop.Tuning)
            {
                targetCar = ResolveTuningCar();
                var driven = DrivenCar();
                if (driven != null)
                {
                    var rb = driven.GetComponent<Rigidbody>();
                    float kmh = rb != null ? rb.linearVelocity.magnitude * 3.6f : 0f;
                    if (kmh > 8f) { Toast("Pare o carro para customizar."); return; }
                    if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
                }
                if (targetCar != null)
                {
                    var st = LoadTune(targetCar.name, true);
                    ApplyTune(targetCar, st); // reaplica o salvo ao abrir
                }
            }
            openShop = shop;
            openTab = 0;
            openPage = 0;
            panel.SetActive(true);
            RefreshPanel();
        }
        catch (Exception e) { Debug.LogWarning("FRONTIER_ECONOMY_OPEN_FAIL " + e.Message); }
    }

    void ClosePanel()
    {
        openShop = Shop.None;
        targetCar = null;
        nitroTouchHeld = false;
        SetActive(panel, false);
        if (plateInput != null) plateInput.gameObject.SetActive(false);
    }

    string[] TabsFor(Shop shop)
    {
        switch (shop)
        {
            case Shop.Tuning: return new[] { "PINTURA", "RODAS", "PERFORMANCE", "PLACA", "EXTRAS" };
            case Shop.Bank: return new[] { "CONTA" };
            case Shop.Clothes: return new[] { "CAMISAS", "ITENS" };
            case Shop.Bag: return new[] { "MOCHILA" };
            default: return new string[0];
        }
    }

    void RefreshHeader()
    {
        if (panelTitle == null || openShop == Shop.None) return;
        string title = openShop == Shop.Tuning ? "TUNING VALE" :
                       openShop == Shop.Bank ? "BANCO VALE" :
                       openShop == Shop.Clothes ? "ROUPAS VALE" : "MOCHILA";
        panelTitle.text = title;
        string extra = "";
        if (openShop == Shop.Tuning)
            extra = targetCar != null ? "carro: " + targetCar.name : "sem carro por perto — traga um carro";
        else if (openShop == Shop.Bank)
            extra = "banco " + Money(bank) + "  •  juros 1% a cada 12 min jogando (teto " + Money(BankInterestCap) + ")";
        else if (openShop == Shop.Clothes)
            extra = MarketText(1) + "  •  colete " + vest + "%";
        else
            extra = "banco " + Money(bank) + "  •  dia " + (Mathf.FloorToInt(dayFloat) + 1) + "  •  " + MarketText(0);
        panelSub.text = "carteira " + Money(G.money) + "    " + extra;
    }

    struct Item
    {
        public string label;
        public Action action;
        public bool enabled;
        public Color? swatch;
    }

    void RefreshPanel()
    {
        if (openShop == Shop.None || panel == null) return;
        RefreshHeader();
        // abas
        ClearChildren(tabsRoot);
        var tabs = TabsFor(openShop);
        openTab = Mathf.Clamp(openTab, 0, Mathf.Max(0, tabs.Length - 1));
        float tabW = tabs.Length > 0 ? Mathf.Min(300f, 1180f / tabs.Length - 14f) : 300f;
        for (int i = 0; i < tabs.Length; i++)
        {
            int idx = i;
            float x = (i - (tabs.Length - 1) * 0.5f) * (tabW + 14f);
            var btn = MkButton(tabsRoot, new Vector2(0.5f, 0.5f), new Vector2(x, 262f),
                new Vector2(tabW, 80f), tabs[i],
                () => { openTab = idx; openPage = 0; RefreshPanel(); },
                i == openTab ? new Color(0.12f, 0.42f, 0.68f, 0.97f) : new Color(0.14f, 0.20f, 0.30f, 0.95f), 32);
            btn.interactable = true;
        }

        bool plateTab = openShop == Shop.Tuning && openTab == 3;
        if (plateInput != null)
        {
            plateInput.gameObject.SetActive(plateTab);
            if (plateTab && targetCar != null)
            {
                var st = LoadTune(targetCar.name, true);
                if (plateInput.text != st.plate) plateInput.text = st.plate;
            }
        }

        var items = BuildItems();
        int perPage = 8;
        int pages = Mathf.Max(1, Mathf.CeilToInt(items.Count / (float)perPage));
        openPage = Mathf.Clamp(openPage, 0, pages - 1);
        if (pageText != null) pageText.text = pages > 1 ? (openPage + 1) + " / " + pages : "";

        ClearChildren(gridRoot);
        float startY = plateTab ? 40f : 150f;
        for (int i = 0; i < perPage; i++)
        {
            int idx = openPage * perPage + i;
            if (idx >= items.Count) break;
            var item = items[idx];
            int col = i % 2, row = i / 2;
            float x = col == 0 ? -300f : 300f;
            float y = startY - row * 116f;
            var btn = MkButton(gridRoot, new Vector2(0.5f, 0.5f), new Vector2(x, y),
                new Vector2(580f, 104f), item.label, item.action,
                new Color(0.13f, 0.17f, 0.24f, 0.97f), 33, item.swatch);
            btn.interactable = item.enabled;
        }
    }

    static void ClearChildren(Transform root)
    {
        if (root == null) return;
        for (int i = root.childCount - 1; i >= 0; i--)
            Destroy(root.GetChild(i).gameObject);
    }

    List<Item> BuildItems()
    {
        var items = new List<Item>();
        switch (openShop)
        {
            case Shop.Tuning: BuildTuningItems(items); break;
            case Shop.Bank: BuildBankItems(items); break;
            case Shop.Clothes: BuildClothesItems(items); break;
            case Shop.Bag: BuildBagItems(items); break;
        }
        return items;
    }

    Item Info(string label) => new Item { label = label, action = null, enabled = false };
    Item Buy(string label, Action action, bool enabled = true, Color? swatch = null) =>
        new Item { label = label, action = action, enabled = enabled, swatch = swatch };

    void BuildTuningItems(List<Item> items)
    {
        if (targetCar == null)
        {
            items.Add(Info("Traga um carro até a cobertura\n<size=26>a pé ou dirigindo, pare aqui dentro</size>"));
            return;
        }
        var car = targetCar;
        var st = LoadTune(car.name, true);
        if (openTab == 0) // pintura
        {
            for (int i = 0; i < Paints.Length; i++)
            {
                int idx = i;
                int price = Price(Paints[i].price, 0);
                bool current = st.paint == idx;
                items.Add(Buy(Paints[i].name + (current ? "  ✓" : "") +
                              "\n<size=26>" + (current ? "pintura atual" : Money(price) + "  •  " + MarketText(0)) + "</size>",
                    () =>
                    {
                        if (!Spend(price, "a pintura")) return;
                        st.paint = idx; SaveTune(st); ApplyTune(car, st);
                        Toast("Pintura " + Paints[idx].name + " aplicada no " + car.name + ".");
                        RefreshPanel();
                    }, !current, Paints[i].color));
            }
        }
        else if (openTab == 1) // rodas
        {
            for (int i = 0; i < WheelColors.Length; i++)
            {
                int idx = i;
                int price = Price(WheelColors[i].price, 0);
                bool current = st.wheelColor == idx;
                items.Add(Buy("Roda " + WheelColors[i].name + (current ? "  ✓" : "") +
                              "\n<size=26>" + (current ? "cor atual" : Money(price)) + "</size>",
                    () =>
                    {
                        if (!Spend(price, "a cor das rodas")) return;
                        st.wheelColor = idx; SaveTune(st); ApplyTune(car, st);
                        Toast("Rodas " + WheelColors[idx].name + " instaladas.");
                        RefreshPanel();
                    }, !current, WheelColors[i].color));
            }
            for (int i = 0; i < WheelSizes.Length; i++)
            {
                int idx = i;
                int price = Price(WheelSizes[i].price, 0);
                bool current = st.wheelSize == idx;
                items.Add(Buy("Tamanho " + WheelSizes[i].name + (current ? "  ✓" : "") +
                              "\n<size=26>" + (current ? "tamanho atual" : Money(price) + "  •  só visual") + "</size>",
                    () =>
                    {
                        if (!Spend(price, "o tamanho das rodas")) return;
                        st.wheelSize = idx; SaveTune(st); ApplyTune(car, st);
                        Toast("Rodas " + WheelSizes[idx].name + " instaladas.");
                        RefreshPanel();
                    }, !current));
            }
        }
        else if (openTab == 2) // performance
        {
            items.Add(PerfItem(car, st, "Motor", st.motor, PriceMotor, "+18% de torque por nível",
                lvl => st.motor = lvl));
            items.Add(PerfItem(car, st, "Freio", st.brake, PriceBrake, "+22% de freio por nível",
                lvl => st.brake = lvl));
            items.Add(PerfItem(car, st, "Direção", st.steer, PriceSteer, "+3° de esterço por nível",
                lvl => st.steer = lvl));
            if (!st.nitro)
            {
                int price = Price(PriceNitroInstall, 0);
                items.Add(Buy("Instalar NITRO\n<size=26>" + Money(price) + "  •  Shift no carro, recarga no drift</size>",
                    () =>
                    {
                        if (!Spend(price, "o nitro")) return;
                        st.nitro = true; st.tank = 100f; SaveTune(st); ApplyTune(car, st);
                        Toast("Nitro instalado! Segure Shift dirigindo. Drift recarrega.");
                        RefreshPanel();
                    }));
            }
            else
            {
                int missing = Mathf.RoundToInt(100f - st.tank);
                int price = Mathf.Max(10, Price(Mathf.RoundToInt(PriceNitroRefill * missing / 100f), 0));
                items.Add(Buy("Recarregar nitro (" + Mathf.RoundToInt(st.tank) + "%)\n<size=26>" +
                              (missing <= 2 ? "tanque cheio" : Money(price) + " até 100%") + "</size>",
                    () =>
                    {
                        if (!Spend(price, "a recarga de nitro")) return;
                        st.tank = 100f; SaveTune(st);
                        Toast("Nitro cheio.");
                        RefreshPanel();
                    }, missing > 2));
            }
            int kitPrice = Price(PriceRepairKit, 2);
            items.Add(Buy("Kit de reparo (" + kits + "/" + MaxKits + ")\n<size=26>" + Money(kitPrice) +
                          "  •  endireita e destrava o carro (tecla 5)</size>",
                () =>
                {
                    if (kits >= MaxKits) { Toast("Mochila cheia de kits."); return; }
                    if (!Spend(kitPrice, "o kit de reparo")) return;
                    kits++; SaveState();
                    Toast("Kit de reparo na mochila (" + kits + "). Use com a tecla 5.");
                    RefreshPanel();
                }, kits < MaxKits));
            items.Add(Info("Reparo de lataria/motor gasto\n<size=26>é na oficina de reparos da industrial</size>"));
        }
        else if (openTab == 3) // placa
        {
            int price = Price(PricePlate, 0);
            items.Add(Buy("Aplicar placa digitada\n<size=26>" + Money(price) + "  •  até 8 caracteres</size>",
                () =>
                {
                    string plate = SanitizePlate(plateInput != null ? plateInput.text : "");
                    if (plate.Length < 3) { Toast("Placa muito curta (mínimo 3 caracteres)."); return; }
                    if (plate == st.plate) { Toast("Essa já é a placa do carro."); return; }
                    if (!Spend(price, "a placa personalizada")) return;
                    st.plate = plate; SaveTune(st); ApplyTune(car, st);
                    Toast("Placa " + plate + " instalada.");
                    RefreshPanel();
                }));
            foreach (var preset in PlatePresets)
            {
                string p = preset;
                items.Add(Buy("Placa " + p + (st.plate == p ? "  ✓" : "") +
                              "\n<size=26>" + (st.plate == p ? "placa atual" : Money(price)) + "</size>",
                    () =>
                    {
                        if (!Spend(price, "a placa")) return;
                        st.plate = p; SaveTune(st); ApplyTune(car, st);
                        Toast("Placa " + p + " instalada.");
                        RefreshPanel();
                    }, st.plate != p));
            }
            items.Add(Info("Placa atual: " + (string.IsNullOrEmpty(st.plate) ? "de fábrica" : st.plate) +
                           "\n<size=26>placa fictícia, só visual</size>"));
        }
        else // extras visíveis
        {
            for (int i = 0; i < NeonColors.Length; i++)
            {
                int idx = i;
                int price = Price(NeonColors[i].price, 0);
                bool current = st.neon == idx;
                items.Add(Buy(NeonColors[i].name + (current ? "  ✓" : "") +
                              "\n<size=26>" + (current ? "neon atual" : Money(price) + "  •  brilho sob o carro") + "</size>",
                    () =>
                    {
                        if (!Spend(price, "o neon")) return;
                        st.neon = idx; SaveTune(st); ApplyTune(car, st);
                        Toast(NeonColors[idx].name + " instalado. Olhe o carro à noite!");
                        RefreshPanel();
                    }, !current, NeonColors[i].color));
            }
            if (st.neon >= 0)
                items.Add(Buy("Remover neon\n<size=26>grátis</size>",
                    () => { st.neon = -1; SaveTune(st); ApplyTune(car, st); RefreshPanel(); }));
            int tintPrice = Price(PriceTint, 0);
            items.Add(Buy("Vidro fumê" + (st.tint == 1 ? "  ✓" : "") +
                          "\n<size=26>" + (st.tint == 1 ? "já instalado" : Money(tintPrice) + "  •  vidros escuros") + "</size>",
                () =>
                {
                    if (!Spend(tintPrice, "o vidro fumê")) return;
                    st.tint = 1; SaveTune(st); ApplyTune(car, st);
                    Toast("Vidro fumê aplicado.");
                    RefreshPanel();
                }, st.tint == 0));
            int spoilerPrice = Price(PriceSpoiler, 0);
            items.Add(Buy("Aerofólio" + (st.spoiler == 1 ? "  ✓" : "") +
                          "\n<size=26>" + (st.spoiler == 1 ? "remover é grátis" : Money(spoilerPrice) + "  •  asa traseira") + "</size>",
                () =>
                {
                    if (st.spoiler == 1)
                    {
                        st.spoiler = 0; SaveTune(st); ApplyTune(car, st);
                        Toast("Aerofólio removido.");
                    }
                    else
                    {
                        if (!Spend(spoilerPrice, "o aerofólio")) return;
                        st.spoiler = 1; SaveTune(st); ApplyTune(car, st);
                        Toast("Aerofólio instalado.");
                    }
                    RefreshPanel();
                }));
        }
    }

    Item PerfItem(CarController car, TuneState st, string name, int level, int[] prices,
                  string desc, Action<int> setLevel)
    {
        if (level >= 3)
            return Info(name + " Nv.3  ✓ MÁXIMO\n<size=26>" + desc + "</size>");
        int price = Price(prices[level], 0);
        return Buy(name + " Nv." + level + " → Nv." + (level + 1) +
                   "\n<size=26>" + Money(price) + "  •  " + desc + "</size>",
            () =>
            {
                if (!Spend(price, "o upgrade de " + name.ToLowerInvariant())) return;
                setLevel(level + 1);
                SaveTune(st); ApplyTune(car, st);
                Toast(name + " Nv." + (level + 1) + " instalado no " + car.name + ".");
                RefreshPanel();
            });
    }

    void BuildBankItems(List<Item> items)
    {
        items.Add(Info("Saldo no banco: " + Money(bank) +
                       "\n<size=26>juros 1% a cada 12 min jogando, teto " + Money(BankInterestCap) + " — dormir não rende</size>"));
        foreach (int amount in new[] { 100, 500, 2000 })
        {
            int amt = amount;
            items.Add(Buy("Depositar " + Money(amt) + "\n<size=26>carteira " + Money(G.money) + "</size>",
                () => BankMove(amt, true), G.money >= amt));
        }
        items.Add(Buy("Depositar TUDO (" + Money(G.money) + ")\n<size=26>protege da multa ao cair</size>",
            () => BankMove(G.money, true), G.money > 0));
        foreach (int amount in new[] { 100, 500 })
        {
            int amt = amount;
            items.Add(Buy("Sacar " + Money(amt) + "\n<size=26>banco " + Money(bank) + "</size>",
                () => BankMove(amt, false), bank >= amt));
        }
        items.Add(Buy("Sacar TUDO (" + Money(bank) + ")\n<size=26>sem taxa</size>",
            () => BankMove(bank, false), bank > 0));
    }

    void BankMove(int amount, bool deposit)
    {
        if (amount <= 0) return;
        if (deposit)
        {
            if (G.money < amount) { Toast("Carteira sem esse valor."); return; }
            G.AddMoney(-amount);
            bank += amount;
            Toast("Depositou " + Money(amount) + ". Banco: " + Money(bank) + ".");
        }
        else
        {
            if (bank < amount) { Toast("Banco sem esse valor."); return; }
            bank -= amount;
            G.AddMoney(amount);
            Toast("Sacou " + Money(amount) + ". Banco: " + Money(bank) + ".");
        }
        SaveState();
        RefreshPanel();
    }

    void BuildClothesItems(List<Item> items)
    {
        if (openTab == 0) // camisas
        {
            for (int i = 0; i < Shirts.Length; i++)
            {
                int idx = i;
                bool owned = (shirtOwned & (1 << idx)) != 0;
                bool wearing = shirtIdx == idx;
                int price = Price(Shirts[i].price, 1);
                items.Add(Buy(Shirts[i].name + (wearing ? "  ✓ vestindo" : owned ? "  • no armário" : "") +
                              "\n<size=26>" + (wearing ? "já está no corpo" : owned ? "vestir grátis" : Money(price)) + "</size>",
                    () =>
                    {
                        if (!owned)
                        {
                            if (!Spend(price, "a camisa")) return;
                            shirtOwned |= (1 << idx);
                        }
                        shirtIdx = idx;
                        SaveState(); ApplyShirt();
                        Toast("Vestiu a " + Shirts[idx].name.ToLowerInvariant() + ".");
                        RefreshPanel();
                    }, !wearing, Shirts[i].color));
            }
        }
        else // itens
        {
            int snackPrice = Price(PriceSnack, 2);
            items.Add(Buy("Lanche embalado (" + snacks + "/" + MaxSnacks + ")\n<size=26>" + Money(snackPrice) +
                          "  •  +35 de vida ao usar (tecla 4)</size>",
                () =>
                {
                    if (snacks >= MaxSnacks) { Toast("Mochila cheia de lanches."); return; }
                    if (!Spend(snackPrice, "o lanche")) return;
                    snacks++; SaveState();
                    Toast("Lanche na mochila (" + snacks + "). Use com a tecla 4.");
                    RefreshPanel();
                }, snacks < MaxSnacks));
            int packPrice = Price(PriceSnackPack, 2);
            items.Add(Buy("Pacote com 3 lanches\n<size=26>" + Money(packPrice) + "  •  economia no pacote</size>",
                () =>
                {
                    if (snacks > MaxSnacks - 3) { Toast("Não cabem 3 lanches na mochila."); return; }
                    if (!Spend(packPrice, "o pacote de lanches")) return;
                    snacks += 3; SaveState();
                    Toast("3 lanches na mochila (" + snacks + ").");
                    RefreshPanel();
                }, snacks <= MaxSnacks - 3));
            // Preço proporcional ao desgaste (antes: $700 cheios até a 99%).
            int vestPrice = Mathf.Max(50, Price(Mathf.RoundToInt(PriceVest * (100 - vest) / 100f), 1));
            items.Add(Buy("Colete (" + vest + "%)\n<size=26>" + Money(vestPrice) +
                          " p/ deixar novo  •  absorve 40% do dano</size>",
                () =>
                {
                    if (vest >= 100) { Toast("Seu colete já está novo."); return; }
                    if (!Spend(vestPrice, "o colete")) return;
                    vest = 100; SaveState();
                    Toast("Colete novo vestido. Ele absorve 40% do dano.");
                    RefreshPanel();
                }, vest < 100));
            items.Add(Info("Munição e lanche pra comer na hora\n<size=26>é na loja 24H ao lado do posto</size>"));
        }
    }

    void BuildBagItems(List<Item> items)
    {
        items.Add(Buy("Usar lanche (" + snacks + ")\n<size=26>+35 de vida  •  tecla 4  •  vida " +
                      Mathf.RoundToInt(G.health) + "/100</size>",
            UseSnack, snacks > 0 && G.health < 100f));
        items.Add(Buy("Usar kit de reparo (" + kits + ")\n<size=26>endireita/destrava o carro  •  tecla 5</size>",
            UseKit, kits > 0));
        items.Add(Info("Colete: " + vest + "%\n<size=26>" +
                       (vest > 0 ? "absorvendo 40% do dano" : "sem colete — Roupas Vale (V)") + "</size>"));
        items.Add(Info("Camisa: " + (shirtIdx >= 0 && shirtIdx < Shirts.Length ? Shirts[shirtIdx].name : "original") +
                       "\n<size=26>troque na Roupas Vale (V), metrópole</size>"));
        var driven = DrivenCar();
        var st = driven != null ? LoadTune(driven.name, false) : null;
        items.Add(Info("Carro atual: " + (driven != null ? driven.name : "a pé") +
                       "\n<size=26>" + (st != null && st.nitro
                           ? "nitro " + Mathf.RoundToInt(st.tank) + "%  •  Shift / drift recarrega"
                           : "customize no Tuning Vale (T), industrial") + "</size>"));
        items.Add(Info("Banco: " + Money(bank) + "  •  carteira " + Money(G.money) +
                       "\n<size=26>caixa na metrópole (B)  •  " + MarketText(0) + "</size>"));
    }
}
