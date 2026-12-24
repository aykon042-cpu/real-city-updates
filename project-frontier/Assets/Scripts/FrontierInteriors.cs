using System.Collections;
using System.Reflection;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// PROJECT FRONTIER — INTERIORES ENTRÁVEIS E PROPRIEDADES (frente autônoma).
// 4 interiores procedurais originais construídos longe do mapa (y=-60):
//   1) Casa nos subúrbios (sala/cozinha/quarto, dormir recupera vida e avança a hora)
//   2) Loja de conveniência ao lado do posto (lanche/vida e munição por dinheiro)
//   3) Oficina na zona industrial (repara o carro do jogador por dinheiro)
//   4) Casa comprável (propriedade: placa VENDIDA, respawn/salvamento, PlayerPrefs)
// Entrada/saída por marcador luminoso + prompt centro-baixo (botão touch ou tecla E).
// Autoinstalável, idempotente, sem editar nenhum outro arquivo.

public static class FrontierInteriorsBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Init()
    {
        if (Object.FindFirstObjectByType<FrontierInteriors>() != null) return;
        var go = new GameObject("FrontierInteriors");
        Object.DontDestroyOnLoad(go);
        go.AddComponent<FrontierInteriors>();
    }
}

public class FrontierInteriors : MonoBehaviour
{
    // ---------- preços / economia ----------
    const int PriceSnack = 25;      // +40 de vida
    const int PriceAmmo = 60;       // +30 de munição (PlayerPrefs frontier_ammo)
    const int PriceRepair = 250;    // repara e endireita o carro
    const int PriceProperty = 9000; // casa comprável
    const int PriceDrink = 15;      // +20 de vida (geladeira da loja)
    const int PricePackedSnack = 35;// lanche p/ mochila (mesmo preço-base da Economia)
    const int PriceKit = 240;       // kit de reparo p/ mochila (idem)
    const int PriceTheme = 200;     // trocar o tema visual da propriedade
    const int MaxStoredAmmo = 300;  // teto do estoque de munição guardado

    const string PrefOwned = "frontier_prop_owned";
    const string PrefAmmo = "frontier_ammo";
    const string PrefLastInterior = "frontier_last_interior";
    const string PrefGarageCar = "frontier_garage_car"; // nome do carro guardado na garagem
    const string PrefTheme = "frontier_prop_theme";
    // Prefs da frente Economia (mesmas chaves; inventário compartilhado):
    const string PrefInvSnack = "fe_inv_snack";
    const string PrefInvKit = "fe_inv_kit";

    // ---------- interiores (origem = centro do chão, longe/abaixo do mapa) ----------
    static readonly Vector3 OriginHouse = new Vector3(600f, -60f, 600f);
    static readonly Vector3 OriginStore = new Vector3(640f, -60f, 600f);
    static readonly Vector3 OriginGarage = new Vector3(680f, -60f, 600f);
    static readonly Vector3 OriginProperty = new Vector3(720f, -60f, 600f);
    static readonly Vector3 OriginGarageBay = new Vector3(760f, -60f, 600f); // garagem da propriedade

    // ---------- fachadas/marcadores no mapa (parede da fachada; marcador 2,5 m ao sul) ----------
    static readonly Vector3 FacadeHouse = new Vector3(-70f, 0f, 46f);     // subúrbios oeste
    static readonly Vector3 FacadeStore = new Vector3(40f, 0f, -12f);     // ao lado do posto (26,-18)
    static readonly Vector3 FacadeGarage = new Vector3(140f, 0f, 66f);    // industrial leste
    static readonly Vector3 FacadeProperty = new Vector3(-48f, 0f, 80f);  // subúrbios, à venda

    class InteractPoint
    {
        public Vector3 pos;
        public float radius = 2.8f;
        public System.Func<string> label;
        public System.Action action;
    }

    readonly List<InteractPoint> points = new List<InteractPoint>();
    // Luzes por interior: só as 2 do interior atual ficam ligadas (S20 FE).
    readonly Dictionary<string, List<Light>> lightsByInterior = new Dictionary<string, List<Light>>();
    readonly List<Material> themeMats = new List<Material>(); // materiais próprios do tema
    static readonly Color[] ThemeColors =
    {
        C(0.16f, 0.45f, 0.42f), C(0.55f, 0.22f, 0.25f), C(0.25f, 0.35f, 0.65f),
        C(0.85f, 0.55f, 0.18f), C(0.45f, 0.30f, 0.60f),
    };
    static readonly string[] ThemeNames = { "Verde Vale", "Vermelho Tijolo", "Azul Maré", "Âmbar", "Roxo Serra" };
    int themeIdx;
    string garageCarName = "";
    CarController garageCarRef;
    int restoreTries;
    float restoreTimer, ammoTimer;
    readonly Dictionary<string, Material> matCache = new Dictionary<string, Material>();

    bool built;
    int buildStage; // construção escalonada: 1 interior por frame (startup leve)
    bool busy;                 // durante fade/teleporte
    float cooldown;            // evita re-disparar a porta logo após teleporte
    string currentInterior = ""; // "", "casa", "loja", "oficina", "propriedade"
    Vector3 returnPos;         // porta externa para onde a saída devolve o jogador
    bool propertyOwned;
    TextMesh propertySign;

    // UI própria (sortingOrder 40, centro-baixo)
    Canvas canvas;
    Button promptButton;
    Text promptText;
    Text toastText;
    Image fadeImage;
    float toastTimer;
    InteractPoint nearest;

    FrontierGame G => FrontierGame.I;

    void Update()
    {
        if (!built)
        {
            if (G == null || G.player == null) return; // aguarda o jogo montar
            try { BuildStage(); }
            catch (System.Exception e) { Debug.LogWarning("FRONTIER_INTERIORS_STAGE_FAIL " + e.Message); buildStage++; }
            return;
        }

        // Watchdog: morte/respawn ou outro sistema tirou o jogador do
        // interior por fora -> limpa o estado e apaga as luzes internas.
        if (currentInterior != "" && !busy && G.player.position.y > -20f)
        {
            currentInterior = "";
            PlayerPrefs.SetString(PrefLastInterior, "");
            PlayerPrefs.Save();
            SetInteriorLights(false);
        }
        // Queda através do chão do interior -> volta para a entrada dele.
        if (currentInterior != "" && !busy && G.player.position.y < -78f)
            EnterInterior(currentInterior, OriginFor(currentInterior), FacadeFor(currentInterior));
        // Munição guardada (compras antigas) é entregue quando o combate existe.
        ammoTimer -= Time.deltaTime;
        if (ammoTimer <= 0f)
        {
            ammoTimer = 3f;
            int stored = PlayerPrefs.GetInt(PrefAmmo, 0);
            if (stored > 0)
            {
                int delivered = DeliverAmmo(Mathf.Min(stored, 60));
                if (delivered > 0)
                {
                    PlayerPrefs.SetInt(PrefAmmo, stored - delivered);
                    PlayerPrefs.Save();
                }
            }
        }
        // Carro guardado na garagem volta para a vaga após reiniciar o jogo
        // (os carros renascem no mapa; só nos primeiros ~40 s, sem dirigir).
        if (garageCarName != "" && restoreTries < 20)
        {
            restoreTimer -= Time.deltaTime;
            if (restoreTimer <= 0f)
            {
                restoreTimer = 2f;
                restoreTries++;
                var car = FindCarByName(garageCarName);
                if (car != null && !car.playerDriving &&
                    Vector3.Distance(car.transform.position, OriginGarageBay) > 4f &&
                    Vector3.Distance(G.player.position, car.transform.position) > 10f)
                {
                    PlaceCarInBay(car);
                    restoreTries = 20;
                }
                else if (car != null && Vector3.Distance(car.transform.position, OriginGarageBay) <= 4f)
                    restoreTries = 20;
            }
        }

        cooldown -= Time.deltaTime;

        bool canUse = G.hud != null && G.hud.playing && !G.hud.inCar && !busy;
        nearest = null;
        if (canUse && cooldown <= 0f)
        {
            float best = float.MaxValue;
            Vector3 pp = G.player.position;
            foreach (var p in points)
            {
                float d = Vector3.Distance(pp, p.pos);
                if (d <= p.radius && d < best) { best = d; nearest = p; }
            }
        }

        if (promptButton != null)
        {
            bool show = nearest != null;
            if (promptButton.gameObject.activeSelf != show) promptButton.gameObject.SetActive(show);
            if (show) promptText.text = nearest.label();
        }

        if (nearest != null && Input.GetKeyDown(KeyCode.E)) TryInteract();

        if (toastTimer > 0f)
        {
            toastTimer -= Time.deltaTime;
            if (toastText != null)
            {
                var c = toastText.color;
                c.a = Mathf.Clamp01(toastTimer / 0.6f);
                toastText.color = c;
                if (toastTimer <= 0f) toastText.gameObject.SetActive(false);
            }
        }
    }

    void TryInteract()
    {
        if (nearest == null || busy) return;
        var act = nearest.action;
        nearest = null;
        if (promptButton != null) promptButton.gameObject.SetActive(false);
        act?.Invoke();
    }

    // ================= construção =================

    void BuildStage()
    {
        switch (buildStage)
        {
            case 0:
                propertyOwned = PlayerPrefs.GetInt(PrefOwned, 0) == 1;
                themeIdx = Mathf.Clamp(PlayerPrefs.GetInt(PrefTheme, 0), 0, ThemeColors.Length - 1);
                garageCarName = PlayerPrefs.GetString(PrefGarageCar, "");
                BuildUi();
                BuildExterior();
                break;
            case 1: BuildHouseInterior(); break;
            case 2: BuildStoreInterior(); break;
            case 3: BuildGarageInterior(); break;
            case 4: BuildPropertyInterior(); break;
            case 5: BuildGarageBayInterior(); break;
            default:
                SetInteriorLights(false);
                built = true;
                RescueIfUnderground();
                Debug.Log("FRONTIER_INTERIORS_OK propriedade=" + propertyOwned + " garagem=" + garageCarName);
                return;
        }
        buildStage++;
    }

    static Vector3 OriginFor(string id)
    {
        switch (id)
        {
            case "loja": return OriginStore;
            case "oficina": return OriginGarage;
            case "propriedade": return OriginProperty;
            case "garagem": return OriginGarageBay;
            default: return OriginHouse;
        }
    }

    static Vector3 FacadeFor(string id)
    {
        switch (id)
        {
            case "loja": return FacadeStore;
            case "oficina": return FacadeGarage;
            case "propriedade": case "garagem": return FacadeProperty;
            default: return FacadeHouse;
        }
    }

    // ---------- materiais / primitivas ----------

    Material Mat(Color c, bool emissive = false, float emission = 1f)
    {
        string key = c.r.ToString("F2") + "," + c.g.ToString("F2") + "," + c.b.ToString("F2") +
                     (emissive ? "|e" + emission.ToString("F1") : "");
        if (matCache.TryGetValue(key, out var m)) return m;
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (!sh) sh = Shader.Find("Standard");
        m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", emissive ? 0.2f : 0.35f);
        if (emissive)
        {
            m.EnableKeyword("_EMISSION");
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", c * emission);
        }
        matCache[key] = m;
        return m;
    }

