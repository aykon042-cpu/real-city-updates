using UnityEngine;

// NEXUS DEBUG — painel local de desenvolvimento para Project Frontier.
// O ESP usa apenas componentes presentes na própria cena (NPCs) e projeção
// da câmera; não lê memória externa, não injeta código e não altera rede.
public sealed class NexusDebugMenu : MonoBehaviour
{
    static bool installed;
    static Texture2D pixel;
    bool menuOpen;
    bool espEnabled = true;
    bool showNames = true;
    bool showDistance = true;
    Rect window = new Rect(18f, 90f, 270f, 210f);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (installed) return;
        installed = true;
        var go = new GameObject("NexusDebugMenu");
        DontDestroyOnLoad(go);
        go.AddComponent<NexusDebugMenu>();
    }

    void Awake()
    {
        if (pixel == null)
        {
            pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            pixel.SetPixel(0, 0, Color.white);
            pixel.Apply();
        }
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.F8)) menuOpen = !menuOpen;
        if (Input.GetKeyDown(KeyCode.F9)) espEnabled = !espEnabled;
    }

    void OnGUI()
    {
        var game = FrontierGame.I;
        if (game == null || game.hud == null || !game.hud.playing) return;

        float scale = Mathf.Clamp(Screen.height / 900f, 0.75f, 1.25f);
        Matrix4x4 old = GUI.matrix;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

        if (GUI.Button(new Rect(Screen.width / scale - 112f, 14f, 98f, 34f), "NEXUS  F8"))
            menuOpen = !menuOpen;

        if (menuOpen)
            window = GUI.Window(82421, window, DrawWindow, "NEXUS DEBUG");

        if (espEnabled && Event.current.type == EventType.Repaint) DrawNpcEsp(game.player, scale);
        GUI.matrix = old;
    }

    void DrawWindow(int id)
    {
        GUILayout.Space(5f);
        espEnabled = GUILayout.Toggle(espEnabled, " ESP de NPCs");
        showNames = GUILayout.Toggle(showNames, " Mostrar nomes");
        showDistance = GUILayout.Toggle(showDistance, " Mostrar distância");
        GUILayout.Space(8f);
        GUILayout.Label("F8: abrir/fechar menu");
        GUILayout.Label("F9: ligar/desligar ESP");
        GUILayout.Label("Modo local de desenvolvimento");
        if (GUILayout.Button("Fechar")) menuOpen = false;
        GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
    }

    void DrawNpcEsp(Transform localPlayer, float scale)
    {
        Camera cam = Camera.main;
        if (cam == null) return;

        NpcWalker[] npcs = FindObjectsOfType<NpcWalker>();
        for (int i = 0; i < npcs.Length; i++)
        {
            NpcWalker npc = npcs[i];
            if (npc == null || !npc.gameObject.activeInHierarchy) continue;
            if (localPlayer != null && (npc.transform == localPlayer || npc.transform.IsChildOf(localPlayer)))
                continue;

            Renderer[] renderers = npc.GetComponentsInChildren<Renderer>();
            if (renderers == null || renderers.Length == 0) continue;

            Bounds bounds = renderers[0].bounds;
            for (int j = 1; j < renderers.Length; j++)
                if (renderers[j] != null) bounds.Encapsulate(renderers[j].bounds);

            Vector3 center = bounds.center;
            Vector3 ext = bounds.extents;
            Vector3[] corners = new Vector3[8];
            int k = 0;
            for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                    for (int z = -1; z <= 1; z += 2)
                        corners[k++] = center + Vector3.Scale(ext, new Vector3(x, y, z));

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            bool visible = false;
            for (int c = 0; c < corners.Length; c++)
            {
                Vector3 p = cam.WorldToScreenPoint(corners[c]);
                if (p.z <= 0f) continue;
                visible = true;
                float sx = p.x / scale;
                float sy = (Screen.height - p.y) / scale;
                minX = Mathf.Min(minX, sx); maxX = Mathf.Max(maxX, sx);
                minY = Mathf.Min(minY, sy); maxY = Mathf.Max(maxY, sy);
            }
            if (!visible) continue;

            Rect box = Rect.MinMaxRect(minX, minY, maxX, maxY);
            if (box.width < 2f || box.height < 4f) continue;

            DrawRect(box, new Color(0.2f, 1f, 0.55f, 0.95f), 2f);
            string label = "";
            if (showNames) label = "NPC";
            if (showDistance && localPlayer != null)
            {
                float meters = Vector3.Distance(localPlayer.position, npc.transform.position);
                label += (label.Length > 0 ? "  " : "") + meters.ToString("0") + " m";
            }
            if (label.Length > 0)
            {
                GUI.color = new Color(0.2f, 1f, 0.55f, 1f);
                GUI.Label(new Rect(box.xMin, box.yMin - 22f, 180f, 20f), label);
                GUI.color = Color.white;
            }
        }
    }

    static void DrawRect(Rect r, Color color, float thickness)
    {
        GUI.color = color;
        GUI.DrawTexture(new Rect(r.xMin, r.yMin, r.width, thickness), pixel);
        GUI.DrawTexture(new Rect(r.xMin, r.yMax - thickness, r.width, thickness), pixel);
        GUI.DrawTexture(new Rect(r.xMin, r.yMin, thickness, r.height), pixel);
        GUI.DrawTexture(new Rect(r.xMax - thickness, r.yMin, thickness, r.height), pixel);
        GUI.color = Color.white;
    }

    void OnDestroy()
    {
        installed = false;
    }
}
