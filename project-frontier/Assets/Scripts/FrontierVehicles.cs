using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using System.Collections.Generic;

// PROJECT FRONTIER — frente VEÍCULOS, TRÂNSITO E POLÍCIA AVANÇADOS.
// Autoinstalável e idempotente: frota estacionada dirigível (caminhonete,
// hatch, SUV e moto procedurais originais), faróis automáticos à noite,
// setas/buzina, semáforos com frenagem do trânsito, helicóptero policial
// com holofote (wanted>=3), bloqueio viário (wanted>=4), giroflex na
// viatura existente e dano visual com fumaça.
//
// COEXISTÊNCIA COM EnterExitCar: aquele componente só conhece o carro
// principal e consome E/Ação todo frame. Aqui gerenciamos a frota à parte:
//  - só entra num veículo da frota se o jogador estiver a pé, perto dele e
//    mais perto dele do que do carro principal (nunca os dois ao mesmo tempo);
//  - enquanto dirige um veículo da frota, EnterExitCar é DESATIVADO e nós
//    consumimos E/Ação (limpando TouchInput.ActionPressed); ao sair, ele é
//    reativado com 0,45 s de atraso para o mesmo E não entrar no carro
//    principal no mesmo frame;
//  - câmera (rig.target/distance), HUD (inCar/carBody), minimapa e
//    FrontierGame.player são apontados para o veículo ativo e restaurados
//    ao sair. Teclas: E entrar/sair, Z/C setas, X alerta, H buzina.
public class FrontierVehicles : MonoBehaviour
{
    static FrontierVehicles instance;
    static bool sceneHooked;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (!sceneHooked)
        {
            sceneHooked = true;
            SceneManager.sceneLoaded += (scene, mode) => Install();
        }
        if (FindFirstObjectByType<FrontierVehicles>()) return;
        var go = new GameObject("FrontierVehicles");
        go.AddComponent<FrontierVehicles>();
    }

    // ---------- tipos internos ----------
    class LightMats { public Material head, tail, blinkL, blinkR; }

    class FleetVehicle
    {
        public string displayName;
        public GameObject go;
        public CarController ctl;
        public Rigidbody rb;
        public LightMats lamps;
        public float frontZ, camDist, baseTorque;
        public bool isMoto;
        public GameObject rider; // só moto: boneco visível ao dirigir
    }

    class TrafficRef
    {
        public TrafficCar car;
        public float baseSpeed;
        public LightMats lamps;
        public float slowFactor = 1f;
    }

    class Intersection
    {
        public Vector3 center;
        public float offset;
        public int state = -1;                 // 0 verde, 1 amarelo, 2 vermelho
        public List<Material[]> poleMats = new List<Material[]>(); // [vermelho, amarelo, verde] por poste
    }

    static readonly Color HeadColor = new Color(1f, 0.92f, 0.72f);
    static readonly Color TailColor = new Color(1f, 0.12f, 0.08f);
    static readonly Color BlinkColor = new Color(1f, 0.55f, 0.08f);
    static readonly Color LampRed = new Color(1f, 0.10f, 0.06f);
    static readonly Color LampYellow = new Color(1f, 0.72f, 0.10f);
    static readonly Color LampGreen = new Color(0.15f, 1f, 0.35f);
    static readonly Vector3 GasStation = new Vector3(26f, 0f, -18f);

    // ---------- referências da cena ----------
    FrontierGame g;
    EnterExitCar enter;
    GameHud hud;
    CameraRig rig;
    PlayerController pc;
    CarController mainCar;
    Rigidbody mainRb;
    LightMats mainLamps;
    bool built;
    float retryTimer;

    readonly List<FleetVehicle> fleet = new List<FleetVehicle>();
    readonly List<TrafficRef> traffic = new List<TrafficRef>();
    readonly List<Intersection> intersections = new List<Intersection>();
    readonly Dictionary<Rigidbody, FleetVehicle> fleetByRb = new Dictionary<Rigidbody, FleetVehicle>();
    readonly Dictionary<Rigidbody, float> damageByRb = new Dictionary<Rigidbody, float>();
    readonly Dictionary<Rigidbody, float> baseTorqueByRb = new Dictionary<Rigidbody, float>();

    // ---------- estado do jogador ----------
    FleetVehicle driving;      // veículo da frota sendo dirigido (null = a pé ou carro principal)
    FleetVehicle pendingPark;  // veículo solto que deve "estacionar" (kinematic) ao parar
    Transform originalFocus;   // FrontierGame.player original
    float enterCooldown;       // evita entrar logo após sair do carro principal
    float enterReenableAt = -1f;
    bool prevMainDriving;
    int blinker;               // -1 esquerda, 1 direita, 2 alerta, 0 desligado
    float exitArmedUntil = -1f; // saída da frota em velocidade: 2º E pula
    int prevWanted;
    float blockGraceUntil;     // respiro antes do 1º bloqueio (justiça)
    Text speedo;
    string speedoText = "";
    float speedoTimer;
    GameObject handbrakeBtn;
    float hintTimer;
    bool repairing;
    bool repairHint; // danificado perto do posto, mas ainda andando

    // ---------- materiais compartilhados ----------
    Material matTire, matGlass, matChrome, matDark, matPlate, matCone, matBlue;
    Font uiFont;
    Text prompt;
    string promptText = "";

    // ---------- luzes ----------
    Light spotL, spotR;                    // faróis reais: só do veículo do jogador (2 spots)
    Material policeRedMat, policeBlueMat;  // giroflex da viatura existente
    LightMats policeLamps;
    readonly List<LightMats> blockLamps = new List<LightMats>();
    Light policePoint;                     // 1 PointLight piscante na viatura
    Transform policeTr;
    readonly List<Material[]> blockLightMats = new List<Material[]>(); // pares [vermelho, azul]
    float nightFactor, lightsTimer;

    // ---------- helicóptero / bloqueio ----------
    GameObject heli;
    Transform heliRotor, heliTailRotor, heliCone;
    Light heliSpot;
    Material heliRedMat, heliBlueMat;
    bool heliActive;
    float heliFleeTimer;
    GameObject roadblock;
    bool blockActive;
    float blockNextCheck;
    Vector3 blockForward = Vector3.forward;

    // ---------- dano / fumaça / buzina ----------
    ParticleSystem smoke;
    GameObject smokeGo;
    float lastImpactTime = -10f;
    Rigidbody prevActiveRb;
    Vector3 prevActiveVel;
    AudioSource hornSrc;

    void Awake() { instance = this; }

    bool MainDriving() { return mainCar && mainCar.playerDriving; }
    bool DrivingAny() { return driving != null || MainDriving(); }

    Rigidbody ActiveRb()
    {
        if (driving != null) return driving.rb;
        if (MainDriving()) return mainRb;
        return null;
    }

    CarController ActiveCtl()
    {
        if (driving != null) return driving.ctl;
        if (MainDriving()) return mainCar;
        return null;
    }

    LightMats ActiveLamps()
    {
        if (driving != null) return driving.lamps;
        if (MainDriving()) return mainLamps;
        return null;
    }

    Vector3 FocusPos()
    {
        if (driving != null) return driving.go.transform.position;
        if (MainDriving()) return mainCar.transform.position;
        return pc ? pc.transform.position : Vector3.zero;
    }

    Vector3 FocusForward()
    {
        if (driving != null) return driving.go.transform.forward;
        if (MainDriving()) return mainCar.transform.forward;
        return pc ? pc.transform.forward : Vector3.forward;
    }

    void Update()
    {
        if (!built) { TryBuild(); return; }
        float dt = Time.deltaTime;

        // Trânsito/polícia podem ter sido criados depois: tenta de novo.
        if (traffic.Count == 0 || !policeTr)
        {
            retryTimer -= dt;
            if (retryTimer <= 0f) { retryTimer = 2f; BuildTrafficExtras(); BuildPoliceExtras(); }
        }

        if (hud && !hud.playing)
        {
            SetPrompt("");
            if (speedo) speedo.text = "";
            speedoText = "";
            if (handbrakeBtn) handbrakeBtn.SetActive(false);
            TouchInput.Handbrake = false;
            if (hornSrc && hornSrc.isPlaying) hornSrc.Stop();
            return;
        }

        // Reativa o EnterExitCar um pouco depois de sair de um veículo nosso.
        if (enterReenableAt > 0f && Time.time >= enterReenableAt)
        {
            enterReenableAt = -1f;
            if (enter && driving == null) enter.enabled = true;
        }

        // Mudança de estado do carro principal: respira antes de aceitar E
        // na frota e limpa setas/buzina ao sair dele.
        bool md = MainDriving();
        if (md != prevMainDriving)
        {
            enterCooldown = Time.time + 0.4f;
            if (md)
            {
                hintTimer = 6f;
                AttachSpotlights(mainCar.transform, 2.42f, 0.66f);
                AttachSmoke(mainCar.transform, 2.42f, false);
                // Polícia/trânsito perseguem o carro, não o ponto de entrada
                // (EnterExitCar já troca; isto é a rede de segurança).
                if (g && g.player != mainCar.transform) { originalFocus = g.player; g.player = mainCar.transform; }
            }
            else
            {
                blinker = 0; DimBlinkers(mainLamps);
                if (hornSrc && hornSrc.isPlaying) hornSrc.Stop();
                if (g && driving == null && mainCar && g.player == mainCar.transform)
                    g.player = originalFocus ? originalFocus : pc.transform;
            }
            prevMainDriving = md;
        }
        if (hintTimer > 0f) hintTimer -= dt;

        UpdateInput();
        UpdatePendingPark();
        UpdateTrafficLights();
        UpdateTrafficBraking();
        UpdateLights(dt);
        UpdateHeli(dt);
        UpdateRoadblock();
        UpdateDamage(dt);
        UpdatePrompt();
        UpdateSpeedo(dt);
        if (handbrakeBtn) handbrakeBtn.SetActive(DrivingAny());
        if (!DrivingAny() && TouchInput.Handbrake) TouchInput.Handbrake = false;
    }

    void FixedUpdate()
    {
        if (!built) return;

        // Estabilização da moto (upright + inclinação nas curvas).
        foreach (var v in fleet)
        {
            if (!v.isMoto || v.rb.isKinematic) continue;
            float steerIn = (driving == v)
                ? Mathf.Clamp(Input.GetAxis("Horizontal") + TouchInput.Steer, -1f, 1f) : 0f;
            float speed = v.rb.linearVelocity.magnitude;
            float lean = Mathf.Clamp(speed * 1.15f, 0f, 24f) * steerIn;
            Vector3 targetUp = Quaternion.AngleAxis(-lean, v.go.transform.forward) * Vector3.up;
            Vector3 torque = Vector3.Cross(v.go.transform.up, targetUp) * 1500f;
            torque -= Vector3.ProjectOnPlane(v.rb.angularVelocity, v.go.transform.forward) * v.rb.mass * 0.55f;
            v.rb.AddTorque(torque, ForceMode.Force);
        }

        // Dano por desaceleração brusca (reserva ao OnCollisionEnter, p/
        // pouso/teleporte): limiar alto e janela longa p/ NÃO somar com o
        // dano do impacto normal; queda vertical quase não danifica.
        var rb = ActiveRb();
        if (rb && rb == prevActiveRb && !rb.isKinematic)
        {
            Vector3 dvv = prevActiveVel - rb.linearVelocity; dvv.y *= 0.25f;
            float dv = dvv.magnitude;
            if (dv > 14f && Time.time - lastImpactTime > 0.8f)
            {
                lastImpactTime = Time.time;
                damageByRb[rb] = Mathf.Clamp01(GetDamage(rb) +
                    Mathf.Min(0.22f, (dv - 14f) * 0.018f));
                ApplyDamageTorque();
            }
        }
        prevActiveRb = rb;
        prevActiveVel = rb ? rb.linearVelocity : Vector3.zero;
    }

    void LateUpdate()
    {
        // GameHud segue o transform do jogador (inativo dentro do carro);
        // dirigindo um veículo da frota, o minimapa segue o veículo.
        if (built && driving != null && hud && hud.minimapCamera)
        {
            var p = driving.go.transform.position;
            hud.minimapCamera.position = new Vector3(p.x, 120f, p.z);
            hud.minimapCamera.rotation = Quaternion.Euler(90f, 0f, 0f);
        }
    }

    // ================= construção =================

    void TryBuild()
    {
        g = FrontierGame.I;
        if (!g || !g.player) return; // aguarda o gerenciador central
        enter = FindFirstObjectByType<EnterExitCar>();
        hud = g.hud ? g.hud : FindFirstObjectByType<GameHud>();
        rig = FindFirstObjectByType<CameraRig>();
        pc = enter && enter.player ? enter.player
            : hud && hud.player ? hud.player
            : FindFirstObjectByType<PlayerController>();
        if (!pc || !rig) return; // aguarda jogador/câmera
        mainCar = enter ? enter.car : null;
        mainRb = mainCar ? mainCar.GetComponent<Rigidbody>() : null;

        BuildMaterials();
        BuildPrompt();
        BuildFleet();
        BuildMainCarExtras();
        BuildTrafficExtras();
        BuildPoliceExtras();
        BuildIntersections();
        BuildHeli();
        BuildRoadblock();
        BuildSpotlights();
        BuildSmoke();
        BuildHorn();
        if (mainCar)
        {
            AttachSpotlights(mainCar.transform, 2.42f, 0.66f);
            AttachSmoke(mainCar.transform, 2.42f, false);
        }
        built = true;
        Debug.Log("FRONTIER_VEHICLES_OK frota=" + fleet.Count + " transito=" + traffic.Count);
    }

    // ---------- materiais / primitivas ----------

    Material Lit(Color c, float smooth = 0.35f, float metallic = 0f)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (!sh) sh = Shader.Find("Standard");
        var m = new Material(sh);
        m.SetColor("_BaseColor", c);
        m.SetColor("_Color", c);
        m.SetFloat("_Smoothness", smooth);
        m.SetFloat("_Glossiness", smooth);
        m.SetFloat("_Metallic", metallic);
        return m;
    }

    Material EmissiveMat(Color c)
    {
        var m = Lit(new Color(c.r * 0.45f, c.g * 0.45f, c.b * 0.45f), 0.4f);
        m.EnableKeyword("_EMISSION");
        m.SetColor("_EmissionColor", c * 0.15f);
        return m;
    }

    void SetEmission(Material m, Color c, float intensity)
    {
        if (m) m.SetColor("_EmissionColor", c * intensity);
    }

    Material TransparentMat(Color c)
    {
        var m = Lit(c, 0.2f);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_ZWrite", 0f);
        m.SetFloat("_Cull", 0f); // frente e verso (cone do holofote / disco do rotor)
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.EnableKeyword("_EMISSION");
        m.SetColor("_EmissionColor", new Color(c.r, c.g, c.b) * 0.55f);
        m.renderQueue = 3000;
        return m;
    }

    void BuildMaterials()
    {
        uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (!uiFont) uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
        matTire = Lit(new Color(0.05f, 0.05f, 0.06f), 0.25f);
        matGlass = Lit(new Color(0.11f, 0.19f, 0.27f), 0.95f, 0.20f);
        matChrome = Lit(new Color(0.75f, 0.78f, 0.82f), 0.9f, 0.85f);
        matDark = Lit(new Color(0.09f, 0.09f, 0.11f), 0.5f);
        matPlate = Lit(new Color(0.93f, 0.94f, 0.96f), 0.4f);
        matCone = Lit(new Color(0.95f, 0.42f, 0.08f), 0.35f);
        matBlue = Lit(new Color(0.05f, 0.12f, 0.48f), 0.7f, 0.1f);
    }

    // Primitiva sem colisor, filha de parent, em coordenadas locais.
    GameObject Part(Transform parent, string name, PrimitiveType type,
        Vector3 pos, Vector3 scale, Material mat, Vector3 euler = default)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(euler);
        go.transform.localScale = scale;
        var r = go.GetComponent<MeshRenderer>();
        if (r) r.sharedMaterial = mat;
        var c = go.GetComponent<Collider>();
        if (c) Destroy(c);
        return go;
    }

    void AddText(Transform parent, string text, Vector3 pos, Vector3 euler, float height, Color color)
    {
        if (!uiFont) return;
        var go = new GameObject("Text_" + text);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(euler);
        var tm = go.AddComponent<TextMesh>();
        tm.font = uiFont;
        tm.text = text;
        tm.fontSize = 64;
        tm.characterSize = height * 10f / 64f;
        tm.anchor = TextAnchor.MiddleCenter;
        tm.alignment = TextAlignment.Center;
        tm.color = color;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = uiFont.material;
        r.shadowCastingMode = ShadowCastingMode.Off;
    }

    // Cone unitário: ápice em (0,apexY,0), base de raio 1 em y=baseY.
    Mesh ConeMesh(float baseY, float apexY, int segments = 24)
    {
        var verts = new List<Vector3> { new Vector3(0f, apexY, 0f) };
        for (int i = 0; i < segments; i++)
        {
            float a = i / (float)segments * Mathf.PI * 2f;
            verts.Add(new Vector3(Mathf.Cos(a), baseY, Mathf.Sin(a)));
        }
        var tris = new List<int>();
        for (int i = 0; i < segments; i++)
        {
            int cur = 1 + i, next = 1 + (i + 1) % segments;
            tris.Add(0); tris.Add(next); tris.Add(cur);
        }
        var mesh = new Mesh();
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    // ---------- frota estacionada ----------

    void BuildFleet()
    {
        // kind: 0 caminhonete, 1 hatch, 2 SUV, 3 moto
        // torque/freio/esterço/tração/suspensão por classe: antes a moto
        // tinha 950 Nm p/ 230 kg (empinava/patinava) e o hatch acelerava
        // como esportivo; caminhonete/SUV ganham tração integral parcial.
        BuildVehicle("FV_Pickup", "Caminhonete da fazenda", 0,
            new Vector3(-44f, 0f, 213f), 32f, new Color(0.55f, 0.16f, 0.12f),
            1.95f, 5.2f, 0.38f, 0.84f, 1.65f, 1850f, 2600f, 8.2f, 3800f, 30f, 0.40f, 25f);
        BuildVehicle("FV_Hatch", "Hatch dos subúrbios", 1,
            new Vector3(-64f, 0f, 46.5f), 88f, new Color(0.10f, 0.45f, 0.62f),
            1.78f, 4.15f, 0.32f, 0.76f, 1.32f, 1150f, 1500f, 7.0f, 3200f, 34f, 0.85f, 33f);
        BuildVehicle("FV_Suv", "SUV da metrópole", 2,
            new Vector3(27.6f, 0f, 62f), 0f, new Color(0.16f, 0.17f, 0.20f),
            1.98f, 4.85f, 0.39f, 0.86f, 1.58f, 1780f, 2350f, 8.0f, 3800f, 30f, 0.35f, 27f);
        BuildVehicle("FV_Moto", "Moto da orla", 3,
            new Vector3(-28f, 0f, -34f), 101f, new Color(0.85f, 0.45f, 0.08f),
            0.55f, 2.15f, 0.31f, 0.07f, 0.68f, 230f, 520f, 5.6f, 1100f, 32f, 0f, 38f);
    }

    void BuildVehicle(string name, string display, int kind, Vector3 pos, float yaw,
        Color paint, float width, float length, float wheelR, float track,
        float wheelZ, float mass, float torque, float camDist,
        float brake, float steer, float driveShare, float springF)
    {
        bool moto = kind == 3;
        float holderY = moto ? -0.06f : -0.13f;
        float susp = moto ? 0.18f : 0.22f;
        // Altura de repouso: raio + suspensão - compressão estática
        // (spring = massa*springF por roda => compressão = g/(4*springF)).
        float compression = 9.81f / (4f * springF);
        pos.y = wheelR + susp - compression - holderY + 0.04f;

        var root = new GameObject(name);
        root.transform.position = pos;
        root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);

        var v = new FleetVehicle
        {
            displayName = display,
            go = root,
            isMoto = moto,
            frontZ = length * 0.5f,
            camDist = camDist,
            baseTorque = torque
        };
        if (moto)
        {
            var visRoot = new GameObject("MotoVisual");
            visRoot.transform.SetParent(root.transform, false);
            visRoot.transform.localPosition = new Vector3(0f, -0.20f, 0f);
            v.lamps = BuildMotoVisual(visRoot.transform, paint, out v.rider);
        }
        else
            v.lamps = BuildCarVisual(root.transform, kind, width, length, wheelR, wheelZ, paint);

        // Colisor da carroceria (as partes visuais não têm colisor).
        var bodyCol = root.AddComponent<BoxCollider>();
        if (moto) { bodyCol.size = new Vector3(0.44f, 0.80f, 1.95f); bodyCol.center = new Vector3(0f, 0.18f, 0f); }
        else { bodyCol.size = new Vector3(width * 0.90f, 0.95f, length * 0.94f); bodyCol.center = new Vector3(0f, 0.28f, 0f); }

        var ctl = root.AddComponent<CarController>(); // cria o Rigidbody
        v.ctl = ctl;
        v.rb = root.GetComponent<Rigidbody>();
        v.rb.mass = mass;
        // CoM baixo mas não colado no chão (antes -0,42: carro deslizava
        // sem transferir peso); barra anti-rolagem do CarController segura.
        v.rb.centerOfMass = new Vector3(0f, moto ? -0.18f : -0.30f, moto ? 0f : 0.05f);
        v.rb.angularDamping = moto ? 0.9f : 0.45f;
        v.rb.linearDamping = 0.01f; // arrasto aerodinâmico é do CarController
        v.rb.interpolation = RigidbodyInterpolation.Interpolate;
        v.rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        ctl.motorTorque = torque;
        ctl.brakeTorque = brake;
        ctl.maxSteer = steer;
        ctl.frontDriveShare = driveShare;
        ctl.playerDriving = false;

        float wheelW = moto ? 0.12f : 0.28f;
        ctl.fl = AddWheel(root.transform, new Vector3(-track, holderY, wheelZ), wheelR, susp, mass, moto, true, springF, compression, out ctl.flMesh, wheelW);
        ctl.fr = AddWheel(root.transform, new Vector3(track, holderY, wheelZ), wheelR, susp, mass, moto, true, springF, compression, out ctl.frMesh, wheelW);
        ctl.rl = AddWheel(root.transform, new Vector3(-track, holderY, -wheelZ), wheelR, susp, mass, moto, false, springF, compression, out ctl.rlMesh, moto ? 0.15f : wheelW);
        ctl.rr = AddWheel(root.transform, new Vector3(track, holderY, -wheelZ), wheelR, susp, mass, moto, false, springF, compression, out ctl.rrMesh, moto ? 0.15f : wheelW);
        if (moto)
        {
            // Visual de 2 rodas: frente = mesh FL, traseira = mesh RR.
            if (ctl.frMesh) Destroy(ctl.frMesh.gameObject);
            if (ctl.rlMesh) Destroy(ctl.rlMesh.gameObject);
            ctl.frMesh = null; ctl.rlMesh = null;
        }

        var watcher = root.AddComponent<FrontierImpactWatcher>();
        watcher.mgr = this;
        v.rb.isKinematic = true; // estacionado: não rola nem tomba, poupa física
        fleet.Add(v);
        fleetByRb[v.rb] = v;
        baseTorqueByRb[v.rb] = torque;
    }

    WheelCollider AddWheel(Transform root, Vector3 localPos, float radius, float susp,
        float mass, bool moto, bool front, float springF, float compression,
        out Transform mesh, float wheelWidth)
    {
        var holder = new GameObject("WheelCol");
        holder.transform.SetParent(root, false);
        holder.transform.localPosition = localPos;
        var col = holder.AddComponent<WheelCollider>();
        col.radius = radius;
        col.suspensionDistance = susp;
        col.mass = Mathf.Clamp(mass / 55f, 6f, 35f); // roda de moto não pesa 20 kg
        var spring = col.suspensionSpring;
        spring.spring = mass * springF;
        spring.damper = mass * 0.58f * Mathf.Sqrt(springF); // zeta ~0,58
        spring.targetPosition = 0.5f;
        col.suspensionSpring = spring;
        // Fricção base (CarController reaplica a mesma e modula no drift):
        // frente agarra mais que a traseira = subesterço leve e previsível.
        var fwd = col.forwardFriction; fwd.stiffness = 1.20f; col.forwardFriction = fwd;
        var side = col.sidewaysFriction;
        side.stiffness = moto ? (front ? 1.55f : 1.45f) : (front ? 1.30f : 1.12f);
        col.sidewaysFriction = side;

        // Mesh em holder próprio (o CarController sincroniza posição/rotação
        // do holder via GetWorldPose; o pneu cilíndrico é filho girado).
        var meshHolder = new GameObject("WheelMesh");
        meshHolder.transform.position = root.TransformPoint(localPos + new Vector3(0f, -(susp - compression), 0f));
        meshHolder.transform.rotation = root.rotation;
        BuildWheelVisual(meshHolder.transform, radius, wheelWidth);
        mesh = meshHolder.transform;
        return col;
    }

    void BuildWheelVisual(Transform holder, float radius, float width)
    {
        Part(holder, "Tire", PrimitiveType.Cylinder, Vector3.zero,
            new Vector3(radius * 2f, width * 0.5f, radius * 2f), matTire, new Vector3(0f, 0f, 90f));
        Part(holder, "Sidewall", PrimitiveType.Cylinder, Vector3.zero,
            new Vector3(radius * 1.72f, width * 0.5f + 0.006f, radius * 1.72f), matDark, new Vector3(0f, 0f, 90f));
        Part(holder, "BrakeDisc", PrimitiveType.Cylinder, Vector3.zero,
            new Vector3(radius * 0.92f, width * 0.30f, radius * 0.92f), matChrome, new Vector3(0f, 0f, 90f));
        Part(holder, "Caliper", PrimitiveType.Cube, new Vector3(0f, radius * 0.30f, radius * 0.34f),
            new Vector3(width * 0.72f, radius * 0.34f, radius * 0.26f), matCone);
        Part(holder, "Rim", PrimitiveType.Cylinder, Vector3.zero,
            new Vector3(radius * 1.08f, width * 0.5f + 0.012f, radius * 1.08f), matChrome, new Vector3(0f, 0f, 90f));
        for (int i = 0; i < 3; i++)
            Part(holder, "Spoke" + i, PrimitiveType.Cube, Vector3.zero,
                new Vector3(width + 0.03f, radius * 1.45f, radius * 0.20f), matDark,
                new Vector3(i * 60f, 0f, 0f));
        Part(holder, "Hub", PrimitiveType.Sphere, Vector3.zero,
            new Vector3(width + 0.05f, radius * 0.34f, radius * 0.34f), matChrome);
    }

    // Carroceria arredondada procedural: cápsulas/esferas achatadas, vidros,
    // para-choques, grade, espelhos, maçanetas, placa, faróis/lanternas/setas.
    LightMats BuildCarVisual(Transform root, int kind, float w, float len,
        float wheelR, float wheelZ, Color paint)
    {
        var lm = new LightMats
        {
            head = EmissiveMat(HeadColor),
            tail = EmissiveMat(TailColor),
            blinkL = EmissiveMat(BlinkColor),
            blinkR = EmissiveMat(BlinkColor)
        };
        var paintMat = Lit(paint, 0.85f, 0.15f);
        var paintDark = Lit(paint * 0.72f, 0.7f, 0.1f);

        float bodyY = kind == 0 ? 0.16f : kind == 2 ? 0.20f : 0.10f;
        float bodyH = kind == 0 ? 0.62f : kind == 2 ? 0.72f : 0.56f;
        Part(root, "Body", PrimitiveType.Capsule, new Vector3(0f, bodyY, 0f),
            new Vector3(w, len * 0.5f, bodyH), paintMat, new Vector3(90f, 0f, 0f));
        Part(root, "Skirt", PrimitiveType.Capsule, new Vector3(0f, -0.10f, 0f),
            new Vector3(w * 0.96f, len * 0.5f - 0.12f, 0.34f), matDark, new Vector3(90f, 0f, 0f));
        // Capô arredondado.
        Part(root, "Hood", PrimitiveType.Sphere, new Vector3(0f, bodyY + bodyH * 0.5f - 0.10f, len * 0.5f - 0.78f),
            new Vector3(w * 0.92f, 0.30f, 1.15f), paintMat);

        float cabL = kind == 0 ? 1.85f : kind == 2 ? 3.15f : 2.35f;
        float cabH = kind == 0 ? 0.72f : kind == 2 ? 0.82f : 0.60f;
        float cabY = kind == 0 ? 0.72f : kind == 2 ? 0.86f : 0.56f;
        float cabZ = kind == 0 ? 0.78f : kind == 2 ? -0.22f : -0.18f;
        Part(root, "Glass", PrimitiveType.Capsule, new Vector3(0f, cabY, cabZ),
            new Vector3(w * 0.86f, cabL * 0.5f, cabH), matGlass, new Vector3(90f, 0f, 0f));
        Part(root, "Roof", PrimitiveType.Capsule, new Vector3(0f, cabY + cabH * 0.5f - 0.03f, cabZ),
            new Vector3(w * 0.80f, cabL * 0.5f - 0.12f, 0.17f), paintMat, new Vector3(90f, 0f, 0f));

        if (kind == 0) // caçamba da caminhonete
        {
            Part(root, "BedFloor", PrimitiveType.Cube, new Vector3(0f, 0.30f, -1.55f),
                new Vector3(w * 0.88f, 0.08f, 1.95f), matDark);
            for (int s = -1; s <= 1; s += 2)
            {
                Part(root, "BedWall", PrimitiveType.Cube, new Vector3(s * (w * 0.5f - 0.06f), 0.52f, -1.55f),
                    new Vector3(0.07f, 0.48f, 1.95f), paintMat);
                Part(root, "BedRail", PrimitiveType.Capsule, new Vector3(s * (w * 0.5f - 0.06f), 0.79f, -1.55f),
                    new Vector3(0.09f, 0.98f, 0.09f), matDark, new Vector3(90f, 0f, 0f));
            }
            Part(root, "Tailgate", PrimitiveType.Cube, new Vector3(0f, 0.52f, -len * 0.5f + 0.06f),
                new Vector3(w * 0.92f, 0.48f, 0.07f), paintMat);
            Part(root, "BedFront", PrimitiveType.Cube, new Vector3(0f, 0.52f, -0.58f),
                new Vector3(w * 0.92f, 0.48f, 0.07f), paintMat);
        }
        else if (kind == 1) // hatch: aerofólio + vidro traseiro inclinado
        {
            Part(root, "RearGlass", PrimitiveType.Sphere, new Vector3(0f, 0.60f, -1.52f),
                new Vector3(w * 0.80f, 0.50f, 0.72f), matGlass);
            Part(root, "Spoiler", PrimitiveType.Cube, new Vector3(0f, 0.95f, -1.74f),
                new Vector3(w * 0.78f, 0.06f, 0.34f), paintDark, new Vector3(-12f, 0f, 0f));
        }
        else if (kind == 2) // SUV: rack de teto + estribos
        {
            for (int s = -1; s <= 1; s += 2)
            {
                Part(root, "RoofRail", PrimitiveType.Capsule, new Vector3(s * w * 0.32f, cabY + cabH * 0.5f + 0.10f, cabZ),
                    new Vector3(0.07f, 1.35f, 0.07f), matChrome, new Vector3(90f, 0f, 0f));
                Part(root, "Step", PrimitiveType.Cube, new Vector3(s * (w * 0.5f + 0.02f), -0.20f, 0f),
                    new Vector3(0.17f, 0.07f, 2.2f), matDark);
            }
        }

        // Para-lamas sobre as rodas.
        for (int sx = -1; sx <= 1; sx += 2)
        for (int sz = -1; sz <= 1; sz += 2)
            Part(root, "Fender", PrimitiveType.Sphere,
                new Vector3(sx * (w * 0.5f - 0.07f), -0.02f, sz * wheelZ),
                new Vector3(0.30f, 0.24f, wheelR * 2.3f), paintDark);

        // Para-choques, grade e friso.
        Part(root, "BumperF", PrimitiveType.Capsule, new Vector3(0f, -0.02f, len * 0.5f - 0.02f),
            new Vector3(0.34f, w * 0.5f, 0.30f), paintDark, new Vector3(0f, 0f, 90f));
        Part(root, "BumperR", PrimitiveType.Capsule, new Vector3(0f, -0.02f, -len * 0.5f + 0.02f),
            new Vector3(0.34f, w * 0.5f, 0.30f), paintDark, new Vector3(0f, 0f, 90f));
        Part(root, "Grille", PrimitiveType.Sphere, new Vector3(0f, 0.18f, len * 0.5f + 0.01f),
            new Vector3(w * 0.55f, 0.34f, 0.12f), matDark);
        Part(root, "GrilleTrim", PrimitiveType.Cube, new Vector3(0f, 0.31f, len * 0.5f + 0.05f),
            new Vector3(w * 0.50f, 0.05f, 0.04f), matChrome);

        // Espelhos e maçanetas.
        for (int s = -1; s <= 1; s += 2)
        {
            Part(root, "Mirror", PrimitiveType.Sphere,
                new Vector3(s * (w * 0.5f + 0.11f), cabY + 0.10f, cabZ + cabL * 0.5f - 0.28f),
                new Vector3(0.09f, 0.17f, 0.24f), paintMat);
            Part(root, "HandleF", PrimitiveType.Cube, new Vector3(s * (w * 0.5f - 0.02f), 0.40f, 0.55f),
                new Vector3(0.03f, 0.035f, 0.22f), matChrome);
            if (kind != 0)
                Part(root, "HandleR", PrimitiveType.Cube, new Vector3(s * (w * 0.5f - 0.02f), 0.40f, -0.55f),
                    new Vector3(0.03f, 0.035f, 0.22f), matChrome);
        }

        // Faróis, lanternas e setas (materiais emissivos próprios).
        for (int s = -1; s <= 1; s += 2)
        {
            Part(root, "HeadHousing", PrimitiveType.Sphere, new Vector3(s * (w * 0.5f - 0.34f), 0.24f, len * 0.5f - 0.07f),
                new Vector3(0.36f, 0.25f, 0.10f), matDark);
            Part(root, "Headlight", PrimitiveType.Sphere, new Vector3(s * (w * 0.5f - 0.34f), 0.24f, len * 0.5f - 0.03f),
                new Vector3(0.30f, 0.19f, 0.12f), lm.head);
            Part(root, "Taillight", PrimitiveType.Sphere, new Vector3(s * (w * 0.5f - 0.36f), 0.30f, -len * 0.5f + 0.02f),
                new Vector3(0.34f, 0.15f, 0.10f), lm.tail);
            var blink = s < 0 ? lm.blinkL : lm.blinkR;
            Part(root, "BlinkF", PrimitiveType.Sphere, new Vector3(s * (w * 0.5f - 0.10f), 0.22f, len * 0.5f - 0.10f),
                new Vector3(0.13f, 0.13f, 0.09f), blink);
            Part(root, "BlinkR", PrimitiveType.Sphere, new Vector3(s * (w * 0.5f - 0.10f), 0.30f, -len * 0.5f + 0.08f),
                new Vector3(0.13f, 0.13f, 0.09f), blink);
        }

        // Pilares, linha de cintura e vincos de porta: quebram a cápsula de
        // vidro única (era o que mais entregava o visual genérico).
        for (int s = -1; s <= 1; s += 2)
        {
            float x = s * (w * 0.435f);
            Part(root, "PillarB", PrimitiveType.Cube, new Vector3(x, cabY + 0.04f, cabZ - cabL * 0.05f),
                new Vector3(0.05f, cabH * 0.92f, 0.10f), paintMat, new Vector3(0f, 0f, s * 7f));
            Part(root, "PillarA", PrimitiveType.Cube, new Vector3(x * 0.97f, cabY + 0.02f, cabZ + cabL * 0.40f),
                new Vector3(0.05f, cabH * 0.95f, 0.10f), paintMat, new Vector3(24f, 0f, s * 7f));
            if (kind != 0)
                Part(root, "PillarC", PrimitiveType.Cube, new Vector3(x * 0.97f, cabY + 0.02f, cabZ - cabL * 0.42f),
                    new Vector3(0.05f, cabH * 0.95f, 0.13f), paintMat, new Vector3(-20f, 0f, s * 7f));
            Part(root, "Beltline", PrimitiveType.Capsule, new Vector3(s * (w * 0.5f - 0.015f), cabY - cabH * 0.42f, cabZ),
                new Vector3(0.035f, cabL * 0.52f, 0.035f), matChrome, new Vector3(90f, 0f, 0f));
            Part(root, "DoorSeamF", PrimitiveType.Cube, new Vector3(s * (w * 0.5f - 0.01f), 0.22f, 0.98f),
                new Vector3(0.025f, 0.62f, 0.03f), paintDark);
            if (kind != 0)
                Part(root, "DoorSeamR", PrimitiveType.Cube, new Vector3(s * (w * 0.5f - 0.01f), 0.22f, -0.92f),
                    new Vector3(0.025f, 0.62f, 0.03f), paintDark);
            Part(root, "SideIndicator", PrimitiveType.Sphere, new Vector3(s * (w * 0.5f - 0.01f), 0.30f, wheelZ + 0.42f),
                new Vector3(0.04f, 0.07f, 0.16f), s < 0 ? lm.blinkL : lm.blinkR);
        }
        // Grade com filetes, DRL contínuo e barra de luz traseira.
        for (int i = 0; i < 3; i++)
            Part(root, "GrilleSlat" + i, PrimitiveType.Cube,
                new Vector3(0f, 0.10f + i * 0.09f, len * 0.5f + 0.045f),
                new Vector3(w * 0.46f, 0.028f, 0.03f), matChrome);
        Part(root, "DrlBar", PrimitiveType.Capsule, new Vector3(0f, 0.37f, len * 0.5f - 0.05f),
            new Vector3(0.045f, w * 0.36f, 0.045f), lm.head, new Vector3(0f, 0f, 90f));
        Part(root, "TailBar", PrimitiveType.Capsule, new Vector3(0f, 0.33f, -len * 0.5f + 0.01f),
            new Vector3(0.05f, w * 0.34f, 0.05f), lm.tail, new Vector3(0f, 0f, 90f));
        Part(root, "AntennaFin", PrimitiveType.Cube,
            new Vector3(0f, cabY + cabH * 0.5f + 0.10f, cabZ - cabL * 0.34f),
            new Vector3(0.035f, 0.13f, 0.30f), paintDark, new Vector3(-14f, 0f, 0f));
        Part(root, "FuelFlap", PrimitiveType.Cylinder, new Vector3(-(w * 0.5f - 0.01f), 0.34f, -wheelZ - 0.30f),
            new Vector3(0.17f, 0.015f, 0.17f), paintDark, new Vector3(0f, 0f, 90f));

        // Placa traseira + escapamento.
        Part(root, "Plate", PrimitiveType.Cube, new Vector3(0f, 0.04f, -len * 0.5f - 0.10f),
            new Vector3(0.52f, 0.15f, 0.03f), matPlate);
        AddText(root, "FRT-7K26", new Vector3(0f, 0.04f, -len * 0.5f - 0.125f),
            new Vector3(0f, 180f, 0f), 0.11f, new Color(0.10f, 0.12f, 0.35f));
        Part(root, "Exhaust", PrimitiveType.Cylinder, new Vector3(w * 0.5f - 0.35f, -0.24f, -len * 0.5f - 0.04f),
            new Vector3(0.09f, 0.22f, 0.09f), matChrome, new Vector3(90f, 0f, 0f));
        return lm;
    }

    LightMats BuildMotoVisual(Transform root, Color paint, out GameObject rider)
    {
        var lm = new LightMats
        {
            head = EmissiveMat(HeadColor),
            tail = EmissiveMat(TailColor),
            blinkL = EmissiveMat(BlinkColor),
            blinkR = EmissiveMat(BlinkColor)
        };
        var paintMat = Lit(paint, 0.85f, 0.15f);
        Part(root, "Tank", PrimitiveType.Capsule, new Vector3(0f, 0.42f, 0.18f),
            new Vector3(0.42f, 0.42f, 0.40f), paintMat, new Vector3(90f, 0f, 0f));
        Part(root, "Seat", PrimitiveType.Capsule, new Vector3(0f, 0.48f, -0.42f),
            new Vector3(0.34f, 0.48f, 0.18f), matDark, new Vector3(90f, 0f, 0f));
        Part(root, "TailCowl", PrimitiveType.Sphere, new Vector3(0f, 0.50f, -0.78f),
            new Vector3(0.36f, 0.26f, 0.55f), paintMat);
        Part(root, "Fairing", PrimitiveType.Sphere, new Vector3(0f, 0.48f, 0.72f),
            new Vector3(0.46f, 0.55f, 0.60f), paintMat);
        Part(root, "Windshield", PrimitiveType.Sphere, new Vector3(0f, 0.80f, 0.64f),
            new Vector3(0.40f, 0.55f, 0.10f), matGlass, new Vector3(-24f, 0f, 0f));
        Part(root, "Engine", PrimitiveType.Sphere, new Vector3(0f, -0.02f, 0.02f),
            new Vector3(0.44f, 0.48f, 0.70f), matDark);
        for (int s = -1; s <= 1; s += 2)
        {
            Part(root, "EngineCover", PrimitiveType.Sphere, new Vector3(s * 0.23f, -0.02f, 0.02f),
                new Vector3(0.06f, 0.30f, 0.30f), matChrome);
            Part(root, "Fork", PrimitiveType.Cylinder, new Vector3(s * 0.09f, 0.28f, 0.68f),
                new Vector3(0.055f, 0.62f, 0.055f), matChrome, new Vector3(18f, 0f, 0f));
            Part(root, "Grip", PrimitiveType.Capsule, new Vector3(s * 0.37f, 0.82f, 0.52f),
                new Vector3(0.09f, 0.10f, 0.09f), matDark, new Vector3(0f, 0f, 90f));
            Part(root, "MirrorStalk", PrimitiveType.Cylinder, new Vector3(s * 0.32f, 0.94f, 0.54f),
                new Vector3(0.025f, 0.12f, 0.025f), matDark, new Vector3(0f, 0f, s * -18f));
            Part(root, "Mirror", PrimitiveType.Sphere, new Vector3(s * 0.37f, 1.04f, 0.54f),
                new Vector3(0.16f, 0.11f, 0.04f), matDark);
            var blink = s < 0 ? lm.blinkL : lm.blinkR;
            Part(root, "BlinkF", PrimitiveType.Sphere, new Vector3(s * 0.25f, 0.50f, 0.92f),
                new Vector3(0.09f, 0.09f, 0.07f), blink);
            Part(root, "BlinkR", PrimitiveType.Sphere, new Vector3(s * 0.20f, 0.50f, -0.98f),
                new Vector3(0.09f, 0.09f, 0.07f), blink);
        }
        Part(root, "Handlebar", PrimitiveType.Cylinder, new Vector3(0f, 0.82f, 0.52f),
            new Vector3(0.05f, 0.34f, 0.05f), matDark, new Vector3(0f, 0f, 90f));
        Part(root, "HeadHousing", PrimitiveType.Sphere, new Vector3(0f, 0.52f, 0.94f),
            new Vector3(0.28f, 0.28f, 0.12f), matDark);
        Part(root, "Headlight", PrimitiveType.Sphere, new Vector3(0f, 0.52f, 0.99f),
            new Vector3(0.24f, 0.24f, 0.14f), lm.head);
        Part(root, "Taillight", PrimitiveType.Sphere, new Vector3(0f, 0.54f, -1.03f),
            new Vector3(0.20f, 0.10f, 0.07f), lm.tail);
        Part(root, "ExhaustPipe", PrimitiveType.Cylinder, new Vector3(0.24f, -0.14f, -0.42f),
            new Vector3(0.10f, 0.50f, 0.10f), matChrome, new Vector3(90f, 0f, 0f));
        Part(root, "Muffler", PrimitiveType.Capsule, new Vector3(0.26f, -0.08f, -0.80f),
            new Vector3(0.16f, 0.34f, 0.16f), matChrome, new Vector3(90f, 0f, 0f));
        Part(root, "FenderF", PrimitiveType.Sphere, new Vector3(0f, 0.34f, 0.68f),
            new Vector3(0.20f, 0.10f, 0.78f), paintMat);
        Part(root, "FenderR", PrimitiveType.Sphere, new Vector3(0f, 0.37f, -0.70f),
            new Vector3(0.22f, 0.10f, 0.72f), paintMat);
        for (int s = -1; s <= 1; s += 2)
        {
            Part(root, "Swingarm", PrimitiveType.Cube, new Vector3(s * 0.11f, -0.06f, -0.38f),
                new Vector3(0.055f, 0.11f, 0.78f), matDark, new Vector3(4f, 0f, 0f));
            Part(root, "RadiatorShroud", PrimitiveType.Sphere, new Vector3(s * 0.20f, 0.18f, 0.42f),
                new Vector3(0.10f, 0.42f, 0.52f), paintMat);
            Part(root, "Footpeg", PrimitiveType.Cube, new Vector3(s * 0.27f, 0.02f, -0.02f),
                new Vector3(0.16f, 0.035f, 0.07f), matChrome);
        }
        Part(root, "Chain", PrimitiveType.Cube, new Vector3(-0.13f, -0.02f, -0.36f),
            new Vector3(0.03f, 0.05f, 0.80f), matChrome);

        // Piloto simples, visível só ao dirigir (o jogador some como no carro).
        rider = new GameObject("Rider");
        rider.transform.SetParent(root, false);
        var jacket = Lit(new Color(0.08f, 0.42f, 0.48f), 0.4f);
        var pants = Lit(new Color(0.13f, 0.14f, 0.22f), 0.4f);
        Part(rider.transform, "Torso", PrimitiveType.Capsule, new Vector3(0f, 0.98f, -0.16f),
            new Vector3(0.46f, 0.42f, 0.34f), jacket, new Vector3(28f, 0f, 0f));
        Part(rider.transform, "Helmet", PrimitiveType.Sphere, new Vector3(0f, 1.42f, 0.10f),
            new Vector3(0.34f, 0.36f, 0.36f), Lit(new Color(0.92f, 0.92f, 0.95f), 0.7f));
        Part(rider.transform, "Visor", PrimitiveType.Sphere, new Vector3(0f, 1.44f, 0.25f),
            new Vector3(0.28f, 0.16f, 0.14f), matGlass);
        for (int s = -1; s <= 1; s += 2)
        {
            Part(rider.transform, "Arm", PrimitiveType.Capsule, new Vector3(s * 0.30f, 1.04f, 0.24f),
                new Vector3(0.13f, 0.34f, 0.13f), jacket, new Vector3(55f, 0f, s * -16f));
            Part(rider.transform, "Leg", PrimitiveType.Capsule, new Vector3(s * 0.25f, 0.52f, -0.04f),
                new Vector3(0.16f, 0.36f, 0.16f), pants, new Vector3(-38f, 0f, s * 8f));
            Part(rider.transform, "Boot", PrimitiveType.Cube, new Vector3(s * 0.26f, 0.16f, 0.10f),
                new Vector3(0.11f, 0.09f, 0.30f), matDark);
        }
        rider.SetActive(false);
        return lm;
    }

    // ---------- extras nos veículos existentes ----------

    // Faróis/lanternas/setas emissivos acoplados a um carro já existente.
    LightMats AttachLamps(Transform root, float x, float y, float zFront, float zRear)
    {
        var lm = new LightMats
        {
            head = EmissiveMat(HeadColor),
            tail = EmissiveMat(TailColor),
            blinkL = EmissiveMat(BlinkColor),
            blinkR = EmissiveMat(BlinkColor)
        };
        for (int s = -1; s <= 1; s += 2)
        {
            Part(root, "FV_Headlight", PrimitiveType.Sphere, new Vector3(s * x, y, zFront),
                new Vector3(0.28f, 0.18f, 0.11f), lm.head);
            Part(root, "FV_Taillight", PrimitiveType.Sphere, new Vector3(s * x, y + 0.06f, zRear),
                new Vector3(0.32f, 0.14f, 0.09f), lm.tail);
            var blink = s < 0 ? lm.blinkL : lm.blinkR;
            Part(root, "FV_BlinkF", PrimitiveType.Sphere, new Vector3(s * (x + 0.24f), y - 0.02f, zFront - 0.06f),
                new Vector3(0.12f, 0.12f, 0.08f), blink);
            Part(root, "FV_BlinkR", PrimitiveType.Sphere, new Vector3(s * (x + 0.24f), y + 0.06f, zRear + 0.05f),
                new Vector3(0.12f, 0.12f, 0.08f), blink);
        }
        return lm;
    }

    void AttachLightbar(Transform root, float y, float z, out Material red, out Material blue)
    {
        red = EmissiveMat(LampRed);
        blue = EmissiveMat(new Color(0.15f, 0.35f, 1f));
        Part(root, "LightbarBase", PrimitiveType.Cube, new Vector3(0f, y, z),
            new Vector3(1.20f, 0.09f, 0.44f), matDark);
        Part(root, "GiroflexRed", PrimitiveType.Capsule, new Vector3(-0.31f, y + 0.13f, z),
            new Vector3(0.24f, 0.28f, 0.32f), red, new Vector3(0f, 0f, 90f));
        Part(root, "GiroflexBlue", PrimitiveType.Capsule, new Vector3(0.31f, y + 0.13f, z),
            new Vector3(0.24f, 0.28f, 0.32f), blue, new Vector3(0f, 0f, 90f));
    }

    void BuildMainCarExtras()
    {
        if (!mainCar || mainLamps != null) return;
        mainLamps = AttachLamps(mainCar.transform, 0.66f, 0.32f, 2.42f, -2.42f);
        if (mainRb)
        {
            baseTorqueByRb[mainRb] = mainCar.motorTorque;
            var watcher = mainCar.gameObject.AddComponent<FrontierImpactWatcher>();
            watcher.mgr = this;
        }
    }

    void BuildTrafficExtras()
    {
        if (traffic.Count > 0) return;
        foreach (var car in FindObjectsByType<TrafficCar>(FindObjectsSortMode.None))
        {
            var lamps = AttachLamps(car.transform, 0.62f, 0.38f, 2.36f, -2.36f);
            traffic.Add(new TrafficRef { car = car, baseSpeed = car.speed, lamps = lamps });
        }
    }

    void BuildPoliceExtras()
    {
        if (policeTr) return;
        var police = FindFirstObjectByType<PoliceAI>();
        if (!police) return;
        policeTr = police.transform;
        policeLamps = AttachLamps(policeTr, 0.62f, 0.38f, 2.36f, -2.36f);
        AttachLightbar(policeTr, 1.22f, -0.20f, out policeRedMat, out policeBlueMat);
        var go = new GameObject("FV_PolicePoint");
        go.transform.SetParent(policeTr, false);
        go.transform.localPosition = new Vector3(0f, 1.55f, -0.20f);
        policePoint = go.AddComponent<Light>();
        policePoint.type = LightType.Point;
        policePoint.range = 16f;
        policePoint.intensity = 0f;
        policePoint.shadows = LightShadows.None;
        policePoint.enabled = false;
    }

    // ---------- semáforos ----------

    void BuildIntersections()
    {
        // Cruzamentos da avenida da orla com as ruas internas x=±23
        // (por onde o trânsito em arco realmente passa).
        BuildIntersection(new Vector3(23f, 0f, -30.2f), 0f,
            new Vector3(15.5f, 0f, -38.5f), -90f, new Vector3(30.5f, 0f, -21.9f), 90f);
        BuildIntersection(new Vector3(-23f, 0f, -30.2f), 10.25f,
            new Vector3(-30.5f, 0f, -38.5f), -90f, new Vector3(-15.5f, 0f, -21.9f), 90f);
    }

    void BuildIntersection(Vector3 center, float offset,
        Vector3 poleA, float yawA, Vector3 poleB, float yawB)
    {
        var inter = new Intersection { center = center, offset = offset };
        inter.poleMats.Add(BuildTrafficLightPole(poleA, yawA));
        inter.poleMats.Add(BuildTrafficLightPole(poleB, yawB));
        intersections.Add(inter);
    }

    Material[] BuildTrafficLightPole(Vector3 pos, float yaw)
    {
        var root = new GameObject("FV_TrafficLight");
        root.transform.position = pos;
        root.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        var poleMat = Lit(new Color(0.16f, 0.20f, 0.18f), 0.5f, 0.4f);
        Part(root.transform, "Base", PrimitiveType.Cylinder, new Vector3(0f, 0.25f, 0f),
            new Vector3(0.42f, 0.25f, 0.42f), poleMat);
        Part(root.transform, "Pole", PrimitiveType.Cylinder, new Vector3(0f, 2.1f, 0f),
            new Vector3(0.14f, 2.1f, 0.14f), poleMat);
        Part(root.transform, "Backplate", PrimitiveType.Cube, new Vector3(0f, 3.85f, -0.06f),
            new Vector3(0.54f, 1.52f, 0.06f), matDark);
        Part(root.transform, "Housing", PrimitiveType.Capsule, new Vector3(0f, 3.85f, 0f),
            new Vector3(0.44f, 0.66f, 0.32f), matDark);
        var mats = new[] { EmissiveMat(LampRed), EmissiveMat(LampYellow), EmissiveMat(LampGreen) };
        float[] ys = { 4.22f, 3.85f, 3.48f };
        for (int i = 0; i < 3; i++)
        {
            Part(root.transform, "Lamp" + i, PrimitiveType.Sphere, new Vector3(0f, ys[i], 0.15f),
                new Vector3(0.22f, 0.22f, 0.11f), mats[i]);
            Part(root.transform, "Visor" + i, PrimitiveType.Cube, new Vector3(0f, ys[i] + 0.14f, 0.20f),
                new Vector3(0.30f, 0.04f, 0.26f), matDark, new Vector3(18f, 0f, 0f));
        }
        // Colisor do poste (só ele; as partes visuais não têm).
        var col = root.AddComponent<CapsuleCollider>();
        col.radius = 0.16f; col.height = 4.2f; col.center = new Vector3(0f, 2.1f, 0f);
        return mats;
    }

    void UpdateTrafficLights()
    {
        const float cycle = 20.5f; // 9 verde + 2,5 amarelo + 9 vermelho
        foreach (var inter in intersections)
        {
            float phase = (Time.time + inter.offset) % cycle;
            int state = phase < 9f ? 0 : phase < 11.5f ? 1 : 2;
            if (state == inter.state) continue;
            inter.state = state;
            foreach (var mats in inter.poleMats)
            {
                SetEmission(mats[0], LampRed, state == 2 ? 3.6f : 0.07f);
                SetEmission(mats[1], LampYellow, state == 1 ? 3.6f : 0.07f);
                SetEmission(mats[2], LampGreen, state == 0 ? 3.6f : 0.07f);
            }
        }
    }

    // Aproximação honesta: carro de trânsito perto do cruzamento, indo na
    // direção dele e com sinal vermelho/amarelo, reduz a velocidade alvo
    // (campo público TrafficCar.speed) até parar antes do cruzamento.
    void UpdateTrafficBraking()
    {
        Vector3 focus = FocusPos();
        foreach (var t in traffic)
        {
            if (!t.car) continue;
            float factor = 1f;
            Vector3 pos = t.car.transform.position;
            Vector3 fwd = t.car.transform.forward;
            foreach (var inter in intersections)
            {
                if (inter.state == 0) continue;
                Vector3 to = inter.center - pos; to.y = 0f;
                float dist = to.magnitude;
                if (dist > 19f || dist < 4.5f) continue; // longe, ou já dentro do cruzamento
                if (Vector3.Dot(fwd, to.normalized) < 0.65f) continue;
                if (inter.state == 2)
                    factor = Mathf.Min(factor, Mathf.Clamp01((dist - 8.5f) / 9f)); // para antes da faixa
                else if (dist > 12f)
                    factor = Mathf.Min(factor, 0.45f); // amarelo: reduz se ainda dá tempo
            }
            // Não atravessa o carro da frente (mesma faixa em arco): mantém
            // distância em vez de sobrepor quando o da frente freia no sinal.
            foreach (var other in traffic)
            {
                if (other == t || !other.car) continue;
                Vector3 to = other.car.transform.position - pos; to.y = 0f;
                float dist = to.magnitude;
                if (dist > 13f || dist < 0.01f) continue;
                if (Vector3.Dot(fwd, to.normalized) < 0.82f) continue;
                factor = Mathf.Min(factor, Mathf.Clamp01((dist - 6.0f) / 6f));
            }
            // Reduz cedo p/ o jogador à frente (o TrafficCar só para seco a
            // 9 m; aqui a aproximação já vem freando).
            Vector3 toFocus = focus - pos; toFocus.y = 0f;
            float focusDist = toFocus.magnitude;
            if (focusDist < 16f && focusDist > 0.01f &&
                Vector3.Dot(fwd, toFocus.normalized) > 0.75f)
                factor = Mathf.Min(factor, Mathf.Clamp01((focusDist - 7f) / 8f));
            // Velocidade muda com inércia (freia/acelera), não em degrau.
            float rate = factor < t.slowFactor ? 0.85f : 0.40f;
            t.slowFactor = Mathf.MoveTowards(t.slowFactor, factor, rate * Time.deltaTime);
            t.car.speed = t.baseSpeed * t.slowFactor;
        }
    }

    // ---------- helicóptero policial ----------

    void BuildHeli()
    {
        heli = new GameObject("FV_PoliceHeli");
        var white = Lit(new Color(0.94f, 0.95f, 0.97f), 0.65f, 0.1f);
        Part(heli.transform, "Body", PrimitiveType.Capsule, Vector3.zero,
            new Vector3(1.7f, 2.6f, 1.6f), white, new Vector3(90f, 0f, 0f));
        Part(heli.transform, "Stripe", PrimitiveType.Capsule, new Vector3(0f, -0.28f, -0.2f),
            new Vector3(1.76f, 2.1f, 0.85f), matBlue, new Vector3(90f, 0f, 0f));
        Part(heli.transform, "Glass", PrimitiveType.Sphere, new Vector3(0f, -0.02f, 1.55f),
            new Vector3(1.45f, 1.25f, 1.5f), matGlass);
        Part(heli.transform, "TailBoom", PrimitiveType.Cylinder, new Vector3(0f, 0.28f, -3.6f),
            new Vector3(0.34f, 2.7f, 0.34f), white, new Vector3(90f, 0f, 0f));
        Part(heli.transform, "TailFin", PrimitiveType.Cube, new Vector3(0f, 0.72f, -6.1f),
            new Vector3(0.08f, 1.05f, 0.72f), matBlue);
        Part(heli.transform, "TailStripe", PrimitiveType.Cube, new Vector3(0f, 0.28f, -5.2f),
            new Vector3(0.40f, 0.42f, 0.9f), matBlue);
        AddText(heli.transform, "POLICIA", new Vector3(0.88f, 0.18f, 0.1f),
            new Vector3(0f, 90f, 0f), 0.42f, new Color(0.05f, 0.12f, 0.48f));
        AddText(heli.transform, "POLICIA", new Vector3(-0.88f, 0.18f, 0.1f),
            new Vector3(0f, -90f, 0f), 0.42f, new Color(0.05f, 0.12f, 0.48f));

        // Rotor principal: pás + disco translúcido de movimento.
        Part(heli.transform, "Mast", PrimitiveType.Cylinder, new Vector3(0f, 0.95f, 0f),
            new Vector3(0.16f, 0.30f, 0.16f), matDark);
        var rotor = new GameObject("MainRotor");
        rotor.transform.SetParent(heli.transform, false);
        rotor.transform.localPosition = new Vector3(0f, 1.22f, 0f);
        heliRotor = rotor.transform;
        Part(heliRotor, "BladeA", PrimitiveType.Cube, Vector3.zero,
            new Vector3(11f, 0.05f, 0.42f), matDark);
        Part(heliRotor, "BladeB", PrimitiveType.Cube, Vector3.zero,
            new Vector3(0.42f, 0.05f, 11f), matDark);
        var disc = Part(heliRotor, "RotorDisc", PrimitiveType.Cylinder, Vector3.zero,
            new Vector3(11f, 0.015f, 11f), TransparentMat(new Color(0.2f, 0.2f, 0.22f, 0.13f)));
        var discR = disc.GetComponent<MeshRenderer>();
        discR.shadowCastingMode = ShadowCastingMode.Off;
        discR.receiveShadows = false;

        var tailRotor = new GameObject("TailRotor");
        tailRotor.transform.SetParent(heli.transform, false);
        tailRotor.transform.localPosition = new Vector3(0.20f, 0.72f, -6.1f);
        heliTailRotor = tailRotor.transform;
        Part(heliTailRotor, "TailBladeA", PrimitiveType.Cube, Vector3.zero,
            new Vector3(0.04f, 1.6f, 0.18f), matDark);
        Part(heliTailRotor, "TailBladeB", PrimitiveType.Cube, Vector3.zero,
            new Vector3(0.04f, 0.18f, 1.6f), matDark);

        // Patins.
        for (int s = -1; s <= 1; s += 2)
        {
            Part(heli.transform, "Skid", PrimitiveType.Cylinder, new Vector3(s * 0.88f, -1.30f, 0.3f),
                new Vector3(0.09f, 1.9f, 0.09f), matDark, new Vector3(90f, 0f, 0f));
            Part(heli.transform, "StrutF", PrimitiveType.Cylinder, new Vector3(s * 0.78f, -0.95f, 1.15f),
                new Vector3(0.06f, 0.42f, 0.06f), matDark, new Vector3(0f, 0f, s * 22f));
            Part(heli.transform, "StrutR", PrimitiveType.Cylinder, new Vector3(s * 0.78f, -0.95f, -0.65f),
                new Vector3(0.06f, 0.42f, 0.06f), matDark, new Vector3(0f, 0f, s * 22f));
        }

        // Luzes de navegação piscantes (só emissivo).
        heliRedMat = EmissiveMat(LampRed);
        heliBlueMat = EmissiveMat(new Color(0.15f, 0.35f, 1f));
        Part(heli.transform, "BeaconRed", PrimitiveType.Sphere, new Vector3(-0.88f, 0.45f, -0.4f),
            new Vector3(0.18f, 0.18f, 0.18f), heliRedMat);
        Part(heli.transform, "BeaconBlue", PrimitiveType.Sphere, new Vector3(0.88f, 0.45f, -0.4f),
            new Vector3(0.18f, 0.18f, 0.18f), heliBlueMat);
        Part(heli.transform, "SpotHousing", PrimitiveType.Sphere, new Vector3(0f, -0.85f, 1.15f),
            new Vector3(0.42f, 0.42f, 0.42f), matDark);

        // Holofote: 1 SpotLight real + cone translúcido até o jogador.
        var spotGo = new GameObject("FV_HeliSpot");
        heliSpot = spotGo.AddComponent<Light>();
        heliSpot.type = LightType.Spot;
        heliSpot.spotAngle = 20f;
        heliSpot.range = 75f;
        heliSpot.color = new Color(1f, 0.96f, 0.85f);
        heliSpot.shadows = LightShadows.None;
        heliSpot.enabled = false;

        var coneGo = new GameObject("FV_HeliCone");
        var mf = coneGo.AddComponent<MeshFilter>();
        mf.sharedMesh = ConeMesh(-1f, 0f);
        var mr = coneGo.AddComponent<MeshRenderer>();
        mr.sharedMaterial = TransparentMat(new Color(1f, 0.95f, 0.75f, 0.10f));
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        heliCone = coneGo.transform;
        heliCone.gameObject.SetActive(false);

        heli.SetActive(false);
    }

    void UpdateHeli(float dt)
    {
        int wanted = g ? g.wanted : 0;
        Vector3 focus = FocusPos();

        if (!heliActive && wanted >= 3)
        {
            heliActive = true;
            heliFleeTimer = 0f;
            heli.transform.position = focus + new Vector3(58f, 44f, 58f); // chega voando, não nasce em cima
            heli.SetActive(true);
            heliCone.gameObject.SetActive(true);
            heliSpot.enabled = true;
        }
        if (!heliActive) return;

        if (wanted < 3)
        {
            // Despistou: sobe e some.
            heliFleeTimer += dt;
            Vector3 away = heli.transform.position - focus; away.y = 0f;
            if (away.sqrMagnitude < 0.1f) away = Vector3.forward;
            heli.transform.position += (away.normalized * 16f + Vector3.up * 9f) * dt;
            if (heliFleeTimer > 3.5f)
            {
                heliActive = false;
                heli.SetActive(false);
                heliCone.gameObject.SetActive(false);
                heliSpot.enabled = false;
                return;
            }
        }
        else
        {
            // Órbita lenta sobre o jogador, com balanço.
            float a = Time.time * 0.22f;
            Vector3 desired = focus + new Vector3(Mathf.Sin(a) * 16f,
                27f + Mathf.Sin(Time.time * 0.9f) * 1.3f, Mathf.Cos(a) * 16f);
            heli.transform.position += (desired - heli.transform.position) *
                (1f - Mathf.Exp(-1.15f * dt));
            Vector3 look = focus - heli.transform.position; look.y = 0f;
            if (look.sqrMagnitude > 0.1f)
            {
                var targetRot = Quaternion.LookRotation(look.normalized) *
                    Quaternion.Euler(7f, 0f, Mathf.Sin(a) * 11f);
                heli.transform.rotation = Quaternion.Slerp(
                    heli.transform.rotation, targetRot, 2.2f * dt);
            }
        }

        heliRotor.Rotate(0f, 1500f * dt, 0f, Space.Self);
        heliTailRotor.Rotate(2200f * dt, 0f, 0f, Space.Self);
        bool redOn = (Time.time * 2.6f) % 1f < 0.5f;
        SetEmission(heliRedMat, LampRed, redOn ? 5f : 0.15f);
        SetEmission(heliBlueMat, new Color(0.15f, 0.35f, 1f), redOn ? 0.15f : 5f);

        // Holofote apontado ao jogador (cone + luz real).
        Vector3 belly = heli.transform.position + heli.transform.TransformVector(new Vector3(0f, -0.85f, 1.15f));
        Vector3 toFocus = (focus + Vector3.up * 0.4f) - belly;
        float dist = toFocus.magnitude;
        heliSpot.transform.position = belly;
        heliSpot.transform.rotation = Quaternion.LookRotation(toFocus.normalized);
        heliSpot.intensity = Mathf.Lerp(450f, 1700f, nightFactor);
        heliCone.position = belly;
        heliCone.rotation = Quaternion.FromToRotation(Vector3.down, toFocus.normalized);
        heliCone.localScale = new Vector3(6.5f, dist, 6.5f);
    }

    // ---------- bloqueio viário ----------

    void BuildRoadblock()
    {
        roadblock = new GameObject("FV_Roadblock");
        BuildPoliceVisualCar(roadblock.transform, new Vector3(-3.6f, 0.64f, 0f), 74f);
        BuildPoliceVisualCar(roadblock.transform, new Vector3(3.6f, 0.64f, 0.4f), 106f);
        for (int i = 0; i < 7; i++)
            BuildCone(roadblock.transform, new Vector3(-6f + i * 2f, 0f, -4.6f));
        for (int i = 0; i < 4; i++)
            BuildCone(roadblock.transform, new Vector3(-4.5f + i * 3f, 0f, 3.6f));
        roadblock.SetActive(false);
    }

    void BuildPoliceVisualCar(Transform parent, Vector3 localPos, float yaw)
    {
        var root = new GameObject("FV_BlockCar");
        root.transform.SetParent(parent, false);
        root.transform.localPosition = localPos;
        root.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        blockLamps.Add(BuildCarVisual(root.transform, 2, 1.9f, 4.7f, 0.34f, 1.55f,
            new Color(0.94f, 0.95f, 0.97f)));
        // Faixa azul da viatura + letreiro + giroflex.
        Part(root.transform, "Stripe", PrimitiveType.Capsule, new Vector3(0f, 0.10f, 0f),
            new Vector3(1.94f, 2.05f, 0.36f), matBlue, new Vector3(90f, 0f, 0f));
        AddText(root.transform, "POLICIA", new Vector3(0.99f, 0.48f, 0f),
            new Vector3(0f, 90f, 0f), 0.30f, new Color(0.05f, 0.12f, 0.48f));
        AddText(root.transform, "POLICIA", new Vector3(-0.99f, 0.48f, 0f),
            new Vector3(0f, -90f, 0f), 0.30f, new Color(0.05f, 0.12f, 0.48f));
        AttachLightbar(root.transform, 1.34f, -0.22f, out var red, out var blue);
        blockLightMats.Add(new[] { red, blue });
        for (int sx = -1; sx <= 1; sx += 2)
        for (int sz = -1; sz <= 1; sz += 2)
        {
            var holder = new GameObject("WheelMesh");
            holder.transform.SetParent(root.transform, false);
            holder.transform.localPosition = new Vector3(sx * 0.82f, -0.30f, sz * 1.55f);
            BuildWheelVisual(holder.transform, 0.34f, 0.26f);
        }
        var col = root.AddComponent<BoxCollider>();
        col.size = new Vector3(1.9f, 1.15f, 4.7f);
        col.center = new Vector3(0f, 0.10f, 0f);
    }

    void BuildCone(Transform parent, Vector3 localPos)
    {
        var root = new GameObject("FV_Cone");
        root.transform.SetParent(parent, false);
        root.transform.localPosition = localPos;
        var mf = root.AddComponent<MeshFilter>();
        mf.sharedMesh = ConeMesh(0f, 1f, 18);
        var mr = root.AddComponent<MeshRenderer>();
        mr.sharedMaterial = matCone;
        root.transform.localScale = new Vector3(0.30f, 0.72f, 0.30f);
        // Faixa refletiva e base (filhos compensam a escala do pai).
        Part(root.transform, "Band", PrimitiveType.Cylinder, new Vector3(0f, 0.52f, 0f),
            new Vector3(1.05f, 0.14f, 1.05f), matPlate);
        Part(root.transform, "Base", PrimitiveType.Cube, new Vector3(0f, 0.03f, 0f),
            new Vector3(1.8f, 0.07f, 1.8f), matCone);
        // Sem colisor: cone é plástico — antes era um bloco estático que
        // parava o carro e causava dano de parede. Visual apenas.
    }

    void UpdateRoadblock()
    {
        int wanted = g ? g.wanted : 0;
        if (wanted >= 4 && prevWanted < 4)
            blockGraceUntil = Time.time + 7f; // respiro ao atingir 4 estrelas
        prevWanted = wanted;
        if (wanted < 4 || !DrivingAny()) // bloqueio é p/ veículo, não pedestre
        {
            if (blockActive) { blockActive = false; roadblock.SetActive(false); }
            return;
        }
        // Giroflex das viaturas do bloqueio.
        bool redOn = (Time.time * 3f) % 1f < 0.5f;
        foreach (var pair in blockLightMats)
        {
            SetEmission(pair[0], LampRed, redOn ? 5f : 0.15f);
            SetEmission(pair[1], new Color(0.15f, 0.35f, 1f), redOn ? 0.15f : 5f);
        }

        Vector3 focus = FocusPos();
        bool passed = blockActive &&
            Vector3.Dot(focus - roadblock.transform.position, blockForward) > 14f;
        bool far = blockActive &&
            Vector3.Distance(focus, roadblock.transform.position) > 80f;
        if ((!blockActive || passed || far) && Time.time >= blockNextCheck &&
            Time.time >= blockGraceUntil)
            TryDeployBlock(focus);
    }

    void TryDeployBlock(Vector3 focus)
    {
        Vector3 heading = FocusForward(); heading.y = 0f;
        var rb = ActiveRb();
        if (rb && rb.linearVelocity.magnitude > 6f)
        {
            heading = rb.linearVelocity; heading.y = 0f;
        }
        if (heading.sqrMagnitude < 0.01f) heading = Vector3.forward;
        heading.Normalize();

        // Distância escala com a velocidade: sempre >= ~2,2 s de reação
        // (antes 42 m fixos = 1 s a 150 km/h, impossível de desviar).
        float speed = rb ? rb.linearVelocity.magnitude : 0f;
        float baseDist = Mathf.Clamp(40f + speed * 1.7f, 44f, 108f);
        float[] dists = { baseDist, baseDist * 0.82f, baseDist * 1.22f };
        float[] rots = { 0f, 25f, -25f, 50f, -50f };
        foreach (float dist in dists)
        foreach (float rot in rots)
        {
            Vector3 dir = Quaternion.Euler(0f, rot, 0f) * heading;
            Vector3 pos = focus + dir * dist;
            pos.y = 0f;
            // Não monta dentro de prédio/árvore: esfera livre acima do chão.
            if (Physics.CheckSphere(pos + Vector3.up * 3.4f, 3.0f, ~0,
                    QueryTriggerInteraction.Ignore))
                continue;
            roadblock.transform.position = pos;
            roadblock.transform.rotation = Quaternion.LookRotation(dir);
            blockForward = dir;
            roadblock.SetActive(true);
            blockActive = true;
            blockNextCheck = Time.time + 14f; // não remonta toda hora
            Debug.Log("FRONTIER_ROADBLOCK pos=" + pos);
            return;
        }
        blockNextCheck = Time.time + 4f; // sem lugar livre: tenta de novo logo
    }

    // ---------- faróis reais / fumaça / buzina / prompt ----------

    void BuildSpotlights()
    {
        spotL = MakeSpot("FV_HeadSpotL");
        spotR = MakeSpot("FV_HeadSpotR");
    }

    Light MakeSpot(string name)
    {
        var go = new GameObject(name);
        var light = go.AddComponent<Light>();
        light.type = LightType.Spot;
        light.spotAngle = 44f;
        light.innerSpotAngle = 26f;
        light.range = 42f;
        light.color = new Color(1f, 0.93f, 0.78f);
        light.intensity = 0f;
        light.shadows = LightShadows.None;
        light.enabled = false;
        return light;
    }

    // Os 2 SpotLights reais acompanham o veículo do jogador (principal/frota).
    void AttachSpotlights(Transform vehicle, float frontZ, float x)
    {
        if (!spotL || !spotR) return;
        if (!vehicle) { spotL.enabled = spotR.enabled = false; return; }
        spotL.transform.SetParent(vehicle, false);
        spotL.transform.localPosition = new Vector3(-x, 0.45f, frontZ - 0.1f);
        spotL.transform.localRotation = Quaternion.Euler(6f, 0f, 0f);
        spotR.transform.SetParent(vehicle, false);
        spotR.transform.localPosition = new Vector3(x, 0.45f, frontZ - 0.1f);
        spotR.transform.localRotation = Quaternion.Euler(6f, 0f, 0f);
    }

    void BuildSmoke()
    {
        smokeGo = new GameObject("FV_DamageSmoke");
        smoke = smokeGo.AddComponent<ParticleSystem>();
        var main = smoke.main;
        main.loop = true;
        main.startLifetime = 1.5f;
        main.startSpeed = 1.7f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.45f, 1.15f);
        main.startColor = new Color(0.7f, 0.7f, 0.73f, 0.55f);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 240;
        var emission = smoke.emission;
        emission.rateOverTime = 0f;
        var shape = smoke.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 17f;
        shape.radius = 0.18f;
        var col = smoke.colorOverLifetime;
        col.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0.85f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = new ParticleSystem.MinMaxGradient(grad);
        var sol = smoke.sizeOverLifetime;
        sol.enabled = true;
        sol.size = new ParticleSystem.MinMaxCurve(1f,
            AnimationCurve.Linear(0f, 0.55f, 1f, 1.9f));

        // Textura radial suave gerada por código.
        var tex = new Texture2D(64, 64, TextureFormat.RGBA32, false);
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
        {
            float dx = (x - 31.5f) / 31.5f, dy = (y - 31.5f) / 31.5f;
            float r = Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy));
            tex.SetPixel(x, y, new Color(1f, 1f, 1f, (1f - r) * (1f - r)));
        }
        tex.Apply();
        var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (!sh) sh = Shader.Find("Sprites/Default");
        var mat = new Material(sh);
        mat.SetTexture("_BaseMap", tex);
        mat.SetTexture("_MainTex", tex);
        mat.SetFloat("_Surface", 1f);
        mat.SetFloat("_Blend", 0f);
        mat.SetFloat("_ZWrite", 0f);
        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.renderQueue = 3000;
        var renderer = smoke.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = mat;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        smoke.Play();
    }

    void AttachSmoke(Transform vehicle, float frontZ, bool moto)
    {
        if (!smokeGo || !vehicle) return;
        smokeGo.transform.SetParent(vehicle, false);
        smokeGo.transform.localPosition = moto
            ? new Vector3(0f, 0.45f, 0.45f)
            : new Vector3(0f, 0.60f, frontZ - 0.75f);
        smokeGo.transform.localRotation = Quaternion.Euler(-16f, 0f, 0f);
    }

    void BuildHorn()
    {
        // Buzina bitonal gerada (392 + 494 Hz, loop de 1 s sem clique).
        const int rate = 44100;
        var samples = new float[rate];
        for (int i = 0; i < rate; i++)
        {
            float t = i / (float)rate;
            float s = Mathf.Sin(2f * Mathf.PI * 392f * t)
                    + 0.85f * Mathf.Sin(2f * Mathf.PI * 494f * t)
                    + 0.25f * Mathf.Sin(2f * Mathf.PI * 1176f * t);
            samples[i] = s * 0.22f;
        }
        var clip = AudioClip.Create("FV_Horn", rate, 1, rate, false);
        clip.SetData(samples, 0);
        hornSrc = gameObject.AddComponent<AudioSource>();
        hornSrc.clip = clip;
        hornSrc.loop = true;
        hornSrc.volume = 0.55f;
        hornSrc.spatialBlend = 0f;
        hornSrc.playOnAwake = false;
    }

    void BuildPrompt()
    {
        var canvasGo = new GameObject("FrontierVehiclesCanvas");
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 40;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        // Raycaster só p/ o botão de freio de mão; prompt/velocímetro têm
        // raycastTarget=false e nunca bloqueiam toque/clique.
        canvasGo.AddComponent<GraphicRaycaster>();

        var textGo = new GameObject("Prompt");
        textGo.transform.SetParent(canvasGo.transform, false);
        prompt = textGo.AddComponent<Text>();
        prompt.font = uiFont;
        prompt.fontSize = 34;
        prompt.alignment = TextAnchor.MiddleCenter;
        prompt.color = Color.white;
        prompt.raycastTarget = false;
        var rect = prompt.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 148f);
        rect.sizeDelta = new Vector2(1150f, 92f);
        var shadow = textGo.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.75f);
        shadow.effectDistance = new Vector2(2f, -2f);
        prompt.text = "";

        // Velocímetro com marcha (D/R/N): a ré é limitada e o mostrador do
        // HUD só mostra módulo — aqui o sentido fica explícito.
        var speedoGo = new GameObject("Speedo");
        speedoGo.transform.SetParent(canvasGo.transform, false);
        speedo = speedoGo.AddComponent<Text>();
        speedo.font = uiFont;
        speedo.fontSize = 40;
        speedo.fontStyle = FontStyle.Bold;
        speedo.alignment = TextAnchor.MiddleCenter;
        speedo.color = Color.white;
        speedo.raycastTarget = false;
        var srect = speedo.rectTransform;
        srect.anchorMin = srect.anchorMax = new Vector2(0.5f, 0f);
        srect.pivot = new Vector2(0.5f, 0f);
        srect.anchoredPosition = new Vector2(0f, 58f);
        srect.sizeDelta = new Vector2(620f, 56f);
        var sshadow = speedoGo.AddComponent<Shadow>();
        sshadow.effectColor = new Color(0f, 0f, 0f, 0.75f);
        sshadow.effectDistance = new Vector2(2f, -2f);
        speedo.text = "";

        // Botão touch de freio de mão (não existia: só Espaço no teclado).
        // Fica acima dos botões de direção do TouchControls (110/240, 430).
        handbrakeBtn = new GameObject("HandbrakeBtn");
        handbrakeBtn.transform.SetParent(canvasGo.transform, false);
        var hbImg = handbrakeBtn.AddComponent<Image>();
        hbImg.color = new Color(0.55f, 0.10f, 0.08f, 0.45f);
        var hbRect = handbrakeBtn.GetComponent<RectTransform>();
        hbRect.anchorMin = hbRect.anchorMax = new Vector2(0f, 0f);
        hbRect.anchoredPosition = new Vector2(175f, 585f);
        hbRect.sizeDelta = new Vector2(190f, 92f);
        var hbTextGo = new GameObject("T");
        hbTextGo.transform.SetParent(handbrakeBtn.transform, false);
        var hbText = hbTextGo.AddComponent<Text>();
        hbText.font = uiFont;
        hbText.fontSize = 30;
        hbText.fontStyle = FontStyle.Bold;
        hbText.alignment = TextAnchor.MiddleCenter;
        hbText.color = Color.white;
        hbText.raycastTarget = false;
        hbText.text = "FREIO DE MÃO";
        var hbTextRect = hbText.rectTransform;
        hbTextRect.anchorMin = Vector2.zero; hbTextRect.anchorMax = Vector2.one;
        hbTextRect.offsetMin = hbTextRect.offsetMax = Vector2.zero;
        var trig = handbrakeBtn.AddComponent<EventTrigger>();
        AddTrigger(trig, EventTriggerType.PointerDown, () => TouchInput.Handbrake = true);
        AddTrigger(trig, EventTriggerType.PointerUp, () => TouchInput.Handbrake = false);
        AddTrigger(trig, EventTriggerType.PointerExit, () => TouchInput.Handbrake = false);
        handbrakeBtn.SetActive(false);
    }

    void AddTrigger(EventTrigger trig, EventTriggerType type, System.Action act)
    {
        var e = new EventTrigger.Entry { eventID = type };
        e.callback.AddListener(_ => act());
        trig.triggers.Add(e);
    }

    void UpdateSpeedo(float dt)
    {
        if (!speedo) return;
        speedoTimer -= dt;
        if (speedoTimer > 0f) return;
        speedoTimer = 0.1f;
        var ctl = ActiveCtl();
        string text = "";
        if (ctl)
        {
            float fwd = ctl.ForwardSpeedKmh;
            string gear = fwd > 1.8f ? "D" : fwd < -1.8f ? "R" : "N";
            text = Mathf.RoundToInt(Mathf.Abs(fwd)) + " km/h  " + gear +
                   (ctl.HandbrakeOn ? "  •  FREIO DE MÃO" : "");
        }
        if (text != speedoText) { speedoText = text; speedo.text = text; }
    }

    void SetPrompt(string text)
    {
        if (!prompt || text == promptText) return;
        promptText = text;
        prompt.text = text;
    }

    void UpdatePrompt()
    {
        string blinkerText = "";
        bool phase = (Time.time * 1.7f) % 1f < 0.55f;
        if (DrivingAny() && phase)
        {
            if (blinker == -1) blinkerText = "<<< SETA";
            else if (blinker == 1) blinkerText = "SETA >>>";
            else if (blinker == 2) blinkerText = "<<< ALERTA >>>";
        }

        if (driving != null)
        {
            if (Time.time <= exitArmedUntil)
                SetPrompt("Em movimento! E de novo p/ pular do veículo");
            else if (hintTimer > 0f)
                SetPrompt((blinkerText.Length > 0 ? blinkerText + "\n" : "") +
                    driving.displayName + "  •  E sair  •  Espaço freio de mão  •  Z/C setas  •  H buzina");
            else if (repairing)
                SetPrompt("Posto da orla: reparando o veículo...");
            else if (repairHint)
                SetPrompt("Posto da orla: pare junto à bomba p/ reparar");
            else
                SetPrompt(blinkerText);
            return;
        }
        if (MainDriving())
        {
            if (enter && enter.ExitArmed)
                SetPrompt("Em movimento! E de novo p/ pular do carro");
            else if (hintTimer > 0f)
                SetPrompt((blinkerText.Length > 0 ? blinkerText + "\n" : "") +
                    "E sair  •  Espaço freio de mão  •  Z/C setas  •  H buzina");
            else if (repairing)
                SetPrompt("Posto da orla: reparando o veículo...");
            else if (repairHint)
                SetPrompt("Posto da orla: pare junto à bomba p/ reparar");
            else
                SetPrompt(blinkerText);
            return;
        }
        if (!pc || !pc.gameObject.activeInHierarchy || !pc.controlEnabled)
        { SetPrompt(""); return; }
        var near = NearestVehicle(out float dist);
        float distMain = mainCar
            ? Vector3.Distance(pc.transform.position, mainCar.transform.position)
            : float.MaxValue;
        if (near != null && dist < 3.6f && dist <= distMain)
            SetPrompt(near.rb.linearVelocity.magnitude < 3.5f
                ? "E / AÇÃO — Entrar: " + near.displayName
                : near.displayName + " em movimento — espere parar");
        else if (distMain < 3.6f)
            SetPrompt("E / AÇÃO — Entrar no carro");
        else
            SetPrompt("");
    }

    // ================= entrar / sair =================

    FleetVehicle NearestVehicle(out float bestDist)
    {
        FleetVehicle best = null;
        bestDist = float.MaxValue;
        if (!pc) return null;
        foreach (var v in fleet)
        {
            float d = Vector3.Distance(pc.transform.position, v.go.transform.position);
            if (d < bestDist) { bestDist = d; best = v; }
        }
        return best;
    }

    void UpdateInput()
    {
        bool actKey = Input.GetKeyDown(KeyCode.E);
        bool actTouch = TouchInput.ActionPressed;

        if (driving != null)
        {
            // EnterExitCar está desativado: consumimos E/Ação aqui.
            TouchInput.ActionPressed = false;
            if (actKey || actTouch)
            {
                float speed = driving.rb.linearVelocity.magnitude;
                if (speed <= 7f || Time.time <= exitArmedUntil) ExitVehicle();
                else exitArmedUntil = Time.time + 1.2f; // 2º E pula em movimento
                return;
            }
        }
        else if (!MainDriving() && pc && pc.gameObject.activeInHierarchy && pc.controlEnabled)
        {
            var near = NearestVehicle(out float dist);
            float distMain = mainCar
                ? Vector3.Distance(pc.transform.position, mainCar.transform.position)
                : float.MaxValue;
            // Só entra se estiver perto e mais perto da frota que do carro
            // principal (que continua sendo do EnterExitCar).
            if (near != null && dist < 3.6f && dist < distMain &&
                near.rb.linearVelocity.magnitude < 3.5f &&
                Time.time >= enterCooldown && (actKey || actTouch))
            {
                TouchInput.ActionPressed = false;
                EnterVehicle(near);
                return;
            }
        }

        if (!DrivingAny()) return;

        // Setas Z/C e alerta X (E é entrar/sair, por isso não é seta).
        if (Input.GetKeyDown(KeyCode.Z)) blinker = blinker == -1 ? 0 : -1;
        if (Input.GetKeyDown(KeyCode.C)) blinker = blinker == 1 ? 0 : 1;
        if (Input.GetKeyDown(KeyCode.X)) blinker = blinker == 2 ? 0 : 2;
        if (blinker == 0) DimBlinkers(ActiveLamps());

        // Buzina H enquanto segura.
        if (hornSrc)
        {
            if (Input.GetKey(KeyCode.H)) { if (!hornSrc.isPlaying) hornSrc.Play(); }
            else if (hornSrc.isPlaying) hornSrc.Stop();
        }
    }

    void DimBlinkers(LightMats lamps)
    {
        if (lamps == null) return;
        SetEmission(lamps.blinkL, BlinkColor, 0.12f);
        SetEmission(lamps.blinkR, BlinkColor, 0.12f);
    }

    void EnterVehicle(FleetVehicle v)
    {
        driving = v;
        exitArmedUntil = -1f;
        if (pendingPark == v) pendingPark = null;
        v.rb.isKinematic = false;
        v.rb.WakeUp();
        v.ctl.playerDriving = true;
        pc.controlEnabled = false;
        pc.gameObject.SetActive(false);
        rig.target = v.go.transform;
        rig.distance = v.camDist;
        if (hud) { hud.inCar = true; hud.carBody = v.rb; }
        if (enter) enter.enabled = false; // ver contrato de coexistência no topo
        originalFocus = g.player;
        g.player = v.go.transform; // polícia/trânsito/minimapa seguem o veículo
        AttachSpotlights(v.go.transform, v.frontZ, v.isMoto ? 0.14f : 0.66f);
        AttachSmoke(v.go.transform, v.frontZ, v.isMoto);
        if (v.rider) v.rider.SetActive(true);
        blinker = 0;
        hintTimer = 6f;
        ApplyDamageTorque();
        Debug.Log("FRONTIER_VEHICLE_ENTER " + v.displayName);
    }

    void ExitVehicle()
    {
        var v = driving;
        if (v == null) return;
        driving = null;
        blinker = 0;
        DimBlinkers(v.lamps);
        if (hornSrc && hornSrc.isPlaying) hornSrc.Stop();
        v.ctl.playerDriving = false;
        pendingPark = v; // estaciona (kinematic) quando parar
        if (v.rider) v.rider.SetActive(false);

        // Sai pelo lado esquerdo; se bloqueado, direito; depois atrás.
        Vector3[] candidates =
        {
            v.go.transform.position - v.go.transform.right * 2.3f,
            v.go.transform.position + v.go.transform.right * 2.3f,
            v.go.transform.position - v.go.transform.forward * (v.frontZ + 1.3f)
        };
        Vector3 exitPos = candidates[0];
        foreach (var cand in candidates)
        {
            Vector3 probe = cand + Vector3.up * 1.0f;
            if (!Physics.CheckSphere(probe, 0.35f, ~0, QueryTriggerInteraction.Ignore))
            { exitPos = cand; break; }
        }
        if (Physics.Raycast(exitPos + Vector3.up * 3f, Vector3.down, out var hit, 8f,
                ~0, QueryTriggerInteraction.Ignore))
            exitPos.y = hit.point.y + 1.06f;
        else
            exitPos.y = v.go.transform.position.y + 0.4f;
        pc.transform.position = exitPos;
        Vector3 face = v.go.transform.position - exitPos; face.y = 0f;
        if (face.sqrMagnitude > 0.01f)
            pc.transform.rotation = Quaternion.LookRotation(face.normalized);
        pc.gameObject.SetActive(true);
        pc.controlEnabled = true;

        rig.target = pc.transform;
        rig.distance = 4.2f;
        if (hud) { hud.inCar = false; hud.carBody = mainRb; }
        if (g && g.player == v.go.transform)
            g.player = originalFocus && originalFocus != v.go.transform
                ? originalFocus : pc.transform;
        if (mainCar)
        {
            AttachSpotlights(mainCar.transform, 2.42f, 0.66f);
            AttachSmoke(mainCar.transform, 2.42f, false);
        }
        // EnterExitCar volta com atraso: o mesmo E não entra no carro
        // principal se ele estiver estacionado do lado.
        enterReenableAt = Time.time + 0.45f;
        enterCooldown = Time.time + 0.45f;
        Debug.Log("FRONTIER_VEHICLE_EXIT " + v.displayName);
    }

    void UpdatePendingPark()
    {
        var v = pendingPark;
        if (v == null || driving == v) { if (driving == v) pendingPark = null; return; }
        if (v.rb.isKinematic) { pendingPark = null; return; }
        if (v.rb.linearVelocity.magnitude > 0.7f) return;
        if (v.isMoto)
        {
            // Endireita a moto parada antes de congelar (descanso).
            float yaw = v.go.transform.eulerAngles.y;
            v.go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            var p = v.go.transform.position;
            if (Physics.Raycast(p + Vector3.up * 2f, Vector3.down, out var hit, 5f,
                    ~0, QueryTriggerInteraction.Ignore))
                v.go.transform.position = new Vector3(p.x, hit.point.y + 0.47f, p.z);
        }
        v.rb.linearVelocity = Vector3.zero;
        v.rb.angularVelocity = Vector3.zero;
        v.rb.isKinematic = true;
        pendingPark = null;
    }

    // ================= luzes / noite =================

    void UpdateLights(float dt)
    {
        float t = g ? g.timeOfDay : 12f;
        float nf = Mathf.Clamp01((Mathf.Abs(t - 12f) - 5.5f) / 1.5f);
        if (g && g.raining) nf = Mathf.Max(nf, 0.7f);
        nightFactor = nf;

        // Setas do veículo ativo (piscam todo frame).
        var lamps = ActiveLamps();
        if (lamps != null && blinker != 0)
        {
            bool phase = (Time.time * 1.7f) % 1f < 0.55f;
            SetEmission(lamps.blinkL, BlinkColor,
                (blinker == -1 || blinker == 2) && phase ? 4.5f : 0.12f);
            SetEmission(lamps.blinkR, BlinkColor,
                (blinker == 1 || blinker == 2) && phase ? 4.5f : 0.12f);
        }

        // Giroflex da viatura existente: piscando na perseguição.
        if (policeRedMat && policeBlueMat)
        {
            int wanted = g ? g.wanted : 0;
            if (wanted > 0)
            {
                bool redOn = (Time.time * 3f) % 1f < 0.5f;
                SetEmission(policeRedMat, LampRed, redOn ? 5f : 0.15f);
                SetEmission(policeBlueMat, new Color(0.15f, 0.35f, 1f), redOn ? 0.15f : 5f);
                if (policePoint)
                {
                    policePoint.enabled = true;
                    policePoint.color = redOn
                        ? new Color(1f, 0.15f, 0.1f) : new Color(0.2f, 0.4f, 1f);
                    policePoint.intensity = 55f;
                }
            }
            else
            {
                SetEmission(policeRedMat, LampRed, 0.25f);
                SetEmission(policeBlueMat, new Color(0.15f, 0.35f, 1f), 0.25f);
                if (policePoint) policePoint.enabled = false;
            }
        }

        lightsTimer -= dt;
        if (lightsTimer > 0f) return;
        lightsTimer = 0.15f;

        float headI = 0.15f + 3.2f * nf;
        float tailI = 0.25f + 2.4f * nf;
        // Luz de freio do veículo ativo.
        bool braking = DrivingAny() && (Input.GetKey(KeyCode.Space) || TouchInput.Handbrake ||
            Input.GetAxis("Vertical") < -0.15f || TouchInput.Throttle < -0.15f);
        float activeTail = tailI + (braking ? 3.2f : 0f);

        if (mainLamps != null)
        {
            float dim = MainDriving() ? 1f : 0.45f;
            SetEmission(mainLamps.head, HeadColor, headI * dim);
            SetEmission(mainLamps.tail, TailColor, MainDriving() ? activeTail : tailI * dim);
        }
        foreach (var v in fleet)
        {
            float dim = driving == v ? 1f : 0.45f;
            SetEmission(v.lamps.head, HeadColor, headI * dim);
            SetEmission(v.lamps.tail, TailColor, driving == v ? activeTail : tailI * dim);
        }
        if (policeLamps != null)
        {
            SetEmission(policeLamps.head, HeadColor, headI);
            SetEmission(policeLamps.tail, TailColor, tailI);
        }
        foreach (var bl in blockLamps)
        {
            SetEmission(bl.head, HeadColor, headI);
            SetEmission(bl.tail, TailColor, tailI);
        }
        foreach (var tr in traffic)
        {
            SetEmission(tr.lamps.head, HeadColor, headI);
            SetEmission(tr.lamps.tail, TailColor,
                tailI * (tr.slowFactor < 0.65f ? 2.3f : 1f)); // luz de freio no semáforo
        }

        // Faróis reais só no veículo do jogador, à noite/chuva.
        bool spotsOn = nf > 0.04f && DrivingAny();
        if (spotL) { spotL.enabled = spotsOn; spotL.intensity = 260f * nf; }
        if (spotR) { spotR.enabled = spotsOn; spotR.intensity = 260f * nf; }
    }

    // ================= dano =================

    float GetDamage(Rigidbody rb)
    {
        return rb && damageByRb.TryGetValue(rb, out float d) ? d : 0f;
    }

    void ApplyDamageTorque()
    {
        var rb = ActiveRb();
        var ctl = ActiveCtl();
        if (!rb || !ctl) return;
        float damage = GetDamage(rb);
        float baseTorque = baseTorqueByRb.TryGetValue(rb, out float bt) ? bt : ctl.motorTorque;
        ctl.motorTorque = baseTorque * (1f - 0.45f * damage);
        // Dano grave também pesa no freio e puxa a direção (progressivo,
        // sem tirar o controle: no máximo ~3,6 graus de puxada).
        ctl.brakeEfficiency = 1f - 0.30f * damage;
        float pullSign = (rb.GetInstanceID() & 1) == 0 ? 1f : -1f;
        ctl.steeringPull = damage > 0.55f ? pullSign * (damage - 0.55f) * 8f : 0f;
    }

    public void OnVehicleImpact(Rigidbody rb, Collision collision)
    {
        // Bater num veículo estacionado da frota solta ele (deixa de ser
        // um bloco imóvel) e ele reestaciona quando parar.
        if (fleetByRb.TryGetValue(rb, out var v) && rb.isKinematic &&
            collision.relativeVelocity.magnitude > 2.5f)
        {
            rb.isKinematic = false;
            if (driving != v) pendingPark = v;
        }
        float rv = collision.relativeVelocity.magnitude;
        if (rb != ActiveRb())
        {
            // Veículo estacionado atingido também amassa (dano aparece ao
            // entrar nele depois), com o mesmo limiar justo.
            if (fleetByRb.ContainsKey(rb) && rv > 4.5f)
                damageByRb[rb] = Mathf.Clamp01(GetDamage(rb) +
                    Mathf.Min(0.25f, (rv - 4.5f) * 0.02f));
            return;
        }
        if (Time.time - lastImpactTime < 0.35f) return;
        // Dano pelo impulso (Δv real do carro), não pela velocidade
        // relativa: encostar/raspar e bater em objeto leve quase não
        // danifica; parede em velocidade danifica em proporção, com teto
        // por batida (antes: 25 m/s = dano total numa batida só).
        float dv = collision.impulse.magnitude / Mathf.Max(50f, rb.mass);
        if (dv < 2.2f) return; // toque de estacionamento é grátis
        lastImpactTime = Time.time;
        damageByRb[rb] = Mathf.Clamp01(GetDamage(rb) +
            Mathf.Min(0.34f, (dv - 2.2f) * 0.030f));
        ApplyDamageTorque();
    }

    void UpdateDamage(float dt)
    {
        var rb = ActiveRb();
        float damage = GetDamage(rb);
        repairing = false;
        repairHint = rb && damage > 0f &&
            Vector3.Distance(FocusPos(), GasStation) < 10f &&
            rb.linearVelocity.magnitude >= 1.5f;

        // Reparo no posto da orla: parado junto à bomba (antes reparava
        // passando a 100 km/h pela área).
        if (rb && damage > 0f &&
            Vector3.Distance(FocusPos(), GasStation) < 10f &&
            rb.linearVelocity.magnitude < 1.5f)
        {
            repairing = true;
            damage = Mathf.Max(0f, damage - dt * 0.10f);
            damageByRb[rb] = damage;
            ApplyDamageTorque();
        }

        if (smoke)
        {
            var emission = smoke.emission;
            emission.rateOverTime = damage < 0.16f
                ? 0f : Mathf.Lerp(5f, 42f, damage);
            var main = smoke.main;
            main.startColor = Color.Lerp(
                new Color(0.75f, 0.75f, 0.78f, 0.55f),
                new Color(0.15f, 0.15f, 0.17f, 0.78f), damage);
        }
    }
}

// Repassa impactos fortes do veículo do jogador (e solta veículos
// estacionados da frota quando atingidos) para o gerenciador.
public class FrontierImpactWatcher : MonoBehaviour
{
    public FrontierVehicles mgr;
    void OnCollisionEnter(Collision collision)
    {
        var rb = GetComponent<Rigidbody>();
        if (mgr && rb) mgr.OnVehicleImpact(rb, collision);
    }
}