    static Color C(float r, float g, float b) => new Color(r, g, b);

    GameObject Group(Transform parent, string name, Vector3 pos, float rotY = 0f)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(0f, rotY, 0f);
        return go;
    }

    GameObject Box(Transform parent, Vector3 pos, Vector3 size, Color color,
                   bool collider = true, bool emissive = false, float rotY = 0f)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(0f, rotY, 0f);
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = Mat(color, emissive, 1.4f);
        if (!collider) Destroy(go.GetComponent<Collider>());
        return go;
    }

    GameObject Cyl(Transform parent, Vector3 pos, float diameter, float height, Color color,
                   bool collider = true, bool emissive = false)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = new Vector3(diameter, height * 0.5f, diameter);
        go.GetComponent<Renderer>().sharedMaterial = Mat(color, emissive, 1.4f);
        if (!collider) Destroy(go.GetComponent<Collider>());
        return go;
    }

    GameObject Ball(Transform parent, Vector3 pos, Vector3 size, Color color, bool emissive = false)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = Mat(color, emissive, 1.6f);
        Destroy(go.GetComponent<Collider>());
        return go;
    }

    // AUDITORIA: characterSize era `size` puro (placas ~6x maiores que o
    // resto do jogo) e sem fonte/material. Agora segue a convenção das
    // outras frentes (size*10/64) e é legível dos dois lados.
    void Sign(Transform parent, Vector3 pos, string text, Color color, float size = 0.55f)
    {
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        for (int i = 0; i < 2; i++)
        {
            var go = new GameObject("Placa");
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
            if (i == 0 && text.StartsWith("VEND")) propertySign = tm;
        }
    }

    GameObject Capsule(Transform parent, Vector3 pos, Vector3 size, Color color, bool collider = false)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = Mat(color);
        if (!collider) Destroy(go.GetComponent<Collider>());
        return go;
    }

    // Morador/atendente simples e humano (cápsulas/esfera), com respiro idle.
    void Npc(Transform p, Vector3 pos, float rotY, Color shirt, Color pants)
    {
        var g = Group(p, "Morador", pos, rotY);
        Capsule(g.transform, new Vector3(-0.13f, 0.45f, 0f), new Vector3(0.2f, 0.45f, 0.2f), pants);
        Capsule(g.transform, new Vector3(0.13f, 0.45f, 0f), new Vector3(0.2f, 0.45f, 0.2f), pants);
        Capsule(g.transform, new Vector3(0f, 1.12f, 0f), new Vector3(0.52f, 0.42f, 0.34f), shirt);
        Capsule(g.transform, new Vector3(-0.36f, 1.05f, 0f), new Vector3(0.15f, 0.38f, 0.15f), shirt);
        Capsule(g.transform, new Vector3(0.36f, 1.05f, 0f), new Vector3(0.15f, 0.38f, 0.15f), shirt);
        Ball(g.transform, new Vector3(0f, 1.72f, 0f), new Vector3(0.34f, 0.38f, 0.34f), C(0.82f, 0.62f, 0.48f));
        Ball(g.transform, new Vector3(0f, 1.86f, -0.02f), new Vector3(0.37f, 0.2f, 0.37f), C(0.16f, 0.12f, 0.1f));
        var col = g.AddComponent<CapsuleCollider>();
        col.center = new Vector3(0f, 0.95f, 0f); col.radius = 0.34f; col.height = 1.9f;
        g.AddComponent<FrontierNpcIdle>();
    }

    void Picture(Transform p, Vector3 pos, float rotY, Color art)
    {
        var g = Group(p, "Quadro", pos, rotY).transform;
        Box(g, Vector3.zero, new Vector3(1.25f, 0.92f, 0.06f), C(0.3f, 0.22f, 0.14f), false);
        Box(g, new Vector3(0f, 0f, 0.045f), new Vector3(1.08f, 0.76f, 0.03f), art, false, true);
        Ball(g, new Vector3(-0.3f, 0.18f, 0.07f), new Vector3(0.3f, 0.3f, 0.04f), C(0.98f, 0.85f, 0.4f), true);
        Box(g, new Vector3(0.05f, -0.24f, 0.07f), new Vector3(0.95f, 0.2f, 0.03f), C(0.25f, 0.5f, 0.35f), false, true);
    }

    void Clock(Transform p, Vector3 pos, float rotY)
    {
        var g = Group(p, "Relogio", pos, rotY).transform;
        var face = Cyl(g, Vector3.zero, 0.62f, 0.07f, C(0.96f, 0.95f, 0.92f), false);
        face.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        Box(g, new Vector3(0f, 0.1f, 0.06f), new Vector3(0.045f, 0.24f, 0.03f), C(0.1f, 0.1f, 0.12f), false);
        Box(g, new Vector3(0.11f, 0f, 0.06f), new Vector3(0.26f, 0.04f, 0.03f), C(0.1f, 0.1f, 0.12f), false);
    }

    void CeilingFan(Transform p, Vector3 pos)
    {
        var g = Group(p, "Ventilador", pos).transform;
        Cyl(g, new Vector3(0f, -0.16f, 0f), 0.06f, 0.34f, C(0.3f, 0.3f, 0.33f), false);
        var blades = Group(g, "Pas", new Vector3(0f, -0.36f, 0f));
        for (int i = 0; i < 4; i++)
            Box(blades.transform, new Vector3(Mathf.Cos(i * 1.57f) * 0.62f, 0f, Mathf.Sin(i * 1.57f) * 0.62f),
                new Vector3(1.05f, 0.03f, 0.3f), C(0.45f, 0.34f, 0.24f), false, false, -i * 90f);
        Ball(blades.transform, Vector3.zero, new Vector3(0.3f, 0.22f, 0.3f), C(0.35f, 0.28f, 0.2f));
        blades.AddComponent<FrontierFanSpin>();
    }

    // Banheiro compacto (box de vidro, vaso, pia) — vida e detalhe.
    void Bathroom(Transform p, Vector3 pos, float rotY)
    {
        var g = Group(p, "Banheiro", pos, rotY).transform;
        Box(g, new Vector3(0f, 0.03f, 0f), new Vector3(2.3f, 0.06f, 1.7f), C(0.75f, 0.85f, 0.9f), false);
        Box(g, new Vector3(-0.62f, 1.05f, -0.55f), new Vector3(1.0f, 2.1f, 0.05f), C(0.7f, 0.88f, 0.95f), false, true);
        Cyl(g, new Vector3(-0.62f, 2.0f, -0.15f), 0.3f, 0.06f, C(0.8f, 0.82f, 0.85f), false);
        Cyl(g, new Vector3(0.68f, 0.24f, -0.45f), 0.46f, 0.48f, C(0.95f, 0.96f, 0.97f));
        Box(g, new Vector3(0.68f, 0.72f, -0.72f), new Vector3(0.5f, 0.55f, 0.18f), C(0.95f, 0.96f, 0.97f));
        Box(g, new Vector3(0.68f, 0.82f, 0.35f), new Vector3(0.72f, 0.14f, 0.55f), C(0.95f, 0.96f, 0.97f));
        Box(g, new Vector3(0.68f, 0.4f, 0.35f), new Vector3(0.55f, 0.72f, 0.42f), C(0.55f, 0.42f, 0.3f));
        Box(g, new Vector3(0.68f, 1.5f, 0.66f), new Vector3(0.62f, 0.85f, 0.04f), C(0.75f, 0.9f, 0.97f), false, true);
    }

    // Marcador luminoso de porta: anel emissivo no chão + losango flutuante girando.
    void DoorMarker(Transform parent, Vector3 pos, Color color)
    {
        var g = Group(parent, "MarcadorPorta", pos);
        Cyl(g.transform, new Vector3(0f, 0.04f, 0f), 1.7f, 0.08f, color, false, true);
        Cyl(g.transform, new Vector3(0f, 0.05f, 0f), 1.15f, 0.09f, C(0.08f, 0.08f, 0.1f), false);
        var gem = Box(g.transform, new Vector3(0f, 1.7f, 0f), new Vector3(0.34f, 0.34f, 0.34f),
                      color, false, true);
        gem.transform.localRotation = Quaternion.Euler(45f, 45f, 0f);
        gem.AddComponent<FrontierMarkerSpin>();
    }

    // ---------- exterior: fachadas com porta, placa e marcador ----------

    void Facade(Vector3 at, string sign, Color wall, Color trim, Color marker)
    {
        var g = Group(transform, "Fachada_" + sign, at);
        // parede com vão de porta (1,3 x 2,3) no centro, voltada para o sul (-z)
        Box(g.transform, new Vector3(-2.35f, 1.7f, 0f), new Vector3(3.4f, 3.4f, 0.35f), wall);
        Box(g.transform, new Vector3(2.35f, 1.7f, 0f), new Vector3(3.4f, 3.4f, 0.35f), wall);
        Box(g.transform, new Vector3(0f, 2.85f, 0f), new Vector3(1.3f, 1.1f, 0.35f), wall);
        Box(g.transform, new Vector3(0f, 3.55f, -0.15f), new Vector3(8.6f, 0.3f, 1.1f), trim); // marquise
        Box(g.transform, new Vector3(0f, 1.15f, 0.1f), new Vector3(1.2f, 2.3f, 0.12f), trim); // porta
        Ball(g.transform, new Vector3(0.42f, 1.05f, -0.02f), new Vector3(0.11f, 0.11f, 0.11f),
             C(0.85f, 0.7f, 0.25f));
        // janelas emissivas
        Box(g.transform, new Vector3(-2.35f, 1.9f, -0.2f), new Vector3(1.5f, 1.2f, 0.06f),
            C(0.55f, 0.75f, 0.9f), false, true);
        Box(g.transform, new Vector3(2.35f, 1.9f, -0.2f), new Vector3(1.5f, 1.2f, 0.06f),
            C(0.55f, 0.75f, 0.9f), false, true);
        Box(g.transform, new Vector3(0f, 0.09f, -0.75f), new Vector3(2.2f, 0.18f, 1.2f),
            C(0.45f, 0.45f, 0.48f)); // degrau
        Sign(g.transform, new Vector3(0f, 4.15f, -0.35f), sign, C(1f, 0.95f, 0.8f));
        DoorMarker(transform, at + new Vector3(0f, 0f, -2.5f), marker);
    }

    void BuildExterior()
    {
        Facade(FacadeHouse, "CASA", C(0.92f, 0.85f, 0.7f), C(0.45f, 0.25f, 0.15f), C(0.2f, 0.9f, 0.45f));
        Facade(FacadeStore, "LOJA 24H", C(0.85f, 0.88f, 0.9f), C(0.85f, 0.2f, 0.15f), C(1f, 0.75f, 0.15f));
        Facade(FacadeGarage, "OFICINA", C(0.55f, 0.58f, 0.62f), C(0.15f, 0.3f, 0.6f), C(0.2f, 0.6f, 1f));
        Facade(FacadeProperty,
               propertyOwned ? "VENDIDA" : "VENDE-SE  $" + PriceProperty.ToString("N0"),
               C(0.8f, 0.88f, 0.95f), C(0.12f, 0.4f, 0.35f), C(0.75f, 0.35f, 1f));
        if (propertyOwned && propertySign != null) propertySign.color = C(0.3f, 1f, 0.45f);

        AddPoint(FacadeHouse + new Vector3(0f, 0f, -2.5f),
                 () => "Entrar na casa (E)",
                 () => EnterInterior("casa", OriginHouse, FacadeHouse));
        AddPoint(FacadeStore + new Vector3(0f, 0f, -2.5f),
                 () => "Entrar na loja 24h (E)",
                 () => EnterInterior("loja", OriginStore, FacadeStore));
        AddPoint(FacadeGarage + new Vector3(0f, 0f, -2.5f),
                 () => "Entrar na oficina (E)",
                 () => EnterInterior("oficina", OriginGarage, FacadeGarage));
        // Portão da garagem da propriedade (ao lado da fachada).
        var gate = Group(transform, "GaragemExterior", FacadeProperty + new Vector3(-5.4f, 0f, 0f)).transform;
        Box(gate, new Vector3(0f, 1.35f, 0f), new Vector3(3.6f, 2.7f, 0.3f), C(0.35f, 0.42f, 0.48f));
        for (int i = 0; i < 4; i++)
            Box(gate, new Vector3(0f, 0.45f + i * 0.62f, -0.18f), new Vector3(3.3f, 0.09f, 0.05f), C(0.2f, 0.26f, 0.32f), false);
        Sign(gate, new Vector3(0f, 3.1f, -0.3f), "GARAGEM", C(0.75f, 0.9f, 1f), 0.45f);
        DoorMarker(transform, FacadeProperty + new Vector3(-5.4f, 0f, -2.5f), C(0.3f, 0.8f, 1f));
        AddPoint(FacadeProperty + new Vector3(-5.4f, 0f, -2.5f),
                 () => propertyOwned ? "Entrar na garagem (E)" : "Garagem — compre a casa primeiro (E)",
                 () =>
                 {
                     if (propertyOwned)
                     {
                         EnterInterior("garagem", OriginGarageBay, FacadeProperty);
                         returnPos = FacadeProperty + new Vector3(-5.4f, 0.2f, -3.4f); // sai pelo portão
                     }
                     else Toast("A garagem vem com a casa: $" + PriceProperty.ToString("N0") + " na placa ao lado.");
                 });
        AddPoint(FacadeProperty + new Vector3(0f, 0f, -2.5f),
                 () => propertyOwned
                     ? "Entrar na sua casa (E)"
                     : "Comprar esta casa por $" + PriceProperty.ToString("N0") + " (E)",
                 () =>
                 {
                     if (propertyOwned) EnterInterior("propriedade", OriginProperty, FacadeProperty);
                     else BuyProperty();
                 });
    }

    void AddPoint(Vector3 pos, System.Func<string> label, System.Action action, float radius = 2.8f)
    {
        points.Add(new InteractPoint { pos = pos, label = label, action = action, radius = radius });
    }

    // ---------- sala genérica: chão, paredes, teto, porta sul, janelas, luzes ----------

    Transform BuildRoom(string id, string name, Vector3 origin, float w, float d, float h,
                        Color floor, Color wall, Color ceiling)
    {
        var root = Group(transform, name, origin).transform;
        Box(root, new Vector3(0f, -0.1f, 0f), new Vector3(w, 0.2f, d), floor);
        Box(root, new Vector3(0f, h + 0.1f, 0f), new Vector3(w, 0.2f, d), ceiling);
        float t = 0.25f;
        // norte / leste / oeste
        Box(root, new Vector3(0f, h / 2f, d / 2f), new Vector3(w, h, t), wall);
        Box(root, new Vector3(-w / 2f, h / 2f, 0f), new Vector3(t, h, d), wall);
        Box(root, new Vector3(w / 2f, h / 2f, 0f), new Vector3(t, h, d), wall);
        // sul com vão de porta no centro
        float seg = (w - 1.3f) / 2f;
        Box(root, new Vector3(-(0.65f + seg / 2f), h / 2f, -d / 2f), new Vector3(seg, h, t), wall);
        Box(root, new Vector3(0.65f + seg / 2f, h / 2f, -d / 2f), new Vector3(seg, h, t), wall);
        Box(root, new Vector3(0f, 2.3f + (h - 2.3f) / 2f, -d / 2f), new Vector3(1.3f, h - 2.3f, t), wall);
        Box(root, new Vector3(0f, 1.15f, -d / 2f + 0.06f), new Vector3(1.2f, 2.3f, 0.1f),
            C(0.4f, 0.26f, 0.16f)); // porta fechada (saída é por marcador)
        Ball(root, new Vector3(-0.42f, 1.05f, -d / 2f + 0.16f), new Vector3(0.11f, 0.11f, 0.11f),
            C(0.85f, 0.7f, 0.25f));
        // janelas falsas emissivas na parede norte (luz do dia simulada)
        for (int i = -1; i <= 1; i += 2)
        {
            Box(root, new Vector3(i * w * 0.26f, h * 0.58f, d / 2f - 0.15f),
                new Vector3(1.7f, 1.3f, 0.06f), C(0.65f, 0.82f, 0.95f), false, true);
            Box(root, new Vector3(i * w * 0.26f, h * 0.58f, d / 2f - 0.11f),
                new Vector3(0.08f, 1.3f, 0.05f), C(0.25f, 0.25f, 0.28f), false);
        }
        // tábuas/faixas no chão + cortinas: menos "caixa quadrada vazia"
        for (int i = -2; i <= 2; i++)
            Box(root, new Vector3(i * w * 0.19f, 0.012f, 0f), new Vector3(0.07f, 0.025f, d - 0.4f),
                floor * 0.72f, false);
        for (int i = -1; i <= 1; i += 2)
        {
            Box(root, new Vector3(i * w * 0.26f - 1.02f, h * 0.58f, d / 2f - 0.2f),
                new Vector3(0.34f, 1.65f, 0.09f), C(0.62f, 0.3f, 0.32f), false);
            Box(root, new Vector3(i * w * 0.26f + 1.02f, h * 0.58f, d / 2f - 0.2f),
                new Vector3(0.34f, 1.65f, 0.09f), C(0.62f, 0.3f, 0.32f), false);
        }
        Box(root, new Vector3(0f, h - 0.32f, d / 2f - 0.16f), new Vector3(w - 0.3f, 0.16f, 0.05f),
            wall * 0.8f, false); // sanca
        // rodapé
        Box(root, new Vector3(0f, 0.09f, d / 2f - 0.16f), new Vector3(w - 0.3f, 0.18f, 0.05f),
            C(0.3f, 0.3f, 0.32f), false);
        // 2 luzes pontuais (só acesas com o jogador dentro — máx. 2 ativas no total)
        for (int i = -1; i <= 1; i += 2)
        {
            var lg = new GameObject("LuzInterior");
            lg.transform.SetParent(root, false);
            lg.transform.localPosition = new Vector3(i * w * 0.24f, h - 0.35f, 0f);
            var li = lg.AddComponent<Light>();
            li.type = LightType.Point;
            li.color = C(1f, 0.92f, 0.8f);
            li.intensity = 55f;
            li.range = Mathf.Max(w, d) * 1.15f;
            li.shadows = LightShadows.None;
            if (!lightsByInterior.TryGetValue(id, out var list))
                lightsByInterior[id] = list = new List<Light>();
            list.Add(li);
            Ball(root, new Vector3(i * w * 0.24f, h - 0.18f, 0f), new Vector3(0.42f, 0.22f, 0.42f),
                 C(1f, 0.95f, 0.85f), true); // luminária de teto
        }
        // saída
        DoorMarker(root, new Vector3(0f, 0f, -d / 2f + 1.1f), C(1f, 0.45f, 0.3f));
        AddPoint(origin + new Vector3(0f, 0f, -d / 2f + 1.1f),
                 () => "Sair (E)", ExitInterior);
        return root;
    }

    void SetInteriorLights(bool on)
    {
        // Apenas as 2 luzes do interior atual; as demais ficam desligadas.
        foreach (var kv in lightsByInterior)
            foreach (var li in kv.Value)
                if (li != null) li.enabled = on && kv.Key == currentInterior;
    }

    // ---------- móveis compostos ----------

    void Sofa(Transform p, Vector3 pos, float rotY, Color fabric)
    {
        var g = Group(p, "Sofa", pos, rotY).transform;
        Box(g, new Vector3(0f, 0.38f, 0f), new Vector3(2.3f, 0.5f, 0.95f), fabric);
        Box(g, new Vector3(0f, 0.85f, -0.36f), new Vector3(2.3f, 0.75f, 0.24f), fabric);
        Box(g, new Vector3(-1.05f, 0.68f, 0f), new Vector3(0.26f, 0.45f, 0.95f), fabric);
        Box(g, new Vector3(1.05f, 0.68f, 0f), new Vector3(0.26f, 0.45f, 0.95f), fabric);
        var cushion = fabric * 1.18f;
        Box(g, new Vector3(-0.5f, 0.66f, 0.05f), new Vector3(0.92f, 0.16f, 0.78f), cushion, false);
        Box(g, new Vector3(0.5f, 0.66f, 0.05f), new Vector3(0.92f, 0.16f, 0.78f), cushion, false);
        Box(g, new Vector3(-0.5f, 0.92f, -0.22f), new Vector3(0.9f, 0.5f, 0.16f), cushion, false);
        Box(g, new Vector3(0.5f, 0.92f, -0.22f), new Vector3(0.9f, 0.5f, 0.16f), cushion, false);
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f })
                Box(g, new Vector3(sx * 1.02f, 0.07f, sz * 0.38f), new Vector3(0.09f, 0.14f, 0.09f),
                    C(0.2f, 0.15f, 0.1f), false);
    }

    void Table(Transform p, Vector3 pos, float rotY, float w, float d, Color top)
    {
        var g = Group(p, "Mesa", pos, rotY).transform;
        Box(g, new Vector3(0f, 0.74f, 0f), new Vector3(w, 0.07f, d), top);
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f })
                Box(g, new Vector3(sx * (w / 2f - 0.09f), 0.36f, sz * (d / 2f - 0.09f)),
                    new Vector3(0.08f, 0.72f, 0.08f), C(0.25f, 0.18f, 0.12f), false);
    }

    void Chair(Transform p, Vector3 pos, float rotY, Color color)
    {
        var g = Group(p, "Cadeira", pos, rotY).transform;
        Box(g, new Vector3(0f, 0.46f, 0f), new Vector3(0.46f, 0.06f, 0.44f), color);
        Box(g, new Vector3(0f, 0.78f, -0.2f), new Vector3(0.46f, 0.62f, 0.06f), color);
        foreach (var sx in new[] { -1f, 1f })
            foreach (var sz in new[] { -1f, 1f })
                Box(g, new Vector3(sx * 0.19f, 0.22f, sz * 0.18f), new Vector3(0.05f, 0.44f, 0.05f),
                    C(0.2f, 0.2f, 0.22f), false);
    }

    void Bed(Transform p, Vector3 pos, float rotY, Color blanket)
    {
        var g = Group(p, "Cama", pos, rotY).transform;
        Box(g, new Vector3(0f, 0.28f, 0f), new Vector3(1.6f, 0.34f, 2.3f), C(0.35f, 0.24f, 0.16f));
        Box(g, new Vector3(0f, 0.55f, 0f), new Vector3(1.5f, 0.24f, 2.2f), C(0.95f, 0.94f, 0.92f));
        Box(g, new Vector3(0f, 0.62f, 0.38f), new Vector3(1.54f, 0.14f, 1.45f), blanket, false);
        Box(g, new Vector3(0f, 0.72f, -0.82f), new Vector3(0.95f, 0.16f, 0.45f),
            C(0.98f, 0.97f, 0.95f), false); // travesseiro
        Box(g, new Vector3(0f, 0.75f, -1.18f), new Vector3(1.6f, 1.1f, 0.12f), C(0.35f, 0.24f, 0.16f));
    }

    void Shelf(Transform p, Vector3 pos, float rotY, Color frame, int seed)
    {
        var g = Group(p, "Prateleira", pos, rotY).transform;
        Box(g, new Vector3(-0.95f, 1.0f, 0f), new Vector3(0.08f, 2.0f, 0.42f), frame);
        Box(g, new Vector3(0.95f, 1.0f, 0f), new Vector3(0.08f, 2.0f, 0.42f), frame);
        var rng = new System.Random(seed);
        Color[] palette =
        {
            C(0.85f, 0.3f, 0.25f), C(0.25f, 0.55f, 0.85f), C(0.3f, 0.75f, 0.4f),
            C(0.95f, 0.75f, 0.25f), C(0.65f, 0.4f, 0.85f), C(0.95f, 0.55f, 0.2f),
        };
        for (int s = 0; s < 4; s++)
        {
            float y = 0.12f + s * 0.55f;
            Box(g, new Vector3(0f, y, 0f), new Vector3(1.95f, 0.06f, 0.42f), frame);
            float x = -0.82f;
            while (x < 0.78f)
            {
                float bw = 0.14f + (float)rng.NextDouble() * 0.16f;
                float bh = 0.26f + (float)rng.NextDouble() * 0.18f;
                Box(g, new Vector3(x + bw / 2f, y + 0.03f + bh / 2f, 0f),
                    new Vector3(bw, bh, 0.3f), palette[rng.Next(palette.Length)], false);
                x += bw + 0.035f;
            }
        }
        Box(g, new Vector3(0f, 2.02f, 0f), new Vector3(1.98f, 0.07f, 0.44f), frame);
    }

    void Tv(Transform p, Vector3 pos, float rotY)
    {
        var g = Group(p, "TV", pos, rotY).transform;
        Box(g, new Vector3(0f, 0.32f, 0f), new Vector3(1.9f, 0.55f, 0.42f), C(0.22f, 0.18f, 0.15f));
        Box(g, new Vector3(0f, 1.28f, -0.05f), new Vector3(1.75f, 1.0f, 0.07f), C(0.05f, 0.05f, 0.07f));
        Box(g, new Vector3(0f, 1.28f, 0.0f), new Vector3(1.62f, 0.88f, 0.03f),
            C(0.25f, 0.55f, 0.85f), false, true); // tela emissiva
        Box(g, new Vector3(-0.4f, 1.05f, 0.02f), new Vector3(0.5f, 0.3f, 0.02f),
            C(0.9f, 0.6f, 0.25f), false, true);
    }

    void Rug(Transform p, Vector3 pos, float w, float d, Color color)
    {
        Box(p, pos + new Vector3(0f, 0.025f, 0f), new Vector3(w, 0.05f, d), color, false);
        Box(p, pos + new Vector3(0f, 0.055f, 0f), new Vector3(w - 0.5f, 0.02f, d - 0.5f),
            color * 1.25f, false);
    }

    void Plant(Transform p, Vector3 pos)
    {
        var g = Group(p, "Planta", pos).transform;
        Cyl(g, new Vector3(0f, 0.24f, 0f), 0.44f, 0.48f, C(0.65f, 0.35f, 0.22f));
        Cyl(g, new Vector3(0f, 0.7f, 0f), 0.07f, 0.5f, C(0.3f, 0.22f, 0.14f), false);
        Ball(g, new Vector3(0f, 1.15f, 0f), new Vector3(0.75f, 0.8f, 0.75f), C(0.2f, 0.55f, 0.28f));
        Ball(g, new Vector3(0.28f, 0.95f, 0.15f), new Vector3(0.5f, 0.5f, 0.5f), C(0.26f, 0.65f, 0.32f));
        Ball(g, new Vector3(-0.26f, 1.0f, -0.12f), new Vector3(0.45f, 0.55f, 0.45f), C(0.17f, 0.48f, 0.25f));
    }

    void FloorLamp(Transform p, Vector3 pos)
    {
        var g = Group(p, "Luminaria", pos).transform;
        Cyl(g, new Vector3(0f, 0.04f, 0f), 0.34f, 0.08f, C(0.2f, 0.2f, 0.22f));
        Cyl(g, new Vector3(0f, 0.85f, 0f), 0.05f, 1.65f, C(0.3f, 0.3f, 0.33f), false);
        Cyl(g, new Vector3(0f, 1.78f, 0f), 0.46f, 0.4f, C(1f, 0.9f, 0.7f), false, true);
    }

    // ================= 1) CASA (subúrbios) =================

    void BuildHouseInterior()
    {
        var r = BuildRoom("casa", "Interior_Casa", OriginHouse, 14f, 10f, 3.2f,
                          C(0.62f, 0.48f, 0.34f), C(0.93f, 0.88f, 0.78f), C(0.96f, 0.95f, 0.92f));
        // divisórias parciais: cozinha (leste) e quarto (noroeste)
        Box(r, new Vector3(2.6f, 1.6f, 1.6f), new Vector3(0.18f, 3.2f, 6.6f), C(0.9f, 0.85f, 0.74f));
        Box(r, new Vector3(-4.4f, 1.6f, 0.6f), new Vector3(5.0f, 3.2f, 0.18f), C(0.9f, 0.85f, 0.74f));

        // sala
        Rug(r, new Vector3(-0.6f, 0f, -1.0f), 4.4f, 3.2f, C(0.55f, 0.22f, 0.25f));
        Sofa(r, new Vector3(-0.6f, 0f, -2.3f), 0f, C(0.28f, 0.42f, 0.6f));
        Table(r, new Vector3(-0.6f, 0f, -0.9f), 0f, 1.5f, 0.8f, C(0.45f, 0.32f, 0.2f));
        Tv(r, new Vector3(-0.6f, 0f, 0.7f), 180f);
        Shelf(r, new Vector3(-6.55f, 0f, -2.6f), 90f, C(0.4f, 0.28f, 0.18f), 11);
        FloorLamp(r, new Vector3(1.6f, 0f, -3.0f));
        Plant(r, new Vector3(-3.4f, 0f, -4.2f));

        // cozinha
        Box(r, new Vector3(6.45f, 0.5f, 1.2f), new Vector3(0.85f, 1.0f, 5.6f), C(0.88f, 0.9f, 0.92f));
        Box(r, new Vector3(6.42f, 1.04f, 1.2f), new Vector3(0.92f, 0.08f, 5.7f), C(0.25f, 0.25f, 0.28f));
        Box(r, new Vector3(6.45f, 2.35f, 0.2f), new Vector3(0.55f, 1.0f, 2.6f), C(0.8f, 0.83f, 0.86f));
        Box(r, new Vector3(6.42f, 1.09f, 2.9f), new Vector3(0.7f, 0.03f, 0.9f), C(0.12f, 0.12f, 0.14f), false); // fogão
        foreach (var dz in new[] { -0.22f, 0.22f })
            foreach (var dx in new[] { -0.18f, 0.18f })
                Cyl(r, new Vector3(6.42f + dx, 1.12f, 2.9f + dz), 0.26f, 0.03f, C(0.3f, 0.3f, 0.33f), false);
        Box(r, new Vector3(6.35f, 0.95f, -2.6f), new Vector3(0.95f, 1.9f, 0.9f), C(0.82f, 0.85f, 0.88f)); // geladeira
        Box(r, new Vector3(5.85f, 1.25f, -2.6f), new Vector3(0.05f, 0.7f, 0.06f), C(0.4f, 0.42f, 0.45f), false);
        Table(r, new Vector3(4.4f, 0f, -1.4f), 0f, 1.7f, 1.1f, C(0.55f, 0.4f, 0.26f));
        Chair(r, new Vector3(3.9f, 0f, -2.35f), 0f, C(0.5f, 0.35f, 0.22f));
        Chair(r, new Vector3(4.9f, 0f, -2.35f), 0f, C(0.5f, 0.35f, 0.22f));
        Chair(r, new Vector3(3.9f, 0f, -0.45f), 180f, C(0.5f, 0.35f, 0.22f));
        Chair(r, new Vector3(4.9f, 0f, -0.45f), 180f, C(0.5f, 0.35f, 0.22f));

        // quarto
        Rug(r, new Vector3(-4.4f, 0f, 3.0f), 3.6f, 2.6f, C(0.25f, 0.4f, 0.55f));
        Bed(r, new Vector3(-5.4f, 0f, 3.4f), 90f, C(0.3f, 0.5f, 0.75f));
        Box(r, new Vector3(-3.2f, 0.32f, 4.45f), new Vector3(0.6f, 0.64f, 0.5f), C(0.4f, 0.28f, 0.18f)); // criado-mudo
        Cyl(r, new Vector3(-3.2f, 0.82f, 4.45f), 0.3f, 0.32f, C(1f, 0.88f, 0.65f), false, true);
        Box(r, new Vector3(-1.4f, 1.15f, 4.55f), new Vector3(1.9f, 2.3f, 0.65f), C(0.48f, 0.34f, 0.22f)); // guarda-roupa
        Box(r, new Vector3(-1.4f, 1.15f, 4.2f), new Vector3(0.05f, 2.1f, 0.04f), C(0.3f, 0.2f, 0.13f), false);

        CeilingFan(r, new Vector3(-0.6f, 3.2f, -1.0f));
        Picture(r, new Vector3(-6.82f, 1.95f, 0.4f), 90f, C(0.45f, 0.65f, 0.85f));
        Clock(r, new Vector3(0.9f, 2.35f, 4.82f), 180f);
        Bathroom(r, new Vector3(4.55f, 0f, 3.9f), 180f);
        // fruteira + canecas na mesa, gato dormindo no tapete
        Ball(r, new Vector3(4.4f, 0.86f, -1.4f), new Vector3(0.42f, 0.16f, 0.42f), C(0.7f, 0.72f, 0.75f));
        foreach (var fp in new[] { new Vector3(4.28f, 0.98f, -1.48f), new Vector3(4.52f, 0.98f, -1.34f),
                                   new Vector3(4.4f, 1.06f, -1.4f) })
            Ball(r, fp, Vector3.one * 0.17f, C(0.9f, 0.45f, 0.15f));
        var cat = Group(r, "Gato", new Vector3(-2.2f, 0f, -0.2f), 35f);
        Ball(cat.transform, new Vector3(0f, 0.16f, 0f), new Vector3(0.55f, 0.3f, 0.38f), C(0.85f, 0.55f, 0.25f));
        Ball(cat.transform, new Vector3(0.3f, 0.24f, 0f), Vector3.one * 0.26f, C(0.88f, 0.6f, 0.3f));
        cat.AddComponent<FrontierNpcIdle>();
        AddPoint(OriginHouse + new Vector3(-0.6f, 0f, -1.7f),
                 () => "Assistir TV — passa 1 hora (E)",
                 () => StartCoroutine(WatchTv()), 2.6f);
        AddPoint(OriginHouse + new Vector3(-4.2f, 0f, 3.4f),
                 () => "Dormir (E) — recupera a vida",
                 () => Sleep(false), 3.0f);
    }

    // ================= 2) LOJA DE CONVENIÊNCIA =================

    void BuildStoreInterior()
    {
        var r = BuildRoom("loja", "Interior_Loja", OriginStore, 12f, 9f, 3.4f,
                          C(0.78f, 0.8f, 0.82f), C(0.9f, 0.92f, 0.94f), C(0.95f, 0.95f, 0.96f));
        // faixa vermelha nas paredes
        Box(r, new Vector3(0f, 2.75f, 4.34f), new Vector3(11.6f, 0.5f, 0.05f), C(0.85f, 0.2f, 0.15f), false);
        Box(r, new Vector3(-5.84f, 2.75f, 0f), new Vector3(0.05f, 0.5f, 8.6f), C(0.85f, 0.2f, 0.15f), false);
        Box(r, new Vector3(5.84f, 2.75f, 0f), new Vector3(0.05f, 0.5f, 8.6f), C(0.85f, 0.2f, 0.15f), false);
        Sign(r, new Vector3(0f, 2.75f, 4.28f), "LOJA 24H", C(1f, 1f, 1f), 0.5f);

        // gôndolas com produtos
        Shelf(r, new Vector3(-3.4f, 0f, 1.6f), 0f, C(0.35f, 0.38f, 0.42f), 21);
        Shelf(r, new Vector3(-0.6f, 0f, 1.6f), 0f, C(0.35f, 0.38f, 0.42f), 22);
        Shelf(r, new Vector3(-3.4f, 0f, -0.6f), 0f, C(0.35f, 0.38f, 0.42f), 23);
        Shelf(r, new Vector3(-5.55f, 0f, -2.4f), 90f, C(0.35f, 0.38f, 0.42f), 24);

        // geladeira de bebidas emissiva
        var fridge = Group(r, "GeladeiraBebidas", new Vector3(3.4f, 0f, 4.0f)).transform;
        Box(fridge, new Vector3(0f, 1.05f, 0f), new Vector3(2.6f, 2.1f, 0.8f), C(0.2f, 0.35f, 0.7f));
        Box(fridge, new Vector3(0f, 1.15f, -0.42f), new Vector3(2.35f, 1.7f, 0.04f),
            C(0.75f, 0.9f, 1f), false, true);
        var rng = new System.Random(7);
        Color[] cans = { C(0.9f, 0.25f, 0.2f), C(0.25f, 0.7f, 0.3f), C(0.95f, 0.6f, 0.15f), C(0.3f, 0.45f, 0.95f) };
        for (int row = 0; row < 3; row++)
            for (int i = 0; i < 9; i++)
                Cyl(fridge, new Vector3(-1.0f + i * 0.25f, 0.62f + row * 0.55f, -0.38f),
                    0.13f, 0.3f, cans[rng.Next(cans.Length)], false);

        // freezer horizontal
        Box(r, new Vector3(5.35f, 0.45f, 1.2f), new Vector3(0.95f, 0.9f, 2.6f), C(0.88f, 0.9f, 0.92f));
        Box(r, new Vector3(5.35f, 0.93f, 1.2f), new Vector3(0.85f, 0.06f, 2.45f),
            C(0.7f, 0.85f, 0.95f), false, true);

        // balcão + caixa registradora + vitrine de lanches
        var counter = Group(r, "Balcao", new Vector3(3.6f, 0f, -2.9f)).transform;
        Box(counter, new Vector3(0f, 0.55f, 0f), new Vector3(3.4f, 1.1f, 0.9f), C(0.85f, 0.22f, 0.18f));
        Box(counter, new Vector3(0f, 1.14f, 0f), new Vector3(3.55f, 0.08f, 1.0f), C(0.25f, 0.25f, 0.28f));
        Box(counter, new Vector3(-1.1f, 1.38f, 0.1f), new Vector3(0.55f, 0.4f, 0.5f), C(0.3f, 0.32f, 0.36f));
        Box(counter, new Vector3(-1.1f, 1.62f, -0.12f), new Vector3(0.45f, 0.3f, 0.05f),
            C(0.4f, 0.95f, 0.6f), false, true);
        Box(counter, new Vector3(0.9f, 1.45f, 0f), new Vector3(1.3f, 0.55f, 0.7f),
            C(0.85f, 0.93f, 0.97f), false, true); // vitrine
        for (int i = 0; i < 4; i++)
            Ball(counter, new Vector3(0.5f + i * 0.28f, 1.3f, 0f), new Vector3(0.2f, 0.14f, 0.2f),
                 C(0.95f, 0.75f, 0.4f));
        Plant(r, new Vector3(-5.2f, 0f, -3.8f));
        Npc(r, new Vector3(3.6f, 0f, -3.85f), 180f, C(0.85f, 0.2f, 0.15f), C(0.2f, 0.22f, 0.35f)); // atendente
        Sign(r, new Vector3(-2.0f, 2.5f, 4.28f), "LANCHES  •  BEBIDAS  •  MUNICAO", C(0.2f, 0.35f, 0.6f), 0.34f);
        // máquina de café + pilha de caixas + cartaz de preço
        Box(r, new Vector3(5.5f, 0.85f, -3.9f), new Vector3(0.8f, 1.7f, 0.7f), C(0.25f, 0.27f, 0.32f));
        Box(r, new Vector3(5.5f, 1.25f, -3.52f), new Vector3(0.55f, 0.5f, 0.05f), C(0.95f, 0.6f, 0.2f), false, true);
        Box(r, new Vector3(-5.2f, 0.35f, 3.6f), new Vector3(0.9f, 0.7f, 0.9f), C(0.72f, 0.58f, 0.4f));
        Box(r, new Vector3(-5.15f, 1.0f, 3.62f), new Vector3(0.75f, 0.6f, 0.75f), C(0.78f, 0.64f, 0.45f), false, false, 18f);
        Picture(r, new Vector3(-5.82f, 1.9f, 1.4f), 90f, C(0.95f, 0.75f, 0.3f));

        AddPoint(OriginStore + new Vector3(3.6f, 0f, -1.7f),
                 () => "Comprar lanche $" + PriceSnack + " (+40 de vida) (E)",
                 BuySnack, 3.0f);
        AddPoint(OriginStore + new Vector3(-2.0f, 0f, 0.5f),
                 () => "Comprar munição $" + PriceAmmo + " (+30) (E)",
                 BuyAmmo, 3.2f);
        AddPoint(OriginStore + new Vector3(3.4f, 0f, 2.7f),
                 () => "Bebida gelada $" + PriceDrink + " (+20 de vida) (E)",
                 BuyDrink, 2.8f);
        AddPoint(OriginStore + new Vector3(1.4f, 0f, -1.7f),
                 () => "Lanche p/ mochila $" + PricePackedSnack + " (tecla 4) (E)",
                 BuyPackedSnack, 2.6f);
    }

    // ================= 3) OFICINA / GARAGEM =================

    void BuildGarageInterior()
    {
        var r = BuildRoom("oficina", "Interior_Oficina", OriginGarage, 16f, 12f, 4.6f,
                          C(0.42f, 0.44f, 0.47f), C(0.62f, 0.65f, 0.68f), C(0.5f, 0.52f, 0.55f));
        // faixas de segurança no chão + vigas no teto
        for (int i = -3; i <= 3; i++)
            Box(r, new Vector3(i * 1.6f, 0.02f, -3.4f), new Vector3(0.5f, 0.04f, 3.6f),
                i % 2 == 0 ? C(0.95f, 0.75f, 0.15f) : C(0.15f, 0.15f, 0.17f), false);
        for (int i = -2; i <= 2; i++)
            Box(r, new Vector3(i * 3.2f, 4.35f, 0f), new Vector3(0.28f, 0.5f, 11.6f), C(0.3f, 0.32f, 0.36f));
        Sign(r, new Vector3(0f, 3.7f, 5.8f), "OFICINA — REPAROS", C(1f, 0.85f, 0.3f), 0.55f);

        // elevador de dois postes (centro)
        var lift = Group(r, "Elevador", new Vector3(0f, 0f, 0.6f)).transform;
        foreach (var sx in new[] { -1f, 1f })
        {
            Box(lift, new Vector3(sx * 2.1f, 1.9f, 0f), new Vector3(0.42f, 3.8f, 0.55f), C(0.15f, 0.35f, 0.75f));
            Box(lift, new Vector3(sx * 2.1f, 0.12f, 0f), new Vector3(0.8f, 0.24f, 1.1f), C(0.12f, 0.28f, 0.6f));
            Box(lift, new Vector3(sx * 1.45f, 0.32f, 0.75f), new Vector3(1.3f, 0.14f, 0.3f),
                C(0.95f, 0.75f, 0.15f), false, false, sx * 18f);
            Box(lift, new Vector3(sx * 1.45f, 0.32f, -0.75f), new Vector3(1.3f, 0.14f, 0.3f),
                C(0.95f, 0.75f, 0.15f), false, false, -sx * 18f);
        }
        Box(lift, new Vector3(0f, 3.95f, 0f), new Vector3(4.6f, 0.3f, 0.4f), C(0.15f, 0.35f, 0.75f));

        // bancada com ferramentas
        var bench = Group(r, "Bancada", new Vector3(-6.9f, 0f, 2.5f), 90f).transform;
        Box(bench, new Vector3(0f, 0.5f, 0f), new Vector3(3.6f, 1.0f, 0.85f), C(0.7f, 0.2f, 0.16f));
        Box(bench, new Vector3(0f, 1.05f, 0f), new Vector3(3.7f, 0.1f, 0.95f), C(0.45f, 0.34f, 0.22f));
        for (int i = 0; i < 5; i++)
            Box(bench, new Vector3(-1.4f + i * 0.7f, 1.55f, -0.32f), new Vector3(0.5f, 0.8f, 0.08f),
                C(0.35f, 0.37f, 0.4f), false);
        var rng = new System.Random(31);
        for (int i = 0; i < 7; i++)
            Box(bench, new Vector3(-1.6f + i * 0.52f, 1.22f, 0.12f),
                new Vector3(0.34f, 0.24f, 0.3f),
                new[] { C(0.85f, 0.6f, 0.15f), C(0.25f, 0.5f, 0.85f), C(0.3f, 0.7f, 0.35f) }[rng.Next(3)],
                false);

        // pilhas de pneus, barris, prateleiras de peças
        TireStack(r, new Vector3(6.9f, 0f, 4.6f), 4);
        TireStack(r, new Vector3(6.0f, 0f, 4.9f), 3);
        TireStack(r, new Vector3(-7.0f, 0f, -4.8f), 3);
        foreach (var bp in new[] { new Vector3(7.1f, 0f, -1.5f), new Vector3(7.1f, 0f, -2.5f),
                                   new Vector3(6.3f, 0f, -2.0f) })
        {
            Cyl(r, bp + new Vector3(0f, 0.45f, 0f), 0.62f, 0.9f, C(0.2f, 0.4f, 0.75f));
            Cyl(r, bp + new Vector3(0f, 0.68f, 0f), 0.65f, 0.07f, C(0.85f, 0.85f, 0.88f), false);
        }
        Shelf(r, new Vector3(-4.5f, 0f, 5.55f), 0f, C(0.32f, 0.34f, 0.38f), 41);
        Shelf(r, new Vector3(4.5f, 0f, 5.55f), 0f, C(0.32f, 0.34f, 0.38f), 42);
        // caixa de ferramentas + cone
        Box(r, new Vector3(2.9f, 0.28f, -1.2f), new Vector3(0.85f, 0.55f, 0.45f), C(0.85f, 0.2f, 0.16f));
        Cyl(r, new Vector3(-3.1f, 0.32f, -2.2f), 0.42f, 0.64f, C(0.95f, 0.45f, 0.12f));
        Cyl(r, new Vector3(-3.1f, 0.36f, -2.2f), 0.34f, 0.14f, C(0.95f, 0.95f, 0.95f), false);

        Npc(r, new Vector3(-5.6f, 0f, 2.5f), 90f, C(0.15f, 0.35f, 0.75f), C(0.18f, 0.2f, 0.26f)); // mecânico
        // carro em manutenção no elevador (silhueta arredondada, sem colisor)
        var lifted = Group(r, "CarroElevador", new Vector3(0f, 0.85f, 0.6f)).transform;
        Box(lifted, new Vector3(0f, 0.35f, 0f), new Vector3(1.8f, 0.55f, 4.4f), C(0.6f, 0.16f, 0.14f));
        Capsule(lifted, new Vector3(0f, 0.78f, -0.15f), new Vector3(1.55f, 0.42f, 2.1f), C(0.18f, 0.28f, 0.42f));
        foreach (var wx in new[] { -0.85f, 0.85f })
            foreach (var wz in new[] { -1.45f, 1.45f })
            {
                var wheel = Cyl(lifted, new Vector3(wx, 0.05f, wz), 0.68f, 0.3f, C(0.08f, 0.08f, 0.09f), false);
                wheel.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            }
        Picture(r, new Vector3(7.82f, 2.4f, 0.5f), -90f, C(0.85f, 0.4f, 0.2f));
        Clock(r, new Vector3(-3.5f, 3.4f, 5.82f), 180f);
        AddPoint(OriginGarage + new Vector3(-5.4f, 0f, 0.6f),
                 () => "Kit de reparo p/ mochila $" + PriceKit + " (tecla 5) (E)",
                 BuyKit, 2.8f);
        AddPoint(OriginGarage + new Vector3(0f, 0f, -1.6f),
                 () => "Reparar meu carro $" + PriceRepair + " (E)",
                 RepairCar, 3.4f);
    }

    void TireStack(Transform p, Vector3 pos, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Cyl(p, pos + new Vector3(0f, 0.17f + i * 0.34f, 0f), 0.78f, 0.33f, C(0.09f, 0.09f, 0.1f));
            Cyl(p, pos + new Vector3(0f, 0.34f + i * 0.34f, 0f), 0.42f, 0.03f, C(0.55f, 0.57f, 0.6f), false);
        }
    }

    // ================= 4) PROPRIEDADE COMPRÁVEL =================

    void BuildPropertyInterior()
    {
        var r = BuildRoom("propriedade", "Interior_Propriedade", OriginProperty, 12f, 10f, 3.3f,
                          C(0.55f, 0.42f, 0.3f), C(0.88f, 0.9f, 0.92f), C(0.96f, 0.96f, 0.95f));
        Box(r, new Vector3(1.8f, 1.65f, 1.4f), new Vector3(0.18f, 3.3f, 7.0f), C(0.84f, 0.87f, 0.9f));

        // sala premium
        Rug(r, new Vector3(-1.8f, 0f, -1.2f), 5.0f, 3.6f, C(0.18f, 0.35f, 0.38f));
        Sofa(r, new Vector3(-1.8f, 0f, -2.7f), 0f, C(0.16f, 0.45f, 0.42f));
        Table(r, new Vector3(-1.8f, 0f, -1.2f), 0f, 1.7f, 0.9f, C(0.2f, 0.2f, 0.23f));
        Tv(r, new Vector3(-1.8f, 0f, 0.55f), 180f);
        Shelf(r, new Vector3(-5.55f, 0f, 1.8f), 90f, C(0.25f, 0.22f, 0.2f), 51);
        FloorLamp(r, new Vector3(0.9f, 0f, -3.8f));
        Plant(r, new Vector3(-5.1f, 0f, -4.1f));
        // quadro na parede
        Box(r, new Vector3(-5.82f, 1.9f, -1.6f), new Vector3(0.06f, 1.2f, 1.7f), C(0.3f, 0.22f, 0.14f), false);
        Box(r, new Vector3(-5.78f, 1.9f, -1.6f), new Vector3(0.04f, 1.02f, 1.52f),
            C(0.9f, 0.55f, 0.3f), false, true);

        // cozinha compacta (leste, sul)
        Box(r, new Vector3(5.5f, 0.5f, -2.2f), new Vector3(0.85f, 1.0f, 4.4f), C(0.3f, 0.33f, 0.38f));
        Box(r, new Vector3(5.48f, 1.04f, -2.2f), new Vector3(0.92f, 0.08f, 4.5f), C(0.92f, 0.92f, 0.94f));
        Box(r, new Vector3(5.4f, 0.95f, 0.6f), new Vector3(0.95f, 1.9f, 0.9f), C(0.75f, 0.78f, 0.82f));
        Table(r, new Vector3(3.6f, 0f, -3.4f), 0f, 1.5f, 1.0f, C(0.35f, 0.26f, 0.18f));
        Chair(r, new Vector3(3.6f, 0f, -4.25f), 0f, C(0.2f, 0.2f, 0.23f));
        Chair(r, new Vector3(3.6f, 0f, -2.55f), 180f, C(0.2f, 0.2f, 0.23f));

        // quarto (leste, norte)
        Rug(r, new Vector3(3.9f, 0f, 3.2f), 3.4f, 2.8f, C(0.45f, 0.3f, 0.5f));
        Bed(r, new Vector3(4.6f, 0f, 3.5f), -90f, C(0.5f, 0.32f, 0.62f));
        Box(r, new Vector3(2.6f, 0.32f, 4.5f), new Vector3(0.6f, 0.64f, 0.5f), C(0.3f, 0.24f, 0.18f));
        Cyl(r, new Vector3(2.6f, 0.82f, 4.5f), 0.3f, 0.32f, C(1f, 0.88f, 0.65f), false, true);
        // cofre / ponto de salvamento
        var safe = Group(r, "Cofre", new Vector3(2.45f, 0f, 1.9f)).transform;
        Box(safe, new Vector3(0f, 0.42f, 0f), new Vector3(0.8f, 0.84f, 0.7f), C(0.22f, 0.24f, 0.28f));
        Cyl(safe, new Vector3(0f, 0.48f, -0.37f), 0.3f, 0.06f, C(0.8f, 0.68f, 0.3f), false);
        safe.GetChild(1).localRotation = Quaternion.Euler(90f, 0f, 0f);
        Sign(r, new Vector3(2.45f, 1.35f, 1.85f), "SALVAR", C(0.4f, 1f, 0.55f), 0.32f);

        CeilingFan(r, new Vector3(-1.8f, 3.3f, -1.2f));
        Bathroom(r, new Vector3(-4.4f, 0f, 3.9f), 180f);
        Clock(r, new Vector3(-1.8f, 2.5f, 4.82f), 180f);
        // parede de destaque + cortina do tema (personalização visível)
        var accent = Box(r, new Vector3(-5.84f, 1.65f, -1.6f), new Vector3(0.08f, 3.3f, 4.6f),
                         ThemeColors[themeIdx], false);
        var themeMat = new Material(accent.GetComponent<Renderer>().sharedMaterial);
        accent.GetComponent<Renderer>().sharedMaterial = themeMat;
        themeMats.Add(themeMat);
        var curtain = Box(r, new Vector3(2.4f, 1.7f, 4.78f), new Vector3(1.7f, 2.2f, 0.08f),
                          ThemeColors[themeIdx], false);
        var curtainMat = new Material(curtain.GetComponent<Renderer>().sharedMaterial);
        curtain.GetComponent<Renderer>().sharedMaterial = curtainMat;
        themeMats.Add(curtainMat);
        Sign(r, new Vector3(-4.4f, 2.6f, 4.55f), "MINHA CASA", C(1f, 0.9f, 0.6f), 0.36f);
        AddPoint(OriginProperty + new Vector3(-4.9f, 0f, -1.6f),
                 () => "Tema da casa: " + ThemeNames[themeIdx] + " — trocar $" + PriceTheme + " (E)",
                 CycleTheme, 2.8f);
        AddPoint(OriginProperty + new Vector3(-4.4f, 0f, 2.6f),
                 () => "Tomar banho (+25 de vida) (E)",
                 () => StartCoroutine(Shower()), 2.6f);
        AddPoint(OriginProperty + new Vector3(3.4f, 0f, 3.5f),
                 () => "Dormir (E) — recupera a vida",
                 () => Sleep(true), 3.0f);
        AddPoint(OriginProperty + new Vector3(2.45f, 0f, 1.0f),
                 () => "Salvar jogo (E)",
                 () =>
                 {
                     G.Save();
                     Toast("Jogo salvo na sua casa.");
                     G.SetObjective("Jogo salvo. Sua casa é seu ponto de retorno.");
                 }, 2.6f);
    }

    // ================= 5) GARAGEM DA PROPRIEDADE =================

    void BuildGarageBayInterior()
    {
        var r = BuildRoom("garagem", "Interior_Garagem", OriginGarageBay, 12f, 9f, 4f,
                          C(0.4f, 0.42f, 0.45f), C(0.78f, 0.8f, 0.84f), C(0.9f, 0.9f, 0.92f));
        // vaga demarcada + faixa do tema + prateleiras e pneus
        for (int i = -1; i <= 1; i += 2)
            Box(r, new Vector3(i * 1.7f, 0.02f, 1.2f), new Vector3(0.16f, 0.04f, 5.6f),
                C(0.95f, 0.8f, 0.2f), false);
        Box(r, new Vector3(0f, 2.9f, 4.36f), new Vector3(11.6f, 0.55f, 0.05f), ThemeColors[themeIdx], false);
        Sign(r, new Vector3(0f, 2.9f, 4.28f), "MINHA GARAGEM", C(1f, 1f, 1f), 0.5f);
        Shelf(r, new Vector3(-5.5f, 0f, 2.6f), 90f, C(0.32f, 0.34f, 0.38f), 61);
        TireStack(r, new Vector3(5.2f, 0f, 3.6f), 3);
        Box(r, new Vector3(5.3f, 0.55f, -1.8f), new Vector3(1.1f, 1.1f, 0.8f), C(0.75f, 0.16f, 0.14f));
        Picture(r, new Vector3(5.82f, 2.1f, 0.8f), -90f, C(0.3f, 0.55f, 0.85f));
        Plant(r, new Vector3(-5.2f, 0f, -3.7f));
        AddPoint(OriginGarageBay + new Vector3(3.9f, 0f, -2.6f),
                 () => garageCarName != ""
                     ? "Retirar o " + garageCarName + " da garagem (E)"
                     : "Guardar meu carro aqui (E)",
                 ToggleGarageCar, 3.0f);
    }

    CarController FindCarByName(string name)
    {
        foreach (var car in FindObjectsByType<CarController>(FindObjectsSortMode.None))
            if (car != null && car.name == name) return car;
        return null;
    }

    void PlaceCarInBay(CarController car)
    {
        var rb = car.GetComponent<Rigidbody>();
        if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        car.transform.position = OriginGarageBay + new Vector3(0f, 0.45f, 1.2f);
        car.transform.rotation = Quaternion.identity;
        if (rb != null) rb.Sleep();
        garageCarRef = car;
    }

    void ToggleGarageCar()
    {
        if (garageCarName != "")
        {
            var stored = garageCarRef != null ? garageCarRef : FindCarByName(garageCarName);
            if (stored == null)
            {
                garageCarName = "";
                PlayerPrefs.SetString(PrefGarageCar, ""); PlayerPrefs.Save();
                Toast("O carro guardado não foi encontrado — vaga liberada.");
                return;
            }
            var rb = stored.GetComponent<Rigidbody>();
            if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            stored.transform.position = FacadeProperty + new Vector3(6f, 1f, -6.5f);
            stored.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            if (rb != null) rb.WakeUp();
            Toast(stored.name + " retirado e estacionado em frente à casa.");
            G.SetObjective("Carro fora da garagem, em frente à sua casa.");
            garageCarName = ""; garageCarRef = null;
            PlayerPrefs.SetString(PrefGarageCar, ""); PlayerPrefs.Save();
            return;
        }
        // Guardar: carro do jogador (ou o mais perto da casa), sem dirigir.
        CarController car = null;
        var enter = FindFirstObjectByType<EnterExitCar>();
        if (enter != null && enter.car != null &&
            Vector3.Distance(enter.car.transform.position, FacadeProperty) <= 35f)
            car = enter.car;
        if (car == null)
        {
            float best = 35f;
            foreach (var c in FindObjectsByType<CarController>(FindObjectsSortMode.None))
            {
                if (c == null || c.playerDriving) continue;
                float d = Vector3.Distance(c.transform.position, FacadeProperty);
                if (d < best) { best = d; car = c; }
            }
        }
        if (car == null || car.playerDriving)
        {
            Toast("Traga um carro e estacione perto da casa para guardar.");
            return;
        }
        PlaceCarInBay(car);
        garageCarName = car.name;
        restoreTries = 20;
        PlayerPrefs.SetString(PrefGarageCar, garageCarName);
        PlayerPrefs.Save();
        Toast(car.name + " guardado na sua garagem. Ele fica aqui, do seu jeito.");
        G.SetObjective("Carro guardado na garagem da sua casa.");
    }

    void CycleTheme()
    {
        if (!Charge(PriceTheme, "o tema da casa")) return;
        themeIdx = (themeIdx + 1) % ThemeColors.Length;
        foreach (var m in themeMats)
        {
            if (m == null) continue;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", ThemeColors[themeIdx]);
            if (m.HasProperty("_Color")) m.SetColor("_Color", ThemeColors[themeIdx]);
        }
        PlayerPrefs.SetInt(PrefTheme, themeIdx);
        PlayerPrefs.Save();
        Toast("Tema aplicado: " + ThemeNames[themeIdx] + ". ($" + PriceTheme + ")");
    }

    IEnumerator WatchTv()
    {
        if (busy) yield break;
        busy = true;
        yield return Fade(0f, 1f, 0.35f);
        G.timeOfDay = (G.timeOfDay + 1f) % 24f;
        yield return new WaitForSecondsRealtime(0.4f);
        yield return Fade(1f, 0f, 0.35f);
        busy = false; cooldown = 0.5f;
        Toast("Você assistiu ao jornal de Frontier County. +1 hora.");
    }

    IEnumerator Shower()
    {
        if (busy) yield break;
        if (G.health >= 100f) { Toast("Você já está descansado e de banho tomado."); yield break; }
        busy = true;
        yield return Fade(0f, 1f, 0.4f);
        G.health = Mathf.Min(100f, G.health + 25f);
        G.timeOfDay = (G.timeOfDay + 0.5f) % 24f;
        G.RefreshHud();
        yield return new WaitForSecondsRealtime(0.4f);
        yield return Fade(1f, 0f, 0.4f);
        busy = false; cooldown = 0.5f;
        Toast("Banho tomado: +25 de vida.");
    }

    // ================= ações =================

    void EnterInterior(string id, Vector3 origin, Vector3 facade)
    {
        if (busy) return;
        currentInterior = id;
        returnPos = facade + new Vector3(0f, 0.2f, -3.4f);
        PlayerPrefs.SetString(PrefLastInterior, id);
        PlayerPrefs.Save();
        float depth = id == "oficina" ? 6f : id == "loja" || id == "garagem" ? 4.5f : 5f;
        StartCoroutine(Teleport(origin + new Vector3(0f, 0.2f, -depth + 1.6f), 0f));
    }

    void ExitInterior()
    {
        if (busy) return;
        if (returnPos == Vector3.zero) returnPos = FacadeFor(currentInterior) + new Vector3(0f, 0.2f, -3.4f);
        currentInterior = "";
        PlayerPrefs.SetString(PrefLastInterior, "");
        PlayerPrefs.Save();
        StartCoroutine(Teleport(returnPos, 180f, () => G.Save())); // salva já do lado de fora
    }

    IEnumerator Teleport(Vector3 dest, float facingYaw, System.Action after = null)
    {
        busy = true;
        yield return Fade(0f, 1f, 0.22f);
        var player = G.player;
        var cc = player.GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;
        player.position = dest;
        player.rotation = Quaternion.Euler(0f, facingYaw, 0f);
        if (cc != null) cc.enabled = true;
        SetInteriorLights(currentInterior != "");
        cooldown = 0.6f;
        yield return Fade(1f, 0f, 0.28f);
        busy = false;
        after?.Invoke();
    }

    IEnumerator Fade(float from, float to, float duration)
    {
        float t = 0f;
        while (t < duration)
        {
            t += Time.unscaledDeltaTime;
            if (fadeImage != null)
            {
                var c = fadeImage.color;
                c.a = Mathf.Lerp(from, to, Mathf.Clamp01(t / duration));
                fadeImage.color = c;
            }
            yield return null;
        }
    }

    void Sleep(bool ownHome)
    {
        StartCoroutine(SleepRoutine(ownHome));
    }

    IEnumerator SleepRoutine(bool ownHome)
    {
        busy = true;
        yield return Fade(0f, 1f, 0.7f);
        bool daytime = G.timeOfDay >= 6f && G.timeOfDay < 18f;
        if (daytime)
        {
            // Cochilo de dia: +2 h e metade da vida (sem virar cura grátis
            // infinita nem máquina de pular o dia).
            G.health = Mathf.Min(100f, G.health + 50f);
            G.timeOfDay = (G.timeOfDay + 2f) % 24f;
        }
        else
        {
            G.health = 100f;
            G.timeOfDay = 7f; // dorme até as 7h da manhã
        }
        G.RefreshHud();
        // Sem G.Save() aqui dentro: salvaria a posição sob o mapa. O
        // autosave periódico pode fazê-lo; RescueIfUnderground cobre a volta.
        yield return new WaitForSecondsRealtime(0.6f);
        yield return Fade(1f, 0f, 0.7f);
        busy = false;
        cooldown = 0.6f;
        Toast(daytime ? "Cochilo de 2 horas. Vida recuperada pela metade."
                      : "Você dormiu bem. Vida cheia — 7h da manhã.");
        if (!daytime)
            G.SetObjective(ownHome ? "Bom dia! Sua casa, suas regras." : "Bom dia em Frontier County.");
    }

    bool Charge(int price, string what)
    {
        if (G.money < price)
        {
            Toast("Dinheiro insuficiente para " + what + " (custa $" + price + ").");
            return false;
        }
        G.AddMoney(-price);
        return true;
    }

    void BuySnack()
    {
        if (G.health >= 100f) { Toast("Sua vida já está cheia."); return; }
        if (!Charge(PriceSnack, "o lanche")) return;
        G.health = Mathf.Min(100f, G.health + 40f);
        G.RefreshHud();
        Toast("Lanche comprado: +40 de vida. ($" + PriceSnack + ")");
    }

    // AUDITORIA: a munição comprada ia para um PlayerPrefs que nenhuma
    // frente lia — dinheiro sumia. Agora é entregue na reserva das armas
    // do FrontierCombat (campos públicos de CombatWeapon; a lista é
    // privada, daí a reflexão protegida). Se não der, fica guardada e a
    // entrega é tentada de novo a cada poucos segundos.
    int DeliverAmmo(int amount)
    {
        try
        {
            var combat = FindFirstObjectByType<FrontierCombat>();
            if (combat == null) return 0;
            var field = typeof(FrontierCombat).GetField("weapons",
                BindingFlags.NonPublic | BindingFlags.Instance);
            var arr = field != null ? field.GetValue(combat) as System.Array : null;
            if (arr == null) return 0;
            int left = amount;
            foreach (var w in arr)
            {
                if (w == null || left <= 0) continue;
                var wt = w.GetType();
                if ((bool)wt.GetField("melee").GetValue(w)) continue;
                var rf = wt.GetField("reserve");
                int res = (int)rf.GetValue(w);
                int max = (int)wt.GetField("reserveMax").GetValue(w);
                int add = Mathf.Min(left, Mathf.Max(0, max - res));
                if (add > 0) { rf.SetValue(w, res + add); left -= add; }
            }
            return amount - left;
        }
        catch { return 0; }
    }

    void BuyAmmo()
    {
        int stored = PlayerPrefs.GetInt(PrefAmmo, 0);
        if (stored >= MaxStoredAmmo) { Toast("Estoque de munição cheio (" + MaxStoredAmmo + ")."); return; }
        if (!Charge(PriceAmmo, "a munição")) return;
        int delivered = DeliverAmmo(30);
        int rest = 30 - delivered;
        if (rest > 0)
        {
            PlayerPrefs.SetInt(PrefAmmo, Mathf.Min(MaxStoredAmmo, stored + rest));
            PlayerPrefs.Save();
        }
        Toast(delivered > 0
            ? "Munição comprada: +" + delivered + " na reserva das armas."
            : "Munição guardada: será entregue às suas armas em instantes.");
    }

    void BuyDrink()
    {
        if (G.health >= 100f) { Toast("Sua vida já está cheia."); return; }
        if (!Charge(PriceDrink, "a bebida")) return;
        G.health = Mathf.Min(100f, G.health + 20f);
        G.RefreshHud();
        Toast("Bebida gelada: +20 de vida. ($" + PriceDrink + ")");
    }

    void BuyPackedSnack()
    {
        int n = PlayerPrefs.GetInt(PrefInvSnack, 0);
        if (n >= 5) { Toast("Mochila cheia de lanches (5)."); return; }
        if (!Charge(PricePackedSnack, "o lanche embalado")) return;
        PlayerPrefs.SetInt(PrefInvSnack, n + 1);
        PlayerPrefs.Save();
        Toast("Lanche na mochila (" + (n + 1) + "). Use com a tecla 4 / ITENS.");
    }

    void BuyKit()
    {
        int n = PlayerPrefs.GetInt(PrefInvKit, 0);
        if (n >= 3) { Toast("Mochila cheia de kits (3)."); return; }
        if (!Charge(PriceKit, "o kit de reparo")) return;
        PlayerPrefs.SetInt(PrefInvKit, n + 1);
        PlayerPrefs.Save();
        Toast("Kit de reparo na mochila (" + (n + 1) + "). Use com a tecla 5 / ITENS.");
    }

    void RepairCar()
    {
        // AUDITORIA: antes pegava o PRIMEIRO CarController da cena (podia
        // ser qualquer carro) e cobrava mesmo sem dano. Agora: carro do
        // jogador ou o mais perto da oficina, dentro de 70 m, e só cobra
        // se houver algo a fazer (capotado, roda desativada ou longe da porta).
        CarController car = null;
        var enter = FindFirstObjectByType<EnterExitCar>();
        if (enter != null && enter.car != null &&
            Vector3.Distance(enter.car.transform.position, FacadeGarage) <= 70f)
            car = enter.car;
        if (car == null)
        {
            float best = 70f;
            foreach (var c in FindObjectsByType<CarController>(FindObjectsSortMode.None))
            {
                if (c == null || c.playerDriving) continue;
                float d = Vector3.Distance(c.transform.position, FacadeGarage);
                if (d < best) { best = d; car = c; }
            }
        }
        if (car == null)
        {
            Toast("Traga seu carro para perto da oficina (até 70 m) para reparar.");
            return;
        }
        bool flipped = car.transform.up.y < 0.35f;
        bool wheelOff = (car.fl != null && !car.fl.enabled) || (car.fr != null && !car.fr.enabled) ||
                        (car.rl != null && !car.rl.enabled) || (car.rr != null && !car.rr.enabled);
        bool farFromDoor = Vector3.Distance(car.transform.position, FacadeGarage) > 14f;
        if (!flipped && !wheelOff && !farFromDoor)
        {
            Toast("Seu carro já está inteiro e estacionado aqui. Sem cobrança.");
            return;
        }
        if (!Charge(PriceRepair, "o reparo")) return;
        var rb = car.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
        float yaw = car.transform.eulerAngles.y;
        car.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        // entrega o carro reparado em frente à oficina
        car.transform.position = FacadeGarage + new Vector3(4.5f, 1.2f, -6.5f);
        foreach (var w in new[] { car.fl, car.fr, car.rl, car.rr })
            if (w != null) w.enabled = true;
        if (rb != null) rb.WakeUp();
        Toast("Carro reparado e entregue em frente à oficina. ($" + PriceRepair + ")");
        G.SetObjective("Carro reparado! Ele está estacionado em frente à oficina.");
    }

    void BuyProperty()
    {
        if (!Charge(PriceProperty, "a casa")) return;
        propertyOwned = true;
        PlayerPrefs.SetInt(PrefOwned, 1);
        PlayerPrefs.Save();
        if (propertySign != null)
        {
            propertySign.text = "VENDIDA";
            propertySign.color = C(0.3f, 1f, 0.45f);
        }
        G.Save();
        Toast("Parabéns! A casa agora é sua.");
        G.SetObjective("Casa comprada! Entre para dormir e salvar o jogo.");
        EnterInterior("propriedade", OriginProperty, FacadeProperty);
    }

    // Se o save foi feito dentro de um interior (autosave), o jogador acorda
    // no interior certo em vez de ficar preso sob o mapa.
    void RescueIfUnderground()
    {
        if (G.player.position.y > -20f) return;
        string last = PlayerPrefs.GetString(PrefLastInterior, "");
        switch (last)
        {
            case "casa": EnterInterior("casa", OriginHouse, FacadeHouse); break;
            case "loja": EnterInterior("loja", OriginStore, FacadeStore); break;
            case "oficina": EnterInterior("oficina", OriginGarage, FacadeGarage); break;
            case "propriedade": EnterInterior("propriedade", OriginProperty, FacadeProperty); break;
            case "garagem": EnterInterior("garagem", OriginGarageBay, FacadeProperty); break;
            default:
                Vector3 dest = propertyOwned
                    ? FacadeProperty + new Vector3(0f, 0.2f, -3.4f)
                    : new Vector3(0f, 1f, -32f);
                StartCoroutine(Teleport(dest, 0f));
                break;
        }
    }

    // ================= UI =================

    void BuildUi()
    {
        var go = new GameObject("FrontierInteriorsCanvas");
        go.transform.SetParent(transform, false);
        canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 40;
        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        go.AddComponent<GraphicRaycaster>();

        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        // fade preto (dormir/teleporte)
        var fadeGo = new GameObject("Fade");
        fadeGo.transform.SetParent(go.transform, false);
        fadeImage = fadeGo.AddComponent<Image>();
        fadeImage.color = new Color(0f, 0f, 0f, 0f);
        fadeImage.raycastTarget = false;
        var frt = fadeGo.GetComponent<RectTransform>();
        frt.anchorMin = Vector2.zero;
        frt.anchorMax = Vector2.one;
        frt.offsetMin = Vector2.zero;
        frt.offsetMax = Vector2.zero;

        // botão/prompt centro-baixo
        var btnGo = new GameObject("PromptInteracao");
        btnGo.transform.SetParent(go.transform, false);
        var img = btnGo.AddComponent<Image>();
        img.color = new Color(0.05f, 0.07f, 0.1f, 0.82f);
        promptButton = btnGo.AddComponent<Button>();
        promptButton.targetGraphic = img;
        var colors = promptButton.colors;
        colors.highlightedColor = new Color(0.15f, 0.35f, 0.55f, 0.95f);
        colors.pressedColor = new Color(0.1f, 0.5f, 0.3f, 0.95f);
        promptButton.colors = colors;
        promptButton.onClick.AddListener(TryInteract);
        var brt = btnGo.GetComponent<RectTransform>();
        brt.anchorMin = new Vector2(0.5f, 0f);
        brt.anchorMax = new Vector2(0.5f, 0f);
        brt.pivot = new Vector2(0.5f, 0f);
        brt.anchoredPosition = new Vector2(0f, 180f);
        brt.sizeDelta = new Vector2(640f, 88f);

        var txtGo = new GameObject("Texto");
        txtGo.transform.SetParent(btnGo.transform, false);
        promptText = txtGo.AddComponent<Text>();
        promptText.font = font;
        promptText.fontSize = 36;
        promptText.alignment = TextAnchor.MiddleCenter;
        promptText.color = Color.white;
        promptText.raycastTarget = false;
        var trt = txtGo.GetComponent<RectTransform>();
        trt.anchorMin = Vector2.zero;
        trt.anchorMax = Vector2.one;
        trt.offsetMin = new Vector2(12f, 4f);
        trt.offsetMax = new Vector2(-12f, -4f);
        btnGo.SetActive(false);

        // toast de feedback acima do prompt
        var toastGo = new GameObject("Toast");
        toastGo.transform.SetParent(go.transform, false);
        toastText = toastGo.AddComponent<Text>();
        toastText.font = font;
        toastText.fontSize = 34;
        toastText.fontStyle = FontStyle.Bold;
        toastText.alignment = TextAnchor.MiddleCenter;
        toastText.color = new Color(1f, 0.95f, 0.75f, 1f);
        toastText.raycastTarget = false;
        var shadow = toastGo.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
        shadow.effectDistance = new Vector2(2f, -2f);
        var tort = toastGo.GetComponent<RectTransform>();
        tort.anchorMin = new Vector2(0.5f, 0f);
        tort.anchorMax = new Vector2(0.5f, 0f);
        tort.pivot = new Vector2(0.5f, 0f);
        tort.anchoredPosition = new Vector2(0f, 292f);
        tort.sizeDelta = new Vector2(1300f, 60f);
        toastGo.SetActive(false);
    }

    void Toast(string msg)
    {
        if (toastText == null) return;
        toastText.text = msg;
        var c = toastText.color;
        c.a = 1f;
        toastText.color = c;
        toastText.gameObject.SetActive(true);
        toastTimer = 3.6f;
    }
}

