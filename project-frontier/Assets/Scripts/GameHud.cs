using UnityEngine;
using UnityEngine.UI;

// HUD limpo: minimapa grande (câmera ortográfica -> RenderTexture),
// dinheiro, vida, velocidade e menu inicial clean estilo GTA VI (original).
// Fluxo garantido: menu é a camada superior clicável; HUD e botões touch
// ficam DESATIVADOS até apertar JOGAR. Nenhum painel invisível bloqueia toque.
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

    void Awake()
    {
        ShowMenu();
    }

    void Start()
    {
        if (moneyText) moneyText.text = "$ 3.000";
        if (objectiveText) objectiveText.text = "Explore Costa Dourada";
        if (healthBar) healthBar.value = 1f;
        ShowMenu();
    }

    public void ShowMenu()
    {
        playing = false;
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
    }

    public void Play()
    {
        playing = true;
        if (menuPanel) menuPanel.SetActive(false);
        if (hudRoot) hudRoot.SetActive(true);
        if (touchRoot) touchRoot.SetActive(true);
        if (player) player.controlEnabled = true;
    }

    void Update()
    {
        if (!playing) return;
        if (speedText)
            speedText.text = inCar && carBody
                ? Mathf.RoundToInt(carBody.linearVelocity.magnitude * 3.6f) + " km/h" : "";
        // Minimapa segue o jogador (norte para cima).
        if (minimapCamera && player)
        {
            var p = player.transform.position;
            minimapCamera.position = new Vector3(p.x, 120f, p.z);
            minimapCamera.rotation = Quaternion.Euler(90f, 0f, 0f);
        }
        if (Input.GetKeyDown(KeyCode.Escape)) ShowMenu();
    }
}
