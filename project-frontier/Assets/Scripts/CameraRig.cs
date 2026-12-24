using UnityEngine;

// ============================================================================
// PROJECT FRONTIER — CÂMERA terceira pessoa cinematográfica (RDR2/GTA V)
// ----------------------------------------------------------------------------
//   * Sobre o ombro direito; mirando aproxima, fecha no ombro, reduz a
//     sensibilidade (mira estável) e fecha o FOV. Correndo/dirigindo o FOV
//     abre com a velocidade. Este rig é o ÚNICO dono do FOV da câmera
//     principal (o combate só informa aimBlend/recuo — sem briga de FOV).
//   * Suavização exponencial independente de FPS: entrada (yaw/pitch com
//     inércia curta), posição e distância de colisão (entra rápido p/ não
//     atravessar parede, sai devagar p/ não "pular" ao desencostar).
//   * Colisão por SphereCast ignorando triggers (marcadores de missão não
//     puxam a câmera) e o próprio alvo (jogador/carro não colapsam a câmera
//     p/ 0,4 m como na versão anterior). Piso mínimo acima do chão.
//   * Carro: ombro centra, câmera sobe, auto-alinha atrás em velocidade,
//     FOV abre. Troca de alvo (entrar/sair) não varre a cidade: reposiciona
//     com blend rápido atrás do novo alvo.
//   * Detalhes: look-ahead pela velocidade, roll sutil em curva/strafe,
//     mergulho de aterrissagem, recuo de tiro com recuperação (AddRecoil),
//     auto-alinhamento gentil correndo p/ frente sem mexer no olhar.
// APIs preservadas: target/offset/distance/sensitivity/smooth/collisionMask
// (EnterExitCar/FrontierVehicles mudam target+distance; FrontierControls
// ajusta sensitivity). TouchInput.LookDelta continua a entrada de toque.
// ============================================================================
public class CameraRig : MonoBehaviour
{
    public Transform target;
    // Ombro direito a partir da RAIZ do jogador (raiz já fica ~0,95 m acima
    // dos pés): 0,78 = altura da cabeça. Cenas antigas serializaram 1,65
    // (âncora a 2,6 m do chão, câmera "drone") — Awake converte o legado.
    public Vector3 offset = new Vector3(0.55f, 0.78f, 0f);
    public float distance = 4.2f;
    public float sensitivity = 2.4f;
    public float smooth = 14f;
    public LayerMask collisionMask = ~0;

    // Combate informa; rig aplica (distância/FOV/sensibilidade de mira).
    public float aimBlend { get; private set; }
    public void SetAimBlend(float v) => aimBlend = Mathf.Clamp01(v);

    float yaw, pitch = 12f;          // alvo da entrada
    float yawS, pitchS;              // suavizados (o que a câmera usa)
    float recoilPitch, recoilYaw;    // recuo transitório com recuperação
    float collisionDist = -1f;       // distância pós-colisão suavizada
    float fovBase = 58f;
    bool fovCaptured;
    Camera cam;
    Transform lastTarget, playerCheckedFor;
    PlayerController targetPlayer;
    Vector3 prevTargetPos, targetVel;
    float targetSpeed, lookIdleT, switchBlend = 1f;
    readonly RaycastHit[] hitBuf = new RaycastHit[10];

    void Awake()
    {
        if (offset.y > 1.2f) offset.y -= 0.87f; // legado serializado (1,65)
        cam = GetComponentInChildren<Camera>();
        if (target) { yaw = yawS = target.eulerAngles.y; lastTarget = target; }
        prevTargetPos = target ? target.position : transform.position;
    }

    // Recuo de tiro: empurra a mira p/ cima/lado e recupera sozinho.
    public void AddRecoil(float pitchDeg, float yawDeg)
    {
        recoilPitch = Mathf.Clamp(recoilPitch + pitchDeg, 0f, 4.5f);
        recoilYaw = Mathf.Clamp(recoilYaw + yawDeg, -2.5f, 2.5f);
    }