// Losango do marcador: gira e flutua para chamar atenção na porta.
public class FrontierMarkerSpin : MonoBehaviour
{
    float baseY;
    float phase;

    void Start()
    {
        baseY = transform.localPosition.y;
        phase = Random.Range(0f, 6.28f);
    }

    void Update()
    {
        transform.Rotate(0f, 90f * Time.deltaTime, 0f, Space.Self);
        var p = transform.localPosition;
        p.y = baseY + Mathf.Sin(Time.time * 2.2f + phase) * 0.14f;
        transform.localPosition = p;
    }
}

// Respiro idle dos moradores/gato: sobe-desce e balanço suaves, sem custo.
public class FrontierNpcIdle : MonoBehaviour
{
    float baseY, baseRotY, phase;
    void Start()
    {
        baseY = transform.localPosition.y;
        baseRotY = transform.localRotation.eulerAngles.y;
        phase = Random.Range(0f, 6.28f);
    }
    void Update()
    {
        var p = transform.localPosition;
        p.y = baseY + Mathf.Sin(Time.time * 1.6f + phase) * 0.02f;
        transform.localPosition = p;
        transform.localRotation = Quaternion.Euler(0f, baseRotY,
            Mathf.Sin(Time.time * 0.9f + phase) * 1.6f);
    }
}

public class FrontierFanSpin : MonoBehaviour
{
    void Update() { transform.Rotate(0f, 260f * Time.deltaTime, 0f, Space.Self); }
}
