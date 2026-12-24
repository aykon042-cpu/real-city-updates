using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

// Entrada touch compartilhada: joystick virtual flutuante (metade esquerda,
// a base nasce sob o polegar e volta p/ a posição-casa ao soltar), arrastar
// a metade direita = câmera, botões AÇÃO/PULO/CORRER e pedais no carro.
//
// AUDITORIA 2026-12-23 (correções):
// - Toque que começa SOBRE um botão de UI (MAPA/PAUSA/ATIRAR/pedais/…) não
//   vira mais joystick nem câmera: a reivindicação do toque é adiada 1 frame
//   p/ o EventSystem processar e IsPointerOverGameObject responder certo.
//   Antes, apertar ACELERA/◀/ATIRAR também arrastava a câmera.
// - Botão segurado não trava mais: PointerExit solta (antes só PointerUp —
//   deslizar o dedo p/ fora deixava CORRER/ACELERA/◀ presos), vários dedos
//   no mesmo botão são contados, e trocar pé<->carro, abrir mapa/pausa ou
//   voltar ao menu zera tudo que estava segurado.
// - Com mapa/pausa abertos (FrontierUi.OverlayOpen) ou fora de partida,
//   nenhum botão/joystick escreve no TouchInput (o fundo do mapa não tem
//   raycast em tudo, então o toque atravessaria p/ o AÇÃO atrás dele).
// - Joystick com zona morta e raio em unidades de canvas (antes 90 px crus:
//   a sensibilidade mudava com a resolução); câmera normalizada p/ 1080p
//   (no S20 FE paisagem o comportamento é o mesmo de antes).
// - Feedback de toque: botão encolhe (localScale, não briga com o preset
//   de tamanho do FrontierControls) e a base do joystick acende.
// Centros dos botões NÃO mudaram (mapeamento do mobilador continua válido);
// PULO/CORRER/AÇÃO(carro)/◀/▶ cresceram de 104 p/ 112.
public static class TouchInput
{
    public static Vector2 Move;          // joystick -1..1
    public static Vector2 LookDelta;     // arrasto da câmera neste frame
    public static bool ActionPressed;    // consumido por EnterExitCar
    public static bool JumpPressed;
    public static bool RunHeld;
    public static float Throttle;        // pedais -1..1
    public static float Steer;
    public static bool Handbrake;
}

public class TouchControls : MonoBehaviour
{
    public GameHud hud;

    static readonly Vector2 JoyHome = new Vector2(185f, 430f);
    const float JoyRadius = 80f;         // unidades de canvas até o talo
    const float JoyDead = 0.12f;

    RectTransform joyBase, joyKnob;
    Image joyBaseImg, joyKnobImg;
    Canvas canvas;
    int joyId = -1, lookId = -1;
    Vector2 joyCenter, lookLast;
    GameObject pedals, footButtons;
    bool wasDriving, started;

    // Toque aguardando o EventSystem decidir se nasceu sobre um botão.
    struct Pending { public Vector2 pos; public int frame; }
    readonly Dictionary<int, Pending> pending = new Dictionary<int, Pending>();
    readonly List<int> pendingDone = new List<int>();

    class BtnState
    {
        public RectTransform rect;
        public System.Action down, up;
        public readonly HashSet<int> pointers = new HashSet<int>();
    }
    readonly List<BtnState> btnStates = new List<BtnState>();

    bool InputBlocked
    {
        get { return (hud != null && !hud.playing) || FrontierUi.OverlayOpen; }
    }