    void LateUpdate()
    {
        if (!target) return;
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        if (dt <= 0f) return;
        if (cam == null) cam = GetComponentInChildren<Camera>();
        if (cam != null && !fovCaptured)
        { fovBase = cam.fieldOfView; fovCaptured = true; }

        // Troca de alvo (entrar/sair do carro): alinha atrás sem varrer o mapa.
        if (target != lastTarget)
        {
            lastTarget = target;
            playerCheckedFor = target;
            targetPlayer = target.GetComponent<PlayerController>();
            yaw = target.eulerAngles.y;
            pitch = Mathf.Clamp(pitch, 6f, 20f);
            switchBlend = 0f;
            collisionDist = -1f;
            prevTargetPos = target.position;
            targetVel = Vector3.zero;
        }
        else if (playerCheckedFor != target)
        {
            playerCheckedFor = target;
            targetPlayer = target.GetComponent<PlayerController>();
        }
        bool inCar = targetPlayer == null;
        switchBlend = Mathf.Min(1f, switchBlend + dt * 2.6f);

        // Velocidade do alvo (look-ahead, FOV, auto-alinhamento).
        Vector3 rawVel = (target.position - prevTargetPos) / dt;
        prevTargetPos = target.position;
        if (rawVel.magnitude > 60f) rawVel = Vector3.zero; // teleporte/respawn
        targetVel = Vector3.Lerp(targetVel, rawVel,
            1f - Mathf.Exp(-6f * dt));
        targetSpeed = Mathf.Lerp(targetSpeed,
            new Vector2(rawVel.x, rawVel.z).magnitude,
            1f - Mathf.Exp(-5f * dt));

        // ---- entrada de olhar ----------------------------------------------
        float sens = sensitivity * Mathf.Lerp(1f, 0.52f, aimBlend);
        Vector2 look = Vector2.zero;
        if (Input.GetMouseButton(1) || Input.GetMouseButton(0))
            look += new Vector2(Input.GetAxis("Mouse X"),
                                Input.GetAxis("Mouse Y")) * sens;
        look += TouchInput.LookDelta * sens * 0.6f;
        if (look.sqrMagnitude > 0.0001f) lookIdleT = 0f;
        else lookIdleT += dt;
        yaw += look.x;
        pitch -= look.y;

        // Auto-alinhamento: carro em velocidade e corrida p/ frente, só
        // quando o jogador não está mexendo no olhar (nunca rouba a mira).
        if (lookIdleT > 1.1f && aimBlend < 0.2f)
        {
            float alignRate = 0f;
            if (inCar && targetSpeed > 5f) alignRate = 0.85f;
            else if (!inCar && targetPlayer != null
                     && targetPlayer.HorizontalSpeed > 3.6f
                     && targetPlayer.MoveDirection.sqrMagnitude > 0.1f)
            {
                Vector3 camF = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                if (Vector3.Dot(camF, targetPlayer.MoveDirection) > 0.72f)
                    alignRate = 0.38f;
            }
            if (alignRate > 0f)
            {
                float heading = Mathf.Atan2(targetVel.x, targetVel.z)
                    * Mathf.Rad2Deg;
                if (targetVel.sqrMagnitude > 1f)
                    yaw = Mathf.LerpAngle(yaw, heading,
                        1f - Mathf.Exp(-alignRate * dt));
            }
        }

        pitch = Mathf.Clamp(pitch, -34f, 58f);
        float lookLambda = Mathf.Lerp(17f, 26f, aimBlend);
        float lk = 1f - Mathf.Exp(-lookLambda * dt);
        yawS = Mathf.LerpAngle(yawS, yaw, lk);
        pitchS = Mathf.Lerp(pitchS, pitch, lk);
        recoilPitch = Damp(recoilPitch, 0f, 7.5f, dt);
        recoilYaw = Damp(recoilYaw, 0f, 7.5f, dt);

        // ---- âncora e distância desejada -------------------------------------
        float crouch = targetPlayer ? targetPlayer.CrouchBlend : 0f;
        float swim = targetPlayer ? targetPlayer.SwimBlend : 0f;
        Vector3 off = offset;
        if (inCar) off = new Vector3(0f, 2.05f, 0f);
        else
        {
            off.x = Mathf.Lerp(offset.x, offset.x + 0.14f, aimBlend);
            off.y = offset.y - crouch * 0.48f + swim * 0.62f
                - aimBlend * 0.06f;
        }
        Quaternion yawRot = Quaternion.Euler(0f, yawS + recoilYaw, 0f);
        Vector3 anchor = target.position + yawRot * off;
        // Look-ahead curto na direção do movimento (some mirando).
        Vector3 ahead = targetVel * (0.055f * (1f - aimBlend));
        ahead.y = 0f;
        if (ahead.magnitude > 0.55f) ahead = ahead.normalized * 0.55f;
        anchor += ahead;

        float wantDist = distance * (inCar ? 1f
            : Mathf.Lerp(1f, 0.60f, aimBlend)
              * Mathf.Lerp(1f, 0.82f, crouch));
        Quaternion rot = Quaternion.Euler(pitchS - recoilPitch,
                                          yawS + recoilYaw, 0f);
        Vector3 back = rot * Vector3.back;

        // ---- colisão ----------------------------------------------------------
        float allowed = wantDist;
        Vector3 castOrigin = anchor + back * 0.12f;
        int n = Physics.SphereCastNonAlloc(castOrigin, 0.24f, back, hitBuf,
            wantDist, collisionMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var h = hitBuf[i];
            if (h.transform == target || h.transform.IsChildOf(target))
                continue;
            allowed = Mathf.Min(allowed,
                Mathf.Max(h.distance + 0.02f, 0.45f));
        }
        if (collisionDist < 0f) collisionDist = allowed;
        // Entra rápido (não atravessa), sai devagar (não salta).
        float distLambda = allowed < collisionDist ? 34f : 4.5f;
        collisionDist = Damp(collisionDist, allowed, distLambda, dt);
        float dist = Mathf.Min(collisionDist, wantDist);

        Vector3 desired = anchor + back * dist;
        // Nunca embaixo do chão do alvo (praia/rio ~0; morro sobe junto).
        float floorY = target.position.y - (inCar ? 0.4f : 1.25f) + 0.28f;
        if (swim > 0.5f) // camera nao mergulha junto
            floorY = Mathf.Max(floorY, target.position.y - 0.30f);
        if (desired.y < floorY) desired.y = floorY;

        // ---- posição/rotação finais -------------------------------------------
        float posLambda = smooth * Mathf.Lerp(0.85f, 1.7f, aimBlend)
            * Mathf.Lerp(2.6f, 1f, switchBlend);
        if (Vector3.Distance(transform.position, desired) > 26f)
            transform.position = desired; // teleporte: sem voo pelo mapa
        else
            transform.position = Vector3.Lerp(transform.position, desired,
                1f - Mathf.Exp(-posLambda * dt));

        float roll = 0f;
        if (!inCar && targetPlayer != null)
        {
            // Roll sutil de strafe/aterrizagem; zero mirando (estabilidade).
            Vector3 right = yawRot * Vector3.right;
            float strafe = Vector3.Dot(targetVel, right);
            roll = Mathf.Clamp(strafe * 0.55f, -2.2f, 2.2f)
                * (1f - aimBlend);
        }
        float landDip = targetPlayer ? targetPlayer.LandImpact * 1.6f : 0f;
        transform.rotation = Quaternion.Euler(
            pitchS - recoilPitch + landDip, yawS + recoilYaw, roll);

        // ---- FOV (dono único) ---------------------------------------------------
        if (cam != null)
        {
            float speedFov = inCar
                ? Mathf.Clamp((targetSpeed - 9f) * 0.38f, 0f, 9f)
                : Mathf.Clamp((targetSpeed - 3.4f) * 1.5f, 0f, 5.5f);
            float wantFov = fovBase + speedFov * (1f - aimBlend)
                - 11f * aimBlend - swim * 2f;
            cam.fieldOfView = Damp(cam.fieldOfView, wantFov, 6f, dt);
        }
    }

    static float Damp(float cur, float target, float lambda, float dt)
        => Mathf.Lerp(cur, target, 1f - Mathf.Exp(-lambda * dt));
}
