using UnityEngine;

// ============================================================================
// PROJECT FRONTIER — PERSONAGEM (terceira pessoa, escala real 1,8 m)
// ----------------------------------------------------------------------------
// Movimento estilo RDR2/GTA V, tudo por código e sem alocação por frame:
//   * Aceleração/frenagem exponenciais (independentes do FPS), velocidade
//     analógica de verdade (joystick meio = andar devagar), corrida só com
//     Shift/CORRER ou joystick no talo — sem salto brusco andar->correr.
//   * Giro com taxa máxima (curva mais larga correndo, fecha andando),
//     mirando encara a câmera. Pulo com coyote + buffer + altura variável,
//     gravidade maior caindo, "grude" no chão p/ descer degrau sem quicar.
//   * AGACHAR: C ou Ctrl (alterna), botão B do gamepad, botão AGACHAR do
//     HUD de combate (TouchInput não tem campo p/ isso). Cápsula baixa,
//     passo curto e silencioso; só levanta se houver teto livre.
//   * VAULT: pulo (ou corrida contra o obstáculo) sobre muretas/caixas/
//     cercas de 0,35–1,18 m com arco suave; degraus até ~0,38 m sobem
//     sozinhos pelo stepOffset. Parede alta continua parede.
//   * NADAR: mar (z < -74), centro do rio/lago/poço da cachoeira (geometria
//     do FrontierWorld/Bootstrap): flutua na superfície, braçada lenta,
//     Shift = crawl rápido, PULO perto da margem sai da água. Nas bordas
//     é vau (anda devagar). Cápsula encolhe p/ não brigar com o fundo.
//   * Estado público p/ câmera/animação/combate: IsCrouching/IsSwimming/
//     IsVaulting/IsGrounded, blends, velocidade, impacto de aterrissagem.
// APIs preservadas: walkSpeed/runSpeed/acceleration/turnSpeed/jumpHeight/
// cameraRig/controlEnabled + TouchInput (Move/RunHeld/JumpPressed).
// ============================================================================
[RequireComponent(typeof(CharacterController))]
public class PlayerController : MonoBehaviour
{
    public float walkSpeed = 2.2f;
    public float runSpeed = 6.5f;
    public float acceleration = 10f;   // lambda de aceleração (1/s)
    public float turnSpeed = 12f;      // ~x30 = graus/s de giro andando
    public float jumpHeight = 1.1f;
    public Transform cameraRig;
    public bool controlEnabled = true;

    public float crouchSpeed = 1.35f;
    public float swimSpeed = 1.7f;
    public float swimRunSpeed = 2.5f;

    // Estado p/ outros sistemas (somente leitura de fora).
    public bool IsCrouching { get; private set; }
    public bool IsSwimming { get; private set; }
    public bool IsVaulting { get; private set; }
    public bool IsGrounded { get; private set; }
    public float CrouchBlend { get; private set; }
    public float SwimBlend { get; private set; }
    public float VaultProgress { get; private set; } // 0..1 durante o vault
    public float HorizontalSpeed { get; private set; }
    public float LandImpact { get; private set; }    // 0..1, decai sozinho
    public Vector3 Velocity => velocity;
    public Vector3 MoveDirection { get; private set; }
    // Combate escreve aqui (0 quadril .. 1 mirando): trava corrida e giro.
    public float aimBlend;

    CharacterController cc;
    Vector3 velocity;
    float coyote, jumpBuffer, vaultProbeCd, swimBobPhase, jumpHeldUntil;
    float standHeight, standCenterY, feetRelY;
    bool wasGrounded, jumpHeld;
    Vector3 vaultFrom, vaultTo;
    float vaultT, vaultDur;
    readonly RaycastHit[] hitBuf = new RaycastHit[12];
    readonly Collider[] overlapBuf = new Collider[12];
    Vector3 prevPos;
    bool prevPosInit;

    const float CrouchHeight = 1.15f;
    const float SwimHeight = 0.55f;

