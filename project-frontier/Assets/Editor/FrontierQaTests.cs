using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// PROJECT FRONTIER — smoke tests de QA (complemento ao FrontierTests.cs,
// que valida o conteúdo da cena; aqui o foco é startup/build/orçamento,
// para nunca mais entregar um APK que fecha sozinho sem diagnóstico).
//
// Uso: Unity -batchmode -quit -executeMethod FrontierQaTests.Run
// Loga FRONTIER_QA PASS/WARN/FAIL por checagem e termina com
// FRONTIER_QA_OK ou FRONTIER_QA_FAIL (com a lista do que falhou).
// Em batchmode sai com código 1 se houver FAIL (CI/coordenador detecta).
// WARN não reprova: é orçamento/heurística para revisão humana.
//
// O que valida:
//  1. Tipos Frontier*/núcleo existem por reflexão (scripts compilaram) e
//     o FrontierQa tem instalador RuntimeInitializeOnLoadMethod.
//  2. Awake pesado conhecido (varredura de fonte: Find/Resources.Load/
//     Instantiate dentro de Awake) — WARN com arquivo/linha; FrontierQa
//     com Find no Awake é FAIL (contrato da frente de QA).
//  3. Cena inicial na lista de build, habilitada e existente em disco.
//  4. PlayerSettings Android: pacote, versão, minSdk, ARM64, IL2CPP.
//  5. Manifesto manual de tools/build-apk-manual.sh coerente com o
//     PlayerSettings (pacote/versão/versionCode/minSdk/targetSdk) e com
//     libil2cpp.so + arm64-v8a + zipalign + apksigner no script.
//  6. Orçamento da cena inicial (renderers/colliders/luzes/canvas/
//     texturas/materiais/vértices) com WARN acima do teto p/ S20 FE.
//     Obs.: o mundo é gerado em runtime; isto mede a cena como salva.
//     A contagem real em jogo fica no overlay F10 do FrontierQa.
//  7. Materiais sem shader / shader de erro (magenta) e scripts missing.
//  8. Objetos grandes renderizados sem collider (heurística, WARN) e
//     Rigidbody/jogador/carro sem collider (FAIL).
public static class FrontierQaTests
{
    const string ExpectedPackage = "com.frontier.project";
    const string ExpectedScene = "Assets/Scenes/FrontierCounty.unity";
    const string ManualBuildScript = "tools/build-apk-manual.sh";

    // Orçamentos para Galaxy S20 FE (cena como salva no editor).
    const int BudgetRenderersWarn = 1500, BudgetRenderersFail = 4000;
    const int BudgetCollidersWarn = 1000, BudgetCollidersFail = 3000;
    const int BudgetLightsWarn = 8;
    const int BudgetCanvasesWarn = 4;
    const int BudgetTexturesWarn = 150;
    const long BudgetTextureBytesWarn = 256L * 1024 * 1024;
    const long BudgetVerticesWarn = 2000000;

    static readonly string[] ExpectedTypes =
    {
        // Núcleo
        "FrontierGame", "GameHud", "PlayerController", "CameraRig",
        "CarController", "EnterExitCar", "TouchControls",
        // Frentes Frontier
        "FrontierWorld", "FrontierVehicles", "FrontierPerformance",
        "FrontierAudio", "FrontierStory", "FrontierInteriors",
        "FrontierAnimation", "FrontierCombatBoot", "FrontierCombat",
        "NpcWalker", "TrafficCar", "PoliceAI",
        // Esta frente
        "FrontierQa",
    };

    static int passed, warned, failed;
    static readonly List<string> failures = new List<string>();
    static readonly List<string> warnings = new List<string>();

