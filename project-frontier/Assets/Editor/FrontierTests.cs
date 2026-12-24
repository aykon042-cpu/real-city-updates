using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// PROJECT FRONTIER — validação da cena em modo editor, sem framework externo.
//
// Uso: Unity -batchmode -quit -executeMethod FrontierTests.Run
// Abre Assets/Scenes/FrontierCounty.unity se ela não for a cena ativa,
// valida jogador/câmera/HUD/menu/EventSystem/FrontierGame/carro/NPCs/
// trânsito/polícia/marcadores, scripts faltando (missing) e a presença dos
// tipos das outras frentes por reflexão (sem depender deles em compilação).
// Loga uma linha FRONTIER_TEST PASS/FAIL por checagem e termina com
// FRONTIER_TESTS_OK ou FRONTIER_TESTS_FAIL (com a lista do que falhou).
public static class FrontierTests
{
    const string ScenePath = "Assets/Scenes/FrontierCounty.unity";

    // Tipos das frentes paralelas: checados só por nome, via reflexão.
    static readonly string[] FrontTypes =
    {
        "FrontierCombat", "FrontierInteriors", "FrontierStory", "FrontierAudio",
        "FrontierAnimation", "FrontierVehicles", "FrontierWorld", "FrontierPerformance",
    };

    static int passed, failed;
    static readonly List<string> failures = new List<string>();

    public static void Run()
    {
        passed = 0;
        failed = 0;
        failures.Clear();
        try
        {
            EnsureSceneOpen();
            ValidateScene();
        }
        catch (Exception e)
        {
            Check("execução dos testes sem exceção", false, e.GetType().Name + ": " + e.Message);
        }

        if (failed == 0)
            Debug.Log("FRONTIER_TESTS_OK (" + passed + "/" + (passed + failed) + " checagens)");
        else
            Debug.LogError("FRONTIER_TESTS_FAIL (" + passed + "/" + (passed + failed) +
                           " checagens) falhou: " + string.Join("; ", failures.ToArray()));
    }

    static void EnsureSceneOpen()
    {
        var active = SceneManager.GetActiveScene();
        if (active.IsValid() && active.isLoaded &&
            string.Equals(active.path, ScenePath, StringComparison.OrdinalIgnoreCase))
        {
            Debug.Log("FRONTIER_TEST cena já aberta: " + ScenePath);
            return;
        }
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
            throw new InvalidOperationException("cena não encontrada: " + ScenePath);
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Debug.Log("FRONTIER_TEST cena aberta: " + ScenePath);
    }