    void Awake()
    {
        cc = GetComponent<CharacterController>();
        standHeight = cc.height;
        standCenterY = cc.center.y;
        feetRelY = standCenterY - standHeight * 0.5f;
        // Degrau/curb sobe sem pular; parede continua bloqueando.
        cc.stepOffset = Mathf.Max(cc.stepOffset, 0.38f);
        cc.slopeLimit = Mathf.Max(cc.slopeLimit, 50f);
        cc.skinWidth = Mathf.Clamp(cc.skinWidth, 0.04f, 0.1f);
        cc.minMoveDistance = 0f;
    }

    public void ToggleCrouch()
    {
        if (IsSwimming || IsVaulting) return;
        if (IsCrouching) TryStand();
        else IsCrouching = true;
    }

    // Empurrão externo (soco, explosão, empurrão de NPC): soma à velocidade.
    public void AddImpulse(Vector3 impulse)
    {
        velocity.x += impulse.x;
        velocity.z += impulse.z;
        if (impulse.y > 0f) velocity.y = Mathf.Max(velocity.y, impulse.y);
    }

    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        if (dt <= 0f) return;

        // Pulo nunca fica "guardado" p/ disparar ao reativar o controle.
        bool jumpPressed = Input.GetButtonDown("Jump") || TouchInput.JumpPressed;
        TouchInput.JumpPressed = false;
        // Toque não informa "segurar": pulo touch conta como segurado 0,28 s
        // (altura cheia); no teclado, soltar cedo encurta o pulo.
        if (jumpPressed) jumpHeldUntil = Time.time + 0.28f;
        jumpHeld = Input.GetButton("Jump") || Time.time < jumpHeldUntil;

        LandImpact = Mathf.MoveTowards(LandImpact, 0f, 3.2f * dt);
        if (!prevPosInit) { prevPos = transform.position; prevPosInit = true; }
        else if (Vector3.Distance(transform.position, prevPos) > 20f
                 && !IsVaulting)
        {
            // Respawn/teleporte: nao acorda nadando/agachado no spawn.
            IsSwimming = false; IsCrouching = false;
            SwimBlend = CrouchBlend = 0f;
            velocity = Vector3.zero;
            ApplyCapsule();
        }
        prevPos = transform.position;

        if (!controlEnabled)
        {
            // Menu/morte/carro: freia e zera estado transitório (sem cair
            // pelo mundo nem retomar com velocidade fantasma).
            velocity = Vector3.zero;
            HorizontalSpeed = 0f;
            jumpBuffer = 0f;
            if (IsVaulting) EndVault(true);
            return;
        }

        if (IsVaulting) { UpdateVault(dt); return; }

        // ---- entrada ------------------------------------------------------
        Vector2 raw = new Vector2(
            Input.GetAxisRaw("Horizontal") + TouchInput.Move.x,
            Input.GetAxisRaw("Vertical") + TouchInput.Move.y);
        float mag = raw.magnitude;
        // Zona morta radial com reescala: analógico proporcional de verdade.
        float analog = mag <= 0.12f ? 0f
            : Mathf.Clamp01((mag - 0.12f) / 0.88f);
        Vector2 input = mag > 0.001f ? raw / mag * analog : Vector2.zero;

        bool runKey = Input.GetKey(KeyCode.LeftShift)
            || Input.GetKey(KeyCode.RightShift) || TouchInput.RunHeld;
        bool run = (runKey || TouchInput.Move.magnitude > 0.92f)
            && aimBlend < 0.35f;

        if (Input.GetKeyDown(KeyCode.C)
            || Input.GetKeyDown(KeyCode.LeftControl)
            || Input.GetKeyDown(KeyCode.RightControl)
            || Input.GetKeyDown(KeyCode.JoystickButton1))
            ToggleCrouch();

