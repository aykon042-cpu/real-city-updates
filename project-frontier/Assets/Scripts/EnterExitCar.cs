using UnityEngine;

// Entrar/sair do carro principal com E (ou botão de ação no toque).
// - Entrada: perto da porta (não através do centro do carro), carro quase
//   parado, com respiro anti-repique entre entrar/sair.
// - Saída: lado livre (esquerda → direita → atrás) com chão verificado;
//   em velocidade, o 1º E só arma a saída e o 2º (em 1,2 s) pula do carro
//   em movimento — sem teleporte instantâneo a 150 km/h.
// - Mantém coerentes câmera, HUD (inCar/carBody) e FrontierGame.player
//   (polícia/trânsito/minimapa perseguem o CARRO, não o ponto onde o
//   jogador entrou). A frota estacionada é do FrontierVehicles, que
//   desativa este componente enquanto dirige um veículo dela.
public class EnterExitCar : MonoBehaviour
{
    public PlayerController player;
    public CarController car;
    public CameraRig rig;
    public GameHud hud;
    bool inside;
    float cooldownUntil;
    float exitArmedUntil = -1f;
    float prevRigDistance = 4.2f;
    Transform prevFocus;
    float desyncTime;

    public bool Inside => inside;
    public bool ExitArmed => inside && Time.time <= exitArmedUntil; // p/ prompt

    void Update()
    {
        bool act = Input.GetKeyDown(KeyCode.E) || TouchInput.ActionPressed;
        TouchInput.ActionPressed = false; // sempre consome (contrato antigo)
        if (!player || !car) return;
        if (hud && !hud.playing) return;  // menu/pausa não entra nem sai

        // Vigia de dessincronia: se outro sistema desligou o carro com o
        // jogador dentro, devolve o jogador em vez de travar sem personagem.
        if (inside && !car.playerDriving)
        {
            desyncTime += Time.deltaTime;
            if (desyncTime > 0.5f) { Exit(force: true); return; }
        }
        else desyncTime = 0f;

        if (!act || Time.time < cooldownUntil) return;

        if (!inside)
        {
            if (!player.gameObject.activeInHierarchy || !player.controlEnabled) return;
            var rb = car.GetComponent<Rigidbody>();
            float carSpeed = rb ? rb.linearVelocity.magnitude : 0f;
            if (carSpeed < 3.5f && NearDoor())
                Enter();
        }
        else
        {
            var rb = car.GetComponent<Rigidbody>();
            float speed = rb ? rb.linearVelocity.magnitude : 0f;
            if (speed <= 7f || Time.time <= exitArmedUntil)
                Exit(force: false);
            else
                exitArmedUntil = Time.time + 1.2f; // 2º E pula em movimento
        }
    }

    // Perto de uma das portas (ou do centro, p/ compatibilidade de alcance).
    bool NearDoor()
    {
        Vector3 p = player.transform.position;
        Vector3 c = car.transform.position;
        if (Vector3.Distance(p, c) < 3.4f) return true;
        Vector3 side = car.transform.right * 1.1f;
        return Vector3.Distance(p, c - side) < 2.4f ||
               Vector3.Distance(p, c + side) < 2.4f;
    }

    void Enter()
    {
        inside = true;
        exitArmedUntil = -1f;
        cooldownUntil = Time.time + 0.35f;
        player.controlEnabled = false;
        player.gameObject.SetActive(false);
        car.playerDriving = true;
        if (rig)
        {
            prevRigDistance = rig.distance;
            rig.target = car.transform;
            rig.distance = 7.5f;
        }
        if (hud)
        {
            hud.inCar = true;
            var rb = car.GetComponent<Rigidbody>();
            if (rb) hud.carBody = rb;
        }
        var g = FrontierGame.I;
        if (g)
        {
            prevFocus = g.player;
            g.player = car.transform;
        }
    }

    void Exit(bool force)
    {
        inside = false;
        exitArmedUntil = -1f;
        cooldownUntil = Time.time + 0.35f;
        car.playerDriving = false;

        // Sai pelo lado livre, com chão de verdade embaixo (não dentro de
        // parede nem flutuando/caindo de altura errada).
        Transform ct = car.transform;
        Vector3[] candidates =
        {
            ct.position - ct.right * 2.3f,
            ct.position + ct.right * 2.3f,
            ct.position - ct.forward * 3.6f,
            ct.position + ct.forward * 3.6f
        };
        Vector3 exitPos = candidates[0];
        foreach (var cand in candidates)
        {
            if (!Physics.CheckSphere(cand + Vector3.up * 1.0f, 0.35f, ~0,
                    QueryTriggerInteraction.Ignore))
            { exitPos = cand; break; }
        }
        if (Physics.Raycast(exitPos + Vector3.up * 3f, Vector3.down, out var hit, 8f,
                ~0, QueryTriggerInteraction.Ignore))
            exitPos.y = hit.point.y + 1.06f;
        else
            exitPos.y = ct.position.y + 0.4f;
        player.transform.position = exitPos;
        Vector3 face = ct.position - exitPos; face.y = 0f;
        if (face.sqrMagnitude > 0.01f)
            player.transform.rotation = Quaternion.LookRotation(face.normalized);
        player.gameObject.SetActive(true);
        player.controlEnabled = true;

        if (rig)
        {
            rig.target = player.transform;
            rig.distance = prevRigDistance > 0.5f ? prevRigDistance : 4.2f;
        }
        if (hud) hud.inCar = false;
        var g = FrontierGame.I;
        if (g && g.player == ct)
            g.player = prevFocus && prevFocus != ct ? prevFocus : player.transform;
    }
}
