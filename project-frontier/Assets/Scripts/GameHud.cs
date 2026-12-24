using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

// HUD limpo: minimapa grande (câmera ortográfica -> RenderTexture),
// dinheiro, vida, velocidade e menu inicial clean estilo GTA VI (original).
// Fluxo garantido: menu é a camada superior clicável; HUD e botões touch
// ficam DESATIVADOS até apertar JOGAR. Nenhum painel invisível bloqueia toque.
//
// AUDITORIA 2026-12-23 (correções, sem mexer na cena):
// - Voltar ao menu (Esc/Start) com pedal/joystick segurado não deixa mais o
//   carro acelerando sozinho atrás do menu: ShowMenu/Play zeram o TouchInput
//   e restauram o timeScale (mapa/pausa congelam o tempo).
// - Esc com mapa/pausa abertos fecha só o mapa/pausa (antes caía no menu).
// - Minimapa segue a posição EFETIVA (carro quando dirigindo; antes seguia
//   o jogador inativo e congelava ao entrar no carro base) e tocar nele
//   abre o mapa grande. Ganhou moldura + "N" (norte p/ cima).
// - Legibilidade no S20 FE paisagem: fontes maiores, sombra nos textos,
//   chip escuro atrás do objetivo/velocidade, barra de vida mais grossa.
//   Tudo que não é botão fica com raycastTarget=false.
// - JOGAR maior (380x80), cores de pressionado e foco inicial p/ gamepad/
//   teclado (Submit/Espaço joga; o foco é limpo ao jogar p/ Espaço=pulo
//   não reativar o botão escondido).
public class GameHud : MonoBehaviour
{
    public Text moneyText, speedText, objectiveText;
    public Slider healthBar;
    public GameObject menuPanel;
    public GameObject hudRoot;
    public GameObject touchRoot;
    public PlayerController player;
    public Transform minimapCamera;
    public Rigidbody carBody;
    public bool inCar;
    public bool playing;

    Button playButton;
    GameObject speedChip;
    bool polished;
    int lastSpeedKmh = int.MinValue;

    void Awake()
    {
        Polish();
        ShowMenu();
    }

    void Start()
    {
        Polish();
        if (moneyText) moneyText.text = "$ 3.000";
        if (objectiveText) objectiveText.text = "Explore Costa Dourada";
        if (healthBar) healthBar.value = 1f;
        ShowMenu();
    }

    public void ShowMenu()
    {
        playing = false;
        ResetTouchInput();
        Time.timeScale = 1f; // menu nunca fica congelado por mapa/pausa
        if (hudRoot) hudRoot.SetActive(false);
        if (touchRoot) touchRoot.SetActive(false);
        if (player) player.controlEnabled = false;
        if (menuPanel)
        {
            menuPanel.SetActive(true);
            menuPanel.transform.SetAsLastSibling(); // camada superior
            var cg = menuPanel.GetComponent<CanvasGroup>();
            if (cg) { cg.alpha = 1f; cg.interactable = true; cg.blocksRaycasts = true; }
        }
        // Foco no JOGAR p/ gamepad/teclado (Enter/Start/A também jogam).
        if (playButton != null && EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(playButton.gameObject);
    }

    public void Play()
    {
        playing = true;
        ResetTouchInput();
        Time.timeScale = 1f;
        if (menuPanel) menuPanel.SetActive(false);
        if (hudRoot) hudRoot.SetActive(true);
        if (touchRoot) touchRoot.SetActive(true);
        // Voltou ao menu dirigindo? O jogador segue inativo dentro do carro.
        if (player) player.controlEnabled = !inCar;
        if (EventSystem.current != null &&
            EventSystem.current.currentSelectedGameObject != null &&
            playButton != null &&
            EventSystem.current.currentSelectedGameObject == playButton.gameObject)
            EventSystem.current.SetSelectedGameObject(null);
    }

    static void ResetTouchInput()
    {
        TouchInput.Move = Vector2.zero;
        TouchInput.LookDelta = Vector2.zero;
        TouchInput.ActionPressed = false;
        TouchInput.JumpPressed = false;
        TouchInput.RunHeld = false;
        TouchInput.Throttle = 0f;
        TouchInput.Steer = 0f;
        TouchInput.Handbrake = false;
    }

    void Update()
    {
        if (!playing) return;
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            // Esc fecha mapa/pausa primeiro; só sem overlay volta ao menu.
            if (FrontierUi.OverlayOpen) FrontierUi.CloseOverlays();
            else ShowMenu();
            return;
        }
        if (speedText)
        {
            int kmh = inCar && carBody
                ? Mathf.RoundToInt(carBody.linearVelocity.magnitude * 3.6f) : -1;
            if (kmh != lastSpeedKmh)
            {
                lastSpeedKmh = kmh;
                speedText.text = kmh >= 0 ? kmh + " km/h" : "";
                if (speedChip != null) speedChip.SetActive(kmh >= 0);
            }
        }
        // Minimapa segue a posição efetiva (norte para cima).
        if (minimapCamera)
        {
            Vector3 p;
            if (inCar && carBody) p = carBody.position;
            else if (player) p = player.transform.position;
            else return;
            minimapCamera.position = new Vector3(p.x, 120f, p.z);
            minimapCamera.rotation = Quaternion.Euler(90f, 0f, 0f);
        }
    }