        // Direção relativa à câmera (só yaw: olhar p/ baixo não empurra).
        Vector3 camF = cameraRig ? cameraRig.forward : transform.forward;
        Vector3 camR = cameraRig ? cameraRig.right : transform.right;
        camF.y = 0f; camR.y = 0f;
        if (camF.sqrMagnitude < 0.001f) camF = transform.forward;
        camF.Normalize();
        camR = Vector3.Cross(Vector3.up, camF);
        Vector3 moveDir = camF * input.y + camR * input.x;
        float moveMag = moveDir.magnitude;
        if (moveMag > 0.001f) MoveDirection = moveDir / moveMag;

        // ---- água ----------------------------------------------------------
        float waterY;
        bool inWater = WaterAt(transform.position, out waterY);
        bool deepWater = inWater && DeepWaterAt(transform.position);
        if (deepWater && !IsSwimming && velocity.y < 2.5f)
        {
            IsSwimming = true;
            IsCrouching = false;
            velocity.y = Mathf.Max(velocity.y, -1.2f); // amortece a queda
        }
        else if (IsSwimming && !inWater)
        {
            IsSwimming = false;
            velocity.y = Mathf.Max(velocity.y, 0.8f); // ajuda a subir na margem
        }
        SwimBlend = Damp(SwimBlend, IsSwimming ? 1f : 0f, 3.2f, dt);
        CrouchBlend = Damp(CrouchBlend, IsCrouching ? 1f : 0f, 9f, dt);
        ApplyCapsule();

        // ---- velocidade horizontal alvo ------------------------------------
        float topSpeed;
        if (IsSwimming) topSpeed = runKey ? swimRunSpeed : swimSpeed;
        else if (IsCrouching) topSpeed = crouchSpeed;
        else if (inWater) topSpeed = walkSpeed * 0.55f; // vau na borda
        else if (aimBlend > 0.35f) topSpeed = walkSpeed * 0.82f;
        else topSpeed = run ? Mathf.Lerp(walkSpeed, runSpeed,
                                Mathf.SmoothStep(0.45f, 1f, analog))
                            : walkSpeed;
        Vector3 target = moveDir * topSpeed; // moveDir já carrega o analógico

        bool grounded = cc.isGrounded;
        IsGrounded = grounded;
        if (grounded && !wasGrounded && velocity.y < -3.2f)
            LandImpact = Mathf.Clamp01((-velocity.y - 3.2f) / 7f);
        wasGrounded = grounded;

        float lambda;
        if (IsSwimming) lambda = 2.6f;
        else if (!grounded) lambda = 1.7f;                    // controle no ar
        else if (moveMag < 0.05f) lambda = acceleration * 1.55f; // freada firme
        else
        {
            // Reversão de direção freia mais rápido que acelerar (peso).
            float dot = HorizontalSpeed > 0.4f
                ? Vector3.Dot(new Vector3(velocity.x, 0f, velocity.z).normalized,
                              MoveDirection)
                : 1f;
            lambda = acceleration * (dot < 0f ? 1.35f : 1f);
        }
        float k = 1f - Mathf.Exp(-lambda * dt);
        velocity.x += (target.x - velocity.x) * k;
        velocity.z += (target.z - velocity.z) * k;
        HorizontalSpeed = Mathf.Sqrt(velocity.x * velocity.x
                                   + velocity.z * velocity.z);

        // ---- giro ------------------------------------------------------------
        if (aimBlend > 0.35f && !IsSwimming)
        {
            // Mirando: corpo encara a câmera (combate também ajuda).
            RotateTowards(camF, turnSpeed * 42f, dt);
        }
        else if (moveMag > 0.08f)
        {
            float speedNorm = Mathf.Clamp01(HorizontalSpeed / runSpeed);
            float rate = turnSpeed * 30f
                * Mathf.Lerp(1.15f, 0.62f, speedNorm)   // correndo: curva larga
                * (IsSwimming ? 0.45f : 1f)
                * (IsCrouching ? 0.8f : 1f);
            RotateTowards(MoveDirection, rate, dt);
        }