    public static void Run()
    {
        passed = warned = failed = 0;
        failures.Clear();
        warnings.Clear();
        Debug.Log("FRONTIER_QA inicio dos smoke tests (startup/build/orcamento)");

        Section("tipos por reflexao", CheckTypes);
        Section("awake pesado (fonte)", CheckHeavyAwakes);
        Section("cena de build", CheckBuildScenes);
        Section("playersettings android", CheckPlayerSettings);
        Section("manifesto manual", CheckManualManifest);
        Section("orcamento e integridade da cena", CheckSceneBudgetAndIntegrity);

        string summary = "pass=" + passed + " warn=" + warned + " fail=" + failed;
        if (failed == 0)
        {
            Debug.Log("FRONTIER_QA_OK " + summary +
                      (warned > 0 ? " avisos: " + string.Join("; ", warnings.ToArray()) : ""));
        }
        else
        {
            Debug.LogError("FRONTIER_QA_FAIL " + summary +
                           " falhou: " + string.Join("; ", failures.ToArray()) +
                           (warned > 0 ? " | avisos: " + string.Join("; ", warnings.ToArray()) : ""));
        }

        // Só força código de saída em batchmode; no editor interativo
        // jamais fechar a janela de quem rodou pelo menu/console.
        if (Application.isBatchMode && failed > 0)
            EditorApplication.Exit(1);
    }