    // ---------- polimento de legibilidade (uma vez, idempotente) ----------
    void Polish()
    {
        if (polished) return;
        polished = true;
        try
        {
            StyleText(moneyText, 34);
            StyleText(speedText, 36);
            StyleText(objectiveText, 28);
            if (objectiveText != null) AddChipBehind(objectiveText.rectTransform, 500f, 54f);
            if (speedText != null) speedChip = AddChipBehind(speedText.rectTransform, 300f, 56f);
            if (speedChip != null) speedChip.SetActive(false);

            if (healthBar != null)
            {
                var r = healthBar.GetComponent<RectTransform>();
                if (r != null && r.sizeDelta.y < 24f)
                {
                    r.sizeDelta = new Vector2(Mathf.Max(r.sizeDelta.x, 320f), 24f);
                    r.anchoredPosition = new Vector2(184f, -38f);
                }
                healthBar.interactable = false;
                foreach (var gr in healthBar.GetComponentsInChildren<Graphic>(true))
                    gr.raycastTarget = false; // vida nunca rouba toque
            }

            PolishMinimap();
            PolishPlayButton();
        }
        catch (System.Exception e) { Debug.LogWarning("GAMEHUD_POLISH_FAIL " + e.Message); }
    }

    static void StyleText(Text t, int fontSize)
    {
        if (t == null) return;
        t.fontSize = Mathf.Max(t.fontSize, fontSize);
        t.fontStyle = FontStyle.Bold;
        t.raycastTarget = false;
        if (t.GetComponent<Shadow>() == null)
        {
            var sh = t.gameObject.AddComponent<Shadow>();
            sh.effectColor = new Color(0f, 0f, 0f, 0.85f);
            sh.effectDistance = new Vector2(2f, -2f);
        }
    }

    // Chip escuro atrás de um texto (mesma âncora/posição), sem raycast.
    static GameObject AddChipBehind(RectTransform target, float w, float h)
    {
        if (target == null || target.parent == null) return null;
        var go = new GameObject(target.name + "Chip");
        go.transform.SetParent(target.parent, false);
        go.transform.SetSiblingIndex(target.GetSiblingIndex());
        var img = go.AddComponent<Image>();
        img.color = new Color(0.07f, 0.05f, 0.13f, 0.55f);
        img.raycastTarget = false;
        var r = go.GetComponent<RectTransform>();
        r.anchorMin = target.anchorMin; r.anchorMax = target.anchorMax;
        r.pivot = target.pivot;
        r.anchoredPosition = target.anchoredPosition;
        r.sizeDelta = new Vector2(w, h);
        return go;
    }

