using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Monta a cena base "Costa Dourada" por código (batchmode):
// avenida curva (não quadrada), calçadas, prédios variados com textura
// PBR CC0, palmeiras, mar, personagem, carro dirigível, HUD/minimapa/menu.
public static class Bootstrap
{
    static int matCount;
    static Texture2D Tex(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        return AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/" + name);
    }

    // Material PBR completo: base + normal map + smoothness/metallic.
    // set: prefixo das texturas (ex. "asphalt" -> asphalt_diff/nor/rough.jpg)
    static Material Pbr(string set, Color tint, float tiling = 1f, float smooth = 0.25f, float metallic = 0f)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        var diff = Tex(set + "_diff.jpg");
        if (diff)
        {
            m.SetTexture("_BaseMap", diff);
            m.SetTextureScale("_BaseMap", new Vector2(tiling, tiling));
        }
        var nor = Tex(set + "_nor.jpg");
        if (nor && !set.StartsWith("facade"))
        {
            m.SetTexture("_BumpMap", nor);
            m.SetTextureScale("_BumpMap", new Vector2(tiling, tiling));
            m.SetFloat("_BumpScale", 1.2f);
            m.EnableKeyword("_NORMALMAP");
        }
        m.SetColor("_BaseColor", tint);
        m.SetFloat("_Smoothness", smooth);
        m.SetFloat("_Metallic", metallic);
        if (set.StartsWith("facade") && diff)
        {
            // Janelas acesas: emissao com a propria textura da fachada.
            m.SetTexture("_EmissionMap", diff);
            m.SetTextureScale("_EmissionMap", new Vector2(tiling, tiling));
            m.SetColor("_EmissionColor", new Color(0.55f, 0.5f, 0.42f));
            m.EnableKeyword("_EMISSION");
        }
        System.IO.Directory.CreateDirectory("Assets/Materials");
        AssetDatabase.CreateAsset(m, "Assets/Materials/Mat" + (matCount++) + ".mat"); EditorUtility.SetDirty(m);
        return m;
    }

    static Material Mat(string tex, Color tint, float tiling = 1f, float smooth = 0.2f)
    {
        if (!string.IsNullOrEmpty(tex) && tex.EndsWith("_diff.jpg"))
            return Pbr(tex.Substring(0, tex.Length - 9), tint, tiling, smooth);
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        if (!string.IsNullOrEmpty(tex))
        {
            var t = Tex(tex);
            if (t) { m.SetTexture("_BaseMap", t); m.SetTextureScale("_BaseMap", new Vector2(tiling, tiling)); }
        }
        m.SetColor("_BaseColor", tint);
        m.SetFloat("_Smoothness", smooth);
        System.IO.Directory.CreateDirectory("Assets/Materials");
        AssetDatabase.CreateAsset(m, "Assets/Materials/Mat" + (matCount++) + ".mat"); EditorUtility.SetDirty(m);
        return m;
    }

    // Instancia modelo FBX CC0 com material PBR aplicado a todos os renderers.
    static GameObject Model(string fbx, Vector3 pos, float yaw, float scale, Material mat, Transform parent = null)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/" + fbx);
        if (!prefab) { Debug.LogWarning("REALCITY_MODEL_MISSING " + fbx); return null; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        go.transform.position = pos;
        go.transform.rotation = Quaternion.Euler(0, yaw, 0);
        go.transform.localScale = Vector3.one * scale;
        if (mat != null)
            foreach (var r in go.GetComponentsInChildren<Renderer>()) r.sharedMaterial = mat;
        if (parent) go.transform.SetParent(parent, true);
        return go;
    }

    static GameObject Box(string name, Vector3 pos, Vector3 scale, Material mat, float yaw = 0f, Transform parent = null)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name; go.transform.position = pos; go.transform.localScale = scale;
        go.transform.rotation = Quaternion.Euler(0, yaw, 0);
        go.GetComponent<MeshRenderer>().sharedMaterial = mat;
        if (parent) go.transform.SetParent(parent, true);
        return go;
    }

    [MenuItem("RealCity/Build Base Scene")]
    public static void BuildScene()
    {
        // Limpa materiais da rodada anterior (nomes MatN reutilizados
        // faziam o CreateAsset falhar e a cena usar material cinza).
        matCount = 0;
        if (AssetDatabase.IsValidFolder("Assets/Materials"))
            foreach (var guid in AssetDatabase.FindAssets("", new[] { "Assets/Materials" }))
                AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(guid));
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var asphalt = Mat("asphalt_diff.jpg", new Color(2.3f, 2.3f, 2.35f), 6f, 0.35f);
        var sidewalk = Mat("sidewalk_diff.jpg", new Color(1.9f, 1.85f, 1.75f), 8f);
        var facade = Mat("facade_diff.jpg", new Color(1f, 0.95f, 0.88f), 3f);
        var sand = Mat("sand_diff.jpg", Color.white, 10f);
        var grass = Mat(null, new Color(0.45f, 0.72f, 0.38f));
        var water = Mat(null, new Color(0.1f, 0.45f, 0.65f), 1f, 0.9f);
        var trunk = Mat(null, new Color(0.45f, 0.32f, 0.2f));
        var leaf = Mat(null, new Color(0.18f, 0.5f, 0.25f));
        var paint = Mat(null, new Color(0.75f, 0.08f, 0.1f), 1f, 0.85f);
        var dark = Mat(null, new Color(0.08f, 0.08f, 0.1f), 1f, 0.6f);
        var skin = Mat(null, new Color(0.72f, 0.5f, 0.38f));
        var shirt = Mat(null, new Color(0.15f, 0.35f, 0.6f));
        var pants = Mat(null, new Color(0.12f, 0.12f, 0.2f));

        // Sol + céu
        var sun = new GameObject("Sun");
        var light = sun.AddComponent<Light>();
        light.type = LightType.Directional; light.intensity = 3.2f;
        light.color = new Color(1f, 0.92f, 0.8f);
        light.shadows = LightShadows.Soft; light.shadowStrength = 0.15f; light.shadowBias = 0.05f; light.shadowNormalBias = 0.6f;
        sun.transform.rotation = Quaternion.Euler(50f, -18f, 0f); // luz viaja do mar (-z) p/ cidade (+z): ilumina fachadas da orla
        // Céu HDRI CC0 (Poly Haven Golden Bay) como skybox panorâmico
        var skyMat = new Material(Shader.Find("Skybox/Procedural"));
        skyMat.SetFloat("_Exposure", 1.25f);
        skyMat.SetFloat("_AtmosphereThickness", 0.85f);
        skyMat.SetColor("_SkyTint", new Color(0.35f, 0.58f, 0.92f));
        skyMat.SetColor("_GroundColor", new Color(0.45f, 0.42f, 0.36f));
        AssetDatabase.CreateAsset(skyMat, "Assets/Materials/SkyMat.mat");
        RenderSettings.skybox = skyMat;
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.62f, 0.72f, 0.88f);
        RenderSettings.ambientEquatorColor = new Color(0.55f, 0.58f, 0.6f);
        RenderSettings.ambientGroundColor = new Color(0.38f, 0.34f, 0.28f);
        RenderSettings.ambientIntensity = 1.45f;
        RenderSettings.reflectionIntensity = 1.1f;
        var volGo = new GameObject("GlobalVolume");
        var vol = volGo.AddComponent<Volume>(); vol.isGlobal = true;
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        var ca = profile.Add<ColorAdjustments>(); ca.postExposure.Override(0.6f); ca.saturation.Override(14f); ca.contrast.Override(6f);
        var tm = profile.Add<Tonemapping>(); tm.mode.Override(TonemappingMode.ACES);
        System.IO.Directory.CreateDirectory("Assets/Settings");
        AssetDatabase.CreateAsset(profile, "Assets/Settings/RealCityVolume.asset");
        vol.sharedProfile = profile;
        var bloom = profile.Add<Bloom>(); bloom.intensity.Override(0.25f); bloom.threshold.Override(1.1f);
        var vig = profile.Add<Vignette>(); vig.intensity.Override(0.22f);
        RenderSettings.fog = true; RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogDensity = 0.0016f;
        RenderSettings.fogColor = new Color(0.75f, 0.83f, 0.92f);

        // Chão, praia e mar
        Box("Ground", new Vector3(0, -0.25f, 40), new Vector3(500, 0.5f, 500), grass);
        Box("Beach", new Vector3(0, 0.02f, -55), new Vector3(500, 0.1f, 45), sand);
        var sea = Box("Sea", new Vector3(0, -0.15f, -140), new Vector3(600, 0.1f, 130), water);
        Object.DestroyImmediate(sea.GetComponent<Collider>());

        // Avenida curva da orla: segmentos seguindo um arco (nada de grade quadrada)
        var city = new GameObject("City").transform;
        for (int i = 0; i < 28; i++)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, i / 27f);
            float r = 150f;
            Vector3 p = new Vector3(Mathf.Sin(a) * r, 0.06f, -Mathf.Cos(a) * r + 118f);
            float yaw = -a * Mathf.Rad2Deg;
            Box("Road" + i, p, new Vector3(13f, 0.12f, 15f), asphalt, yaw, city);
            Vector3 side = new Vector3(Mathf.Sin(a), 0, -Mathf.Cos(a)); // radial p/ mar
            Box("WalkA" + i, p + side * 8.6f + Vector3.up * 0.05f, new Vector3(4.4f, 0.2f, 15f), sidewalk, yaw, city);
            Box("WalkB" + i, p - side * 8.6f + Vector3.up * 0.05f, new Vector3(4.4f, 0.2f, 15f), sidewalk, yaw, city);
            // Prédios variados do lado da cidade, alturas e tons diferentes
            if (i % 2 == 0)
            {
                float h = 14f + ((i * 37) % 5) * 7f;
                var tint = Color.HSVToRGB(0.08f + (i % 5) * 0.03f, 0.25f, 0.95f);
                Box("Building" + i, p - side * 20f + Vector3.up * h / 2f,
                    new Vector3(16f, h, 14f),
                    Pbr("facade_real_" + (i / 2 % 4), tint, 2.2f, 0.3f), yaw, city);
            }
            // Palmeiras do lado da praia
            if (i % 3 == 0)
            {
                Vector3 tp = p + side * 13f;
                var trunkGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                trunkGo.name = "PalmTrunk" + i;
                trunkGo.transform.position = tp + Vector3.up * 3.2f;
                trunkGo.transform.localScale = new Vector3(0.45f, 3.2f, 0.45f);
                trunkGo.transform.rotation = Quaternion.Euler(6f, yaw, 4f);
                trunkGo.GetComponent<MeshRenderer>().sharedMaterial = trunk;
                trunkGo.transform.SetParent(city, true);
                for (int f = 0; f < 6; f++)
                {
                    var frond = Box("Frond" + i + "_" + f, tp + Vector3.up * 6.6f,
                        new Vector3(0.5f, 0.06f, 3.4f), leaf, f * 60f, city);
                    frond.transform.rotation = Quaternion.Euler(-28f, f * 60f, 0f);
                    Object.DestroyImmediate(frond.GetComponent<Collider>());
                }
            }
        }
        // Rua transversal suave + praça
        for (int i = 0; i < 10; i++)
            Box("CrossRoad" + i, new Vector3(Mathf.Sin(i * 0.16f) * 9f, 0.06f, -20f + i * 15f),
                new Vector3(11f, 0.12f, 16f), asphalt, Mathf.Cos(i * 0.16f) * 9f, city);

        // ===== Cidade maior: quarteirões internos + prédios/props CC0 =====
        var blockMat = Mat("building_block_city-block-filler_body_basecolor.jpg", Color.white, 1f, 0.35f);
        for (int bx = -3; bx <= 3; bx++)
        for (int bz = 0; bz < 4; bz++)
        {
            if (bx == 0 && bz < 2) continue; // respiro da rua transversal/praça
            float x = bx * 46f + ((bz * 13 + bx * 7) % 5) - 2f;
            float z = 26f + bz * 48f;
            float yawB = ((bx + bz) % 3 - 1) * 4f;
            if ((bx + bz) % 2 == 0)
            {
                var b = Model("building_block.fbx", new Vector3(x, 0f, z), yawB, 1.6f, blockMat, city);
                if (b) { var col = b.AddComponent<BoxCollider>(); col.size = new Vector3(16f, 22f, 20f); col.center = new Vector3(0, 11f, 0); }
            }
            else
            {
                float h = 18f + (((bx * 31 + bz * 17) % 4 + 4) % 4) * 9f;
                var tint = Color.HSVToRGB(0.05f + ((bx + bz + 8) % 6) * 0.035f, 0.28f, 0.96f);
                Box("Tower" + bx + "_" + bz, new Vector3(x, h / 2f, z), new Vector3(20f, h, 18f),
                    Pbr("facade_real_" + ((bx + bz + 8) % 4), tint, 2.6f, 0.35f), yawB, city);
            }
        }
        // Ruas internas (grade suave, levemente rotacionada — não quadrada)
        for (int i = -3; i <= 3; i++)
            Box("InnerRoadX" + i, new Vector3(i * 46f + 23f, 0.05f, 95f), new Vector3(11f, 0.1f, 210f), asphalt, 2f, city);
        for (int i = 0; i < 4; i++)
            Box("InnerRoadZ" + i, new Vector3(0, 0.05f, 2f + i * 48f), new Vector3(330f, 0.1f, 11f), asphalt, -1.5f, city);
        // Props CC0 na orla: postes e bancos
        var lampMat = Mat("prop_lamp_street_lamp_01_diff.jpg", Color.white, 1f, 0.5f);
        var benchMat = Mat("prop_bench_painted_wooden_bench_diff.jpg", Color.white, 1f, 0.3f);
        for (int i = 0; i < 28; i += 2)
        {
            float a = Mathf.Lerp(-0.62f, 0.62f, i / 27f);
            Vector3 p = new Vector3(Mathf.Sin(a) * 150f, 0f, -Mathf.Cos(a) * 150f + 118f);
            Vector3 side = new Vector3(Mathf.Sin(a), 0, -Mathf.Cos(a));
            Model("prop_lamp.fbx", p + side * 7.6f, -a * Mathf.Rad2Deg, 1.15f, lampMat, city);
            if (i % 4 == 0)
                Model("prop_bench.fbx", p + side * 10.5f, -a * Mathf.Rad2Deg + 180f, 1.1f, benchMat, city);
        }
        // Morros estilo RDR2 ao fundo + estrada de terra rural
        var hillMat = Mat(null, new Color(0.42f, 0.48f, 0.3f), 1f, 0.05f);
        var rockMat = Mat(null, new Color(0.5f, 0.44f, 0.38f), 1f, 0.1f);
        for (int i = 0; i < 7; i++)
        {
            float x = -260f + i * 85f;
            var hill = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            hill.name = "Hill" + i;
            hill.transform.position = new Vector3(x, -18f, 300f + (i % 3) * 45f);
            hill.transform.localScale = new Vector3(150f, 62f + (i % 3) * 16f, 110f);
            hill.GetComponent<MeshRenderer>().sharedMaterial = i % 2 == 0 ? hillMat : rockMat;
            hill.transform.SetParent(city, true);
        }
        for (int i = 0; i < 12; i++)
            Box("DirtRoad" + i, new Vector3(Mathf.Sin(i * 0.35f) * 26f, 0.04f, 200f + i * 16f),
                new Vector3(7f, 0.08f, 17f), sand, Mathf.Cos(i * 0.35f) * 16f, city);

        // Personagem (1,8 m): cápsula com cabeça/tronco/pernas modelados simples
        var player = new GameObject("Player");
        player.transform.position = new Vector3(0, 1.05f, -32f);
        player.transform.rotation = Quaternion.Euler(0, 90f, 0);
        var cc = player.AddComponent<CharacterController>();
        cc.height = 1.8f; cc.radius = 0.32f; cc.center = new Vector3(0, -0.15f, 0);
        var pc = player.AddComponent<PlayerController>();
        // Modelo humano CC0 (Grab3D Man in T-Shirt) com textura PBR;
        // primitivas só como reserva se o FBX faltar.
        var charMat = Mat("char_rafa_rig_basecolor.jpg", Color.white, 1f, 0.35f);
        var charModel = Model("char_rafa.fbx", Vector3.zero, 0f, 1f, charMat, null);
        if (charModel)
        {
            charModel.transform.SetParent(player.transform, false);
            charModel.transform.localPosition = Vector3.zero;
            charModel.transform.localRotation = Quaternion.identity;
            foreach (var c in charModel.GetComponentsInChildren<Collider>()) Object.DestroyImmediate(c);
            // Normaliza: 1,8 m de altura, pés no chão, centro no jogador.
            var cb = new Bounds(charModel.transform.position, Vector3.zero);
            foreach (var r in charModel.GetComponentsInChildren<Renderer>()) cb.Encapsulate(r.bounds);
            float cs = 1.8f / Mathf.Max(cb.size.y, 0.01f);
            charModel.transform.localScale = Vector3.one * cs;
            var cb2 = new Bounds(charModel.transform.position, Vector3.zero);
            foreach (var r in charModel.GetComponentsInChildren<Renderer>()) cb2.Encapsulate(r.bounds);
            var off = player.transform.position - new Vector3(cb2.center.x, cb2.min.y, cb2.center.z);
            charModel.transform.position += off + new Vector3(0, -0.92f, 0);
            Debug.Log("REALCITY_CHAR_BOUNDS size=" + cb.size + " scale=" + cs);
        }
        else
        {
            void Part(string n, PrimitiveType t, Vector3 lp, Vector3 ls, Material m)
            {
                var g = GameObject.CreatePrimitive(t); g.name = n;
                g.transform.SetParent(player.transform, false);
                g.transform.localPosition = lp; g.transform.localScale = ls;
                g.GetComponent<MeshRenderer>().sharedMaterial = m;
                Object.DestroyImmediate(g.GetComponent<Collider>());
            }
            Part("Torso", PrimitiveType.Capsule, new Vector3(0, 0.15f, 0), new Vector3(0.52f, 0.42f, 0.34f), shirt);
            Part("Head", PrimitiveType.Sphere, new Vector3(0, 0.78f, 0), new Vector3(0.3f, 0.34f, 0.3f), skin);
            Part("LegL", PrimitiveType.Capsule, new Vector3(-0.14f, -0.55f, 0), new Vector3(0.2f, 0.42f, 0.22f), pants);
            Part("LegR", PrimitiveType.Capsule, new Vector3(0.14f, -0.55f, 0), new Vector3(0.2f, 0.42f, 0.22f), pants);
        }

        // Carro dirigível com WheelColliders
        var car = new GameObject("Car");
        car.transform.position = new Vector3(9f, 0.7f, -32f);
        car.transform.rotation = Quaternion.Euler(0, 90f, 0);
        var rb = car.AddComponent<Rigidbody>();
        var carMat = Mat("car_mint_gt_diffuse.jpg", Color.white, 1f, 0.8f);
        var carModel = Model("car_mint_gt.fbx", Vector3.zero, 0f, 1f, carMat, null);
        if (carModel)
        {
            carModel.transform.SetParent(car.transform, false);
            carModel.transform.localPosition = new Vector3(0, -0.42f, 0);
            carModel.transform.localRotation = Quaternion.identity;
            foreach (var c in carModel.GetComponentsInChildren<Collider>()) Object.DestroyImmediate(c);
            // rodas do modelo somem: quem gira são os meshes dos WheelColliders
            foreach (var t in carModel.GetComponentsInChildren<Transform>())
                if (t.name.StartsWith("wheel")) t.gameObject.SetActive(false);
            var kb = new Bounds(car.transform.position, Vector3.zero);
            foreach (var r in carModel.GetComponentsInChildren<Renderer>()) kb.Encapsulate(r.bounds);
            Debug.Log("REALCITY_CAR_BOUNDS center=" + kb.center + " size=" + kb.size);
            var bodyCol = car.AddComponent<BoxCollider>();
            bodyCol.size = new Vector3(1.9f, 0.75f, 4.8f); bodyCol.center = new Vector3(0, 0.25f, 0);
        }
        else
        {
            var body = Box("Body", Vector3.zero, new Vector3(1.85f, 0.55f, 4.8f), paint, 0, car.transform);
            body.transform.localPosition = new Vector3(0, 0.15f, 0);
            var cabin = Box("Cabin", Vector3.zero, new Vector3(1.65f, 0.5f, 2.3f), dark, 0, car.transform);
            cabin.transform.localPosition = new Vector3(0, 0.65f, -0.2f);
        }
        var carCtl = car.AddComponent<CarController>();
        WheelCollider Wheel(string n, Vector3 lp, out Transform mesh)
        {
            var holder = new GameObject(n); holder.transform.SetParent(car.transform, false);
            holder.transform.localPosition = lp;
            var col = holder.AddComponent<WheelCollider>();
            col.radius = 0.34f; col.suspensionDistance = 0.22f;
            var spring = col.suspensionSpring; spring.spring = 42000f; spring.damper = 4500f;
            col.suspensionSpring = spring;
            var m = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            m.name = n + "Mesh"; m.transform.localScale = new Vector3(0.68f, 0.13f, 0.68f);
            m.transform.rotation = Quaternion.Euler(0, 0, 90f);
            m.GetComponent<MeshRenderer>().sharedMaterial = dark;
            Object.DestroyImmediate(m.GetComponent<Collider>());
            mesh = m.transform;
            return col;
        }
        carCtl.fl = Wheel("FL", new Vector3(-0.82f, -0.25f, 1.55f), out carCtl.flMesh);
        carCtl.fr = Wheel("FR", new Vector3(0.82f, -0.25f, 1.55f), out carCtl.frMesh);
        carCtl.rl = Wheel("RL", new Vector3(-0.82f, -0.25f, -1.55f), out carCtl.rlMesh);
        carCtl.rr = Wheel("RR", new Vector3(0.82f, -0.25f, -1.55f), out carCtl.rrMesh);


        // ===== PROJECT FRONTIER: regiões + vida =====
        // Subúrbios (oeste): casas com telhado, cercas e árvores.
        var roofMat = Mat(null, new Color(0.55f, 0.25f, 0.18f));
        var wallMat = Mat(null, new Color(0.92f, 0.86f, 0.74f));
        for (int i = 0; i < 12; i++)
        {
            float x = -120f + (i % 4) * 26f, z = 30f + (i / 4) * 34f;
            Box("House" + i, new Vector3(x, 2.2f, z), new Vector3(11f, 4.4f, 9f), wallMat, (i % 3 - 1) * 6f, city);
            var roof = Box("Roof" + i, new Vector3(x, 5.4f, z), new Vector3(12f, 0.5f, 10f), roofMat, (i % 3 - 1) * 6f, city);
            roof.transform.rotation = Quaternion.Euler(0, (i % 3 - 1) * 6f, 14f);
        }
        // Industrial (leste): galpões, contêineres, chaminés.
        var shedMat = Mat(null, new Color(0.45f, 0.5f, 0.55f), 1f, 0.5f);
        for (int i = 0; i < 6; i++)
        {
            float x = 105f + (i % 3) * 38f, z = 40f + (i / 3) * 55f;
            Box("Warehouse" + i, new Vector3(x, 5f, z), new Vector3(28f, 10f, 20f), shedMat, (i % 2) * 8f - 4f, city);
            Box("Container" + i, new Vector3(x - 18f, 1.3f, z + 8f), new Vector3(6f, 2.6f, 2.4f),
                Mat(null, Color.HSVToRGB(i * 0.14f, 0.7f, 0.8f)), i * 17f, city);
        }
        // Interior/fazenda (norte): celeiro, silo, cerca, fardos.
        Box("Barn", new Vector3(-55f, 4f, 225f), new Vector3(16f, 8f, 12f),
            Mat(null, new Color(0.62f, 0.2f, 0.16f)), 10f, city);
        var silo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        silo.name = "Silo"; silo.transform.position = new Vector3(-38f, 7f, 228f);
        silo.transform.localScale = new Vector3(5f, 7f, 5f);
        silo.GetComponent<MeshRenderer>().sharedMaterial = shedMat; silo.transform.SetParent(city, true);
        for (int i = 0; i < 10; i++)
            Box("Hay" + i, new Vector3(-80f + i * 11f, 0.8f, 205f + (i % 3) * 9f),
                new Vector3(1.6f, 1.6f, 1.6f), Mat(null, new Color(0.85f, 0.7f, 0.35f)), i * 23f, city);
        // Posto da orla (objetivo da missão 1) + loja.
        Box("GasStation", new Vector3(26f, 2.6f, -18f), new Vector3(14f, 5.2f, 10f), wallMat, 0, city);
        Box("GasCanopy", new Vector3(26f, 5.6f, -26f), new Vector3(16f, 0.4f, 9f),
            Mat(null, new Color(0.9f, 0.45f, 0.1f)), 0, city);

        GameObject SimpleCar(string name, Vector3 pos, Color color, Transform parent)
        {
            var root = new GameObject(name); root.transform.position = pos; root.transform.SetParent(parent, true);
            var b = Box(name + "Body", Vector3.zero, new Vector3(1.85f, 0.6f, 4.7f),
                Mat(null, color, 1f, 0.8f), 0, root.transform); b.transform.localPosition = new Vector3(0, 0.35f, 0);
            var c = Box(name + "Cabin", Vector3.zero, new Vector3(1.65f, 0.55f, 2.2f), dark, 0, root.transform);
            c.transform.localPosition = new Vector3(0, 0.9f, -0.2f);
            foreach (var wp in new[]{new Vector3(-0.82f,0,1.5f),new Vector3(0.82f,0,1.5f),
                                     new Vector3(-0.82f,0,-1.5f),new Vector3(0.82f,0,-1.5f)})
            {
                var w = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                w.transform.SetParent(root.transform, false); w.transform.localPosition = wp;
                w.transform.localScale = new Vector3(0.66f, 0.14f, 0.66f);
                w.transform.rotation = Quaternion.Euler(0, 0, 90f);
                w.GetComponent<MeshRenderer>().sharedMaterial = dark;
                Object.DestroyImmediate(w.GetComponent<Collider>());
            }
            return root;
        }
        // Trânsito na avenida curva.
        for (int i = 0; i < 8; i++)
        {
            var tc = SimpleCar("Traffic" + i, Vector3.zero,
                Color.HSVToRGB(i * 0.12f, 0.65f, 0.9f), city);
            var drv = tc.AddComponent<TrafficCar>();
            drv.angle = i * 0.16f - 0.55f; drv.clockwise = i % 2 == 0;
            drv.laneRadius = drv.clockwise ? 146f : 154f; drv.speed = 9f + (i % 3) * 2.5f;
        }
        // Viatura policial.
        var police = SimpleCar("Police", new Vector3(0, 0.55f, -20f), Color.white, city);
        Box("PoliceStripe", Vector3.zero, new Vector3(1.9f, 0.3f, 4.75f),
            Mat(null, new Color(0.05f, 0.1f, 0.45f)), 0, police.transform)
            .transform.localPosition = new Vector3(0, 0.55f, 0);
        police.AddComponent<PoliceAI>();
        // Pedestres com rotina.
        for (int i = 0; i < 16; i++)
        {
            float a = -0.5f + i * 0.065f;
            Vector3 pp = new Vector3(Mathf.Sin(a) * 141f, 0.95f, -Mathf.Cos(a) * 141f + 118f);
            var npc = new GameObject("NPC" + i); npc.transform.position = pp; npc.transform.SetParent(city, true);
            var torso = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            torso.transform.SetParent(npc.transform, false); torso.transform.localScale = new Vector3(0.5f, 0.55f, 0.34f);
            torso.GetComponent<MeshRenderer>().sharedMaterial =
                Mat(null, Color.HSVToRGB(i * 0.07f, 0.6f, 0.9f));
            Object.DestroyImmediate(torso.GetComponent<Collider>());
            var head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.transform.SetParent(npc.transform, false); head.transform.localPosition = new Vector3(0, 0.72f, 0);
            head.transform.localScale = Vector3.one * 0.3f;
            head.GetComponent<MeshRenderer>().sharedMaterial = skin;
            Object.DestroyImmediate(head.GetComponent<Collider>());
            npc.AddComponent<NpcWalker>();
        }
        // Animais: cavalos na fazenda, cachorros na orla.
        for (int i = 0; i < 5; i++)
        {
            var horse = new GameObject("Horse" + i);
            horse.transform.position = new Vector3(-70f + i * 14f, 1.1f, 238f + (i % 2) * 10f);
            horse.transform.SetParent(city, true);
            var hb = Box("HorseBody", Vector3.zero, new Vector3(0.7f, 0.8f, 2.1f),
                Mat(null, new Color(0.42f, 0.28f, 0.18f)), 0, horse.transform);
            hb.transform.localPosition = new Vector3(0, 0.35f, 0);
            var hh = Box("HorseHead", Vector3.zero, new Vector3(0.35f, 0.45f, 0.8f),
                Mat(null, new Color(0.38f, 0.25f, 0.16f)), 0, horse.transform);
            hh.transform.localPosition = new Vector3(0, 0.95f, 1.25f);
            horse.AddComponent<Animal>();
        }
        // Marcadores de missão (história Cap. 1-3).
        void Marker(int stage, Vector3 pos, int reward, string done, int wanted)
        {
            var m = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            m.name = "Mission" + stage; m.transform.position = pos + Vector3.up * 1.6f;
            m.transform.localScale = new Vector3(2.4f, 1.6f, 2.4f);
            var mm = Mat(null, new Color(1f, 0.75f, 0.15f, 0.55f), 1f, 0.9f);
            m.GetComponent<MeshRenderer>().sharedMaterial = mm;
            Object.DestroyImmediate(m.GetComponent<Collider>());
            var mk = m.AddComponent<MissionMarker>();
            mk.stage = stage; mk.reward = reward; mk.doneText = done; mk.wantedOnComplete = wanted;
            m.transform.SetParent(city, true);
        }
        Marker(0, new Vector3(26f, 0f, -26f), 400,
            "Cap. 2 — Entregue a encomenda na fazenda Boa Vista (norte).", 0);
        Marker(1, new Vector3(-55f, 0f, 214f), 700,
            "Cap. 3 — Pegue o pacote no galpão industrial (leste). Cuidado com a polícia.", 2);
        Marker(2, new Vector3(105f, 0f, 30f), 1500,
            "Cap. 4 — Despiste a polícia e explore Frontier County. Novas missões em breve.", 0);

        // Câmera principal + rig
        var rigGo = new GameObject("CameraRig");
        var rig = rigGo.AddComponent<CameraRig>();
        rig.target = player.transform;
        var camGo = new GameObject("Main Camera");
        camGo.tag = "MainCamera";
        camGo.transform.SetParent(rigGo.transform, false);
        var cam = camGo.AddComponent<Camera>();
        cam.fieldOfView = 58f; cam.farClipPlane = 800f;
        camGo.AddComponent<AudioListener>();
        pc.cameraRig = rigGo.transform;
        rigGo.transform.position = new Vector3(-4.5f, 3f, -32f);
        rigGo.transform.rotation = Quaternion.Euler(12f, 90f, 0);

        // Minimapa: câmera ortográfica de cima -> RenderTexture
        var mapCamGo = new GameObject("MinimapCamera");
        mapCamGo.transform.position = new Vector3(0, 120f, -32f);
        mapCamGo.transform.rotation = Quaternion.Euler(90f, 0, 0);
        var mapCam = mapCamGo.AddComponent<Camera>();
        mapCam.orthographic = true; mapCam.orthographicSize = 70f;
        mapCam.farClipPlane = 200f;
        var rt = new RenderTexture(512, 512, 16);
        AssetDatabase.CreateAsset(rt, "Assets/MinimapRT.renderTexture");
        mapCam.targetTexture = rt;

        // HUD + menu clean
        var canvasGo = new GameObject("Canvas");
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;
        canvasGo.AddComponent<GraphicRaycaster>();
        var esGo = new GameObject("EventSystem");
        esGo.AddComponent<UnityEngine.EventSystems.EventSystem>();
        esGo.AddComponent<UnityEngine.EventSystems.StandaloneInputModule>();
        var hud = canvasGo.AddComponent<GameHud>();
        hud.carBody = rb;
        hud.player = pc;
        hud.minimapCamera = mapCamGo.transform;
        var hudRoot = new GameObject("HudRoot");
        hudRoot.transform.SetParent(canvasGo.transform, false);
        var hudRect = hudRoot.AddComponent<RectTransform>();
        hudRect.anchorMin = Vector2.zero; hudRect.anchorMax = Vector2.one;
        hudRect.offsetMin = hudRect.offsetMax = Vector2.zero;
        hud.hudRoot = hudRoot;
        Text MkText(string n, Vector2 anchor, Vector2 pos, int size, string text, TextAnchor align = TextAnchor.MiddleLeft)
        {
            var g = new GameObject(n); g.transform.SetParent(hudRoot.transform, false);
            var t = g.AddComponent<Text>(); t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            t.fontSize = size; t.color = Color.white; t.text = text; t.alignment = align; t.raycastTarget = false;
            var r = t.rectTransform; r.anchorMin = r.anchorMax = anchor; r.anchoredPosition = pos;
            r.sizeDelta = new Vector2(420, 44);
            var sh = g.AddComponent<Shadow>(); sh.effectColor = new Color(0, 0, 0, 0.7f);
            return t;
        }
        hud.moneyText = MkText("Money", new Vector2(1, 1), new Vector2(-230, -36), 30, "$ 3.000", TextAnchor.MiddleRight);
        hud.objectiveText = MkText("Objective", new Vector2(0.5f, 1), new Vector2(0, -36), 24, "Cap. 1 — Chegue ao posto da orla", TextAnchor.MiddleCenter);
        hud.speedText = MkText("Speed", new Vector2(1, 0), new Vector2(-230, 40), 30, "", TextAnchor.MiddleRight);
        var mapImgGo = new GameObject("Minimap");
        mapImgGo.transform.SetParent(hudRoot.transform, false);
        var raw = mapImgGo.AddComponent<RawImage>(); raw.texture = rt; raw.raycastTarget = false;
        var mr = raw.rectTransform;
        mr.anchorMin = mr.anchorMax = new Vector2(0, 0);
        mr.anchoredPosition = new Vector2(145, 145); mr.sizeDelta = new Vector2(250, 250);
        var healthGo = new GameObject("Health");
        healthGo.transform.SetParent(hudRoot.transform, false);
        var slider = healthGo.AddComponent<Slider>();
        slider.minValue = 0; slider.maxValue = 1; slider.value = 1; slider.interactable = false;
        foreach (var gr in healthGo.GetComponentsInChildren<Graphic>()) gr.raycastTarget = false;
        var hr = slider.GetComponent<RectTransform>();
        hr.anchorMin = hr.anchorMax = new Vector2(0, 1);
        hr.anchoredPosition = new Vector2(160, -36); hr.sizeDelta = new Vector2(280, 18);
        hud.healthBar = slider;

        var menu = new GameObject("Menu");
        menu.transform.SetParent(canvasGo.transform, false);
        var menuImg = menu.AddComponent<Image>();
        menuImg.color = new Color(0.16f, 0.05f, 0.30f, 0.78f);
        var menuCg = menu.AddComponent<CanvasGroup>();
        menuCg.interactable = true; menuCg.blocksRaycasts = true;
        var menuRect = menu.GetComponent<RectTransform>();
        menuRect.anchorMin = Vector2.zero; menuRect.anchorMax = Vector2.one;
        menuRect.offsetMin = menuRect.offsetMax = Vector2.zero;
        var title = MkText("Title", new Vector2(0.5f, 0.72f), Vector2.zero, 84, "PROJECT FRONTIER", TextAnchor.MiddleCenter);
        title.transform.SetParent(menu.transform, false);
        title.rectTransform.sizeDelta = new Vector2(900, 110);
        var sub = MkText("Subtitle", new Vector2(0.5f, 0.63f), Vector2.zero, 30, "F R O N T I E R   C O U N T Y", TextAnchor.MiddleCenter);
        sub.transform.SetParent(menu.transform, false);
        sub.rectTransform.sizeDelta = new Vector2(900, 44);
        var playGo = new GameObject("PlayButton");
        playGo.transform.SetParent(menu.transform, false);
        var playImg = playGo.AddComponent<Image>(); playImg.color = new Color(1, 1, 1, 0.14f);
        var playBtn = playGo.AddComponent<Button>();
        var pr = playGo.GetComponent<RectTransform>();
        pr.anchorMin = pr.anchorMax = new Vector2(0.5f, 0.45f); pr.sizeDelta = new Vector2(340, 64);
        var playTxt = MkText("PlayText", new Vector2(0.5f, 0.5f), Vector2.zero, 32, "▶  JOGAR", TextAnchor.MiddleCenter);
        playTxt.transform.SetParent(playGo.transform, false);
        playTxt.rectTransform.anchorMin = Vector2.zero; playTxt.rectTransform.anchorMax = Vector2.one;
        playTxt.rectTransform.offsetMin = playTxt.rectTransform.offsetMax = Vector2.zero;
        hud.menuPanel = menu;
        playBtn.onClick.AddListener(hud.Play);

        var touchRoot = new GameObject("TouchRoot");
        touchRoot.transform.SetParent(canvasGo.transform, false);
        var touchRect = touchRoot.AddComponent<RectTransform>();
        touchRect.anchorMin = Vector2.zero; touchRect.anchorMax = Vector2.one;
        touchRect.offsetMin = touchRect.offsetMax = Vector2.zero;
        var touch = touchRoot.AddComponent<TouchControls>();
        touch.hud = hud;
        hud.touchRoot = touchRoot;
        touchRoot.SetActive(false);
        hudRoot.SetActive(false);
        menu.transform.SetAsLastSibling();
        hud.ShowMenu();
        var enter = new GameObject("EnterExit");
        var ee = enter.AddComponent<EnterExitCar>();
        ee.player = pc; ee.car = carCtl; ee.rig = rig; ee.hud = hud;


        var frontier = new GameObject("FrontierGame");
        var fg = frontier.AddComponent<FrontierGame>();
        fg.hud = hud; fg.player = player.transform; fg.sun = light;
        hud.objectiveText.text = fg.missionStage == 0 ? "Cap. 1 — Chegue ao posto da orla" :
            fg.missionStage == 1 ? "Cap. 2 — Entregue a encomenda na fazenda Boa Vista (norte)." :
            fg.missionStage == 2 ? "Cap. 3 — Pegue o pacote no galpão industrial (leste)." :
            "Explore Frontier County";
        System.IO.Directory.CreateDirectory("Assets/Scenes");
        AssetDatabase.SaveAssets();
        EditorSceneManager.SaveScene(scene, "Assets/Scenes/FrontierCounty.unity");
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene("Assets/Scenes/FrontierCounty.unity", true) };
        Debug.Log("FRONTIER_SCENE_OK");
    }
}