        // ---- vertical: pulo / gravidade / flutuação -------------------------
        if (jumpPressed) jumpBuffer = 0.12f;
        else jumpBuffer -= dt;
        if (grounded) coyote = 0.12f;
        else coyote -= dt;
        vaultProbeCd -= dt;

        if (IsSwimming)
        {
            // Flutua com a cabeça fora: raiz ~0,38 m acima da superfície,
            // balanço de onda; PULO tenta sair p/ a margem à frente.
            swimBobPhase += dt * (1.6f + HorizontalSpeed * 1.1f);
            float floatY = waterY + 0.38f + Mathf.Sin(swimBobPhase) * 0.045f;
            velocity.y = (floatY - transform.position.y) * 4.5f;
            velocity.y = Mathf.Clamp(velocity.y, -2.2f, 2.2f);
            if (jumpBuffer > 0f && TryExitWater(moveMag > 0.1f
                    ? MoveDirection : transform.forward))
                jumpBuffer = 0f;
        }
        else
        {
            if (grounded && velocity.y < 0f) velocity.y = -3.2f; // grude/degrau
            if (jumpBuffer > 0f && coyote > 0f)
            {
                jumpBuffer = 0f;
                coyote = 0f;
                // Pulo contra mureta vira vault; agachado levanta em vez de pular.
                if (IsCrouching) TryStand();
                else if (!TryVault(moveMag > 0.1f ? MoveDirection
                                                  : transform.forward))
                    velocity.y = Mathf.Sqrt(jumpHeight * -2f * Physics.gravity.y);
            }
            else if (grounded && run && HorizontalSpeed > 3.4f
                     && vaultProbeCd <= 0f && BlockedAhead())
            {
                // Correndo contra obstáculo baixo: vault automático (GTA).
                vaultProbeCd = 0.22f;
                TryVault(MoveDirection);
            }
            float g = Physics.gravity.y;
            if (velocity.y < 0f) g *= 1.55f;          // queda com peso
            else if (!jumpHeld && velocity.y > 1.2f) g *= 2.1f; // pulo curto
            velocity.y = Mathf.Max(velocity.y + g * dt, -23f);
        }