    void PolishMinimap()
    {
        if (hudRoot == null) return;
        var mm = hudRoot.transform.Find("Minimap");
        if (mm == null) return;
        var rt = mm.GetComponent<RectTransform>();
        var graphic = mm.GetComponent<Graphic>();
        if (rt == null || graphic == null) return;

        // Moldura escura um pouco maior, atrás do minimapa.
        var frame = new GameObject("MinimapFrame");
        frame.transform.SetParent(mm.parent, false);
        frame.transform.SetSiblingIndex(mm.GetSiblingIndex());
        var fimg = frame.AddComponent<Image>();
        fimg.color = new Color(0.07f, 0.05f, 0.13f, 0.85f);
        fimg.raycastTarget = false;
        var fr = frame.GetComponent<RectTransform>();
        fr.anchorMin = rt.anchorMin; fr.anchorMax = rt.anchorMax; fr.pivot = rt.pivot;
        fr.anchoredPosition = rt.anchoredPosition;
        fr.sizeDelta = rt.sizeDelta + new Vector2(14f, 14f);

        // "N" de norte no topo do minimapa.
        var nGo = new GameObject("MinimapNorth");
        nGo.transform.SetParent(mm, false);
        var n = nGo.AddComponent<Text>();
        n.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        n.fontSize = 26; n.fontStyle = FontStyle.Bold;
        n.color = Color.white; n.alignment = TextAnchor.MiddleCenter;
        n.raycastTarget = false; n.text = "N";
        var nsh = nGo.AddComponent<Shadow>();
        nsh.effectColor = new Color(0f, 0f, 0f, 0.9f);
        nsh.effectDistance = new Vector2(2f, -2f);
        var nr = n.rectTransform;
        nr.anchorMin = nr.anchorMax = new Vector2(0.5f, 1f);
        nr.pivot = new Vector2(0.5f, 1f);
        nr.anchoredPosition = new Vector2(0f, -4f);
        nr.sizeDelta = new Vector2(48f, 36f);

        // Tocar no minimapa abre o mapa grande (padrão GTA mobile). É o
        // único gráfico do HUD com raycast além dos botões touch.
        graphic.raycastTarget = true;
        var btn = mm.GetComponent<Button>();
        if (btn == null) btn = mm.gameObject.AddComponent<Button>();
        btn.targetGraphic = graphic;
        btn.transition = Selectable.Transition.None;
        btn.onClick.RemoveAllListeners();
        btn.onClick.AddListener(() => FrontierUi.OpenMap());
    }

    void PolishPlayButton()
    {
        if (menuPanel == null) return;
        playButton = menuPanel.GetComponentInChildren<Button>(true);
        if (playButton == null) return;
        playButton.interactable = true;
        var r = playButton.GetComponent<RectTransform>();
        if (r != null)
            r.sizeDelta = new Vector2(Mathf.Max(r.sizeDelta.x, 380f),
                                      Mathf.Max(r.sizeDelta.y, 80f));
        var img = playButton.GetComponent<Image>();
        if (img != null)
        {
            img.raycastTarget = true; // JOGAR clicável é sagrado
            playButton.targetGraphic = img;
            var colors = playButton.colors;
            colors.normalColor = new Color(0.49f, 0.23f, 0.93f, 1f);
            colors.highlightedColor = new Color(0.62f, 0.40f, 1f, 1f);
            colors.pressedColor = new Color(0.36f, 0.16f, 0.72f, 1f);
            colors.selectedColor = new Color(0.62f, 0.40f, 1f, 1f);
            playButton.colors = colors;
        }
        var label = playButton.GetComponentInChildren<Text>(true);
        if (label != null)
        {
            label.raycastTarget = false;
            label.fontSize = Mathf.Max(label.fontSize, 36);
            label.fontStyle = FontStyle.Bold;
        }
    }
}