    static void ValidateScene()
    {
        // ---- Gerenciador central ----
        var games = FindAll<FrontierGame>();
        Check("FrontierGame presente e único", games.Count == 1, "encontrados=" + games.Count);
        var game = games.Count > 0 ? games[0] : null;
        Check("FrontierGame.hud ligado", game != null && game.hud != null);
        Check("FrontierGame.player ligado", game != null && game.player != null);
        Check("FrontierGame.sun ligado", game != null && game.sun != null);
        Check("FrontierGame.timeOfDay em [0,24)",
              game != null && game.timeOfDay >= 0f && game.timeOfDay < 24f,
              game != null ? "timeOfDay=" + game.timeOfDay.ToString("0.00") : "sem FrontierGame");

        // ---- Jogador ----
        var players = FindAll<PlayerController>();
        var playerGo = FindByName("Player");
        Check("jogador presente (PlayerController ou objeto Player)",
              players.Count >= 1 || playerGo != null,
              "PlayerController=" + players.Count + " objetoPlayer=" + (playerGo != null));
        Check("jogador tem Collider",
              playerGo != null && playerGo.GetComponentInChildren<Collider>(true) != null);
        Check("jogador tem Rigidbody ou CharacterController",
              playerGo != null && (playerGo.GetComponentInChildren<Rigidbody>(true) != null ||
                                   playerGo.GetComponentInChildren<CharacterController>(true) != null));

        // ---- Câmera ----
        var mainCam = Camera.main;
        Check("câmera principal (Camera.main)", mainCam != null,
              mainCam != null ? mainCam.name : "nenhuma câmera com tag MainCamera");
        Check("câmera principal com farClip razoável",
              mainCam != null && mainCam.farClipPlane >= 100f,
              mainCam != null ? "farClip=" + mainCam.farClipPlane : "sem câmera");
        Check("câmera do minimapa presente", FindByNameContains("MinimapCamera") != null);

        // ---- HUD e menu ----
        var huds = FindAll<GameHud>();
        Check("GameHud presente e único", huds.Count == 1, "encontrados=" + huds.Count);
        var hud = huds.Count > 0 ? huds[0] : null;
        Check("HUD: hudRoot ligado", hud != null && hud.hudRoot != null);
        Check("HUD: menuPanel ligado", hud != null && hud.menuPanel != null);
        Check("HUD: touchRoot ligado", hud != null && hud.touchRoot != null);
        Check("HUD: textos ligados (dinheiro/objetivo)",
              hud != null && hud.moneyText != null && hud.objectiveText != null);
        Check("HUD: barra de vida ligada", hud != null && hud.healthBar != null);
        Check("menu tem botão clicável (JOGAR)",
              hud != null && hud.menuPanel != null &&
              hud.menuPanel.GetComponentsInChildren<Button>(true).Length >= 1);
        Check("canvas presente", FindAll<Canvas>().Count >= 1,
              "canvas=" + FindAll<Canvas>().Count);

        // ---- EventSystem (toque/clique do menu depende dele) ----
        var eventSystems = FindAll<EventSystem>();
        Check("EventSystem presente e único", eventSystems.Count == 1,
              "encontrados=" + eventSystems.Count);
        bool hasInputModule = false;
        if (eventSystems.Count > 0)
            foreach (var c in eventSystems[0].GetComponents<Component>())
                if (c != null && c.GetType().Name.IndexOf("InputModule",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    hasInputModule = true;
        Check("EventSystem tem módulo de input", hasInputModule);

        // ---- Carro do jogador ----
        var cars = FindAll<CarController>();
        var carGo = FindByName("Car");
        Check("carro presente (CarController ou objeto Car)",
              cars.Count >= 1 || carGo != null,
              "CarController=" + cars.Count + " objetoCar=" + (carGo != null));
        Check("carro tem Rigidbody",
              carGo != null && carGo.GetComponentInChildren<Rigidbody>(true) != null);
        Check("HUD.carBody ligado (velocímetro/culling)",
              hud != null && hud.carBody != null);

        // ---- Atores do mundo ----
        int npcs = FindAll<NpcWalker>().Count;
        if (npcs == 0) npcs = CountByNamePrefix("NPC");
        Check("NPCs presentes (>= 3)", npcs >= 3, "npcs=" + npcs);

        int traffic = FindAll<TrafficCar>().Count;
        if (traffic == 0) traffic = CountByNamePrefix("Traffic");
        Check("trânsito presente (>= 2 carros)", traffic >= 2, "transito=" + traffic);

        int police = FindAll<PoliceAI>().Count;
        if (police == 0) police = FindByName("Police") != null ? 1 : 0;
        Check("polícia presente", police >= 1, "policia=" + police);

        int markers = FindAll<MissionMarker>().Count;
        if (markers == 0) markers = CountByNamePrefix("Mission");
        Check("marcadores de missão presentes (>= 1)", markers >= 1, "marcadores=" + markers);

        // ---- Luz / cena populada ----
        var sun = game != null ? game.sun : null;
        Check("sol é luz direcional",
              sun != null && sun.type == LightType.Directional,
              sun != null ? "tipo=" + sun.type : "sem sol");
        int renderers = FindAll<Renderer>().Count;
        Check("cena populada (renderers > 100)", renderers > 100, "renderers=" + renderers);
        int colliders = FindAll<Collider>().Count;
        Check("cena com colisão (colliders > 50)", colliders > 50, "colliders=" + colliders);

        // ---- Scripts faltando (missing) em qualquer objeto ----
        var missing = FindMissingScripts();
        Check("nenhum script faltando (missing)", missing.Count == 0,
              missing.Count == 0 ? "ok"
                                 : missing.Count + " objeto(s): " +
                                   string.Join(", ", missing.GetRange(0, Math.Min(5, missing.Count)).ToArray()));

        // ---- Frentes paralelas, só por nome de tipo (reflexão) ----
        foreach (var typeName in FrontTypes)
        {
            var type = FindTypeByName(typeName);
            Check("frente presente: " + typeName, type != null,
                  type != null ? type.FullName + " (autoinstala em runtime ou é ligado na cena)"
                               : "tipo não encontrado em nenhum assembly carregado");
        }

        // API mínima da frente de performance, também por reflexão.
        var perf = FindTypeByName("FrontierPerformance");
        Check("FrontierPerformance.SetPreset(int) existe",
              perf != null && perf.GetMethod("SetPreset",
                  BindingFlags.Public | BindingFlags.Instance) != null);
        Check("FrontierPerformance.CyclePreset() existe",
              perf != null && perf.GetMethod("CyclePreset",
                  BindingFlags.Public | BindingFlags.Instance) != null);
    }

    // ------------------------------------------------------------------
    // Helpers (incluem objetos inativos: menu/HUD começam desligados)
    // ------------------------------------------------------------------
    static void Check(string name, bool ok, string detail = null)
    {
        if (ok)
        {
            passed++;
            Debug.Log("FRONTIER_TEST PASS " + name + (detail != null ? " (" + detail + ")" : ""));
        }
        else
        {
            failed++;
            failures.Add(name);
            Debug.LogError("FRONTIER_TEST FAIL " + name + (detail != null ? " (" + detail + ")" : ""));
        }
    }

    static List<T> FindAll<T>() where T : Component
    {
        var result = new List<T>();
        foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
            result.AddRange(root.GetComponentsInChildren<T>(true));
        return result;
    }

    static List<Transform> AllTransforms()
    {
        var result = new List<Transform>();
        foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
            result.AddRange(root.GetComponentsInChildren<Transform>(true));
        return result;
    }

    static GameObject FindByName(string exactName)
    {
        foreach (var t in AllTransforms())
            if (t.name == exactName) return t.gameObject;
        return null;
    }

    static GameObject FindByNameContains(string fragment)
    {
        foreach (var t in AllTransforms())
            if (t.name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
                return t.gameObject;
        return null;
    }

    static int CountByNamePrefix(string prefix)
    {
        int count = 0;
        foreach (var t in AllTransforms())
            if (t.name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) count++;
        return count;
    }

    static List<string> FindMissingScripts()
    {
        var missing = new List<string>();
        foreach (var t in AllTransforms())
            foreach (var c in t.GetComponents<Component>())
                if (c == null) { missing.Add(t.name); break; }
        return missing;
    }

    static Type FindTypeByName(string typeName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types; }
            catch { continue; }
            foreach (var t in types)
                if (t != null && t.Name == typeName) return t;
        }
        return null;
    }
}
