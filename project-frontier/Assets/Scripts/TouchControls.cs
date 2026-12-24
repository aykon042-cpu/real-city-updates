using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

// Entrada touch compartilhada: joystick virtual (esquerda), arrastar
// metade direita = câmera, botões AÇÃO/PULO/CORRER e pedais no carro.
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
    RectTransform joyBase, joyKnob;
    int joyId = -1, lookId = -1;
    Vector2 joyCenter, lookLast;
    GameObject pedals, footButtons;

    void Start()
    {
        var canvas = GetComponentInParent<Canvas>();
        if (!canvas) return;
        joyBase = MkCircle(transform, new Vector2(0, 0), new Vector2(185, 430), 200, new Color(1, 1, 1, 0.10f));
        joyKnob = MkCircle(joyBase, new Vector2(0.5f, 0.5f), Vector2.zero, 92, new Color(1, 1, 1, 0.28f));
        footButtons = MkRoot("FootButtons");
        MkButton(footButtons.transform, new Vector2(1, 0), new Vector2(-110, 190), 120, "AÇÃO",
            () => TouchInput.ActionPressed = true, null);
        MkButton(footButtons.transform, new Vector2(1, 0), new Vector2(-250, 110), 104, "PULO",
            () => TouchInput.JumpPressed = true, null);
        MkButton(footButtons.transform, new Vector2(1, 0), new Vector2(-110, 330), 104, "CORRER",
            () => TouchInput.RunHeld = true, () => TouchInput.RunHeld = false);
        pedals = MkRoot("Pedals");
        MkButton(pedals.transform, new Vector2(1, 0), new Vector2(-110, 210), 140, "ACELERA",
            () => TouchInput.Throttle = 1f, () => TouchInput.Throttle = 0f);
        MkButton(pedals.transform, new Vector2(1, 0), new Vector2(-270, 120), 120, "FREIO",
            () => TouchInput.Throttle = -1f, () => TouchInput.Throttle = 0f);
        MkButton(pedals.transform, new Vector2(1, 0), new Vector2(-110, 370), 104, "AÇÃO",
            () => TouchInput.ActionPressed = true, null);
        MkButton(pedals.transform, new Vector2(0, 0), new Vector2(110, 430), 104, "◀",
            () => TouchInput.Steer = -1f, () => TouchInput.Steer = 0f);
        MkButton(pedals.transform, new Vector2(0, 0), new Vector2(240, 430), 104, "▶",
            () => TouchInput.Steer = 1f, () => TouchInput.Steer = 0f);
        pedals.SetActive(false);
    }

    GameObject MkRoot(string n)
    {
        var g = new GameObject(n); g.transform.SetParent(transform, false);
        var r = g.AddComponent<RectTransform>();
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = r.offsetMax = Vector2.zero;
        return g;
    }

    RectTransform MkCircle(Transform parent, Vector2 anchor, Vector2 pos, float size, Color c)
    {
        var g = new GameObject("Joy"); g.transform.SetParent(parent, false);
        var img = g.AddComponent<Image>(); img.color = c; img.raycastTarget = false;
        var r = g.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = anchor; r.anchoredPosition = pos; r.sizeDelta = new Vector2(size, size);
        return r;
    }

    void MkButton(Transform parent, Vector2 anchor, Vector2 pos, float size, string label,
        System.Action down, System.Action up)
    {
        var g = new GameObject(label); g.transform.SetParent(parent, false);
        var img = g.AddComponent<Image>(); img.color = new Color(0, 0, 0, 0.35f);
        var r = g.GetComponent<RectTransform>();
        r.anchorMin = r.anchorMax = anchor; r.anchoredPosition = pos; r.sizeDelta = new Vector2(size, size);
        var tGo = new GameObject("T"); tGo.transform.SetParent(g.transform, false);
        var t = tGo.AddComponent<Text>();
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        t.fontSize = 26; t.raycastTarget = false; t.color = Color.white; t.text = label; t.alignment = TextAnchor.MiddleCenter;
        var tr = t.rectTransform; tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
        tr.offsetMin = tr.offsetMax = Vector2.zero;
        var trig = g.AddComponent<EventTrigger>();
        AddEntry(trig, EventTriggerType.PointerDown, down);
        if (up != null) AddEntry(trig, EventTriggerType.PointerUp, up);
    }

    void AddEntry(EventTrigger trig, EventTriggerType type, System.Action act)
    {
        var e = new EventTrigger.Entry { eventID = type };
        e.callback.AddListener(_ => act());
        trig.triggers.Add(e);
    }

    void Update()
    {
        TouchInput.LookDelta = Vector2.zero;
        bool driving = hud && hud.inCar;
        if (pedals) pedals.SetActive(driving);
        if (footButtons) footButtons.SetActive(!driving);
        if (joyBase) joyBase.gameObject.SetActive(!driving);

        for (int i = 0; i < Input.touchCount; i++)
        {
            var t = Input.GetTouch(i);
            if (t.phase == TouchPhase.Began)
            {
                if (t.position.x < Screen.width * 0.45f && joyId < 0 && !driving)
                { joyId = t.fingerId; joyCenter = t.position; }
                else if (lookId < 0) { lookId = t.fingerId; lookLast = t.position; }
            }
            else if (t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary)
            {
                if (t.fingerId == joyId)
                {
                    Vector2 d = (t.position - joyCenter) / 90f;
                    TouchInput.Move = Vector2.ClampMagnitude(d, 1f);
                    if (joyKnob) joyKnob.anchoredPosition = TouchInput.Move * 55f;
                }
                else if (t.fingerId == lookId)
                {
                    TouchInput.LookDelta = (t.position - lookLast) * 0.35f;
                    lookLast = t.position;
                }
            }
            else if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled)
            {
                if (t.fingerId == joyId)
                {
                    joyId = -1; TouchInput.Move = Vector2.zero;
                    if (joyKnob) joyKnob.anchoredPosition = Vector2.zero;
                }
                if (t.fingerId == lookId) lookId = -1;
            }
        }
    }
}
