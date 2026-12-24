using UnityEngine;

// Entrar/sair do carro com E (ou botão de ação no toque).
public class EnterExitCar : MonoBehaviour
{
    public PlayerController player;
    public CarController car;
    public CameraRig rig;
    public GameHud hud;
    bool inside;

    void Update()
    {
        bool act = Input.GetKeyDown(KeyCode.E) || TouchInput.ActionPressed;
        TouchInput.ActionPressed = false;
        if (!act) return;
        if (!inside && Vector3.Distance(player.transform.position, car.transform.position) < 3.5f)
        {
            inside = true;
            player.controlEnabled = false;
            player.gameObject.SetActive(false);
            car.playerDriving = true;
            rig.target = car.transform;
            rig.distance = 7.5f;
            if (hud) hud.inCar = true;
        }
        else if (inside)
        {
            inside = false;
            car.playerDriving = false;
            Vector3 side = car.transform.position - car.transform.right * 2.2f + Vector3.up * 0.2f;
            player.transform.position = side;
            player.gameObject.SetActive(true);
            player.controlEnabled = true;
            rig.target = player.transform;
            rig.distance = 4.2f;
            if (hud) hud.inCar = false;
        }
    }
}