    void Start()
    {
        canvas = GetComponentInParent<Canvas>();
        if (!canvas) return;
        var circle = MakeCircleSprite();
        joyBase = MkCircle(transform, JoyHome, 200, new Color(1, 1, 1, 0.10f), circle);
        joyBaseImg = joyBase.GetComponent<Image>();
        joyKnob = MkCircle(joyBase, Vector2.zero, 92, new Color(1, 1, 1, 0.28f), circle);
        joyKnobImg = joyKnob.GetComponent<Image>();
        footButtons = MkRoot("FootButtons");
        MkButton(footButtons.transform, new Vector2(1, 0), new Vector2(-110, 190), 120, "AÇÃO", circle,
            () => TouchInput.ActionPressed = true, null);
        MkButton(footButtons.transform, new Vector2(1, 0), new Vector2(-250, 110), 112, "PULO", circle,
            () => TouchInput.JumpPressed = true, null);
        MkButton(footButtons.transform, new Vector2(1, 0), new Vector2(-110, 330), 112, "CORRER", circle,
            () => TouchInput.RunHeld = true, () => TouchInput.RunHeld = false);
        pedals = MkRoot("Pedals");
        MkButton(pedals.transform, new Vector2(1, 0), new Vector2(-110, 210), 140, "ACELERA", circle,
            () => TouchInput.Throttle = 1f, () => TouchInput.Throttle = 0f);
        MkButton(pedals.transform, new Vector2(1, 0), new Vector2(-270, 120), 120, "FREIO", circle,
            () => TouchInput.Throttle = -1f, () => TouchInput.Throttle = 0f);
        MkButton(pedals.transform, new Vector2(1, 0), new Vector2(-110, 370), 112, "AÇÃO", circle,
            () => TouchInput.ActionPressed = true, null);
        MkButton(pedals.transform, new Vector2(0, 0), new Vector2(110, 430), 112, "◀", circle,
            () => TouchInput.Steer = -1f, () => TouchInput.Steer = 0f);
        MkButton(pedals.transform, new Vector2(0, 0), new Vector2(240, 430), 112, "▶", circle,
            () => TouchInput.Steer = 1f, () => TouchInput.Steer = 0f);
        pedals.SetActive(false);
        started = true;
    }

    void OnDisable() { ResetAllHeld(); }

    // Solta tudo: botões, joystick, câmera e campos contínuos do TouchInput.
    // Pulsos (Action/Jump) também zeram p/ não dispararem ao fechar o mapa.
    void ResetAllHeld()
    {
        foreach (var b in btnStates)
        {
            if (b.pointers.Count > 0 && b.up != null) b.up();
            b.pointers.Clear();
            if (b.rect != null) b.rect.localScale = Vector3.one;
        }
        pending.Clear();
        joyId = lookId = -1;
        TouchInput.Move = Vector2.zero;
        TouchInput.LookDelta = Vector2.zero;
        TouchInput.ActionPressed = false;
        TouchInput.JumpPressed = false;
        TouchInput.RunHeld = false;
        TouchInput.Throttle = 0f;
        TouchInput.Steer = 0f;
        TouchInput.Handbrake = false;
        if (joyKnob != null) joyKnob.anchoredPosition = Vector2.zero;
        if (joyBase != null) joyBase.anchoredPosition = JoyHome;
        SetJoyGlow(false);
    }

    void SetJoyGlow(bool active)
    {
        if (joyBaseImg != null)
        {
            var c = joyBaseImg.color; c.a = active ? 0.20f : 0.10f; joyBaseImg.color = c;
        }
        if (joyKnobImg != null)
        {
            var c = joyKnobImg.color; c.a = active ? 0.50f : 0.28f; joyKnobImg.color = c;
        }
    }

    GameObject MkRoot(string n)
    {
        var g = new GameObject(n); g.transform.SetParent(transform, false);
        var r = g.AddComponent<RectTransform>();
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = r.offsetMax = Vector2.zero;
        // Raiz sem gráfico: nunca bloqueia toque.
        return g;
    }

    RectTransform MkCircle(Transform parent, Vector2 pos, float size, Color c, Sprite circle)
    {
        var g = new GameObject("Joy"); g.transform.SetParent(parent, false);
        var img = g.AddComponent<Image>();
        img.color = c; img.raycastTarget = false; img.sprite = circle;
        var r = g.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = parent == transform ? Vector2.zero : new Vector2(0.5f, 0.5f);
        r.pivot = new Vector2(0.5f, 0.5f);
        r.anchoredPosition = pos; r.sizeDelta = new Vector2(size, size);
        return r;
    }

