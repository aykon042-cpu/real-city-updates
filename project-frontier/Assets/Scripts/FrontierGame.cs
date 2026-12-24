using UnityEngine;
using System.IO;

// PROJECT FRONTIER — gerenciador central: economia, procurado, missão,
// ciclo dia/noite, clima e salvamento real em JSON.
public class FrontierGame : MonoBehaviour
{
    public static FrontierGame I;
    public int money = 3000;
    public int wanted;
    public int missionStage;
    public float health = 100f;
    public float timeOfDay = 10.5f; // horas
    public bool raining;
    public GameHud hud;
    public Transform player;
    public Light sun;
    float wantedTimer, saveTimer;
    string SavePath => Path.Combine(Application.persistentDataPath, "frontier_save.json");

    [System.Serializable]
    class SaveData { public int money, missionStage; public float px, py, pz, timeOfDay; }

    void Awake() { I = this; Load(); }
    void Start() { RefreshHud(); }

    public void AddMoney(int v) { money += v; RefreshHud(); Save(); }
    public void AddWanted(int v) { wanted = Mathf.Clamp(wanted + v, 0, 5); wantedTimer = 0; RefreshHud(); }
    public void SetObjective(string t) { if (hud && hud.objectiveText) hud.objectiveText.text = t; }
    public void RefreshHud()
    {
        if (!hud) return;
        if (hud.moneyText) hud.moneyText.text = "$ " + money.ToString("N0") +
            (wanted > 0 ? "   " + new string('★', wanted) : "");
        if (hud.healthBar) hud.healthBar.value = health / 100f;
    }

    void Update()
    {
        // Ciclo dia/noite: dia completo em 12 min reais.
        timeOfDay = (timeOfDay + Time.deltaTime * 24f / 720f) % 24f;
        if (sun)
        {
            float ang = (timeOfDay - 6f) / 12f * 180f;
            sun.transform.rotation = Quaternion.Euler(ang, -30f, 0f);
            float day = Mathf.Clamp01(Mathf.Sin((timeOfDay - 6f) / 12f * Mathf.PI));
            sun.intensity = Mathf.Lerp(0.12f, 3.1f, day) * (raining ? 0.55f : 1f);
            RenderSettings.fogDensity = raining ? 0.004f : 0.0016f;
        }
        if (Input.GetKeyDown(KeyCode.K)) raining = !raining; // clima manual p/ teste
        if (Input.GetKeyDown(KeyCode.L)) timeOfDay = (timeOfDay + 2f) % 24f;
        // Despiste: longe da polícia, estrelas caem com o tempo.
        if (wanted > 0)
        {
            wantedTimer += Time.deltaTime;
            if (wantedTimer > 25f) { wanted--; wantedTimer = 0; RefreshHud(); }
        }
        saveTimer += Time.deltaTime;
        if (saveTimer > 20f) { saveTimer = 0; Save(); }
    }

    public void Save()
    {
        try
        {
            var d = new SaveData { money = money, missionStage = missionStage, timeOfDay = timeOfDay };
            if (player) { d.px = player.position.x; d.py = player.position.y; d.pz = player.position.z; }
            File.WriteAllText(SavePath, JsonUtility.ToJson(d));
        }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_SAVE_FAIL " + e.Message); }
    }

    void Load()
    {
        try
        {
            if (!File.Exists(SavePath)) return;
            var d = JsonUtility.FromJson<SaveData>(File.ReadAllText(SavePath));
            if (d == null) return;
            money = d.money; missionStage = d.missionStage; timeOfDay = d.timeOfDay;
            Debug.Log("FRONTIER_SAVE_LOADED money=" + money + " stage=" + missionStage);
        }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_LOAD_FAIL " + e.Message); }
    }
}
