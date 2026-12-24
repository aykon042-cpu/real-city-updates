using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// PROJECT FRONTIER — MUNDO, REGIÕES E VEGETAÇÃO (frente de direção de arte).
// Autoinstalável e idempotente: constrói uma única vez, de forma
// determinística (seed fixa), a camada viva do mapa sobre a cidade base:
// pinheiros no norte/morros, árvores frondosas em subúrbios/praças,
// arbustos/flores/grama alta, cactos no leste seco, rio + lago com ponte
// de madeira sobre a estrada de terra, cachoeira nos morros, mirante,
// letreiro FRONTIER na encosta, postes e janelas emissivas noturnas,
// letreiros neon originais, cercas/curral da fazenda, pedras, troncos,
// nuvens baratas e névoa de vale ao amanhecer.
// AUDITORIA/EXPANSÃO 2026-12-23: a cidade lia vazia e quadrada onde o
// jogador anda. Nova camada (tudo fundido nos mesmos batches, +9
// materiais compartilhados): fachadas com profundidade (vitrine,
// marquise/toldo listrado, sacadas com guarda-corpo de vidro, platibanda
// + laje que cobre o topo esticado, AC/caixa d'água/antena), ruas com
// faixa central/borda, meio-fio, faixa de pedestre, bueiro e dreno,
// calçadão com floreiras/lixeiras/baldrames e árvores nos vãos, praça
// pavimentada com canteiros e mesas de café, praia com 4 quiosques,
// esteiras, salva-vidas, vôlei e passarelas de madeira, subúrbio com
// varanda/driveway/caixa de correio/sebe. Vegetação menos genérica:
// pinheiro 4 copas com jitter, frondosa com galhos e 4 copas, palmeira
// 9 folhas em 2 camadas. Sem collider novo salvo quiosque/bomba (6).
// Performance (Galaxy S20 FE): quase tudo é fundido em ~44 meshes
// combinadas por material compartilhado (URP/Lit), meshes primitivas
// low-poly compartilhadas, sem collider em itens pequenos e castShadow
// desligado neles. Nada aqui bloqueia ruas, spawn ou marcadores de missão.
public class FrontierWorld : MonoBehaviour
{
    static bool spawned;
    bool built;
    Transform root;
    Transform collidersRoot;
    Transform cloudRoot;
    Transform windmillRotor;
    Transform foamDisc;
    readonly List<Light> nightLights = new List<Light>();
    int instanceCount;
    int colliderCount;

    // Materiais compartilhados (poucos, reutilizados em tudo).
    Material trunkMat, trunkDarkMat, pineMat, pineMat2, leafMat, leafMat2, leafDarkMat;
    Material bushMat, bushMat2, grassMat, grassDryMat, reedMat, cropMat, cactusMat;
    Material rockMat, rockMat2, woodMat, woodDarkMat, sandMat, dirtMat, whiteMat;
    Material darkMetalMat, boardMat, redMat, creamMat, hayMat, barrelMat;
    Material waterMat, fallMat, foamMat, cloudMat;
    Material lampGlowMat, windowWarmMat, windowCoolMat, signGlowMat;
    Material neonPinkMat, neonCyanMat, neonOrangeMat, neonGreenMat;
    Material flowerRedMat, flowerYellowMat, flowerPurpleMat, umbrellaMat, umbrellaMat2;
    Material glassMat, concreteMat, curbMat, roadPaintWhiteMat, roadPaintYellowMat;
    Material awningTealMat, awningCoralMat, thatchMat, tileMat;

    // Meshes low-poly compartilhadas (unidade: centradas na origem).
    Mesh cubeMesh, cylMesh, coneMesh, sphereMesh, quadMesh, discMesh, tuftMesh;

    class Batch
    {
        public Material mat;
        public bool castShadow;
        public bool receiveShadow = true;
        public readonly List<CombineInstance> items = new List<CombineInstance>();
    }
    readonly Dictionary<Material, Batch> batches = new Dictionary<Material, Batch>();

    // RNG determinístico próprio (não perturba o Random global dos outros).
    uint rngState = 20261223u;
    float Rnd()
    {
        rngState ^= rngState << 13; rngState ^= rngState >> 17; rngState ^= rngState << 5;
        return (rngState & 0xFFFFFF) / 16777216f;
    }
    float Rnd(float a, float b) => a + Rnd() * (b - a);
    int RndInt(int a, int b) => a + Mathf.FloorToInt(Rnd() * (b - a));

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void AutoInstall()
    {
        if (spawned || FindFirstObjectByType<FrontierWorld>() != null) { spawned = true; return; }
        spawned = true;
        var go = new GameObject("FrontierWorld");
        go.AddComponent<FrontierWorld>();
    }

    void Awake()
    {
        if (FindObjectsByType<FrontierWorld>(FindObjectsSortMode.None).Length > 1)
        {
            built = true;
            Destroy(gameObject);
            return;
        }
        spawned = true;
    }

    IEnumerator Start()
    {
        // Aguarda o jogo e o jogador existirem (com teto de segurança para
        // o mundo nunca ficar sem construir se algo atrasar).
        float waited = 0f;
        while ((FrontierGame.I == null || FrontierGame.I.player == null) && waited < 10f)
        {
            waited += Time.deltaTime;
            yield return null;
        }
        if (!built) Build();
    }

    // ------------------------------------------------------------------
    // Geometria conhecida do mapa (espelha o Bootstrap da cidade base).
    // ------------------------------------------------------------------
    static float GroundY(float x, float z)
    {
        // Morros: esferas centro y=-18, raio x=75, z=55, topo 13/21/29.
        float y = 0f;
        for (int i = 0; i < 7; i++)
        {
            float hx = -260f + i * 85f;
            float hz = 300f + (i % 3) * 45f;
            float ry = (62f + (i % 3) * 16f) * 0.5f;
            float dx = (x - hx) / 75f, dz = (z - hz) / 55f;
            float q = 1f - dx * dx - dz * dz;
            if (q > 0f) y = Mathf.Max(y, -18f + ry * Mathf.Sqrt(q));
        }
        return y;
    }

    static float RiverZ(float x) => 261f + 6f * Mathf.Sin(x * 0.02f + 0.7f);

    static bool InWater(float x, float z, float margin)
    {
        if (Mathf.Abs(z - RiverZ(x)) < 5.5f + margin && x > -185f && x < 185f) return true;
        float lx = (x + 95f) / (40f + margin), lz = (z - 270f) / (17f + margin);
        if (lx * lx + lz * lz < 1f) return true;                       // lago
        float px = (x - 80f) / (9f + margin), pz = (z - 286f) / (8f + margin);
        if (px * px + pz * pz < 1f) return true;                       // poço da cachoeira
        if (Mathf.Abs(x - 80f) < 2.5f + margin && z > 262f && z < 288f) return true; // córrego
        return false;
    }

    // Distância (aprox.) até a borda da via mais próxima; >0 = fora da rua.
    static float RoadClearance(float x, float z)
    {
        float best = 999f;
        // Avenida curva da orla: arco r=150, centro (0,118), meia-largura ~11
        // contando calçadas.
        float ang = Mathf.Atan2(x, 118f - z);
        if (Mathf.Abs(ang) < 0.72f)
        {
            float r = Mathf.Sqrt(x * x + (z - 118f) * (z - 118f));
            best = Mathf.Min(best, Mathf.Abs(r - 150f) - 11f);
        }
        // Rua transversal suave (x ondula com z).
        if (z > -28f && z < 122f)
        {
            float cx = Mathf.Sin((z + 20f) / 15f * 0.16f) * 9f;
            best = Mathf.Min(best, Mathf.Abs(x - cx) - 5.5f);
        }
        // Ruas internas da metrópole.
        if (z > -12f && z < 202f)
            foreach (float rx in new[] { -115f, -69f, -23f, 23f, 69f, 115f, 161f })
                best = Mathf.Min(best, Mathf.Abs(x - rx) - 5.5f);
        if (x > -168f && x < 168f)
            foreach (float rz in new[] { 2f, 50f, 98f, 146f })
                best = Mathf.Min(best, Mathf.Abs(z - rz) - 5.5f);
        // Estrada de terra norte (x ondula com z).
        if (z > 192f && z < 382f)
        {
            float cx = Mathf.Sin((z - 200f) / 16f * 0.35f) * 26f;
            best = Mathf.Min(best, Mathf.Abs(x - cx) - 3.5f);
        }
        return best;
    }

    // Retângulos ocupados por construções/marcadores: {x, z, meiaLarg, meiaProf}.
    static readonly float[][] BlockedRects = BuildBlockedRects();
    static float[][] BuildBlockedRects()
    {
        var list = new List<float[]>();
        for (int bx = -3; bx <= 3; bx++)           // quarteirões da metrópole
            for (int bz = 0; bz < 4; bz++)
            {
                if (bx == 0 && bz < 2) continue;
                list.Add(new[] { bx * 46f, 26f + bz * 48f, 11.5f, 10.5f });
            }
        for (int i = 0; i < 12; i++)               // casas dos subúrbios
            list.Add(new[] { -120f + (i % 4) * 26f, 30f + (i / 4) * 34f, 6.5f, 5.5f });
        for (int i = 0; i < 6; i++)                // galpões industriais
            list.Add(new[] { 105f + (i % 3) * 38f, 40f + (i / 3) * 55f, 15f, 11f });
        list.Add(new[] { -55f, 225f, 9f, 7f });    // celeiro
        list.Add(new[] { -38f, 228f, 4f, 4f });    // silo
        list.Add(new[] { 26f, -20f, 9f, 8f });     // posto da orla
        list.Add(new[] { -53f, 237f, 25f, 7f });   // curral dos cavalos
        list.Add(new[] { -94f, 211f, 12f, 11f });  // plantação
        list.Add(new[] { -12f, 74f, 5f, 5f });     // fonte da praça
        return list.ToArray();
    }