    static void Section(string name, Action body)
    {
        try { body(); }
        catch (Exception e)
        {
            Check("secao '" + name + "' sem excecao", false,
                  e.GetType().Name + ": " + e.Message);
        }
    }

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok)
        {
            passed++;
            Debug.Log("FRONTIER_QA PASS " + name + Suffix(detail));
        }
        else
        {
            failed++;
            failures.Add(name + Suffix(detail));
            Debug.LogError("FRONTIER_QA FAIL " + name + Suffix(detail));
        }
    }

    static void Warn(string name, string detail = null)
    {
        warned++;
        warnings.Add(name + Suffix(detail));
        Debug.LogWarning("FRONTIER_QA WARN " + name + Suffix(detail));
    }

    static string Suffix(string detail)
    {
        return string.IsNullOrEmpty(detail) ? "" : " (" + detail + ")";
    }

    // ==================================================================
    // 1. Tipos por reflexão — se um script não compila, o tipo some da
    //    assembly e a checagem pega (além do erro de compilação no log).
    // ==================================================================
    static void CheckTypes()
    {
        var byName = new Dictionary<string, Type>();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; }
            catch { continue; }
            if (types == null) continue;
            foreach (var t in types)
            {
                if (t == null || t.Namespace != null) continue;
                if (!byName.ContainsKey(t.Name)) byName[t.Name] = t;
            }
        }

        foreach (var name in ExpectedTypes)
            Check("tipo existe: " + name, byName.ContainsKey(name),
                  byName.ContainsKey(name) ? byName[name].Assembly.GetName().Name
                                           : "ausente (script nao compilou ou foi removido?)");

        // Qualquer tipo Frontier* presente deve ser MonoBehaviour ou static.
        int frontierCount = 0;
        foreach (var kv in byName)
        {
            if (!kv.Key.StartsWith("Frontier", StringComparison.Ordinal)) continue;
            frontierCount++;
            bool ok = typeof(MonoBehaviour).IsAssignableFrom(kv.Value) ||
                      (kv.Value.IsAbstract && kv.Value.IsSealed); // static class
            if (!ok)
                Warn("tipo Frontier* fora do padrao", kv.Key + " nao e MonoBehaviour nem static");
        }
        Check("tipos Frontier* encontrados", frontierCount >= 8, "total=" + frontierCount);

        // Contrato do QA de runtime: instalador automático presente.
        Type qa;
        if (byName.TryGetValue("FrontierQa", out qa))
        {
            bool hasInstaller = false;
            foreach (var m in qa.GetMethods(BindingFlags.Static | BindingFlags.NonPublic |
                                            BindingFlags.Public))
            {
                if (m.GetCustomAttributes(typeof(RuntimeInitializeOnLoadMethodAttribute),
                                          false).Length > 0)
                    hasInstaller = true;
            }
            Check("FrontierQa tem instalador RuntimeInitializeOnLoadMethod", hasInstaller);
            Check("FrontierQa e MonoBehaviour",
                  typeof(MonoBehaviour).IsAssignableFrom(qa));
            Check("FrontierQa expoe CopySummary/MarkMilestone",
                  qa.GetMethod("CopySummary", BindingFlags.Public | BindingFlags.Static) != null &&
                  qa.GetMethod("MarkMilestone", BindingFlags.Public | BindingFlags.Static) != null);
        }
    }

    // ==================================================================
    // 2. Awake pesado — varredura de fonte. Find/Resources.Load dentro de
    //    Awake atrasa/derruba a abertura; aqui vira WARN nomeado para a
    //    frente dona corrigir. FrontierQa é FAIL (contrato desta frente).
    // ==================================================================
    static void CheckHeavyAwakes()
    {
        string scriptsDir = Path.Combine(Application.dataPath, "Scripts");
        if (!Directory.Exists(scriptsDir))
        {
            Check("pasta Assets/Scripts existe", false, scriptsDir);
            return;
        }
        var heavy = new Regex(
            @"\b(GameObject\.Find|FindObject|FindObjects|FindFirstObject|FindAnyObject|" +
            @"Resources\.Load|Instantiate\s*\(|File\.ReadAll|File\.WriteAll)",
            RegexOptions.Compiled);
        int filesScanned = 0, awakesScanned = 0;

        foreach (var file in Directory.GetFiles(scriptsDir, "*.cs"))
        {
            filesScanned++;
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch (Exception e) { Warn("ler fonte", Path.GetFileName(file) + ": " + e.Message); continue; }

            for (int i = 0; i < lines.Length; i++)
            {
                if (!Regex.IsMatch(lines[i], @"\bvoid\s+Awake\s*\(")) continue;
                awakesScanned++;
                // Corpo aproximado: até fechar o bloco (contagem de chaves).
                int depth = 0; bool started = false;
                for (int j = i; j < lines.Length && j < i + 200; j++)
                {
                    string line = StripLineComment(lines[j]);
                    foreach (char c in line)
                    {
                        if (c == '{') { depth++; started = true; }
                        else if (c == '}') depth--;
                    }
                    var m = heavy.Match(line);
                    if (m.Success && j > i)
                    {
                        string where = Path.GetFileName(file) + ":" + (j + 1) +
                                       " Awake usa " + m.Groups[1].Value;
                        if (Path.GetFileName(file) == "FrontierQa.cs")
                            Check("FrontierQa sem Find/IO pesado no Awake", false, where);
                        else
                            Warn("awake pesado conhecido", where);
                    }
                    if (started && depth <= 0) break;
                }
            }
        }
        Check("varredura de Awake executou", filesScanned > 0,
              "arquivos=" + filesScanned + " awakes=" + awakesScanned);
    }

    static string StripLineComment(string line)
    {
        int idx = line.IndexOf("//", StringComparison.Ordinal);
        return idx >= 0 ? line.Substring(0, idx) : line;
    }

    // ==================================================================
    // 3. Cena inicial na lista de build
    // ==================================================================
    static string FirstEnabledBuildScene()
    {
        foreach (var s in EditorBuildSettings.scenes)
            if (s.enabled) return s.path;
        return null;
    }

    static void CheckBuildScenes()
    {
        var scenes = EditorBuildSettings.scenes;
        Check("lista de build nao vazia", scenes != null && scenes.Length > 0,
              "total=" + (scenes == null ? 0 : scenes.Length));
        string first = FirstEnabledBuildScene();
        Check("cena inicial habilitada existe na lista", first != null, first ?? "nenhuma habilitada");
        if (first == null) return;

        string abs = Path.Combine(Directory.GetParent(Application.dataPath).FullName, first);
        Check("cena inicial existe em disco", File.Exists(abs), first);
        Check("cena inicial e asset importavel",
              AssetDatabase.LoadAssetAtPath<SceneAsset>(first) != null, first);
        if (!string.Equals(first, ExpectedScene, StringComparison.OrdinalIgnoreCase))
            Warn("cena inicial diferente da esperada",
                 "atual=" + first + " esperada=" + ExpectedScene);

        foreach (var s in scenes)
        {
            if (!s.enabled) continue;
            string p = Path.Combine(Directory.GetParent(Application.dataPath).FullName, s.path);
            if (!File.Exists(p))
                Check("cena habilitada existe: " + s.path, false, "arquivo ausente");
        }
    }

    // ==================================================================
    // 4. PlayerSettings Android
    // ==================================================================
    static void CheckPlayerSettings()
    {
        string pkg = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
        Check("pacote Android definido", !string.IsNullOrEmpty(pkg), pkg);
        if (!string.IsNullOrEmpty(pkg) && pkg != ExpectedPackage)
            Warn("pacote Android diferente do esperado",
                 "atual=" + pkg + " esperado=" + ExpectedPackage);

        Check("bundleVersion definido", !string.IsNullOrEmpty(PlayerSettings.bundleVersion),
              PlayerSettings.bundleVersion);
        Check("AndroidBundleVersionCode > 0", PlayerSettings.Android.bundleVersionCode > 0,
              "code=" + PlayerSettings.Android.bundleVersionCode);

        int minSdk = (int)PlayerSettings.Android.minSdkVersion;
        int targetSdk = (int)PlayerSettings.Android.targetSdkVersion;
        Check("minSdk >= 25 (S20 FE / Vulkan)", minSdk >= 25, "minSdk=" + minSdk);
        Check("targetSdk >= minSdk", targetSdk >= minSdk,
              "target=" + targetSdk + " min=" + minSdk);

        var arch = PlayerSettings.Android.targetArchitectures;
        Check("arquitetura ARM64 habilitada",
              (arch & AndroidArchitecture.ARM64) != 0, "arch=" + arch);
        if ((arch & AndroidArchitecture.ARMv7) != 0)
            Warn("ARMv7 tambem habilitado", "APK maior; S20 FE e ARM64");

        var backend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Android);
        Check("scripting backend IL2CPP", backend == ScriptingImplementation.IL2CPP,
              "backend=" + backend);

        Check("produto/empresa definidos",
              !string.IsNullOrEmpty(PlayerSettings.productName) &&
              !string.IsNullOrEmpty(PlayerSettings.companyName),
              PlayerSettings.companyName + " / " + PlayerSettings.productName);
    }

    // ==================================================================
    // 5. Manifesto manual (tools/build-apk-manual.sh) x PlayerSettings.
    //    Divergência aqui = APK com pacote/versão errados ou que o
    //    Android recusa/atualiza por cima errado.
    // ==================================================================
    static void CheckManualManifest()
    {
        string root = Directory.GetParent(Application.dataPath).FullName;
        string scriptPath = Path.Combine(root, ManualBuildScript);
        Check("script de APK manual existe", File.Exists(scriptPath), ManualBuildScript);
        if (!File.Exists(scriptPath)) return;

        string sh = File.ReadAllText(scriptPath);
        string pkg = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);

        string mPkg = MatchGroup(sh, @"package=""([^""]+)""");
        Check("manifesto: package confere com PlayerSettings",
              mPkg != null && mPkg == pkg,
              "manifesto=" + (mPkg ?? "?") + " playersettings=" + pkg);

        string mVerName = MatchGroup(sh, @"android:versionName=""([^""]+)""");
        Check("manifesto: versionName confere com bundleVersion",
              mVerName != null && mVerName == PlayerSettings.bundleVersion,
              "manifesto=" + (mVerName ?? "?") + " bundle=" + PlayerSettings.bundleVersion);

        string mVerCode = MatchGroup(sh, @"android:versionCode=""(\d+)""");
        int code;
        Check("manifesto: versionCode confere com AndroidBundleVersionCode",
              mVerCode != null && int.TryParse(mVerCode, out code) &&
              code == PlayerSettings.Android.bundleVersionCode,
              "manifesto=" + (mVerCode ?? "?") +
              " playersettings=" + PlayerSettings.Android.bundleVersionCode);

        string mMin = MatchGroup(sh, @"android:minSdkVersion=""(\d+)""");
        int minSdk;
        Check("manifesto: minSdkVersion confere",
              mMin != null && int.TryParse(mMin, out minSdk) &&
              minSdk == (int)PlayerSettings.Android.minSdkVersion,
              "manifesto=" + (mMin ?? "?") +
              " playersettings=" + (int)PlayerSettings.Android.minSdkVersion);

        string mTarget = MatchGroup(sh, @"android:targetSdkVersion=""(\d+)""");
        int targetSdk;
        Check("manifesto: targetSdkVersion confere",
              mTarget != null && int.TryParse(mTarget, out targetSdk) &&
              targetSdk == (int)PlayerSettings.Android.targetSdkVersion,
              "manifesto=" + (mTarget ?? "?") +
              " playersettings=" + (int)PlayerSettings.Android.targetSdkVersion);

        Check("script empacota libil2cpp.so (IL2CPP)",
              sh.Contains("libil2cpp.so"));
        Check("script empacota libs arm64-v8a", sh.Contains("arm64-v8a"));
        Check("script usa zipalign antes de assinar", sh.Contains("zipalign"));
        Check("script assina com apksigner", sh.Contains("apksigner"));
        Check("manifesto declara activity launcher Unity",
              sh.Contains("UnityPlayerActivity") &&
              sh.Contains("android.intent.category.LAUNCHER"));
        if (sh.Contains("android:hardwareAccelerated=\"false\""))
            Warn("manifesto hardwareAccelerated=false",
                 "padrao Unity, mas confirmar se nao degrada UI/composicao no S20 FE");
        if (!sh.Contains("android:screenOrientation"))
            Warn("manifesto sem screenOrientation", "jogo e paisagem; declarar landscape");
    }

    static string MatchGroup(string text, string pattern)
    {
        var m = Regex.Match(text, pattern);
        return m.Success ? m.Groups[1].Value : null;
    }

    // ==================================================================
    // 6-8. Orçamento + integridade da cena inicial (como salva)
    // ==================================================================
    static void CheckSceneBudgetAndIntegrity()
    {
        string first = FirstEnabledBuildScene() ?? ExpectedScene;
        var active = SceneManager.GetActiveScene();
        bool alreadyOpen = active.IsValid() && active.isLoaded &&
            string.Equals(active.path, first, StringComparison.OrdinalIgnoreCase);
        if (!alreadyOpen)
        {
            if (active.IsValid() && active.isDirty)
            {
                // Nunca descartar trabalho não salvo de quem está no editor.
                Warn("cena ativa com alteracoes nao salvas",
                     "orcamento nao medido para nao trocar de cena");
                return;
            }
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(first) == null)
            {
                Check("abrir cena inicial para orcamento", false, first + " nao encontrada");
                return;
            }
            EditorSceneManager.OpenScene(first, OpenSceneMode.Single);
            active = SceneManager.GetActiveScene();
        }
        Debug.Log("FRONTIER_QA cena medida: " + active.path);

        var roots = active.GetRootGameObjects();
        var transforms = UnityEngine.Object.FindObjectsByType<Transform>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        var renderers = UnityEngine.Object.FindObjectsByType<Renderer>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        var colliders = UnityEngine.Object.FindObjectsByType<Collider>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        var lights = UnityEngine.Object.FindObjectsByType<Light>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        var canvases = UnityEngine.Object.FindObjectsByType<Canvas>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);
        var rigidbodies = UnityEngine.Object.FindObjectsByType<Rigidbody>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);

        Debug.Log("FRONTIER_QA contagem cena: roots=" + roots.Length +
                  " objetos=" + transforms.Length +
                  " renderers=" + renderers.Length +
                  " colliders=" + colliders.Length +
                  " rigidbodies=" + rigidbodies.Length +
                  " luzes=" + lights.Length +
                  " canvas=" + canvases.Length);

        Budget("renderers", renderers.Length, BudgetRenderersWarn, BudgetRenderersFail);
        Budget("colliders", colliders.Length, BudgetCollidersWarn, BudgetCollidersFail);
        if (lights.Length > BudgetLightsWarn)
            Warn("orcamento de luzes", lights.Length + " > " + BudgetLightsWarn +
                 " (luz realtime extra custa caro no S20 FE)");
        else
            Check("orcamento de luzes", true, lights.Length + "/" + BudgetLightsWarn);
        if (canvases.Length > BudgetCanvasesWarn)
            Warn("orcamento de canvas", canvases.Length + " > " + BudgetCanvasesWarn);
        else
            Check("orcamento de canvas", true, canvases.Length + "/" + BudgetCanvasesWarn);

        // Materiais / shaders (magenta) / texturas / vértices
        var materials = new HashSet<Material>();
        var textures = new HashSet<Texture>();
        var meshes = new HashSet<Mesh>();
        int nullMaterial = 0, errorShader = 0, unsupportedShader = 0;
        var magentaSamples = new List<string>();
        foreach (var r in renderers)
        {
            if (r == null) continue;
            var mf = r.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) meshes.Add(mf.sharedMesh);
            var smr = r as SkinnedMeshRenderer;
            if (smr != null && smr.sharedMesh != null) meshes.Add(smr.sharedMesh);

            var mats = r.sharedMaterials;
            if (mats == null || mats.Length == 0)
            {
                nullMaterial++;
                if (magentaSamples.Count < 5) magentaSamples.Add(PathOf(r.transform) + " (sem material)");
                continue;
            }
            foreach (var mat in mats)
            {
                if (mat == null)
                {
                    nullMaterial++;
                    if (magentaSamples.Count < 5) magentaSamples.Add(PathOf(r.transform) + " (material null)");
                    continue;
                }
                materials.Add(mat);
                if (mat.shader == null ||
                    mat.shader.name == "Hidden/InternalErrorShader")
                {
                    errorShader++;
                    if (magentaSamples.Count < 5)
                        magentaSamples.Add(PathOf(r.transform) + " mat=" + mat.name);
                }
                else if (!mat.shader.isSupported)
                {
                    unsupportedShader++;
                    if (magentaSamples.Count < 5)
                        magentaSamples.Add(PathOf(r.transform) + " shader=" + mat.shader.name);
                }
                try
                {
                    if (mat.mainTexture != null) textures.Add(mat.mainTexture);
                }
                catch { /* material sem _MainTex: ignora */ }
            }
        }
        Check("nenhum renderer sem material", nullMaterial == 0,
              "semMaterial=" + nullMaterial + Samples(magentaSamples));
        Check("nenhum material com shader de erro (magenta)", errorShader == 0,
              "errorShader=" + errorShader + Samples(magentaSamples));
        if (unsupportedShader > 0)
            Warn("shader nao suportado na plataforma", "qtd=" + unsupportedShader +
                 Samples(magentaSamples));
        else
            Check("shaders suportados", true, "materiais=" + materials.Count);

        long textureBytes = 0;
        foreach (var tex in textures)
        {
            // Estimativa conservadora RGBA32 sem mipmaps; serve de teto.
            try { textureBytes += (long)tex.width * tex.height * 4L; } catch { }
        }
        Debug.Log("FRONTIER_QA materiais=" + materials.Count +
                  " texturas=" + textures.Count +
                  " texturaMB~=" + (textureBytes / (1024 * 1024)) +
                  " meshes=" + meshes.Count);
        if (textures.Count > BudgetTexturesWarn)
            Warn("orcamento de texturas", textures.Count + " > " + BudgetTexturesWarn);
        else
            Check("orcamento de texturas", true, textures.Count + "/" + BudgetTexturesWarn);
        if (textureBytes > BudgetTextureBytesWarn)
            Warn("orcamento de memoria de textura",
                 "~" + (textureBytes / (1024 * 1024)) + "MB > " +
                 (BudgetTextureBytesWarn / (1024 * 1024)) + "MB (estimativa RGBA)");

        long vertices = 0;
        foreach (var mesh in meshes)
        {
            try { vertices += mesh.vertexCount; } catch { }
        }
        Debug.Log("FRONTIER_QA verticesUnicos=" + vertices);
        if (vertices > BudgetVerticesWarn)
            Warn("orcamento de vertices", vertices + " > " + BudgetVerticesWarn);
        else
            Check("orcamento de vertices", true, vertices + "/" + BudgetVerticesWarn);

        // Scripts missing (componente null) em toda a hierarquia
        int missingScripts = 0;
        var missingSamples = new List<string>();
        foreach (var root in roots)
        {
            foreach (var comp in root.GetComponentsInChildren<Component>(true))
            {
                if (comp == null)
                {
                    missingScripts++;
                    if (missingSamples.Count < 5) missingSamples.Add(root.name);
                }
            }
        }
        Check("nenhum script missing na cena", missingScripts == 0,
              "missing=" + missingScripts + Samples(missingSamples));

        // Rigidbody sem collider = objeto atravessa o mundo / física quebrada
        int rbNoCollider = 0;
        var rbSamples = new List<string>();
        foreach (var rb in rigidbodies)
        {
            if (rb == null) continue;
            if (rb.GetComponentInChildren<Collider>(true) == null)
            {
                rbNoCollider++;
                if (rbSamples.Count < 5) rbSamples.Add(PathOf(rb.transform));
            }
        }
        Check("todo Rigidbody tem collider", rbNoCollider == 0,
              "semCollider=" + rbNoCollider + Samples(rbSamples));

        CheckExpectedColliders(renderers);
    }

    static void Budget(string name, int value, int warnAt, int failAt)
    {
        if (value > failAt)
            Check("orcamento de " + name, false, value + " > FAIL " + failAt);
        else if (value > warnAt)
            Warn("orcamento de " + name, value + " > WARN " + warnAt + " (FAIL em " + failAt + ")");
        else
            Check("orcamento de " + name, true, value + "/" + warnAt);
    }

    // Heurística: MeshRenderer grande (>= 2 m em algum eixo), fora de UI e
    // sem nome de efeito/marcador, deveria ter collider em si/pai/filho —
    // senão jogador/carro atravessa prédio/parede. WARN (há exceções
    // legítimas: telhado, decoração alta, céu). Jogador/carro nomeados
    // sem collider é FAIL.
    static readonly string[] NoColliderExpectedNames =
    {
        "sky", "ceu", "cloud", "nuvem", "water", "agua", "marker", "marcador",
        "glow", "fx", "particle", "particula", "light", "luz", "minimap",
        "canvas", "hud", "menu", "icon", "icone", "shadow", "sombra",
        "roof", "telhado", "sign", "placa", "billboard", "sprite",
    };

    static void CheckExpectedColliders(Renderer[] renderers)
    {
        int suspects = 0;
        var samples = new List<string>();
        foreach (var r in renderers)
        {
            if (r == null || !(r is MeshRenderer)) continue;
            if (r.GetComponentInParent<Canvas>(true) != null) continue;
            string lower = r.gameObject.name.ToLowerInvariant();
            bool exempt = false;
            foreach (var token in NoColliderExpectedNames)
                if (lower.Contains(token)) { exempt = true; break; }
            if (exempt) continue;

            Vector3 size;
            try { size = r.bounds.size; } catch { continue; }
            if (size.x < 2f && size.y < 2f && size.z < 2f) continue;
            if (r.GetComponent<Collider>() != null) continue;
            if (r.GetComponentInParent<Collider>(true) != null) continue;
            if (r.GetComponentInChildren<Collider>(true) != null) continue;

            suspects++;
            if (samples.Count < 8)
                samples.Add(PathOf(r.transform) + " tam=" +
                            size.x.ToString("0.0") + "x" + size.y.ToString("0.0") +
                            "x" + size.z.ToString("0.0"));
        }
        if (suspects > 0)
            Warn("objetos grandes sem collider (heuristica)",
                 "qtd=" + suspects + Samples(samples));
        else
            Check("objetos grandes com collider (heuristica)", true);

        // Nomeados críticos: jogador e carro do jogador.
        foreach (var critical in new[] { "Player", "PlayerCar", "Carro" })
        {
            var go = GameObject.Find(critical);
            if (go == null) continue;
            bool has = go.GetComponentInChildren<Collider>(true) != null ||
                       go.GetComponentInChildren<CharacterController>(true) != null;
            Check("objeto critico com collider: " + critical, has, PathOf(go.transform));
        }
    }

    static string Samples(List<string> samples)
    {
        return samples.Count == 0 ? "" : " ex: " + string.Join(", ", samples.ToArray());
    }

    static string PathOf(Transform t)
    {
        if (t == null) return "?";
        string path = t.name;
        var parent = t.parent;
        int guard = 0;
        while (parent != null && guard++ < 6)
        {
            path = parent.name + "/" + path;
            parent = parent.parent;
        }
        return path;
    }
}
