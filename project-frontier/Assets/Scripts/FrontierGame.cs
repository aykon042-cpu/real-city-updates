using UnityEngine;
using System.IO;
using System.Globalization;

// PROJECT FRONTIER — gerenciador central: economia, procurado, missão,
// ciclo dia/noite, clima e salvamento real em JSON.
//
// Save v2 (auditoria de jogabilidade):
//  * versão + checksum (integridade) + escrita atômica (tmp -> replace)
//    com backup .bak: crash no meio da escrita não corrompe o progresso;
//    load valida faixas e cai para o backup se o principal estiver ruim.
//  * persiste também vida, chuva e veículo (inCar/posição do carro);
//    procurado SEMPRE zera ao carregar (reabrir o jogo não é fuga grátis
//    nem punição: é um recomeço limpo, como acordar no dia seguinte).
//  * posição salva é RESTAURADA no Start (antes era gravada e ignorada —
//    checkpoint não existia), inclusive interiores subterrâneos
//    (FrontierInteriors.RescueIfUnderground depende disso) e posição
//    efetiva dirigindo (antes salvava o ponto onde entrou no carro).
//  * AddMoney coalesce escritas (loot/peixe a cada poucos segundos não
//    martela o disco do celular); valores grandes e pausa/quit salvam já.
// APIs preservadas: money/wanted/missionStage/health/timeOfDay/raining,
// AddMoney/AddWanted/SetObjective/RefreshHud/Save.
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
    bool saveDirty;
    float dirtyTimer;
    string lastObjective = "";
    bool hasPendingPos;
    Vector3 pendingPos;
    string SavePath => Path.Combine(Application.persistentDataPath, "frontier_save.json");
    string BackupPath => SavePath + ".bak";
    string TempPath => SavePath + ".tmp";

    [System.Serializable]
    class SaveData
    {
        public int version;            // 0 = save antigo (sem o campo), 2 = atual
        public int money, missionStage;
        public float px, py, pz, timeOfDay;
        public float health = 100f;    // v2+
        public bool raining;           // v2+
        public bool inCar;             // v2+: estava dirigindo ao salvar
        public float carX, carY, carZ; // v2+: onde o carro ficou
        public string savedAt = "";    // v2+: ISO UTC (diagnóstico)
        public int checksum;           // v2+: FNV-1a dos campos acima
    }

    void Awake() { I = this; Load(); }

    void Start()
    {
        // Restaura o checkpoint depois que a cena montou (player serializado).
        try
        {
            if (hasPendingPos && player)
            {
                player.position = pendingPos;
                Debug.Log("FRONTIER_SAVE_POS_RESTORED " + pendingPos);
            }
        }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_POS_FAIL " + e.Message); }
        hasPendingPos = false;
        RefreshHud();
    }

    public void AddMoney(int v)
    {
        // Dinheiro nunca negativo (multa/compra não cria dívida) nem absurdo.
        money = Mathf.Clamp(money + v, 0, 9999999);
        RefreshHud();
        // Escrita coalescida: transações grandes salvam já; troco espera 2 s.
        if (Mathf.Abs(v) >= 1000) Save();
        else { saveDirty = true; dirtyTimer = 0f; }
    }

    public void AddWanted(int v)
    {
        int before = wanted;
        wanted = Mathf.Clamp(wanted + v, 0, 5);
        if (wanted > before) wantedTimer = 0f; // crime novo reinicia o despiste
        RefreshHud();
    }

    public void SetObjective(string t)
    {
        if (t == null || t == lastObjective) return; // evita rebuild de layout
        lastObjective = t;
        if (hud && hud.objectiveText) hud.objectiveText.text = t;
    }

    public void RefreshHud()
    {
        if (!hud) return;
        if (hud.moneyText) hud.moneyText.text = "$ " + money.ToString("N0") +
            (wanted > 0 ? "   " + new string('★', wanted) : "");
        if (hud.healthBar) hud.healthBar.value = Mathf.Clamp01(health / 100f);
    }

    void Update()
    {
        // Sanidade barata: NaN/overflow de outro sistema não quebra o sol.
        if (float.IsNaN(timeOfDay) || float.IsInfinity(timeOfDay)) timeOfDay = 10.5f;
        if (float.IsNaN(health) || float.IsInfinity(health)) health = 100f;
        health = Mathf.Clamp(health, 0f, 100f);

        // Ciclo dia/noite: dia completo em 12 min reais.
        timeOfDay = (timeOfDay + Time.deltaTime * 24f / 720f) % 24f;
        if (timeOfDay < 0f) timeOfDay += 24f;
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
        // Despiste justo: 1 estrela (acidente) some rápido; 5 estrelas demora.
        // Intervalos 15/20/25/30/35 s (total igual ao antigo, alívio antes).
        if (wanted > 0)
        {
            wantedTimer += Time.deltaTime;
            if (wantedTimer > 10f + 5f * wanted)
            {
                wanted--; wantedTimer = 0f; RefreshHud();
            }
        }
        if (saveDirty)
        {
            dirtyTimer += Time.deltaTime;
            if (dirtyTimer > 2f) Save();
        }
        saveTimer += Time.deltaTime;
        if (saveTimer > 20f) { saveTimer = 0f; Save(); }
    }

    void OnApplicationPause(bool paused) { if (paused) Save(); }
    void OnApplicationQuit() { Save(); }

    // Posição efetiva: dirigindo, o objeto do jogador fica congelado onde
    // entrou no carro — o checkpoint tem que ser onde o carro está.
    Vector3 EffectivePos()
    {
        if (hud && hud.inCar && hud.carBody) return hud.carBody.position;
        return player ? player.position : Vector3.zero;
    }

    public void Save()
    {
        try
        {
            var p = EffectivePos();
            var d = new SaveData
            {
                version = 2,
                money = money,
                missionStage = missionStage,
                timeOfDay = timeOfDay,
                health = health,
                raining = raining,
                px = p.x, py = p.y, pz = p.z,
                inCar = hud && hud.inCar && hud.carBody,
                savedAt = System.DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            if (d.inCar)
            {
                var c = hud.carBody.position;
                d.carX = c.x; d.carY = c.y; d.carZ = c.z;
            }
            d.checksum = Checksum(d);
            string json = JsonUtility.ToJson(d);
            // Atômico: grava tmp, guarda o atual como backup, troca.
            File.WriteAllText(TempPath, json);
            if (File.Exists(SavePath))
            {
                try { File.Replace(TempPath, SavePath, BackupPath); }
                catch { File.Copy(SavePath, BackupPath, true); File.Copy(TempPath, SavePath, true); File.Delete(TempPath); }
            }
            else File.Move(TempPath, SavePath);
            saveDirty = false;
        }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_SAVE_FAIL " + e.Message); }
    }

    // Grade de 0,05: o texto float do JsonUtility pode não voltar bit a
    // bit; quantizar evita rejeitar save válido por erro de arredondamento.
    static string Q(float v) =>
        (System.Math.Round(v * 20.0) / 20.0).ToString("F2", CultureInfo.InvariantCulture);

    static int Checksum(SaveData d)
    {
        // Integridade (detectar escrita truncada/corrupção), não anti-cheat.
        string s = string.Join("|", new[]
        {
            d.version.ToString(CultureInfo.InvariantCulture),
            d.money.ToString(CultureInfo.InvariantCulture),
            d.missionStage.ToString(CultureInfo.InvariantCulture),
            Q(d.px),
            Q(d.py),
            Q(d.pz),
            Q(d.timeOfDay),
            Q(d.health),
            d.raining ? "1" : "0", d.inCar ? "1" : "0",
            Q(d.carX),
            Q(d.carY),
            Q(d.carZ),
        });
        unchecked
        {
            int h = unchecked((int)2166136261u);
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 16777619; }
            return h;
        }
    }

    static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    // Posição restaurável: superfície do mapa OU interior subterrâneo
    // (origens 600..720, y=-60 — FrontierInteriors devolve o jogador).
    static bool ValidPos(float x, float y, float z)
    {
        if (!Finite(x) || !Finite(y) || !Finite(z)) return false;
        bool surface = Mathf.Abs(x) <= 500f && z >= -200f && z <= 600f && y >= -5f && y <= 120f;
        bool interior = x >= 550f && x <= 780f && z >= 540f && z <= 680f && y >= -90f && y <= -30f;
        return surface || interior;
    }

    SaveData TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var d = JsonUtility.FromJson<SaveData>(File.ReadAllText(path));
            if (d == null || d.version < 0 || d.version > 2) return null;
            if (d.version >= 2 && d.checksum != Checksum(d))
            {
                Debug.LogWarning("FRONTIER_SAVE_CHECKSUM_FAIL " + path);
                return null;
            }
            return d;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("FRONTIER_LOAD_FAIL " + path + " " + e.Message);
            return null;
        }
    }

    void Load()
    {
        try
        {
            var d = TryRead(SavePath);
            bool fromBackup = false;
            if (d == null) { d = TryRead(BackupPath); fromBackup = d != null; }
            if (d == null) return; // primeiro jogo: padrões do inspetor
            money = Mathf.Clamp(d.money, 0, 9999999);
            missionStage = Mathf.Clamp(d.missionStage, 0, 99);
            timeOfDay = Finite(d.timeOfDay) ? ((d.timeOfDay % 24f) + 24f) % 24f : 10.5f;
            // v0/v1 não tinha vida/chuva: migração segura, sem matar o jogador.
            health = d.version >= 2 && Finite(d.health)
                ? (d.health <= 0f ? 50f : Mathf.Clamp(d.health, 1f, 100f))
                : 100f;
            raining = d.version >= 2 && d.raining;
            wanted = 0; wantedTimer = 0f; // procurado nunca atravessa sessões
            if (ValidPos(d.px, d.py, d.pz) && !(d.px == 0f && d.py == 0f && d.pz == 0f))
            {
                pendingPos = new Vector3(d.px, d.py + 0.25f, d.pz);
                hasPendingPos = true;
            }
            Debug.Log("FRONTIER_SAVE_LOADED v" + d.version + " money=" + money +
                      " stage=" + missionStage + " health=" + Mathf.RoundToInt(health) +
                      (fromBackup ? " (backup)" : ""));
        }
        catch (System.Exception e) { Debug.LogWarning("FRONTIER_LOAD_FAIL " + e.Message); }
    }
}