    static bool Free(float x, float z, float margin)
    {
        if (RoadClearance(x, z) < margin) return false;
        if (InWater(x, z, margin * 0.6f)) return false;
        // Spawn e marcadores de missão sempre livres.
        if (Dist2(x, z, 0f, -32f) < (8f + margin) * (8f + margin)) return false;
        if (Dist2(x, z, 26f, -26f) < (9f + margin) * (9f + margin)) return false;
        if (Dist2(x, z, -55f, 214f) < (9f + margin) * (9f + margin)) return false;
        if (Dist2(x, z, 105f, 30f) < (9f + margin) * (9f + margin)) return false;
        // Letreiro, mirante e cachoeira têm área própria.
        if (x > -42f && x < 32f && z > 256f && z < 284f) return false;
        if (Dist2(x, z, 65f, 312f) < 64f) return false;
        if (Dist2(x, z, 80f, 300f) < 100f) return false;
        foreach (var r in BlockedRects)
            if (Mathf.Abs(x - r[0]) < r[2] + margin && Mathf.Abs(z - r[1]) < r[3] + margin)
                return false;
        // Prédios da orla (lado cidade do arco).
        for (int i = 0; i < 28; i += 2)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, i / 27f);
            float px = Mathf.Sin(a) * 150f, pz = -Mathf.Cos(a) * 150f + 118f;
            float bx = px - Mathf.Sin(a) * 20f, bz = pz + Mathf.Cos(a) * 20f;
            if (Dist2(x, z, bx, bz) < (11f + margin) * (11f + margin)) return false;
        }
        return true;
    }
    static float Dist2(float x, float z, float ox, float oz)
    {
        float dx = x - ox, dz = z - oz;
        return dx * dx + dz * dz;
    }

    // ------------------------------------------------------------------
    // Materiais e meshes compartilhadas.
    // ------------------------------------------------------------------
    Material MakeMat(string name, Color color, float smoothness = 0.15f,
        bool transparent = false, bool doubleSide = false, Color? emission = null)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        var m = new Material(shader) { name = "FW_" + name };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
        if (m.HasProperty("_Color")) m.SetColor("_Color", color);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
        if (doubleSide && m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f);
        if (transparent)
        {
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
            if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
            if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        }
        if (emission.HasValue)
        {
            m.EnableKeyword("_EMISSION");
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", emission.Value);
            if (m.HasProperty("_EmissiveColor")) m.SetColor("_EmissiveColor", emission.Value);
        }
        return m;
    }

    void MakeMaterials()
    {
        trunkMat = MakeMat("Trunk", new Color(0.42f, 0.30f, 0.19f));
        trunkDarkMat = MakeMat("TrunkDark", new Color(0.36f, 0.26f, 0.18f));
        pineMat = MakeMat("Pine", new Color(0.13f, 0.40f, 0.23f));
        pineMat2 = MakeMat("Pine2", new Color(0.17f, 0.48f, 0.27f));
        leafMat = MakeMat("Leaf", new Color(0.22f, 0.55f, 0.26f));
        leafMat2 = MakeMat("Leaf2", new Color(0.35f, 0.62f, 0.28f));
        leafDarkMat = MakeMat("LeafDark", new Color(0.19f, 0.50f, 0.27f));
        bushMat = MakeMat("Bush", new Color(0.20f, 0.50f, 0.28f));
        bushMat2 = MakeMat("Bush2", new Color(0.42f, 0.58f, 0.30f));
        grassMat = MakeMat("GrassTuft", new Color(0.38f, 0.66f, 0.30f), 0.1f, false, true);
        grassDryMat = MakeMat("GrassDry", new Color(0.72f, 0.62f, 0.34f), 0.1f, false, true);
        reedMat = MakeMat("Reed", new Color(0.30f, 0.58f, 0.34f), 0.1f, false, true);
        cropMat = MakeMat("Crop", new Color(0.55f, 0.72f, 0.30f));
        cactusMat = MakeMat("Cactus", new Color(0.24f, 0.52f, 0.34f), 0.35f);
        rockMat = MakeMat("Rock", new Color(0.58f, 0.56f, 0.52f), 0.08f);
        rockMat2 = MakeMat("Rock2", new Color(0.60f, 0.52f, 0.42f), 0.08f);
        woodMat = MakeMat("Wood", new Color(0.55f, 0.40f, 0.26f));
        woodDarkMat = MakeMat("WoodDark", new Color(0.40f, 0.28f, 0.18f));
        sandMat = MakeMat("SandBank", new Color(0.82f, 0.72f, 0.52f));
        dirtMat = MakeMat("Dirt", new Color(0.52f, 0.42f, 0.30f));
        whiteMat = MakeMat("White", new Color(0.95f, 0.94f, 0.90f), 0.3f);
        darkMetalMat = MakeMat("DarkMetal", new Color(0.22f, 0.24f, 0.29f), 0.55f);
        boardMat = MakeMat("SignBoard", new Color(0.13f, 0.14f, 0.20f), 0.4f);
        redMat = MakeMat("Red", new Color(0.70f, 0.20f, 0.16f), 0.35f);
        creamMat = MakeMat("Cream", new Color(0.92f, 0.85f, 0.70f));
        hayMat = MakeMat("Hay", new Color(0.85f, 0.70f, 0.35f));
        barrelMat = MakeMat("Barrel", new Color(0.25f, 0.45f, 0.62f), 0.5f);
        waterMat = MakeMat("Water", new Color(0.08f, 0.42f, 0.62f, 0.78f), 0.9f, true);
        fallMat = MakeMat("Waterfall", new Color(0.75f, 0.88f, 0.98f, 0.55f), 0.7f, true, true);
        foamMat = MakeMat("Foam", new Color(0.96f, 0.98f, 1f, 0.85f), 0.4f, true);
        cloudMat = MakeMat("Cloud", new Color(1f, 1f, 1f, 0.52f), 0f, true);
        cloudMat.renderQueue = (int)RenderQueue.Transparent + 100;
        lampGlowMat = MakeMat("LampGlow", new Color(0.35f, 0.30f, 0.22f), 0.4f,
            false, false, new Color(1f, 0.75f, 0.45f) * 0.2f);
        windowWarmMat = MakeMat("WindowWarm", new Color(0.30f, 0.26f, 0.18f), 0.5f,
            false, false, new Color(1f, 0.80f, 0.50f) * 0.05f);
        windowCoolMat = MakeMat("WindowCool", new Color(0.20f, 0.26f, 0.32f), 0.5f,
            false, false, new Color(0.65f, 0.85f, 1f) * 0.05f);
        signGlowMat = MakeMat("SignGlow", new Color(0.96f, 0.95f, 0.92f), 0.3f,
            false, false, new Color(1f, 0.97f, 0.90f) * 0.03f);
        neonPinkMat = MakeMat("NeonPink", new Color(0.25f, 0.05f, 0.14f), 0.4f,
            false, false, new Color(1f, 0.25f, 0.65f) * 0.3f);
        neonCyanMat = MakeMat("NeonCyan", new Color(0.04f, 0.16f, 0.20f), 0.4f,
            false, false, new Color(0.25f, 0.90f, 1f) * 0.3f);
        neonOrangeMat = MakeMat("NeonOrange", new Color(0.25f, 0.12f, 0.03f), 0.4f,
            false, false, new Color(1f, 0.55f, 0.15f) * 0.3f);
        neonGreenMat = MakeMat("NeonGreen", new Color(0.05f, 0.20f, 0.08f), 0.4f,
            false, false, new Color(0.35f, 1f, 0.45f) * 0.3f);
        flowerRedMat = MakeMat("FlowerRed", new Color(0.85f, 0.25f, 0.35f), 0.3f);
        flowerYellowMat = MakeMat("FlowerYellow", new Color(0.95f, 0.80f, 0.25f), 0.3f);
        flowerPurpleMat = MakeMat("FlowerPurple", new Color(0.62f, 0.40f, 0.85f), 0.3f);
        umbrellaMat = MakeMat("Umbrella", new Color(0.90f, 0.45f, 0.20f), 0.4f);
        umbrellaMat2 = MakeMat("Umbrella2", new Color(0.20f, 0.60f, 0.75f), 0.4f);
        glassMat = MakeMat("Glass", new Color(0.10f, 0.20f, 0.30f), 0.85f);
        concreteMat = MakeMat("Concrete", new Color(0.72f, 0.70f, 0.66f), 0.35f);
        curbMat = MakeMat("Curb", new Color(0.62f, 0.60f, 0.56f), 0.3f);
        roadPaintWhiteMat = MakeMat("RoadPaintWhite", new Color(0.92f, 0.92f, 0.88f), 0.4f);
        roadPaintYellowMat = MakeMat("RoadPaintYellow", new Color(0.95f, 0.72f, 0.18f), 0.4f);
        awningTealMat = MakeMat("AwningTeal", new Color(0.08f, 0.55f, 0.55f), 0.5f);
        awningCoralMat = MakeMat("AwningCoral", new Color(0.92f, 0.38f, 0.28f), 0.5f);
        thatchMat = MakeMat("Thatch", new Color(0.76f, 0.62f, 0.36f), 0.25f);
        tileMat = MakeMat("Tile", new Color(0.55f, 0.68f, 0.66f), 0.45f);
    }

    static Mesh MakeCone(int seg)
    {
        var verts = new List<Vector3>(); var tris = new List<int>();
        for (int i = 0; i < seg; i++)
        {
            float a = i / (float)seg * Mathf.PI * 2f;
            verts.Add(new Vector3(Mathf.Cos(a) * 0.5f, -0.5f, Mathf.Sin(a) * 0.5f));
        }
        verts.Add(new Vector3(0, 0.5f, 0));       // ápice
        verts.Add(new Vector3(0, -0.5f, 0));      // centro da base
        int apex = seg, center = seg + 1;
        for (int i = 0; i < seg; i++)
        {
            int n = (i + 1) % seg;
            tris.Add(i); tris.Add(apex); tris.Add(n);
            tris.Add(n); tris.Add(center); tris.Add(i);
        }
        var m = new Mesh { name = "FW_Cone" };
        m.SetVertices(verts); m.SetTriangles(tris, 0); m.RecalculateNormals();
        return m;
    }

    static Mesh MakeCylinder(int seg)
    {
        var verts = new List<Vector3>(); var tris = new List<int>();
        for (int i = 0; i < seg; i++)
        {
            float a = i / (float)seg * Mathf.PI * 2f;
            verts.Add(new Vector3(Mathf.Cos(a) * 0.5f, -0.5f, Mathf.Sin(a) * 0.5f));
            verts.Add(new Vector3(Mathf.Cos(a) * 0.5f, 0.5f, Mathf.Sin(a) * 0.5f));
        }
        verts.Add(new Vector3(0, -0.5f, 0)); verts.Add(new Vector3(0, 0.5f, 0));
        int cb = seg * 2, ct = seg * 2 + 1;
        for (int i = 0; i < seg; i++)
        {
            int n = (i + 1) % seg;
            tris.Add(i * 2); tris.Add(n * 2 + 1); tris.Add(n * 2);
            tris.Add(i * 2); tris.Add(i * 2 + 1); tris.Add(n * 2 + 1);
            tris.Add(n * 2); tris.Add(cb); tris.Add(i * 2);
            tris.Add(i * 2 + 1); tris.Add(ct); tris.Add(n * 2 + 1);
        }
        var m = new Mesh { name = "FW_Cylinder" };
        m.SetVertices(verts); m.SetTriangles(tris, 0); m.RecalculateNormals();
        return m;
    }

    static Mesh MakeSphere(int seg, int rings)
    {
        var verts = new List<Vector3>(); var tris = new List<int>();
        for (int r = 0; r <= rings; r++)
        {
            float phi = r / (float)rings * Mathf.PI;
            for (int s = 0; s < seg; s++)
            {
                float th = s / (float)seg * Mathf.PI * 2f;
                verts.Add(new Vector3(
                    Mathf.Sin(phi) * Mathf.Cos(th) * 0.5f,
                    Mathf.Cos(phi) * 0.5f,
                    Mathf.Sin(phi) * Mathf.Sin(th) * 0.5f));
            }
        }
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < seg; s++)
            {
                int a = r * seg + s, b = r * seg + (s + 1) % seg;
                int c = a + seg, d = b + seg;
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }
        var m = new Mesh { name = "FW_Sphere" };
        m.SetVertices(verts); m.SetTriangles(tris, 0); m.RecalculateNormals();
        return m;
    }

    static Mesh MakeQuad()
    {
        var m = new Mesh { name = "FW_Quad" };
        m.SetVertices(new List<Vector3>
        {
            new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0),
            new Vector3(0.5f, 0.5f, 0), new Vector3(-0.5f, 0.5f, 0)
        });
        m.SetTriangles(new List<int> { 0, 1, 2, 0, 2, 3 }, 0);
        m.RecalculateNormals();
        return m;
    }

    static Mesh MakeDisc(int seg)
    {
        // Disco horizontal (XZ), raio 0.5, normal +Y.
        var verts = new List<Vector3> { Vector3.zero };
        var tris = new List<int>();
        for (int i = 0; i < seg; i++)
        {
            float a = i / (float)seg * Mathf.PI * 2f;
            verts.Add(new Vector3(Mathf.Cos(a) * 0.5f, 0, Mathf.Sin(a) * 0.5f));
        }
        for (int i = 0; i < seg; i++)
        {
            tris.Add(0); tris.Add(1 + (i + 1) % seg); tris.Add(1 + i);
        }
        var m = new Mesh { name = "FW_Disc" };
        m.SetVertices(verts); m.SetTriangles(tris, 0); m.RecalculateNormals();
        return m;
    }

    static Mesh MakeTuft()
    {
        // Três lâminas cruzadas afuniladas, base na origem, altura 1.
        var verts = new List<Vector3>(); var tris = new List<int>();
        for (int k = 0; k < 3; k++)
        {
            float a = k * Mathf.PI / 3f;
            var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            int b = verts.Count;
            verts.Add(dir * -0.28f);
            verts.Add(dir * 0.28f);
            verts.Add(dir * 0.07f + Vector3.up);
            verts.Add(dir * -0.07f + Vector3.up);
            tris.Add(b); tris.Add(b + 2); tris.Add(b + 1);
            tris.Add(b); tris.Add(b + 3); tris.Add(b + 2);
        }
        var m = new Mesh { name = "FW_Tuft" };
        m.SetVertices(verts); m.SetTriangles(tris, 0); m.RecalculateNormals();
        return m;
    }

    void MakeMeshes()
    {
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cubeMesh = cube.GetComponent<MeshFilter>().sharedMesh;
        Destroy(cube);
        cylMesh = MakeCylinder(10);
        coneMesh = MakeCone(9);
        sphereMesh = MakeSphere(12, 8);
        quadMesh = MakeQuad();
        discMesh = MakeDisc(24);
        tuftMesh = MakeTuft();
    }

    // ------------------------------------------------------------------
    // Batching: instâncias fundidas por material em meshes combinadas.
    // ------------------------------------------------------------------
    Batch GetBatch(Material mat, bool castShadow)
    {
        if (!batches.TryGetValue(mat, out var b))
        {
            b = new Batch { mat = mat, castShadow = castShadow };
            if (mat.renderQueue >= (int)RenderQueue.Transparent) b.receiveShadow = false;
            batches[mat] = b;
        }
        else if (castShadow) b.castShadow = true;
        return b;
    }

    void Add(Material mat, Mesh mesh, Vector3 pos, Quaternion rot, Vector3 scale, bool cast = false)
    {
        GetBatch(mat, cast).items.Add(new CombineInstance
        {
            mesh = mesh,
            transform = Matrix4x4.TRS(pos, rot, scale)
        });
        instanceCount++;
    }

    void Box(Material mat, Vector3 pos, Vector3 size, float yaw = 0f, bool cast = false) =>
        Add(mat, cubeMesh, pos, Quaternion.Euler(0, yaw, 0), size, cast);
    void BoxR(Material mat, Vector3 pos, Vector3 size, Quaternion rot, bool cast = false) =>
        Add(mat, cubeMesh, pos, rot, size, cast);
    void Cyl(Material mat, Vector3 pos, float diameter, float height, bool cast = false) =>
        Add(mat, cylMesh, pos, Quaternion.identity, new Vector3(diameter, height, diameter), cast);
    void CylR(Material mat, Vector3 pos, Vector3 scale, Quaternion rot, bool cast = false) =>
        Add(mat, cylMesh, pos, rot, scale, cast);
    void Sph(Material mat, Vector3 pos, Vector3 scale, bool cast = false) =>
        Add(mat, sphereMesh, pos, Quaternion.Euler(0, Rnd(0, 360), 0), scale, cast);
    void Cone(Material mat, Vector3 pos, float diameter, float height, bool cast = false) =>
        Add(mat, coneMesh, pos, Quaternion.Euler(0, Rnd(0, 360), 0),
            new Vector3(diameter, height, diameter), cast);
    void Disc(Material mat, Vector3 pos, float dx, float dz, bool cast = false) =>
        Add(mat, discMesh, pos, Quaternion.identity, new Vector3(dx, 1f, dz), cast);

    void AddCapsuleCollider(Vector3 pos, float radius, float height)
    {
        var go = new GameObject("Col");
        go.transform.SetParent(collidersRoot, false);
        go.transform.position = pos;
        var c = go.AddComponent<CapsuleCollider>();
        c.radius = radius; c.height = Mathf.Max(height, radius * 2f);
        colliderCount++;
    }

    void AddBoxCollider(Vector3 pos, Vector3 size, Quaternion rot)
    {
        var go = new GameObject("Col");
        go.transform.SetParent(collidersRoot, false);
        go.transform.position = pos;
        go.transform.rotation = rot;
        go.AddComponent<BoxCollider>().size = size;
        colliderCount++;
    }

    void FlushBatches(Transform parent)
    {
        foreach (var b in batches.Values)
        {
            if (b.items.Count == 0) continue;
            var mesh = new Mesh { name = "FW_" + b.mat.name, indexFormat = IndexFormat.UInt32 };
            mesh.CombineMeshes(b.items.ToArray(), true, true);
            mesh.RecalculateBounds();
            var go = new GameObject("Batch_" + b.mat.name);
            go.transform.SetParent(parent, false);
            go.isStatic = true;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = b.mat;
            mr.shadowCastingMode = b.castShadow
                ? ShadowCastingMode.On : ShadowCastingMode.Off;
            mr.receiveShadows = b.receiveShadow;
        }
        batches.Clear();
    }

    // ------------------------------------------------------------------
    // Letras em blocos (fonte pixel 3x5 própria) para letreiros e neon.
    // ------------------------------------------------------------------
    static readonly Dictionary<char, string[]> PixelFont = new Dictionary<char, string[]>
    {
        { 'A', new[] { "010", "101", "111", "101", "101" } },
        { 'B', new[] { "110", "101", "110", "101", "110" } },
        { 'C', new[] { "011", "100", "100", "100", "011" } },
        { 'D', new[] { "110", "101", "101", "101", "110" } },
        { 'E', new[] { "111", "100", "110", "100", "111" } },
        { 'F', new[] { "111", "100", "110", "100", "100" } },
        { 'G', new[] { "011", "100", "101", "101", "011" } },
        { 'H', new[] { "101", "101", "111", "101", "101" } },
        { 'I', new[] { "111", "010", "010", "010", "111" } },
        { 'L', new[] { "100", "100", "100", "100", "111" } },
        { 'M', new[] { "101", "111", "111", "101", "101" } },
        { 'N', new[] { "101", "111", "111", "101", "101" } },
        { 'O', new[] { "111", "101", "101", "101", "111" } },
        { 'P', new[] { "110", "101", "110", "100", "100" } },
        { 'R', new[] { "110", "101", "110", "101", "101" } },
        { 'S', new[] { "011", "100", "010", "001", "110" } },
        { 'T', new[] { "111", "010", "010", "010", "010" } },
        { 'U', new[] { "101", "101", "101", "101", "111" } },
        { 'V', new[] { "101", "101", "101", "101", "010" } },
        { 'Z', new[] { "111", "001", "010", "100", "111" } },
        { ' ', new[] { "000", "000", "000", "000", "000" } },
    };

    static float TextWidth(string text, float cell) =>
        text.Length * cell * 4f - cell;

    // Texto centrado em 'center', de frente para a direção do yaw
    // (yaw 180 = olhando para -Z/cidade). tilt inclina para trás.
    void AddText(Material mat, string text, Vector3 center, float cell,
        float yawDeg, float depth, float tiltDeg = 0f, bool cast = false)
    {
        var rot = Quaternion.Euler(tiltDeg, yawDeg, 0);
        Vector3 right = rot * Vector3.right;
        Vector3 up = rot * Vector3.up;
        float w = TextWidth(text, cell);
        for (int i = 0; i < text.Length; i++)
        {
            if (!PixelFont.TryGetValue(char.ToUpper(text[i]), out var glyph)) continue;
            float ox = -w * 0.5f + i * cell * 4f;
            for (int row = 0; row < 5; row++)
                for (int col = 0; col < 3; col++)
                {
                    if (glyph[row][col] != '1') continue;
                    Vector3 p = center + right * (ox + col * cell + cell * 0.5f)
                        + up * ((2 - row) * cell);
                    BoxR(mat, p, new Vector3(cell * 0.92f, cell * 0.92f, depth), rot, cast);
                }
        }
    }

    // Placa com fundo escuro, filete neon e texto emissivo.
    void NeonSign(string text, Vector3 center, float cell, float yawDeg, Material neon)
    {
        float w = TextWidth(text, cell) + cell * 2.2f;
        float h = cell * 7f;
        var rot = Quaternion.Euler(0, yawDeg, 0);
        Vector3 fwd = rot * Vector3.forward;
        BoxR(boardMat, center - fwd * 0.14f, new Vector3(w, h, 0.28f), rot, true);
        BoxR(neon, center + Vector3.up * (h * 0.5f - cell * 0.35f),
            new Vector3(w - cell * 0.6f, cell * 0.32f, 0.12f), rot);
        BoxR(neon, center - Vector3.up * (h * 0.5f - cell * 0.35f),
            new Vector3(w - cell * 0.6f, cell * 0.32f, 0.12f), rot);
        AddText(neon, text, center + fwd * 0.05f, cell, yawDeg, 0.14f);
    }

    // ------------------------------------------------------------------
    // Vegetação e elementos naturais (instâncias nos batches).
    // ------------------------------------------------------------------
    void Pine(float x, float z, float s)
    {
        float y = GroundY(x, z);
        Cyl(trunkDarkMat, new Vector3(x, y + 0.9f * s, z), 0.45f * s, 1.9f * s, true);
        Cone(trunkDarkMat, new Vector3(x, y + 0.35f * s, z), 0.95f * s, 0.8f * s);
        var mat = Rnd() < 0.5f ? pineMat : pineMat2;
        // 4 copas com jitter lateral: silhueta de pinheiro, não de cone.
        Cone(mat, new Vector3(x + Rnd(-0.18f, 0.18f) * s, y + 2.7f * s, z + Rnd(-0.18f, 0.18f) * s), 3.9f * s, 3.2f * s, true);
        Cone(Rnd() < 0.4f ? pineMat2 : mat, new Vector3(x + Rnd(-0.22f, 0.22f) * s, y + 4.4f * s, z + Rnd(-0.22f, 0.22f) * s), 3.1f * s, 3.0f * s, true);
        Cone(mat, new Vector3(x + Rnd(-0.18f, 0.18f) * s, y + 6.0f * s, z + Rnd(-0.18f, 0.18f) * s), 2.2f * s, 2.8f * s, true);
        Cone(Rnd() < 0.4f ? pineMat2 : mat, new Vector3(x, y + 7.4f * s, z), 1.25f * s, 2.2f * s, true);
        if (s > 1.05f) AddCapsuleCollider(new Vector3(x, y + 1.6f, z), 0.38f, 3.2f);
    }

    void Broadleaf(float x, float z, float s)
    {
        float y = GroundY(x, z);
        float tilt = Rnd(-4f, 4f);
        CylR(trunkMat, new Vector3(x, y + 1.5f * s, z),
            new Vector3(0.55f * s, 3.1f * s, 0.55f * s),
            Quaternion.Euler(tilt, Rnd(0, 360), tilt * 0.6f), true);
        Cone(trunkMat, new Vector3(x, y + 0.3f * s, z), 1.0f * s, 0.7f * s);
        // Galhos visíveis ligando tronco e copas.
        for (int b = 0; b < 3; b++)
        {
            var brot = Quaternion.Euler(Rnd(38f, 58f), b * 120f + Rnd(-25f, 25f), 0);
            CylR(trunkMat, new Vector3(x, y + 2.9f * s, z) + brot * Vector3.up * 0.85f * s,
                new Vector3(0.26f * s, 1.9f * s, 0.26f * s), brot, true);
        }
        var mat = Rnd() < 0.5f ? leafMat : leafMat2;
        Sph(mat, new Vector3(x, y + 4.3f * s, z),
            new Vector3(4.4f * s, 3.6f * s, 4.4f * s), true);
        Sph(Rnd() < 0.5f ? leafDarkMat : mat,
            new Vector3(x + Rnd(-1.2f, 1.2f) * s, y + 5.4f * s, z + Rnd(-1.2f, 1.2f) * s),
            new Vector3(3.1f * s, 2.6f * s, 3.1f * s), true);
        Sph(mat, new Vector3(x + Rnd(-1.6f, 1.6f) * s, y + 3.6f * s, z + Rnd(-1.6f, 1.6f) * s),
            new Vector3(2.7f * s, 2.2f * s, 2.7f * s), true);
        Sph(Rnd() < 0.5f ? leafMat2 : leafDarkMat,
            new Vector3(x + Rnd(-1.9f, 1.9f) * s, y + 4.7f * s, z + Rnd(-1.9f, 1.9f) * s),
            new Vector3(2.3f * s, 1.9f * s, 2.3f * s), true);
        AddCapsuleCollider(new Vector3(x, y + 1.7f, z), 0.42f, 3.4f);
    }

    void Palm(float x, float z, float leanYaw)
    {
        float y = 0f;
        Vector3 p = new Vector3(x, y, z);
        Vector3 dir = new Vector3(Mathf.Sin(leanYaw), 0, Mathf.Cos(leanYaw));
        for (int i = 0; i < 4; i++)
        {
            Vector3 seg = p + dir * (i * 0.42f) + Vector3.up * (0.9f + i * 1.55f);
            CylR(trunkMat, seg, new Vector3(0.42f, 1.7f, 0.42f),
                Quaternion.Euler(dir.z * 14f, 0, -dir.x * 14f), true);
        }
        Vector3 top = p + dir * 1.7f + Vector3.up * 6.9f;
        for (int f = 0; f < 9; f++)
        {
            // Duas camadas: 5 folhas altas + 4 caídas, como palmeira real.
            bool upper = f < 5;
            float a = f / (upper ? 5f : 4f) * 360f + (upper ? 0f : 40f) + Rnd(-12f, 12f);
            var rot = Quaternion.Euler(upper ? Rnd(28f, 42f) : Rnd(52f, 68f), a, 0);
            Vector3 fp = top + rot * Vector3.up * 1.55f;
            Add(upper ? leafMat : leafDarkMat, coneMesh, fp, rot,
                new Vector3(0.85f, upper ? 3.4f : 3.0f, 0.22f), true);
        }
        for (int c = 0; c < 3; c++)
            Sph(trunkDarkMat, top + new Vector3(Rnd(-0.3f, 0.3f), -0.35f, Rnd(-0.3f, 0.3f)),
                Vector3.one * 0.42f);
        AddCapsuleCollider(new Vector3(x, 1.8f, z), 0.36f, 3.6f);
    }

    void Bush(float x, float z, float s)
    {
        float y = GroundY(x, z);
        var mat = Rnd() < 0.55f ? bushMat : bushMat2;
        Sph(mat, new Vector3(x, y + 0.55f * s, z),
            new Vector3(1.7f * s, 1.15f * s, 1.55f * s));
        if (Rnd() < 0.6f)
            Sph(Rnd() < 0.5f ? bushMat : bushMat2,
                new Vector3(x + Rnd(-0.6f, 0.6f) * s, y + 0.85f * s, z + Rnd(-0.6f, 0.6f) * s),
                new Vector3(1.1f * s, 0.85f * s, 1.05f * s));
        if (Rnd() < 0.35f) // pontinhos de flor na copa do arbusto
            for (int i = 0; i < 3; i++)
                Sph(Rnd() < 0.5f ? flowerRedMat : flowerYellowMat,
                    new Vector3(x + Rnd(-0.7f, 0.7f) * s, y + Rnd(0.7f, 1.05f) * s,
                        z + Rnd(-0.6f, 0.6f) * s), Vector3.one * 0.2f * s);
    }

    void Tuft(Material mat, float x, float z, float s)
    {
        float y = GroundY(x, z);
        Add(mat, tuftMesh, new Vector3(x, y - 0.03f, z),
            Quaternion.Euler(0, Rnd(0, 360), 0), Vector3.one * s);
    }

    void Flower(float x, float z)
    {
        float y = GroundY(x, z);
        Cyl(reedMat, new Vector3(x, y + 0.22f, z), 0.05f, 0.45f);
        var mat = Rnd() < 0.4f ? flowerRedMat
            : (Rnd() < 0.55f ? flowerYellowMat : flowerPurpleMat);
        Sph(mat, new Vector3(x, y + 0.5f, z), Vector3.one * Rnd(0.22f, 0.34f));
    }

    void Cactus(float x, float z, float s)
    {
        float y = GroundY(x, z);
        Cyl(cactusMat, new Vector3(x, y + 1.15f * s, z), 0.55f * s, 2.3f * s, true);
        Sph(cactusMat, new Vector3(x, y + 2.3f * s, z), Vector3.one * 0.55f * s, true);
        int arms = RndInt(1, 3);
        for (int i = 0; i < arms; i++)
        {
            float a = Rnd(0, Mathf.PI * 2f);
            var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            float hy = y + Rnd(1.0f, 1.5f) * s;
            CylR(cactusMat, new Vector3(x, hy, z) + dir * 0.45f * s,
                new Vector3(0.34f * s, 0.95f * s, 0.34f * s),
                Quaternion.FromToRotation(Vector3.up, dir), true);
            Vector3 elbow = new Vector3(x, hy, z) + dir * 0.9f * s;
            Cyl(cactusMat, elbow + Vector3.up * 0.45f * s, 0.36f * s, 0.95f * s, true);
            Sph(cactusMat, elbow + Vector3.up * 0.92f * s, Vector3.one * 0.36f * s);
        }
        if (s > 1.1f) AddCapsuleCollider(new Vector3(x, y + 1.2f, z), 0.4f, 2.4f);
    }

    void DeadTree(float x, float z, float s)
    {
        float y = GroundY(x, z);
        CylR(trunkDarkMat, new Vector3(x, y + 1.6f * s, z),
            new Vector3(0.5f * s, 3.3f * s, 0.5f * s),
            Quaternion.Euler(Rnd(-6, 6), 0, Rnd(-6, 6)), true);
        for (int i = 0; i < 3; i++)
        {
            float a = Rnd(0, 360f);
            var rot = Quaternion.Euler(Rnd(35f, 60f), a, 0);
            Vector3 bp = new Vector3(x, y + Rnd(2.4f, 3.2f) * s, z) + rot * Vector3.up * 0.9f * s;
            CylR(trunkDarkMat, bp, new Vector3(0.22f * s, 1.9f * s, 0.22f * s), rot, true);
        }
    }

    void Rock(float x, float z, float s, bool collider)
    {
        float y = GroundY(x, z);
        var mat = Rnd() < 0.6f ? rockMat : rockMat2;
        Add(mat, sphereMesh, new Vector3(x, y + s * 0.28f, z),
            Quaternion.Euler(Rnd(-18, 18), Rnd(0, 360), Rnd(-18, 18)),
            new Vector3(s * Rnd(1.2f, 1.9f), s * Rnd(0.8f, 1.2f), s * Rnd(1.1f, 1.7f)), true);
        if (collider)
            AddBoxCollider(new Vector3(x, y + s * 0.4f, z),
                new Vector3(s * 1.5f, s * 0.95f, s * 1.4f),
                Quaternion.Euler(0, Rnd(0, 360), 0));
    }

    void FallenLog(float x, float z)
    {
        float y = GroundY(x, z);
        float yaw = Rnd(0, 360f);
        var rot = Quaternion.Euler(0, yaw, 90f);
        CylR(trunkMat, new Vector3(x, y + 0.34f, z),
            new Vector3(0.68f, Rnd(3f, 4.6f), 0.68f), rot, true);
        if (Rnd() < 0.7f)
            Cyl(trunkDarkMat, new Vector3(x + Rnd(-1.4f, 1.4f), y + 0.3f, z + Rnd(-1.4f, 1.4f)),
                0.75f, 0.6f, true);
    }

    // Espalha 'count' itens numa região respeitando vias/água/construções.
    void Scatter(int count, float x0, float x1, float z0, float z1,
        float margin, System.Action<float, float> place, float maxGroundY = 99f)
    {
        int placed = 0, guard = count * 40;
        while (placed < count && guard-- > 0)
        {
            float x = Rnd(x0, x1), z = Rnd(z0, z1);
            if (!Free(x, z, margin)) continue;
            if (GroundY(x, z) > maxGroundY) continue;
            place(x, z);
            placed++;
        }
    }

    // ------------------------------------------------------------------
    // Estruturas: cercas, postes, ponte, mirante, fazenda, praça.
    // ------------------------------------------------------------------
    void FenceLine(Vector2 a, Vector2 b, float baseY = -999f)
    {
        float len = Vector2.Distance(a, b);
        int posts = Mathf.Max(2, Mathf.RoundToInt(len / 2.6f) + 1);
        float yaw = Mathf.Atan2(b.x - a.x, b.y - a.y) * Mathf.Rad2Deg;
        for (int i = 0; i < posts; i++)
        {
            Vector2 p = Vector2.Lerp(a, b, i / (float)(posts - 1));
            float y = baseY < -900f ? GroundY(p.x, p.y) : baseY;
            Box(woodDarkMat, new Vector3(p.x, y + 0.58f, p.y),
                new Vector3(0.16f, 1.16f, 0.16f), yaw);
        }
        Vector2 mid = (a + b) * 0.5f;
        float my = baseY < -900f ? GroundY(mid.x, mid.y) : baseY;
        foreach (float h in new[] { 0.55f, 0.98f })
            Box(woodMat, new Vector3(mid.x, my + h, mid.y),
                new Vector3(0.09f, 0.16f, len), yaw);
    }

    void LampPost(float x, float z, float armYawDeg, float groundY = 0f)
    {
        var rot = Quaternion.Euler(0, armYawDeg, 0);
        Vector3 fwd = rot * Vector3.forward;
        Cyl(darkMetalMat, new Vector3(x, groundY + 2.6f, z), 0.22f, 5.2f, true);
        Cyl(darkMetalMat, new Vector3(x, groundY + 0.25f, z), 0.5f, 0.5f);
        BoxR(darkMetalMat, new Vector3(x, groundY + 5.25f, z) + fwd * 0.85f,
            new Vector3(0.14f, 0.14f, 1.9f), rot, true);
        Vector3 head = new Vector3(x, groundY + 5.12f, z) + fwd * 1.7f;
        BoxR(darkMetalMat, head + Vector3.up * 0.14f, new Vector3(0.62f, 0.16f, 0.34f), rot);
        BoxR(lampGlowMat, head, new Vector3(0.52f, 0.14f, 0.28f), rot);
    }

    void AddNightLight(Vector3 pos, Color color, float range)
    {
        var go = new GameObject("NightLight");
        go.transform.SetParent(root, false);
        go.transform.position = pos;
        var l = go.AddComponent<Light>();
        l.type = LightType.Point;
        l.color = color;
        l.range = range;
        l.intensity = 0f;
        l.shadows = LightShadows.None;
        nightLights.Add(l);
    }

    void BuildRiverLakeBridge()
    {
        // Rio sinuoso no interior (segmentos) + margens de areia.
        for (int i = 0; i < 26; i++)
        {
            float x0 = -182f + i * 14f, x1 = x0 + 14f;
            float xm = (x0 + x1) * 0.5f, zm = RiverZ(xm);
            float yaw = Mathf.Atan2(x1 - x0, RiverZ(x1) - RiverZ(x0)) * Mathf.Rad2Deg - 90f;
            Box(sandMat, new Vector3(xm, 0.045f, zm), new Vector3(14.6f, 0.09f, 15.5f), yaw);
            Box(waterMat, new Vector3(xm, 0.13f, zm), new Vector3(14.6f, 0.08f, 11f), yaw);
        }
        // Lago oeste com margem, deque e barquinho.
        Disc(sandMat, new Vector3(-95f, 0.05f, 270f), 88f, 40f);
        Disc(waterMat, new Vector3(-95f, 0.13f, 270f), 80f, 34f);
        for (int i = 0; i < 7; i++)
            Box(woodMat, new Vector3(-58f - i * 1.05f, 0.42f, 262f),
                new Vector3(1f, 0.14f, 2.6f), 0f, true);
        foreach (float px in new[] { -59f, -62f, -65f })
            foreach (float pz in new[] { 260.9f, 263.1f })
                Cyl(woodDarkMat, new Vector3(px, 0.1f, pz), 0.22f, 1f);
        // Barco: casco achatado + banco + remo.
        Sph(redMat, new Vector3(-67f, 0.22f, 265.5f), new Vector3(4.4f, 1.1f, 1.7f), true);
        Box(woodMat, new Vector3(-67f, 0.62f, 265.5f), new Vector3(0.5f, 0.1f, 1.3f));
        CylR(woodMat, new Vector3(-66.2f, 0.7f, 266.6f), new Vector3(0.09f, 2.2f, 0.09f),
            Quaternion.Euler(70f, 20f, 0));
        // Juncos nas margens do rio e do lago.
        for (float x = -168f; x <= 168f; x += Rnd(6f, 11f))
        {
            if (x > 16f && x < 38f) continue; // vão da ponte
            foreach (float side in new[] { -1f, 1f })
            {
                float z = RiverZ(x) + side * Rnd(5.6f, 7.2f);
                if (Free(x, z, 0.2f) || InWater(x, z, -1f))
                    Tuft(reedMat, x + Rnd(-1.5f, 1.5f), z, Rnd(0.9f, 1.5f));
            }
        }
        for (int i = 0; i < 26; i++)
        {
            float a = Rnd(0, Mathf.PI * 2f);
            float x = -95f + Mathf.Cos(a) * Rnd(38f, 42f);
            float z = 270f + Mathf.Sin(a) * Rnd(16f, 18.5f);
            Tuft(reedMat, x, z, Rnd(0.9f, 1.4f));
        }
        Scatter(16, -175f, 175f, 246f, 282f, 0.4f,
            (x, z) => Rock(x, z, Rnd(0.5f, 1.1f), false), 2f);

        // Ponte de madeira arqueada sobre a estrada de terra (x≈26, z≈266).
        const float bx = 26f, bz = 266f;
        for (int i = 0; i < 15; i++)
        {
            float t = i / 14f;
            float z = bz - 11f + t * 22f;
            float y = 0.22f + Mathf.Sin(t * Mathf.PI) * 0.85f;
            float pitch = -Mathf.Cos(t * Mathf.PI) * 13f;
            BoxR(woodMat, new Vector3(bx, y, z), new Vector3(8.6f, 0.22f, 1.62f),
                Quaternion.Euler(pitch, 0, 0), true);
        }
        foreach (float side in new[] { -1f, 1f })
        {
            for (int i = 0; i <= 6; i++)
            {
                float t = i / 6f;
                float z = bz - 10.5f + t * 21f;
                float y = 0.22f + Mathf.Sin(t * Mathf.PI) * 0.85f;
                Box(woodDarkMat, new Vector3(bx + side * 4.05f, y + 0.55f, z),
                    new Vector3(0.18f, 1.1f, 0.18f), 0f, true);
            }
            for (int seg = 0; seg < 3; seg++)
            {
                float t0 = seg / 3f, t1 = (seg + 1) / 3f;
                float z0 = bz - 10.5f + t0 * 21f, z1 = bz - 10.5f + t1 * 21f;
                float y0 = 1.32f + Mathf.Sin(t0 * Mathf.PI) * 0.85f;
                float y1 = 1.32f + Mathf.Sin(t1 * Mathf.PI) * 0.85f;
                float pitch = -Mathf.Atan2(y1 - y0, z1 - z0) * Mathf.Rad2Deg;
                BoxR(woodMat, new Vector3(bx + side * 4.05f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f),
                    new Vector3(0.14f, 0.18f, 7.3f), Quaternion.Euler(pitch, 0, 0), true);
            }
            foreach (float pz in new[] { bz - 6f, bz, bz + 6f })
                Cyl(woodDarkMat, new Vector3(bx + side * 3.6f, -0.4f, pz), 0.4f, 2.4f, true);
        }
        // Colliders do tabuleiro em 3 trechos acompanhando o arco.
        AddBoxCollider(new Vector3(bx, 0.42f, bz - 7.3f), new Vector3(8.6f, 0.3f, 7.6f),
            Quaternion.Euler(-11f, 0, 0));
        AddBoxCollider(new Vector3(bx, 0.98f, bz), new Vector3(8.6f, 0.3f, 7.6f),
            Quaternion.identity);
        AddBoxCollider(new Vector3(bx, 0.42f, bz + 7.3f), new Vector3(8.6f, 0.3f, 7.6f),
            Quaternion.Euler(11f, 0, 0));
        LampPost(bx - 6.4f, bz - 12f, 55f);
        LampPost(bx + 6.4f, bz + 12f, 235f);
    }

    void BuildWaterfall()
    {
        // Cachoeira na encosta do morro leste (80,345): véu translúcido
        // duplo + espuma + poço + córrego até o rio.
        Box(waterMat, new Vector3(80f, 0.13f, 275f), new Vector3(5f, 0.08f, 24f));
        Disc(sandMat, new Vector3(80f, 0.05f, 286f), 20f, 17f);
        Disc(waterMat, new Vector3(80f, 0.13f, 286f), 17f, 14f);
        var fallRot = Quaternion.Euler(-62f, 180f, 0);
        Add(fallMat, quadMesh, new Vector3(80f, 7.6f, 302f), fallRot,
            new Vector3(7.5f, 32f, 1f));
        Add(fallMat, quadMesh, new Vector3(80f, 7.4f, 300.6f), fallRot,
            new Vector3(5f, 30f, 1f));
        Rock(74.5f, 292f, 1.6f, true);
        Rock(85.5f, 291f, 1.9f, true);
        Rock(77f, 283f, 1.0f, false);
        Rock(84f, 281f, 0.8f, false);
        // Espuma animada (GO próprio, pulsa devagar).
        var foam = new GameObject("WaterfallFoam");
        foam.transform.SetParent(root, false);
        foam.transform.position = new Vector3(80f, 0.22f, 289f);
        foam.transform.localScale = new Vector3(11f, 1f, 7f);
        foam.AddComponent<MeshFilter>().sharedMesh = discMesh;
        var fmr = foam.AddComponent<MeshRenderer>();
        fmr.sharedMaterial = foamMat;
        fmr.shadowCastingMode = ShadowCastingMode.Off;
        fmr.receiveShadows = false;
        foamDisc = foam.transform;
    }

    void BuildFrontierSign()
    {
        // Letreiro FRONTIER na encosta do morro central, de frente para a
        // cidade (-Z), letras acompanhando a altura da encosta.
        const string word = "FRONTIER";
        const float cell = 1.65f, z = 270f;
        float w = TextWidth(word, cell);
        for (int i = 0; i < word.Length; i++)
        {
            float cx = -5f - w * 0.5f + i * cell * 4f + cell * 1.5f;
            float gy = GroundY(cx, z);
            float cy = gy + cell * 3.1f;
            AddText(signGlowMat, word[i].ToString(), new Vector3(cx, cy, z),
                cell, 180f, 0.85f, -10f, true);
            foreach (float off in new[] { -cell, cell })
            {
                float px = cx + off;
                float py = GroundY(px, z + 1.2f);
                float topY = cy - cell * 1.6f;
                Cyl(darkMetalMat, new Vector3(px, (py + topY) * 0.5f - 0.4f, z + 1.2f),
                    0.34f, topY - py + 0.8f, true);
            }
        }
    }

    void BuildMirante()
    {
        // Mirante norte sobre a encosta (65,312): deque, cerca, placa,
        // banco e luneta apontando para a cidade.
        float gy = GroundY(65f, 312f);
        float deckY = gy + 0.45f;
        Box(woodMat, new Vector3(65f, deckY, 312f), new Vector3(8f, 0.3f, 6f), 0f, true);
        foreach (float px in new[] { 61.6f, 65f, 68.4f })
            foreach (float pz in new[] { 309.6f, 314.4f })
            {
                float py = GroundY(px, pz);
                Cyl(woodDarkMat, new Vector3(px, (py + deckY) * 0.5f, pz),
                    0.3f, deckY - py + 0.3f, true);
            }
        AddBoxCollider(new Vector3(65f, deckY, 312f), new Vector3(8f, 0.35f, 6f),
            Quaternion.identity);
        float fy = deckY + 0.15f;
        FenceLine(new Vector2(61.2f, 309.2f), new Vector2(68.8f, 309.2f), fy);
        FenceLine(new Vector2(61.2f, 309.2f), new Vector2(61.2f, 314.8f), fy);
        FenceLine(new Vector2(68.8f, 309.2f), new Vector2(68.8f, 314.8f), fy);
        // Placa MIRANTE na borda voltada à cidade.
        Box(woodDarkMat, new Vector3(63.2f, fy + 0.65f, 309.7f),
            new Vector3(0.14f, 1.3f, 0.14f));
        Box(woodDarkMat, new Vector3(66.8f, fy + 0.65f, 309.7f),
            new Vector3(0.14f, 1.3f, 0.14f));
        Box(boardMat, new Vector3(65f, fy + 1.35f, 309.7f),
            new Vector3(4.6f, 1.15f, 0.16f), 0f, true);
        AddText(creamMat, "MIRANTE", new Vector3(65f, fy + 1.35f, 309.58f),
            0.15f, 180f, 0.08f);
        // Banco + luneta.
        Box(woodMat, new Vector3(62.6f, fy + 0.45f, 313.6f), new Vector3(2.2f, 0.12f, 0.55f));
        Box(woodDarkMat, new Vector3(61.8f, fy + 0.22f, 313.6f), new Vector3(0.14f, 0.45f, 0.5f));
        Box(woodDarkMat, new Vector3(63.4f, fy + 0.22f, 313.6f), new Vector3(0.14f, 0.45f, 0.5f));
        Cyl(darkMetalMat, new Vector3(67.2f, fy + 0.55f, 310.4f), 0.12f, 1.1f);
        CylR(barrelMat, new Vector3(67.2f, fy + 1.25f, 310.2f),
            new Vector3(0.34f, 1.15f, 0.34f), Quaternion.Euler(72f, 0, 0), true);
        LampPost(61.6f, 314.4f, 130f, fy);
        AddNightLight(new Vector3(65f, fy + 3.2f, 311f), new Color(1f, 0.8f, 0.55f), 20f);
    }

    void BuildFarm()
    {
        // Curral dos cavalos com porteira ao sul.
        FenceLine(new Vector2(-78f, 230f), new Vector2(-59f, 230f));
        FenceLine(new Vector2(-51f, 230f), new Vector2(-28f, 230f));
        FenceLine(new Vector2(-78f, 244f), new Vector2(-28f, 244f));
        FenceLine(new Vector2(-78f, 230f), new Vector2(-78f, 244f));
        FenceLine(new Vector2(-28f, 230f), new Vector2(-28f, 244f));
        // Porteira entreaberta.
        Box(woodMat, new Vector3(-55.6f, 0.75f, 229.2f), new Vector3(4.6f, 0.14f, 0.1f), 24f);
        Box(woodMat, new Vector3(-55.6f, 0.35f, 229.2f), new Vector3(4.6f, 0.14f, 0.1f), 24f);
        // Cocho com água, caixas e barris junto ao celeiro.
        Box(woodDarkMat, new Vector3(-70f, 0.35f, 240f), new Vector3(3.2f, 0.7f, 1.1f), 8f, true);
        Box(waterMat, new Vector3(-70f, 0.68f, 240f), new Vector3(2.9f, 0.08f, 0.85f), 8f);
        for (int i = 0; i < 5; i++)
            Box(woodMat, new Vector3(-44f + (i % 3) * 1.3f, 0.55f + (i / 3) * 1.1f, 217.5f),
                new Vector3(1.1f, 1.1f, 1.1f), Rnd(0, 40), true);
        for (int i = 0; i < 4; i++)
            Cyl(barrelMat, new Vector3(-64f + i * 1.15f, 0.55f, 216.8f), 0.85f, 1.1f, true);
        // Placa da fazenda perto do marcador (sem bloquear a chegada).
        Box(woodDarkMat, new Vector3(-63f, 1.1f, 210f), new Vector3(0.18f, 2.2f, 0.18f));
        Box(woodDarkMat, new Vector3(-57f, 1.1f, 210f), new Vector3(0.18f, 2.2f, 0.18f));
        Box(boardMat, new Vector3(-60f, 2.35f, 210f), new Vector3(7.4f, 1.5f, 0.18f), 0f, true);
        AddText(creamMat, "FAZENDA SOL", new Vector3(-60f, 2.35f, 209.86f),
            0.155f, 180f, 0.08f);
        // Plantação em fileiras + espantalho (oeste do celeiro).
        for (float x = -104f; x <= -84f; x += 2.3f)
            for (float z = 202f; z <= 220f; z += 2.5f)
                Cone(cropMat, new Vector3(x + Rnd(-0.3f, 0.3f), 0.42f, z + Rnd(-0.3f, 0.3f)),
                    Rnd(0.8f, 1.1f), 0.85f);
        Box(dirtMat, new Vector3(-94f, 0.03f, 211f), new Vector3(24f, 0.06f, 22f));
        Cyl(woodDarkMat, new Vector3(-94f, 1.0f, 211f), 0.14f, 2.0f);
        BoxR(woodDarkMat, new Vector3(-94f, 1.55f, 211f), new Vector3(1.7f, 0.12f, 0.12f),
            Quaternion.Euler(0, 20f, 6f));
        Box(redMat, new Vector3(-94f, 1.35f, 211f), new Vector3(0.75f, 0.85f, 0.4f), 20f);
        Sph(hayMat, new Vector3(-94f, 2.05f, 211f), Vector3.one * 0.5f);
        Cone(hayMat, new Vector3(-94f, 2.38f, 211f), 0.95f, 0.4f);
        // Moinho de vento com rotor animado.
        const float wx = -85f, wz = 238f;
        foreach (var off in new[] { new Vector2(-1.6f, -1.6f), new Vector2(1.6f, -1.6f),
                                    new Vector2(-1.6f, 1.6f), new Vector2(1.6f, 1.6f) })
        {
            Vector3 foot = new Vector3(wx + off.x, 0f, wz + off.y);
            Vector3 top = new Vector3(wx + off.x * 0.25f, 8.6f, wz + off.y * 0.25f);
            Vector3 mid = (foot + top) * 0.5f;
            CylR(darkMetalMat, mid, new Vector3(0.16f, Vector3.Distance(foot, top), 0.16f),
                Quaternion.FromToRotation(Vector3.up, (top - foot).normalized), true);
        }
        Box(darkMetalMat, new Vector3(wx, 4.4f, wz), new Vector3(2.6f, 0.14f, 2.6f));
        var rotor = new GameObject("WindmillRotor");
        rotor.transform.SetParent(root, false);
        rotor.transform.position = new Vector3(wx, 8.9f, wz - 0.9f);
        var bladeBatch = new Batch { mat = creamMat, castShadow = true };
        for (int i = 0; i < 8; i++)
        {
            var rot = Quaternion.Euler(0, 0, i * 45f);
            bladeBatch.items.Add(new CombineInstance
            {
                mesh = cubeMesh,
                transform = Matrix4x4.TRS(rot * new Vector3(0, 1.45f, 0), rot,
                    new Vector3(0.85f, 2.5f, 0.07f))
            });
            instanceCount++;
        }
        var rotorMesh = new Mesh { name = "FW_Rotor" };
        rotorMesh.CombineMeshes(bladeBatch.items.ToArray(), true, true);
        rotor.AddComponent<MeshFilter>().sharedMesh = rotorMesh;
        var rmr = rotor.AddComponent<MeshRenderer>();
        rmr.sharedMaterial = creamMat;
        rmr.shadowCastingMode = ShadowCastingMode.On;
        windmillRotor = rotor.transform;
        Sph(darkMetalMat, new Vector3(wx, 8.9f, wz - 0.9f), Vector3.one * 0.55f, true);
        Box(creamMat, new Vector3(wx, 8.9f, wz + 1.6f), new Vector3(0.08f, 1.3f, 1.8f));
        LampPost(-46f, 218f, 200f);
    }

    void BuildPlazaAndBeach()
    {
        // Praça central (-12,74): fonte, bancos, canteiros.
        Cyl(creamMat, new Vector3(-12f, 0.45f, 74f), 9f, 0.9f, true);
        Disc(waterMat, new Vector3(-12f, 0.82f, 74f), 8f, 8f);
        Cyl(creamMat, new Vector3(-12f, 1.5f, 74f), 0.8f, 2.2f, true);
        Cyl(creamMat, new Vector3(-12f, 2.65f, 74f), 2.6f, 0.35f, true);
        Add(fallMat, coneMesh, new Vector3(-12f, 1.95f, 74f), Quaternion.Euler(180f, 0, 0),
            new Vector3(2.2f, 1.5f, 2.2f));
        Sph(creamMat, new Vector3(-12f, 3.15f, 74f), Vector3.one * 0.7f, true);
        AddCapsuleCollider(new Vector3(-12f, 0.6f, 74f), 4.5f, 1.2f);
        for (int i = 0; i < 4; i++)
        {
            float a = i * 90f + 45f;
            float x = -12f + Mathf.Sin(a * Mathf.Deg2Rad) * 6.8f;
            float z = 74f + Mathf.Cos(a * Mathf.Deg2Rad) * 6.8f;
            Box(woodMat, new Vector3(x, 0.5f, z), new Vector3(2.3f, 0.14f, 0.6f), a + 90f, true);
            Box(woodDarkMat, new Vector3(x, 0.25f, z), new Vector3(2.0f, 0.5f, 0.45f), a + 90f);
        }
        foreach (var lp in new[] { new Vector2(-16f, 66f), new Vector2(-8f, 66f),
                                   new Vector2(-16f, 82f), new Vector2(-8f, 82f) })
            LampPost(lp.x, lp.y, Mathf.Atan2(-12f - lp.x, 74f - lp.y) * Mathf.Rad2Deg);
        AddNightLight(new Vector3(-12f, 4.5f, 74f), new Color(1f, 0.82f, 0.58f), 26f);
        // Guarda-sóis na praia (longe do spawn e do posto).
        foreach (float x in new[] { -105f, -78f, -52f, 58f, 84f, 112f })
        {
            float z = Rnd(-52f, -42f);
            Cyl(whiteMat, new Vector3(x, 1.25f, z), 0.09f, 2.5f);
            Cone(Rnd() < 0.5f ? umbrellaMat : umbrellaMat2,
                new Vector3(x, 2.75f, z), 3.6f, 1.15f, true);
            Box(Rnd() < 0.5f ? umbrellaMat2 : umbrellaMat,
                new Vector3(x + 1.3f, 0.12f, z + 0.6f), new Vector3(1.7f, 0.07f, 0.8f),
                Rnd(0, 180));
        }
    }

    // ------------------------------------------------------------------
    // Cidade à noite: postes, janelas emissivas e neon original.
    // ------------------------------------------------------------------
    void WindowQuad(Vector3 pos, float yawDeg, float w, float h)
    {
        var mat = Rnd() < 0.78f ? windowWarmMat : windowCoolMat;
        Add(mat, quadMesh, pos, Quaternion.Euler(0, yawDeg, 0), new Vector3(w, h, 1f));
    }

    void BuildCityLights()
    {
        // Postes do lado cidade da avenida curva (braço sobre a via).
        for (int i = 0; i < 28; i += 2)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, i / 27f);
            Vector3 p = new Vector3(Mathf.Sin(a) * 150f, 0, -Mathf.Cos(a) * 150f + 118f);
            Vector3 side = new Vector3(Mathf.Sin(a), 0, -Mathf.Cos(a));
            Vector3 lp = p - side * 7.4f;
            float yaw = Mathf.Atan2(side.x, side.z) * Mathf.Rad2Deg;
            LampPost(lp.x, lp.z, yaw);
        }
        // Postes em cruzamentos internos e no posto.
        foreach (var c in new[] { new Vector2(23, 50), new Vector2(-23, 98),
                                  new Vector2(69, 98), new Vector2(-69, 50),
                                  new Vector2(115, 146), new Vector2(-115, 98),
                                  new Vector2(23, 146), new Vector2(-23, 2) })
            LampPost(c.x + 7.6f, c.y + 7.6f, 225f);
        LampPost(17f, -27f, 90f);
        LampPost(35f, -27f, 270f);
        AddNightLight(new Vector3(26f, 6.5f, -26f), new Color(1f, 0.72f, 0.42f), 30f);
        AddNightLight(new Vector3(0f, 6f, -24f), new Color(1f, 0.78f, 0.52f), 30f);
        // Filete emissivo na marquise do posto + letreiro POSTO SOL.
        Box(lampGlowMat, new Vector3(26f, 5.32f, -30.4f), new Vector3(16f, 0.22f, 0.18f));
        Cyl(darkMetalMat, new Vector3(15.5f, 3.4f, -16f), 0.3f, 6.8f, true);
        NeonSign("POSTO SOL", new Vector3(15.5f, 7.6f, -16f), 0.30f, 180f, neonOrangeMat);

        // Janelas emissivas extras nas torres da metrópole (faces N/S).
        for (int bx = -3; bx <= 3; bx++)
            for (int bz = 0; bz < 4; bz++)
            {
                if (bx == 0 && bz < 2) continue;
                if ((bx + bz) % 2 == 0) continue; // blocos-modelo ficam de fora
                float x = bx * 46f + ((bz * 13 + bx * 7) % 5) - 2f;
                float z = 26f + bz * 48f;
                float h = 18f + (((bx * 31 + bz * 17) % 4 + 4) % 4) * 9f;
                for (float wy = 3.4f; wy < h - 1.6f; wy += 3.1f)
                    for (int col = -2; col <= 2; col++)
                    {
                        if (Rnd() < 0.48f)
                            WindowQuad(new Vector3(x + col * 3.6f, wy, z - 9.08f), 180f, 1.15f, 1.5f);
                        if (Rnd() < 0.48f)
                            WindowQuad(new Vector3(x + col * 3.6f, wy, z + 9.08f), 0f, 1.15f, 1.5f);
                    }
            }
        // Janelas nos prédios da orla, voltadas para o mar.
        for (int i = 0; i < 28; i += 2)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, i / 27f);
            Vector3 p = new Vector3(Mathf.Sin(a) * 150f, 0, -Mathf.Cos(a) * 150f + 118f);
            Vector3 side = new Vector3(Mathf.Sin(a), 0, -Mathf.Cos(a));
            Vector3 bp = p - side * 20f;
            float h = 14f + ((i * 37) % 5) * 7f;
            float yaw = Mathf.Atan2(side.x, side.z) * Mathf.Rad2Deg;
            Vector3 right = new Vector3(side.z, 0, -side.x);
            for (float wy = 3.2f; wy < h - 1.4f; wy += 3.2f)
                for (int col = -2; col <= 2; col++)
                    if (Rnd() < 0.52f)
                        WindowQuad(bp + side * 7.08f + right * (col * 3.0f)
                            + Vector3.up * wy, yaw, 1.1f, 1.45f);
        }
        // Janelinhas quentes nas casas dos subúrbios.
        for (int i = 0; i < 12; i++)
        {
            float x = -120f + (i % 4) * 26f, z = 30f + (i / 4) * 34f;
            WindowQuad(new Vector3(x - 2.8f, 2.5f, z - 4.58f), 180f, 1.2f, 1.3f);
            WindowQuad(new Vector3(x + 2.8f, 2.5f, z - 4.58f), 180f, 1.2f, 1.3f);
        }
        // Letreiros neon originais nas torres (face sul, p/ as ruas).
        NeonSign("HOTEL SOL", new Vector3(44f, 13f, 16.6f), 0.42f, 180f, neonCyanMat);
        NeonSign("BAR NEON", new Vector3(94f, 11f, 64.6f), 0.42f, 180f, neonPinkMat);
        NeonSign("CAFE RIO", new Vector3(46f, 12f, 112.6f), 0.42f, 180f, neonOrangeMat);
        NeonSign("MERCADO", new Vector3(-48f, 10f, 112.6f), 0.42f, 180f, neonGreenMat);
        NeonSign("CLUBE VALE", new Vector3(138f, 12f, 112.6f), 0.40f, 180f, neonPinkMat);
    }


    // ------------------------------------------------------------------
    // Profundidade de fachada: vitrine, marquise/toldo, sacadas, platibanda.
    // Frente do prédio = face local -Z (orla p/ o mar, torre/casa p/ sul).
    // ------------------------------------------------------------------
    void FacadeUnit(Vector3 baseCenter, float yawDeg, float width, float height,
        float depth, int variant)
    {
        var rot = Quaternion.Euler(0, yawDeg, 0);
        Vector3 fwd = rot * new Vector3(0, 0, -1f);   // p/ fora da fachada
        Vector3 right = rot * Vector3.right;
        Vector3 P(float lx, float ly, float outFromFace) =>
            baseCenter + right * lx + Vector3.up * ly + fwd * (depth * 0.5f + outFromFace);
        var neon = variant % 4 == 0 ? neonCyanMat : variant % 4 == 1 ? neonPinkMat
            : variant % 4 == 2 ? neonOrangeMat : neonGreenMat;
        var awning = variant % 2 == 0 ? awningTealMat : awningCoralMat;

        // Térreo comercial: vitrine de vidro, montantes, entrada, soleira.
        BoxR(glassMat, P(0, 1.45f, 0.07f), new Vector3(width * 0.82f, 2.7f, 0.14f), rot);
        for (int i = -2; i <= 2; i++)
            BoxR(darkMetalMat, P(i * width * 0.19f, 1.45f, 0.16f),
                new Vector3(0.14f, 2.7f, 0.1f), rot);
        BoxR(boardMat, P(0, 1.35f, 0.18f), new Vector3(1.9f, 2.7f, 0.12f), rot);
        BoxR(concreteMat, P(0, 0.12f, 0.55f), new Vector3(width * 0.86f, 0.24f, 1.2f), rot);
        // Marquise rígida ou toldo listrado inclinado, alternando por prédio.
        if (variant % 2 == 0)
        {
            BoxR(concreteMat, P(0, 3.18f, 0.85f),
                new Vector3(width * 0.9f, 0.22f, 1.8f), rot, true);
            BoxR(neon, P(0, 3.52f, 0.30f), new Vector3(width * 0.55f, 0.36f, 0.14f), rot);
        }
        else
        {
            for (int i = 0; i < 6; i++)
            {
                float lx = -width * 0.375f + i * width * 0.15f;
                BoxR(i % 2 == 0 ? awning : creamMat, P(lx, 2.92f, 0.78f),
                    new Vector3(width * 0.15f, 0.09f, 1.75f),
                    rot * Quaternion.Euler(-26f, 0, 0), true);
            }
            BoxR(signGlowMat, P(0, 3.62f, 0.22f),
                new Vector3(width * 0.5f, 0.4f, 0.14f), rot);
        }
        // Floreiras na base com arbusto e flor.
        foreach (float sx in new[] { -1f, 1f })
        {
            Vector3 pp = P(sx * width * 0.38f, 0f, 1.65f);
            BoxR(concreteMat, pp + Vector3.up * 0.32f, new Vector3(2.2f, 0.64f, 0.8f), rot);
            Sph(bushMat, pp + Vector3.up * 0.82f, new Vector3(2.0f, 0.75f, 0.75f));
            for (int i = 0; i < 2; i++)
                Sph(i % 2 == 0 ? flowerRedMat : flowerYellowMat,
                    pp + right * (i - 0.5f) * 0.8f + Vector3.up * 1.08f, Vector3.one * 0.26f);
        }
        // Sacadas com guarda-corpo de vidro a cada ~6,4 m.
        for (float ly = 6.6f; ly < height - 2.2f; ly += 6.4f)
            foreach (float lx in new[] { -width * 0.28f, 0f, width * 0.28f })
            {
                if (Rnd() < 0.35f) continue; // nem toda unidade tem sacada (teto de instâncias)
                BoxR(concreteMat, P(lx, ly, 0.58f), new Vector3(2.7f, 0.18f, 1.2f), rot, true);
                BoxR(glassMat, P(lx, ly + 0.48f, 1.14f), new Vector3(2.7f, 0.78f, 0.07f), rot);
                BoxR(darkMetalMat, P(lx, ly + 0.9f, 1.14f), new Vector3(2.76f, 0.08f, 0.12f), rot);
                foreach (float sx in new[] { -1f, 1f })
                    BoxR(glassMat, P(lx + sx * 1.32f, ly + 0.48f, 0.58f),
                        new Vector3(0.07f, 0.78f, 1.15f), rot);
                BoxR(glassMat, P(lx, ly + 1.12f, 0.05f), new Vector3(1.15f, 2.15f, 0.1f), rot);
                if (Rnd() < 0.35f) // ar-condicionado na parede
                    BoxR(creamMat, P(lx + 1.85f, ly + 1.5f, 0.28f),
                        new Vector3(0.85f, 0.65f, 0.45f), rot);
                if (Rnd() < 0.25f) // vasinho na sacada
                    Sph(bushMat2, P(lx - 0.95f, ly + 0.32f, 0.95f),
                        new Vector3(0.55f, 0.45f, 0.55f));
            }
        // Platibanda + laje (cobre o topo com textura esticada) + cobertura.
        BoxR(concreteMat, baseCenter + Vector3.up * (height + 0.10f),
            new Vector3(width + 0.35f, 0.24f, depth + 0.35f), rot, true);
        foreach (float sz in new[] { -1f, 1f })
            BoxR(creamMat, baseCenter + fwd * (sz * (depth * 0.5f - 0.12f))
                + Vector3.up * (height + 0.52f),
                new Vector3(width + 0.2f, 0.65f, 0.24f), rot, true);
        foreach (float sx in new[] { -1f, 1f })
            BoxR(creamMat, baseCenter + right * (sx * (width * 0.5f - 0.12f))
                + Vector3.up * (height + 0.52f),
                new Vector3(0.24f, 0.65f, depth + 0.2f), rot, true);
        BoxR(darkMetalMat, baseCenter + right * (width * 0.24f)
            + fwd * (depth * 0.18f) + Vector3.up * (height + 0.75f),
            new Vector3(2.2f, 1.1f, 1.6f), rot, true);
        BoxR(creamMat, baseCenter - right * (width * 0.28f)
            - fwd * (depth * 0.2f) + Vector3.up * (height + 0.6f),
            new Vector3(1.5f, 0.85f, 1.3f), rot, true);
        if (variant % 3 == 0) // caixa d'água
        {
            Vector3 tp = baseCenter + right * (width * 0.05f)
                - fwd * (depth * 0.28f) + Vector3.up * (height + 1.35f);
            Cyl(barrelMat, tp, 2.1f, 2.3f, true);
            Cone(darkMetalMat, tp + Vector3.up * 1.45f, 2.5f, 0.7f, true);
        }
        if (variant % 2 == 1) // antena com luzinha
        {
            Vector3 ap = baseCenter - right * (width * 0.38f)
                + fwd * (depth * 0.3f) + Vector3.up * (height + 2.2f);
            Cyl(darkMetalMat, ap, 0.09f, 4.4f);
            Sph(redMat, ap + Vector3.up * 2.25f, Vector3.one * 0.28f);
        }
    }

    void BuildFacadeDepth()
    {
        // Prédios da orla (mesma geometria do Bootstrap/BuildCityLights).
        for (int i = 0; i < 28; i += 2)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, i / 27f);
            Vector3 p = new Vector3(Mathf.Sin(a) * 150f, 0, -Mathf.Cos(a) * 150f + 118f);
            Vector3 side = new Vector3(Mathf.Sin(a), 0, -Mathf.Cos(a));
            float h = 14f + ((i * 37) % 5) * 7f;
            FacadeUnit(p - side * 20f, -a * Mathf.Rad2Deg, 16f, h, 14f, i / 2);
        }
        // Torres da metrópole (blocos ímpares; pares são modelo FBX).
        for (int bx = -3; bx <= 3; bx++)
            for (int bz = 0; bz < 4; bz++)
            {
                if (bx == 0 && bz < 2) continue;
                if ((bx + bz) % 2 == 0) continue;
                float x = bx * 46f + ((bz * 13 + bx * 7) % 5) - 2f;
                float z = 26f + bz * 48f;
                float h = 18f + (((bx * 31 + bz * 17) % 4 + 4) % 4) * 9f;
                FacadeUnit(new Vector3(x, 0, z), ((bx + bz) % 3 - 1) * 4f,
                    20f, h, 18f, bx + bz + 8);
            }
        // Subúrbio: varanda, porta, venezianas, driveway, correio, sebe.
        for (int i = 0; i < 12; i++)
        {
            float x = -120f + (i % 4) * 26f, z = 30f + (i / 4) * 34f;
            float yaw = (i % 3 - 1) * 6f;
            var rot = Quaternion.Euler(0, yaw, 0);
            Vector3 c = new Vector3(x, 0, z);
            Vector3 fwd = rot * new Vector3(0, 0, -1f);
            Vector3 right = rot * Vector3.right;
            Vector3 P(float lx, float ly, float o) =>
                c + right * lx + Vector3.up * ly + fwd * (4.5f + o);
            BoxR(concreteMat, P(0, 0.14f, 1.15f), new Vector3(7.5f, 0.28f, 2.4f), rot, true);
            BoxR(i % 2 == 0 ? awningTealMat : redMat, P(0, 3.05f, 1.2f),
                new Vector3(7.9f, 0.16f, 2.7f), rot * Quaternion.Euler(-10f, 0, 0), true);
            foreach (float sx in new[] { -3.4f, 3.4f })
            {
                Vector3 pp = P(sx, 1.55f, 2.25f);
                Add(whiteMat, cylMesh, pp, Quaternion.identity, new Vector3(0.18f, 2.9f, 0.18f), true);
            }
            BoxR(woodDarkMat, P(0, 1.35f, 0.08f), new Vector3(1.15f, 2.5f, 0.14f), rot);
            BoxR(lampGlowMat, P(0.95f, 2.5f, 0.14f), new Vector3(0.2f, 0.3f, 0.12f), rot);
            foreach (float wx in new[] { -2.8f, 2.8f })
                foreach (float sx in new[] { -0.85f, 0.85f })
                    BoxR(i % 2 == 0 ? awningTealMat : awningCoralMat,
                        P(wx + sx, 2.5f, 0.09f), new Vector3(0.5f, 1.45f, 0.08f), rot);
            // Driveway só onde não invade a rua transversal.
            Vector3 driveEnd = P(3.6f, 0f, 8.6f);
            if (RoadClearance(driveEnd.x, driveEnd.z) > 0.4f)
                BoxR(concreteMat, P(3.6f, 0.055f, 5.6f), new Vector3(3.1f, 0.11f, 7.4f), rot);
            else
                BoxR(concreteMat, P(0, 0.055f, 3.4f), new Vector3(1.5f, 0.11f, 2.6f), rot);
            Vector3 mail = P(-4.6f, 0f, 6.4f);
            if (RoadClearance(mail.x, mail.z) < 0.4f) mail = P(-4.6f, 0f, 3.6f);
            Add(woodDarkMat, cylMesh, mail + Vector3.up * 0.55f,
                Quaternion.identity, new Vector3(0.12f, 1.1f, 0.12f));
            BoxR(barrelMat, mail + Vector3.up * 1.22f, new Vector3(0.62f, 0.36f, 0.42f), rot);
            foreach (float sx in new[] { -4.4f, -2.2f, 2.2f, 4.4f })
            {
                Vector3 hp = P(sx, 0f, 3.1f);
                Sph(bushMat, hp + Vector3.up * 0.5f, new Vector3(1.7f, 0.95f, 0.8f));
            }
        }
        // Posto: vitrine da loja + 2 bombas sob a cobertura (fora do marcador).
        Box(glassMat, new Vector3(26f, 1.6f, -23.06f), new Vector3(11f, 2.8f, 0.14f));
        for (int i = -2; i <= 2; i++)
            Box(darkMetalMat, new Vector3(26f + i * 2.6f, 1.6f, -23.16f),
                new Vector3(0.14f, 2.8f, 0.1f));
        foreach (float px in new[] { 20.5f, 31.5f })
        {
            Box(redMat, new Vector3(px, 0.75f, -26f), new Vector3(0.85f, 1.5f, 0.6f), 0f, true);
            Box(creamMat, new Vector3(px, 1.28f, -26.34f), new Vector3(0.62f, 0.5f, 0.08f));
            Box(darkMetalMat, new Vector3(px, 1.62f, -26f), new Vector3(0.95f, 0.16f, 0.7f));
            AddBoxCollider(new Vector3(px, 0.8f, -26f), new Vector3(0.9f, 1.6f, 0.65f),
                Quaternion.identity);
        }
    }

    // ------------------------------------------------------------------
    // Rua e calçadão: faixas, meio-fio, bueiros, floreiras, árvores.
    // ------------------------------------------------------------------
    static Vector3 ArcPos(float a, float radial)
    {
        Vector3 p = new Vector3(Mathf.Sin(a) * 150f, 0, -Mathf.Cos(a) * 150f + 118f);
        Vector3 side = new Vector3(Mathf.Sin(a), 0, -Mathf.Cos(a));
        return p + side * radial;
    }

    void BuildStreetDetail()
    {
        // Avenida da orla: eixo amarelo tracejado, bordas, meio-fio, drenos.
        for (int i = 0; i < 56; i++)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, (i + 0.5f) / 56f);
            float yaw = -a * Mathf.Rad2Deg;
            if (i % 2 == 0)
                Box(roadPaintYellowMat, ArcPos(a, 0f) + Vector3.up * 0.145f,
                    new Vector3(3.1f, 0.03f, 0.28f), yaw);
            if (i % 3 == 0)
            {
                Vector3 mh = ArcPos(a, i % 6 == 0 ? 2.9f : -2.9f);
                Disc(darkMetalMat, mh + Vector3.up * 0.14f, 0.95f, 0.95f);
            }
            if (i % 4 == 1)
                Box(darkMetalMat, ArcPos(a, 5.95f) + Vector3.up * 0.145f,
                    new Vector3(1.25f, 0.035f, 0.5f), yaw);
        }
        for (int i = 0; i < 28; i++)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, (i + 0.5f) / 28f);
            float yaw = -a * Mathf.Rad2Deg;
            foreach (float r in new[] { -5.95f, 5.95f })
                Box(roadPaintWhiteMat, ArcPos(a, r) + Vector3.up * 0.14f,
                    new Vector3(6.4f, 0.03f, 0.22f), yaw);
            foreach (float r in new[] { -6.55f, 6.55f })
                Box(curbMat, ArcPos(a, r) + Vector3.up * 0.12f,
                    new Vector3(6.7f, 0.24f, 0.42f), yaw);
            // Baldrames do calçadão (lado mar) e lixeiras junto aos postes.
            Vector3 bol = ArcPos(a, 7.15f);
            Cyl(whiteMat, new Vector3(bol.x, 0.38f, bol.z), 0.2f, 0.76f);
            Cyl(redMat, new Vector3(bol.x, 0.8f, bol.z), 0.22f, 0.12f);
            if (i % 2 == 0)
            {
                Vector3 bin = ArcPos(a + 0.012f, 7.9f);
                Cyl(darkMetalMat, new Vector3(bin.x, 0.45f, bin.z), 0.58f, 0.9f, true);
                Cyl(creamMat, new Vector3(bin.x, 0.93f, bin.z), 0.64f, 0.1f);
            }
            if (i % 4 == 2) // floreira do calçadão
            {
                Vector3 pl = ArcPos(a, 10.1f);
                Box(concreteMat, pl + Vector3.up * 0.3f, new Vector3(2.4f, 0.6f, 0.9f), yaw, true);
                Sph(bushMat2, pl + Vector3.up * 0.78f, new Vector3(2.2f, 0.7f, 0.85f));
                for (int f = 0; f < 3; f++)
                    Sph(flowerPurpleMat, pl + new Vector3((f - 1) * 0.65f, 1.02f, 0f),
                        Vector3.one * 0.24f);
            }
            if (i % 2 == 1) // árvore no vão entre prédios (lado cidade)
            {
                Vector3 tp = ArcPos(a, -11.5f);
                Disc(concreteMat, tp + Vector3.up * 0.09f, 2.3f, 2.3f);
                Broadleaf(tp.x, tp.z, 0.78f);
            }
        }
        // Faixas de pedestre atravessando a avenida.
        foreach (float a in new[] { -0.42f, 0.02f, 0.44f })
            for (int i = -3; i <= 3; i++)
                Box(roadPaintWhiteMat, ArcPos(a, i * 1.7f) + Vector3.up * 0.145f,
                    new Vector3(2.9f, 0.03f, 0.9f), -a * Mathf.Rad2Deg);
        // Ruas internas: eixo tracejado acompanhando a leve rotação da grade.
        for (int i = -3; i <= 3; i++)
        {
            float x0 = i * 46f + 23f;
            for (float z = -2f; z <= 192f; z += 9f)
            {
                bool nearCross = false;
                foreach (float rz in new[] { 2f, 50f, 98f, 146f })
                    if (Mathf.Abs(z - rz) < 7f) nearCross = true;
                if (nearCross) continue;
                float x = x0 + (z - 95f) * 0.0349f; // tan(2°)
                Box(roadPaintYellowMat, new Vector3(x, 0.125f, z),
                    new Vector3(0.28f, 0.03f, 3.1f), 2f);
            }
            foreach (float z in new[] { 26f, 74f, 122f, 170f })
                Disc(darkMetalMat, new Vector3(x0 + (z - 95f) * 0.0349f + 2.7f, 0.12f, z),
                    0.95f, 0.95f);
        }
        for (int i = 0; i < 4; i++)
        {
            float z0 = 2f + i * 48f;
            for (float x = -152f; x <= 152f; x += 9f)
            {
                bool nearCross = false;
                foreach (float rx in new[] { -115f, -69f, -23f, 23f, 69f, 115f, 161f })
                    if (Mathf.Abs(x - rx) < 7f) nearCross = true;
                if (nearCross) continue;
                float z = z0 + x * 0.0262f; // tan(1,5°)
                Box(roadPaintYellowMat, new Vector3(x, 0.125f, z),
                    new Vector3(3.1f, 0.03f, 0.28f), -1.5f);
            }
        }
        // Árvores de calçada da metrópole com canteiro.
        foreach (float rz in new[] { 42.5f, 90.5f })
            foreach (float x in new[] { -100f, -54f, -8f, 38f, 84f, 130f })
            {
                if (!Free(x, rz, 1.1f)) continue;
                Disc(concreteMat, new Vector3(x, 0.09f, rz), 2.3f, 2.3f);
                Broadleaf(x, rz, 0.82f);
            }
        // Praça pavimentada: disco de ladrilho, anel claro, canteiros, café.
        Disc(tileMat, new Vector3(-12f, 0.06f, 74f), 27f, 27f);
        Disc(creamMat, new Vector3(-12f, 0.075f, 74f), 20f, 20f);
        Disc(tileMat, new Vector3(-12f, 0.09f, 74f), 18.4f, 18.4f);
        for (int i = 0; i < 4; i++)
        {
            float a = i * 90f + 45f;
            float x = -12f + Mathf.Sin(a * Mathf.Deg2Rad) * 9.6f;
            float z = 74f + Mathf.Cos(a * Mathf.Deg2Rad) * 9.6f;
            Box(dirtMat, new Vector3(x, 0.22f, z), new Vector3(3.4f, 0.44f, 1.3f), a + 90f, true);
            for (int f = 0; f < 5; f++)
            {
                float fx = x + Mathf.Cos(a * Mathf.Deg2Rad) * (f - 2) * 0.65f;
                float fz = z - Mathf.Sin(a * Mathf.Deg2Rad) * (f - 2) * 0.65f;
                Flower(fx, fz);
            }
            Sph(bushMat, new Vector3(x, 0.62f, z), new Vector3(3.1f, 0.65f, 1.1f));
        }
        foreach (var t in new[] { new Vector2(-19.5f, 66.5f), new Vector2(-4.5f, 81.5f) })
        {
            Cyl(whiteMat, new Vector3(t.x, 0.72f, t.y), 1.15f, 0.08f, true);
            Cyl(darkMetalMat, new Vector3(t.x, 0.36f, t.y), 0.1f, 0.72f);
            Cyl(whiteMat, new Vector3(t.x, 1.5f, t.y), 0.07f, 1.9f);
            Cone(umbrellaMat, new Vector3(t.x, 2.55f, t.y), 2.9f, 0.85f, true);
            foreach (float sx in new[] { -1f, 1f })
            {
                Box(woodMat, new Vector3(t.x + sx * 0.95f, 0.45f, t.y),
                    new Vector3(0.5f, 0.08f, 0.5f), sx * 12f, true);
                Box(woodMat, new Vector3(t.x + sx * 1.18f, 0.78f, t.y),
                    new Vector3(0.08f, 0.62f, 0.5f), sx * 12f);
            }
        }
    }

    // ------------------------------------------------------------------
    // Praia viva: quiosques, esteiras, salva-vidas, vôlei, passarelas.
    // ------------------------------------------------------------------
    void BeachKiosk(float a, int variant)
    {
        Vector3 c = ArcPos(a, 20f);
        float yaw = -a * Mathf.Rad2Deg;
        var rot = Quaternion.Euler(0, yaw, 0);
        Vector3 fwd = rot * new Vector3(0, 0, -1f); // p/ o mar
        Vector3 right = rot * Vector3.right;
        Vector3 P(float lx, float ly, float o) =>
            c + right * lx + Vector3.up * ly + fwd * o;
        BoxR(creamMat, P(0, 1.2f, 0f), new Vector3(5.2f, 2.4f, 3.4f), rot, true);
        BoxR(glassMat, P(0, 1.55f, 1.74f), new Vector3(4.5f, 1.25f, 0.12f), rot);
        BoxR(woodMat, P(0, 1.08f, 2.05f), new Vector3(5.3f, 0.13f, 0.75f), rot, true);
        foreach (float sx in new[] { -2.7f, 2.7f })
            foreach (float sz in new[] { -1.9f, 2.15f })
            {
                Vector3 pp = P(sx, 1.6f, sz);
                Add(woodDarkMat, cylMesh, pp, Quaternion.identity,
                    new Vector3(0.2f, 3.2f, 0.2f), true);
            }
        Cone(thatchMat, P(0, 3.85f, 0.1f), 8.2f, 1.9f, true);
        Cone(thatchMat, P(0, 4.65f, 0.1f), 4.6f, 1.2f, true);
        BoxR(lampGlowMat, P(0, 2.92f, 2.2f), new Vector3(5.4f, 0.14f, 0.14f), rot);
        BoxR(boardMat, P(0, 2.62f, 1.86f), new Vector3(3.6f, 0.62f, 0.12f), rot);
        AddText(creamMat, "QUIOSQUE", P(0, 2.62f, 1.96f), 0.085f,
            180f - a * Mathf.Rad2Deg, 0.06f);
        for (int i = -1; i <= 1; i++)
        {
            Vector3 st = P(i * 1.7f, 0f, 3.1f);
            Cyl(i % 2 == 0 ? umbrellaMat : umbrellaMat2,
                new Vector3(st.x, 0.42f, st.z), 0.52f, 0.84f, true);
        }
        BoxR(woodMat, P(-3.4f, 0.5f, 0.6f), new Vector3(1f, 1f, 1f), rot, true);
        BoxR(woodMat, P(-3.3f, 1.45f, 0.5f), new Vector3(0.85f, 0.85f, 0.85f),
            rot * Quaternion.Euler(0, 18f, 0), true);
        Vector3 br = P(3.5f, 0f, 0.4f);
        Cyl(barrelMat, new Vector3(br.x, 0.55f, br.z), 0.85f, 1.1f, true);
        AddBoxCollider(c + Vector3.up * 1.3f, new Vector3(5.4f, 2.6f, 3.8f), rot);
    }

    void BuildBeachDetail()
    {
        int k = 0;
        foreach (float a in new[] { -0.52f, -0.30f, 0.32f, 0.54f })
            BeachKiosk(a, k++);
        // Esteiras listradas + guarda-sol + cooler + cadeira.
        for (int i = 0; i < 12; i++)
        {
            float a = -0.56f + i * 0.098f + Rnd(-0.02f, 0.02f);
            if (Mathf.Abs(a - 0.17f) < 0.07f) continue; // frente do posto/spawn
            Vector3 c = ArcPos(a, Rnd(24f, 33f));
            float yaw = Rnd(0f, 180f);
            var rot = Quaternion.Euler(0, yaw, 0);
            var towel = i % 3 == 0 ? umbrellaMat : i % 3 == 1 ? umbrellaMat2 : flowerPurpleMat;
            for (int sIdx = -1; sIdx <= 1; sIdx++)
                BoxR(sIdx == 0 ? creamMat : towel,
                    c + rot * new Vector3(0, 0.10f, sIdx * 0.58f),
                    new Vector3(1.85f, 0.055f, 0.56f), rot);
            Vector3 up = c + rot * new Vector3(1.25f, 0f, 0.4f);
            Cyl(whiteMat, new Vector3(up.x, 1.2f, up.z), 0.08f, 2.4f);
            Cone(i % 2 == 0 ? umbrellaMat2 : umbrellaMat,
                new Vector3(up.x, 2.6f, up.z), 3.3f, 1.05f, true);
            BoxR(whiteMat, c + rot * new Vector3(-1.15f, 0.28f, 0.75f),
                new Vector3(0.72f, 0.5f, 0.48f), rot);
            BoxR(towel, c + rot * new Vector3(-0.4f, 0.34f, -1.15f),
                new Vector3(0.62f, 0.07f, 1.15f), rot * Quaternion.Euler(-32f, 0, 0), true);
        }
        // Postos de salva-vidas.
        foreach (float a in new[] { -0.40f, 0.43f })
        {
            Vector3 c = ArcPos(a, 26f);
            float yaw = -a * Mathf.Rad2Deg;
            var rot = Quaternion.Euler(0, yaw, 0);
            Vector3 fwd = rot * new Vector3(0, 0, -1f);
            Vector3 right = rot * Vector3.right;
            foreach (float sx in new[] { -0.95f, 0.95f })
                foreach (float sz in new[] { -0.85f, 0.85f })
                {
                    Vector3 foot = c + right * sx * 1.25f + fwd * sz * 1.25f;
                    Vector3 top = c + right * sx + fwd * sz + Vector3.up * 2.7f;
                    CylR(woodDarkMat, (foot + top) * 0.5f,
                        new Vector3(0.17f, Vector3.Distance(foot, top), 0.17f),
                        Quaternion.FromToRotation(Vector3.up, (top - foot).normalized), true);
                }
            BoxR(whiteMat, c + Vector3.up * 3.55f, new Vector3(2.5f, 1.75f, 2.2f), rot, true);
            BoxR(glassMat, c + fwd * 1.13f + Vector3.up * 3.8f,
                new Vector3(2.1f, 0.85f, 0.1f), rot);
            BoxR(redMat, c + Vector3.up * 4.58f, new Vector3(2.9f, 0.18f, 2.6f), rot, true);
            BoxR(redMat, c + fwd * 1.16f + Vector3.up * 3.05f,
                new Vector3(0.72f, 0.2f, 0.08f), rot);
            BoxR(redMat, c + fwd * 1.16f + Vector3.up * 3.05f,
                new Vector3(0.2f, 0.72f, 0.08f), rot);
            BoxR(woodMat, c - fwd * 2.2f + Vector3.up * 1.35f,
                new Vector3(1.1f, 0.12f, 3.6f), rot * Quaternion.Euler(38f, 0, 0), true);
        }
        // Vôlei de praia com rede de verdade (fios) e linhas na areia.
        {
            Vector3 c = ArcPos(-0.16f, 29f);
            float yaw = 0.16f * Mathf.Rad2Deg;
            var rot = Quaternion.Euler(0, yaw, 0);
            Vector3 right = rot * Vector3.right;
            Vector3 fwd = rot * new Vector3(0, 0, -1f);
            foreach (float sx in new[] { -4.6f, 4.6f })
            {
                Vector3 pp = c + right * sx;
                Cyl(darkMetalMat, new Vector3(pp.x, 1.25f, pp.z), 0.14f, 2.5f, true);
            }
            BoxR(whiteMat, c + Vector3.up * 2.32f, new Vector3(9.2f, 0.14f, 0.05f), rot);
            for (int i = 0; i <= 8; i++)
                BoxR(whiteMat, c + right * (-4.4f + i * 1.1f) + Vector3.up * 1.85f,
                    new Vector3(0.035f, 0.85f, 0.035f), rot);
            foreach (float hy in new[] { 1.62f, 1.9f, 2.16f })
                BoxR(whiteMat, c + Vector3.up * hy, new Vector3(9.2f, 0.035f, 0.035f), rot);
            foreach (float sz in new[] { -4.2f, 4.2f })
                BoxR(roadPaintWhiteMat, c + fwd * sz + Vector3.up * 0.10f,
                    new Vector3(9.4f, 0.04f, 0.22f), rot);
            foreach (float sx in new[] { -4.7f, 4.7f })
                BoxR(roadPaintWhiteMat, c + right * sx + Vector3.up * 0.10f,
                    new Vector3(0.22f, 0.04f, 8.6f), rot);
            Sph(flowerYellowMat, c + right * 1.8f + fwd * 1.6f + Vector3.up * 0.32f,
                Vector3.one * 0.62f, true);
        }
        // Passarelas de madeira do calçadão até a areia.
        foreach (float a in new[] { -0.15f, 0.38f })
        {
            float yaw = -a * Mathf.Rad2Deg;
            for (int i = 0; i < 12; i++)
            {
                Vector3 pp = ArcPos(a, 11.6f + i * 1.05f);
                Box(i % 2 == 0 ? woodMat : woodDarkMat, pp + Vector3.up * 0.13f,
                    new Vector3(2.7f, 0.1f, 0.88f), yaw);
            }
            var rot = Quaternion.Euler(0, yaw, 0);
            Vector3 right = rot * Vector3.right;
            foreach (float sx in new[] { -1.42f, 1.42f })
            {
                Vector3 mid = ArcPos(a, 17.4f) + right * sx;
                BoxR(woodDarkMat, mid + Vector3.up * 0.78f,
                    new Vector3(0.09f, 0.09f, 12.6f), rot, true);
                for (int i = 0; i < 4; i++)
                {
                    Vector3 pp = ArcPos(a, 12.2f + i * 3.6f) + right * sx;
                    Cyl(woodDarkMat, new Vector3(pp.x, 0.4f, pp.z), 0.13f, 0.8f);
                }
            }
        }
    }

    void BuildClouds()
    {
        // Nuvens baratas: esferas achatadas translúcidas fundidas num
        // único mesh que deriva devagar (GO próprio).
        var cloudBatch = new Batch { mat = cloudMat, castShadow = false, receiveShadow = false };
        for (int i = 0; i < 15; i++)
        {
            float cx = Rnd(-280f, 280f), cy = Rnd(58f, 82f), cz = Rnd(-160f, 340f);
            float s = Rnd(15f, 30f);
            int puffs = RndInt(3, 6);
            for (int p = 0; p < puffs; p++)
            {
                cloudBatch.items.Add(new CombineInstance
                {
                    mesh = sphereMesh,
                    transform = Matrix4x4.TRS(
                        new Vector3(cx + Rnd(-0.55f, 0.55f) * s, cy + Rnd(-1.5f, 1.5f),
                            cz + Rnd(-0.28f, 0.28f) * s),
                        Quaternion.Euler(0, Rnd(0, 360), 0),
                        new Vector3(s * Rnd(0.8f, 1.25f), s * 0.30f, s * Rnd(0.5f, 0.75f)))
                });
                instanceCount++;
            }
        }
        var mesh = new Mesh { name = "FW_Clouds", indexFormat = IndexFormat.UInt32 };
        mesh.CombineMeshes(cloudBatch.items.ToArray(), true, true);
        mesh.RecalculateBounds();
        var go = new GameObject("Clouds");
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = cloudMat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        cloudRoot = go.transform;
    }

    // ------------------------------------------------------------------
    // Vegetação por região.
    // ------------------------------------------------------------------
    void BuildVegetation()
    {
        // Norte/morros/interior: floresta de pinheiros densa.
        Scatter(78, -205f, 205f, 192f, 362f, 1.6f,
            (x, z) => Pine(x, z, Rnd(0.85f, 1.55f)), 15f);
        Scatter(14, -190f, 190f, 168f, 205f, 1.6f,
            (x, z) => Pine(x, z, Rnd(0.8f, 1.25f)));
        // Subúrbios: frondosas nos quintais (grade das casas + jitter).
        for (int i = 0; i < 12; i++)
        {
            float hx = -120f + (i % 4) * 26f, hz = 30f + (i / 4) * 34f;
            foreach (var off in new[] { new Vector2(-9.5f, -7f), new Vector2(9.5f, 6f) })
            {
                float x = hx + off.x + Rnd(-1.5f, 1.5f);
                float z = hz + off.y + Rnd(-1.5f, 1.5f);
                if (Free(x, z, 1.2f)) Broadleaf(x, z, Rnd(0.85f, 1.2f));
            }
            float bushX = hx + Rnd(-6f, 6f);
            if (Free(bushX, hz - 6.4f, 0.4f)) Bush(bushX, hz - 6.4f, Rnd(0.8f, 1.2f));
            for (int f = 0; f < 4; f++)
            {
                float fx = hx + Rnd(-6.5f, 6.5f), fz = hz + Rnd(-7.5f, -5.8f);
                if (Free(fx, fz, 0.2f)) Flower(fx, fz);
            }
        }
        // Praça e calçadas da metrópole.
        foreach (var p in new[] { new Vector2(-15f, 62f), new Vector2(-5f, 62f),
                                  new Vector2(-15f, 86f), new Vector2(-5f, 86f) })
            Broadleaf(p.x, p.y, Rnd(0.95f, 1.15f));
        Scatter(20, -155f, 155f, 8f, 168f, 1.4f, (x, z) =>
        {
            if (RoadClearance(x, z) < 4.5f) Broadleaf(x, z, Rnd(0.8f, 1.1f));
        });
        Scatter(26, -160f, 160f, 0f, 175f, 0.8f, (x, z) => Bush(x, z, Rnd(0.7f, 1.3f)));
        Scatter(34, -30f, 30f, 55f, 95f, 0.5f, (x, z) => Flower(x, z));
        // Palmeiras extras na praia/orla (pôr do sol das referências).
        foreach (float x in new[] { -84f, -64f, -38f, 52f, 70f, 84f })
        {
            float a = Mathf.Asin(Mathf.Clamp(x / 150f, -0.62f, 0.62f));
            Vector3 p = new Vector3(Mathf.Sin(a) * 150f, 0, -Mathf.Cos(a) * 150f + 118f);
            Vector3 side = new Vector3(Mathf.Sin(a), 0, -Mathf.Cos(a));
            Vector3 tp = p + side * 16.5f;
            if (Free(tp.x, tp.z, 1f)) Palm(tp.x, tp.z, a + Mathf.PI + Rnd(-0.4f, 0.4f));
        }
        // Leste seco/industrial: cactos, mato seco, árvores mortas.
        Scatter(17, 128f, 215f, 8f, 185f, 1.6f, (x, z) => Cactus(x, z, Rnd(0.8f, 1.5f)));
        Scatter(46, 120f, 220f, 0f, 195f, 0.4f, (x, z) => Tuft(grassDryMat, x, z, Rnd(0.55f, 1.0f)));
        Scatter(7, 130f, 210f, 10f, 180f, 1.8f, (x, z) => DeadTree(x, z, Rnd(0.85f, 1.3f)));
        Scatter(12, 120f, 215f, 0f, 190f, 0.8f, (x, z) => Bush(x, z, Rnd(0.55f, 0.9f)));
        // Fazenda/interior: frondosas de sombra, arbustos, flores, grama alta.
        Scatter(12, -125f, 60f, 185f, 252f, 1.8f, (x, z) => Broadleaf(x, z, Rnd(0.95f, 1.35f)));
        Scatter(30, -150f, 150f, 180f, 290f, 0.7f, (x, z) => Bush(x, z, Rnd(0.8f, 1.5f)));
        Scatter(30, -120f, 40f, 190f, 250f, 0.5f, (x, z) => Flower(x, z));
        Scatter(150, -190f, 190f, 178f, 300f, 0.5f,
            (x, z) => Tuft(grassMat, x, z, Rnd(0.6f, 1.25f)), 10f);
        Scatter(60, -170f, 170f, -8f, 175f, 0.5f,
            (x, z) => Tuft(grassMat, x, z, Rnd(0.45f, 0.8f)));
        // Pedras e troncos caídos (norte e margens).
        Scatter(30, -200f, 200f, 185f, 350f, 1.2f,
            (x, z) => Rock(x, z, Rnd(0.55f, 1.7f), Rnd() < 0.45f), 16f);
        Scatter(8, 120f, 215f, 0f, 190f, 1.2f,
            (x, z) => Rock(x, z, Rnd(0.5f, 1.2f), false));
        Scatter(13, -180f, 180f, 190f, 320f, 1.4f, (x, z) => FallenLog(x, z), 12f);
    }

    // ------------------------------------------------------------------
    // Construção única + ciclo noturno/névoa.
    // ------------------------------------------------------------------
    void Build()
    {
        built = true;
        root = transform;
        var colGo = new GameObject("Colliders");
        colGo.transform.SetParent(root, false);
        collidersRoot = colGo.transform;
        MakeMaterials();
        MakeMeshes();
        BuildVegetation();
        BuildRiverLakeBridge();
        BuildWaterfall();
        BuildFrontierSign();
        BuildMirante();
        BuildFarm();
        BuildPlazaAndBeach();
        BuildCityLights();
        // Camada de detalhe: falha numa seção não derruba o mundo inteiro.
        try { BuildFacadeDepth(); }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_WORLD_FACADE_FAIL " + e.Message); }
        try { BuildStreetDetail(); }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_WORLD_STREET_FAIL " + e.Message); }
        try { BuildBeachDetail(); }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_WORLD_BEACH_FAIL " + e.Message); }
        BuildClouds();
        FlushBatches(root);
        Debug.Log("FRONTIER_WORLD_BUILT instances=" + instanceCount
            + " colliders=" + colliderCount
            + " renderers~" + GetComponentsInChildren<MeshRenderer>().Length);
    }

    static float NightFactor(float timeOfDay)
    {
        float s = Mathf.Sin((timeOfDay - 6f) / 12f * Mathf.PI);
        float n = Mathf.Clamp01((0.14f - s) / 0.38f);
        return n * n * (3f - 2f * n);
    }

    void SetEmission(Material mat, Color color, float intensity)
    {
        if (mat == null) return;
        Color c = color * intensity;
        if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", c);
        if (mat.HasProperty("_EmissiveColor")) mat.SetColor("_EmissiveColor", c);
    }

    void Update()
    {
        if (!built || FrontierGame.I == null) return;
        float night = NightFactor(FrontierGame.I.timeOfDay);
        SetEmission(lampGlowMat, new Color(1f, 0.75f, 0.45f), 0.15f + 3.4f * night);
        SetEmission(windowWarmMat, new Color(1f, 0.80f, 0.50f), 0.04f + 2.3f * night);
        SetEmission(windowCoolMat, new Color(0.65f, 0.85f, 1f), 0.04f + 1.9f * night);
        SetEmission(signGlowMat, new Color(1f, 0.97f, 0.90f), 0.03f + 0.65f * night);
        float flicker = 0.93f + 0.07f * Mathf.Sin(Time.time * 31f)
            + (Mathf.Sin(Time.time * 3.9f) > 0.965f ? -0.45f : 0f);
        SetEmission(neonPinkMat, new Color(1f, 0.25f, 0.65f),
            (0.25f + 3.2f * night) * Mathf.Clamp01(flicker));
        SetEmission(neonCyanMat, new Color(0.25f, 0.90f, 1f), 0.25f + 3.0f * night);
        SetEmission(neonOrangeMat, new Color(1f, 0.55f, 0.15f), 0.25f + 3.0f * night);
        SetEmission(neonGreenMat, new Color(0.35f, 1f, 0.45f), 0.25f + 2.8f * night);
        foreach (var l in nightLights)
        {
            l.enabled = night > 0.03f;
            l.intensity = 46f * night;
        }
        // Vida ambiente barata: nuvens derivam, moinho gira, espuma pulsa,
        // véu da cachoeira respira.
        if (cloudRoot != null)
            cloudRoot.position = new Vector3(
                Mathf.PingPong(Time.time * 0.55f, 56f) - 28f, 0f, 0f);
        if (windmillRotor != null)
            windmillRotor.Rotate(0f, 0f, 26f * Time.deltaTime);
        if (foamDisc != null)
        {
            float s = 1f + 0.07f * Mathf.Sin(Time.time * 2.3f);
            foamDisc.localScale = new Vector3(11f * s, 1f, 7f * s);
        }
        if (fallMat != null && fallMat.HasProperty("_BaseColor"))
        {
            var c = fallMat.GetColor("_BaseColor");
            c.a = 0.50f + 0.09f * Mathf.Sin(Time.time * 3.1f);
            fallMat.SetColor("_BaseColor", c);
        }
    }

    void LateUpdate()
    {
        // Névoa de vale ao amanhecer/entardecer. Roda depois do
        // FrontierGame (que fixa a densidade base) e não briga com a
        // chuva: chovendo, quem manda é o jogo.
        if (!built || FrontierGame.I == null || FrontierGame.I.raining) return;
        float t = FrontierGame.I.timeOfDay;
        float dawn = Mathf.Exp(-Mathf.Pow((t - 6.7f) / 1.15f, 2f));
        float dusk = Mathf.Exp(-Mathf.Pow((t - 18.4f) / 1.05f, 2f));
        float night = NightFactor(t);
        RenderSettings.fog = true;
        RenderSettings.fogDensity = 0.0016f + 0.0026f * dawn + 0.0013f * dusk;
        Color day = new Color(0.75f, 0.83f, 0.92f);
        Color warm = new Color(0.97f, 0.74f, 0.54f);
        Color nightCol = new Color(0.07f, 0.10f, 0.17f);
        Color c = Color.Lerp(day, warm, Mathf.Max(dawn, dusk) * 0.75f);
        RenderSettings.fogColor = Color.Lerp(c, nightCol, night * 0.85f);
    }
}