        if (IsVaulting) return; // vault assumiu o transform neste frame
        Vector3 before = transform.position;
        cc.Move(velocity * dt);
        // Parede: não acumula velocidade dentro dela (desliza, sem tremer).
        if (!IsSwimming && dt > 0f)
        {
            Vector3 actual = (transform.position - before) / dt;
            if ((cc.collisionFlags & CollisionFlags.Sides) != 0)
            {
                if (Mathf.Abs(actual.x) < Mathf.Abs(velocity.x) * 0.35f)
                    velocity.x = actual.x;
                if (Mathf.Abs(actual.z) < Mathf.Abs(velocity.z) * 0.35f)
                    velocity.z = actual.z;
            }
        }
    }

    void RotateTowards(Vector3 dir, float degPerSec, float dt)
    {
        if (dir.sqrMagnitude < 0.001f) return;
        Quaternion look = Quaternion.LookRotation(dir);
        transform.rotation = Quaternion.RotateTowards(
            transform.rotation, look, degPerSec * dt);
    }

    static float Damp(float cur, float target, float lambda, float dt)
        => Mathf.Lerp(cur, target, 1f - Mathf.Exp(-lambda * dt));

    // Cápsula acompanha agachar/nadar mantendo os pés no mesmo lugar.
    void ApplyCapsule()
    {
        float h = Mathf.Lerp(
            Mathf.Lerp(standHeight, CrouchHeight, CrouchBlend),
            SwimHeight, SwimBlend);
        float centerY = Mathf.Lerp(feetRelY + h * 0.5f, 0.12f, SwimBlend);
        if (Mathf.Abs(cc.height - h) > 0.001f) cc.height = h;
        var c = cc.center;
        if (Mathf.Abs(c.y - centerY) > 0.001f)
        { c.y = centerY; cc.center = c; }
    }

    void TryStand()
    {
        // Só levanta com teto livre (ignora triggers: marcadores/hitboxes).
        float feetY = transform.position.y + feetRelY;
        float r = Mathf.Max(cc.radius - 0.03f, 0.1f);
        Vector3 p1 = new Vector3(transform.position.x, feetY + r + 0.03f,
                                 transform.position.z);
        Vector3 p2 = new Vector3(transform.position.x,
                                 feetY + standHeight - r - 0.02f,
                                 transform.position.z);
        if (!CapsuleBlocked(p1, p2, r)) IsCrouching = false;
    }

    // ---- vault ---------------------------------------------------------------
    bool BlockedAhead()
    {
        // Velocidade real bem menor que a comandada = encostou em algo.
        return HorizontalSpeed > 3.4f
            && (cc.collisionFlags & CollisionFlags.Sides) != 0;
    }

    bool TryVault(Vector3 dir)
    {
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.01f) return false;
        dir.Normalize();
        float feetY = transform.position.y + feetRelY;
        Vector3 origin = transform.position + dir * (cc.radius + 0.06f);
        origin.y = feetY + 0.55f;
        if (!RayWorld(origin, dir, 0.85f, out RaycastHit wall)) return false;
        // Topo do obstáculo logo atrás da face atingida.
        Vector3 topProbe = wall.point + dir * 0.28f;
        topProbe.y = feetY + 1.75f;
        if (!RayWorld(topProbe, Vector3.down, 1.85f, out RaycastHit top))
            return false;
        float topH = top.point.y - feetY;
        if (topH < 0.34f || topH > 1.18f) return false;
        // Aterrissagem do outro lado, sem cair em buraco fundo.
        Vector3 landProbe = wall.point + dir * 0.95f;
        landProbe.y = feetY + 1.75f;
        if (!RayWorld(landProbe, Vector3.down, 3.4f, out RaycastHit land))
            return false;
        if (land.point.y < feetY - 1.7f) return false;
        Vector3 landFeet = new Vector3(landProbe.x, land.point.y, landProbe.z);
        float r = Mathf.Max(cc.radius - 0.04f, 0.1f);
        if (CapsuleBlocked(landFeet + Vector3.up * (r + 0.04f),
                landFeet + Vector3.up * (standHeight - r), r))
        {
            // Obstaculo largo (caixa/plataforma): pousa em cima dele.
            landFeet = new Vector3(topProbe.x, top.point.y, topProbe.z);
            if (CapsuleBlocked(landFeet + Vector3.up * (r + 0.04f),
                    landFeet + Vector3.up * (standHeight - r), r))
                return false;
        }

        vaultFrom = transform.position;
        vaultTo = landFeet - Vector3.up * feetRelY;
        vaultDur = Mathf.Clamp(0.34f + topH * 0.10f, 0.36f, 0.46f);
        vaultT = 0f;
        IsVaulting = true;
        VaultProgress = 0f;
        cc.enabled = false;
        velocity = dir * Mathf.Max(HorizontalSpeed * 0.55f, 1.6f);
        velocity.y = 0f;
        RotateTowards(dir, 720f, 1f);
        return true;
    }

    void UpdateVault(float dt)
    {
        vaultT += dt / vaultDur;
        VaultProgress = Mathf.Clamp01(vaultT);
        float e = VaultProgress * VaultProgress * (3f - 2f * VaultProgress);
        Vector3 pos = Vector3.Lerp(vaultFrom, vaultTo, e);
        // Arco: sobe por cima do topo e desce do outro lado.
        pos.y += Mathf.Sin(VaultProgress * Mathf.PI) * 0.34f;
        transform.position = pos;
        HorizontalSpeed = Vector3.Distance(vaultFrom, vaultTo) / vaultDur;
        if (vaultT >= 1f) EndVault(false);
    }

    void EndVault(bool cancel)
    {
        IsVaulting = false;
        VaultProgress = 0f;
        if (cc && !cc.enabled) cc.enabled = true;
        if (cancel) velocity = Vector3.zero;
        else velocity.y = -1.5f;
    }

    bool TryExitWater(Vector3 dir)
    {
        // Sair da água: só se houver margem baixa à frente (senão, braçada).
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.01f) dir = transform.forward;
        dir.Normalize();
        Vector3 probe = transform.position + dir * 1.15f;
        probe.y = transform.position.y + 1.5f;
        if (!RayWorld(probe, Vector3.down, 2.6f, out RaycastHit hit))
            return false;
        if (hit.point.y < transform.position.y - 0.55f) return false;
        IsSwimming = false;
        SwimBlend = Mathf.Min(SwimBlend, 0.35f);
        ApplyCapsule();
        velocity = dir * 2.4f + Vector3.up * 3.4f;
        return true;
    }

    bool CapsuleBlocked(Vector3 p1, Vector3 p2, float r)
    {
        int n = Physics.OverlapCapsuleNonAlloc(p1, p2, r, overlapBuf, ~0,
            QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var t = overlapBuf[i].transform;
            if (t != transform && !t.IsChildOf(transform)) return true;
        }
        return false;
    }

    // Raycast ignorando triggers e o próprio corpo/filhos (arma inclusa).
    bool RayWorld(Vector3 origin, Vector3 dir, float dist, out RaycastHit best)
    {
        best = default;
        int n = Physics.RaycastNonAlloc(origin, dir, hitBuf, dist, ~0,
            QueryTriggerInteraction.Ignore);
        float bestDist = float.MaxValue;
        bool found = false;
        for (int i = 0; i < n; i++)
        {
            var h = hitBuf[i];
            if (h.distance >= bestDist) continue;
            if (h.transform == transform || h.transform.IsChildOf(transform))
                continue;
            best = h; bestDist = h.distance; found = true;
        }
        return found;
    }

    // ---- água do mapa (Bootstrap: Sea topo -0,10; FrontierWorld: rio/lago
    //      superfície 0,17). Analítico = zero custo, sem depender de colliders.
    static bool WaterAt(Vector3 p, out float surfaceY)
    {
        surfaceY = -0.10f;
        if (p.z < -73f && Mathf.Abs(p.x) < 300f) return true;      // mar
        surfaceY = 0.17f;
        float riverZ = 261f + 6f * Mathf.Sin(p.x * 0.02f + 0.7f);
        if (Mathf.Abs(p.x) < 185f && Mathf.Abs(p.z - riverZ) < 5.5f)
            return true;                                            // rio
        float lx = (p.x + 95f) / 40f, lz = (p.z - 270f) / 17f;
        if (lx * lx + lz * lz < 1f) return true;                    // lago
        float px = (p.x - 80f) / 9f, pz = (p.z - 286f) / 8f;
        if (px * px + pz * pz < 1f) return true;                    // poço
        if (Mathf.Abs(p.x - 80f) < 2.5f && p.z > 262f && p.z < 288f)
            return true;                                            // córrego
        return false;
    }

    // Fundo o bastante p/ nadar (borda = vau andando devagar).
    static bool DeepWaterAt(Vector3 p)
    {
        if (p.z < -76f && Mathf.Abs(p.x) < 300f) return true;       // mar
        float riverZ = 261f + 6f * Mathf.Sin(p.x * 0.02f + 0.7f);
        if (Mathf.Abs(p.x) < 182f && Mathf.Abs(p.z - riverZ) < 4.1f)
            return true;
        float lx = (p.x + 95f) / 40f, lz = (p.z - 270f) / 17f;
        if (lx * lx + lz * lz < 0.62f) return true;
        float px = (p.x - 80f) / 9f, pz = (p.z - 286f) / 8f;
        if (px * px + pz * pz < 0.55f) return true;
        return false;
    }
}