    void MkButton(Transform parent, Vector2 anchor, Vector2 pos, float size, string label,
        Sprite circle, System.Action down, System.Action up)
    {
        var g = new GameObject(label); g.transform.SetParent(parent, false);
        var img = g.AddComponent<Image>();
        img.color = new Color(0, 0, 0, 0.38f); img.sprite = circle;
        img.raycastTarget = true; // botão de verdade: captura o próprio toque
        var r = g.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = anchor; r.pivot = new Vector2(0.5f, 0.5f);
        r.anchoredPosition = pos; r.sizeDelta = new Vector2(size, size);
        var tGo = new GameObject("T"); tGo.transform.SetParent(g.transform, false);
        var t = tGo.AddComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = 28; t.fontStyle = FontStyle.Bold;
        t.raycastTarget = false; t.color = Color.white; t.text = label;
        t.alignment = TextAnchor.MiddleCenter;
        var sh = tGo.AddComponent<Shadow>();
        sh.effectColor = new Color(0f, 0f, 0f, 0.85f);
        sh.effectDistance = new Vector2(2f, -2f);
        var tr = t.rectTransform; tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
        tr.offsetMin = tr.offsetMax = Vector2.zero;

        var state = new BtnState { rect = r, down = down, up = up };
        btnStates.Add(state);
        var trig = g.AddComponent<EventTrigger>();
        AddEntry(trig, EventTriggerType.PointerDown, e =>
        {
            if (InputBlocked) return; // mapa/pausa/menu: toque não atravessa
            bool first = state.pointers.Count == 0;
            state.pointers.Add(e.pointerId);
            r.localScale = new Vector3(0.90f, 0.90f, 1f);
            if (first && down != null) down();
        });
        System.Action<PointerEventData> release = e =>
        {
            if (!state.pointers.Remove(e.pointerId)) return;
            if (state.pointers.Count > 0) return; // outro dedo ainda segura
            r.localScale = Vector3.one;
            if (up != null) up();
        };
        AddEntry(trig, EventTriggerType.PointerUp, release);
        AddEntry(trig, EventTriggerType.PointerExit, release);
    }

    void AddEntry(EventTrigger trig, EventTriggerType type,
        System.Action<PointerEventData> act)
    {
        var e = new EventTrigger.Entry { eventID = type };
        e.callback.AddListener(data => act((PointerEventData)data));
        trig.triggers.Add(e);
    }

    void Update()
    {
        TouchInput.LookDelta = Vector2.zero;
        if (!started) return;
        bool driving = hud != null && hud.inCar;
        if (pedals != null && pedals.activeSelf != driving) pedals.SetActive(driving);
        if (footButtons != null && footButtons.activeSelf == driving) footButtons.SetActive(!driving);
        if (joyBase != null && joyBase.gameObject.activeSelf == driving)
            joyBase.gameObject.SetActive(!driving);

        if (InputBlocked || driving != wasDriving)
        {
            // Mapa/pausa/menu ou troca pé<->carro: nada fica segurado.
            bool hadHeld = joyId >= 0 || lookId >= 0 || pending.Count > 0;
            foreach (var b in btnStates) if (b.pointers.Count > 0) hadHeld = true;
            if (hadHeld || InputBlocked) ResetAllHeld();
            wasDriving = driving;
            if (InputBlocked) return;
        }
        wasDriving = driving;

        for (int i = 0; i < Input.touchCount; i++)
        {
            var t = Input.GetTouch(i);
            if (t.phase == TouchPhase.Began)
            {
                // Reivindica só no próximo frame (ver cabeçalho).
                pending[t.fingerId] = new Pending { pos = t.position, frame = Time.frameCount };
            }
            else if (t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary)
            {
                if (t.fingerId == joyId) UpdateJoystick(t.position);
                else if (t.fingerId == lookId)
                {
                    Vector2 d = (t.position - lookLast) * (0.35f * 1080f / Mathf.Max(1f, Screen.height));
                    TouchInput.LookDelta = Vector2.ClampMagnitude(d, 60f);
                    lookLast = t.position;
                }
            }
            else if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled)
            {
                pending.Remove(t.fingerId);
                if (t.fingerId == joyId)
                {
                    joyId = -1; TouchInput.Move = Vector2.zero;
                    if (joyKnob != null) joyKnob.anchoredPosition = Vector2.zero;
                    if (joyBase != null) joyBase.anchoredPosition = JoyHome;
                    SetJoyGlow(false);
                }
                if (t.fingerId == lookId) lookId = -1;
            }
        }
        ConfirmPending(driving);
    }

    void ConfirmPending(bool driving)
    {
        if (pending.Count == 0) return;
        var es = EventSystem.current;
        pendingDone.Clear();
        foreach (var kv in pending)
        {
            if (kv.Value.frame >= Time.frameCount) continue; // espera 1 frame
            pendingDone.Add(kv.Key);
            // Nasceu sobre botão/UI: é do botão, não do joystick/câmera.
            if (es != null && es.IsPointerOverGameObject(kv.Key)) continue;
            Vector2 pos = kv.Value.pos;
            if (!driving && joyId < 0 && pos.x < Screen.width * 0.45f)
            {
                joyId = kv.Key;
                joyCenter = pos;
                PlaceJoyBase(pos);
                SetJoyGlow(true);
                UpdateJoystick(CurrentTouchPos(kv.Key, pos));
            }
            else if (lookId < 0 && pos.x >= Screen.width * 0.40f)
            {
                lookId = kv.Key;
                lookLast = CurrentTouchPos(kv.Key, pos);
            }
            // Toque na faixa morta (esquerda sem joystick livre): ignorado,
            // nunca vira câmera por acidente.
        }
        foreach (int id in pendingDone) pending.Remove(id);
    }

    static Vector2 CurrentTouchPos(int fingerId, Vector2 fallback)
    {
        for (int i = 0; i < Input.touchCount; i++)
        {
            var t = Input.GetTouch(i);
            if (t.fingerId == fingerId) return t.position;
        }
        return fallback;
    }

    void PlaceJoyBase(Vector2 screenPos)
    {
        if (joyBase == null) return;
        var parent = transform as RectTransform;
        Vector2 local;
        if (parent != null &&
            RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screenPos, null, out local))
        {
            Vector2 size = parent.rect.size;
            Vector2 p = local + size * 0.5f; // âncora (0,0) = canto inferior esquerdo
            p.x = Mathf.Clamp(p.x, 105f, Mathf.Max(105f, size.x * 0.45f));
            // Acima do minimapa (topo ~270) e abaixo da coluna MAPA/relógio.
            p.y = Mathf.Clamp(p.y, 330f, Mathf.Max(330f, size.y - 330f));
            joyBase.anchoredPosition = p;
        }
    }

    void UpdateJoystick(Vector2 screenPos)
    {
        float sf = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
        Vector2 d = (screenPos - joyCenter) / sf / JoyRadius;
        float m = d.magnitude;
        if (m <= JoyDead) TouchInput.Move = Vector2.zero;
        else TouchInput.Move = d / m * Mathf.Clamp01((m - JoyDead) / (1f - JoyDead));
        if (joyKnob != null) joyKnob.anchoredPosition = TouchInput.Move * 58f;
    }

    static Sprite MakeCircleSprite()
    {
        try
        {
            const int s = 96;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            var px = new Color32[s * s];
            float r = s * 0.5f;
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                    // Disco com anel de borda mais claro p/ ler sobre o cenário.
                    float a = Mathf.Clamp01(r - d);
                    byte v = (byte)(d > r - 4f ? 255 : 210);
                    px[y * s + x] = new Color32(v, v, v, (byte)(a * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f));
        }
        catch { return null; }
    }
}
