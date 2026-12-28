using UnityEngine;

// Carro com física estilo GTA V/FiveM: WheelColliders com curva de torque
// (sem velocidade infinita), freio com viés dianteiro e anti-travamento
// simples, ré limitada, direção progressiva com Ackermann e retorno rápido,
// freio de mão de verdade (teclado Espaço, toque e gamepad via
// TouchInput.Handbrake) com perda de aderência traseira p/ drift, barras
// anti-rolagem, downforce, arrasto aerodinâmico, assistência de aderência
// lateral (recuperável no contra-esterço) e endireitamento se capotar parado.
//
// API pública preservada: fl/fr/rl/rr, meshes, motorTorque, brakeTorque,
// maxSteer, playerDriving (Economy lê/escreve os três valores; eles seguem
// sendo o PICO de torque/freio/esterço — as curvas internas só modulam).
// Campos novos são aditivos e opcionais: frontDriveShare (0 = tração
// traseira, 1 = dianteira), brakeEfficiency e steeringPull (dano).
[RequireComponent(typeof(Rigidbody))]
public class CarController : MonoBehaviour
{
    public WheelCollider fl, fr, rl, rr;
    public Transform flMesh, frMesh, rlMesh, rrMesh;
    public float motorTorque = 2200f;
    public float brakeTorque = 3500f;
    public float maxSteer = 32f;
    public bool playerDriving;

    // Aditivos (não quebram quem só conhece os campos acima).
    [Range(0f, 1f)] public float frontDriveShare = 0.15f; // AWD leve no principal
    public float brakeEfficiency = 1f;  // dano reduz (FrontierVehicles)
    public float steeringPull;          // graus de puxada com dano grave

    // Leitura p/ HUD/velocímetro coerente (sinal = sentido do carro).
    public float ForwardSpeedKmh => rb ? Vector3.Dot(rb.linearVelocity, transform.forward) * 3.6f : 0f;
    public float SpeedKmh => rb ? rb.linearVelocity.magnitude * 3.6f : 0f;
    public bool IsReversing => ForwardSpeedKmh < -1.8f;
    public bool HandbrakeOn { get; private set; }

    Rigidbody rb;
    float steer;            // ângulo atual (graus, média do eixo)
    float throttleSmooth;   // pedal suavizado -1..1
    float steerSmooth;      // volante suavizado -1..1
    float upsideDownTime;
    bool wheelsReady;
    bool handbrakeApplied;  // fricção traseira já reduzida?
    bool rainStateKnown;
    bool lastRainState;
    float wheelbase = 2.9f, track = 1.65f, wheelRadius = 0.34f;
    float baseSideFront = 1.30f, baseSideRear = 1.12f, baseFwd = 1.20f;
    static bool substepsSet;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        // A cena traz massa 1 (placeholder) e a frota define a massa DEPOIS
        // de AddComponent: só impomos o padrão do carro principal se ninguém
        // definiu uma massa plausível. Idem centro de massa.
        if (rb.mass < 50f) rb.mass = 1400f;
        if (rb.centerOfMass.sqrMagnitude < 0.0001f)
            rb.centerOfMass = new Vector3(0f, -0.38f, 0.05f);
        if (rb.angularDamping < 0.30f) rb.angularDamping = 0.40f;
        if (rb.linearDamping < 0.005f) rb.linearDamping = 0.01f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rb.maxDepenetrationVelocity = 4f; // sem "estilingue" ao desentalar
        if (!substepsSet && fl)
        {
            substepsSet = true;
            // WheelCollider estável em velocidade sem custo relevante (5 carros).
            fl.ConfigureVehicleSubsteps(5f, 12, 15);
        }
    }

    // Rodas da frota são ligadas depois do Awake: inicializa na 1ª vez que
    // as quatro existem (geometria p/ Ackermann + fricção base).
    void EnsureWheels()
    {
        if (wheelsReady || !fl || !fr || !rl || !rr) return;
        wheelsReady = true;
        wheelbase = Mathf.Max(0.8f, Mathf.Abs(fl.transform.localPosition.z - rl.transform.localPosition.z));
        track = Mathf.Max(0.3f, Mathf.Abs(fl.transform.localPosition.x - fr.transform.localPosition.x));
        wheelRadius = Mathf.Max(0.15f, fl.radius);
        bool moto = rb.mass < 400f;
        baseSideFront = moto ? 1.55f : 1.30f;
        baseSideRear = moto ? 1.45f : 1.12f;
        ApplyFriction(fl, baseSideFront, baseFwd);
        ApplyFriction(fr, baseSideFront, baseFwd);
        ApplyFriction(rl, baseSideRear, baseFwd);
        ApplyFriction(rr, baseSideRear, baseFwd);
    }

    static void ApplyFriction(WheelCollider col, float sideStiffness, float fwdStiffness)
    {
        var side = col.sidewaysFriction;
        side.stiffness = sideStiffness;
        side.extremumSlip = 0.22f; side.extremumValue = 1.15f;
        side.asymptoteSlip = 0.55f; side.asymptoteValue = 0.85f; // perde grip, mas recuperável
        col.sidewaysFriction = side;
        var fwd = col.forwardFriction;
        fwd.stiffness = fwdStiffness;
        fwd.extremumSlip = 0.35f; fwd.extremumValue = 1.10f;
        fwd.asymptoteSlip = 0.80f; fwd.asymptoteValue = 0.80f;
        col.forwardFriction = fwd;
    }

    // Aderência dinâmica: a chuva reduz o grip sem alterar os valores-base.
    // Reaplica somente quando o clima ou o freio de mão muda.
    void UpdateSurfaceGrip()
    {
        bool raining = FrontierGame.I != null && FrontierGame.I.raining;
        if (rainStateKnown && raining == lastRainState && HandbrakeOn == handbrakeApplied)
            return;

        rainStateKnown = true;
        lastRainState = raining;
        handbrakeApplied = HandbrakeOn;

        float wetSide = raining ? 0.82f : 1f;
        float wetForward = raining ? 0.90f : 1f;
        float rearSide = HandbrakeOn ? 0.42f : 1f;
        float rearForward = HandbrakeOn ? 0.65f : 1f;

        ApplyFriction(fl, baseSideFront * wetSide, baseFwd * wetForward);
        ApplyFriction(fr, baseSideFront * wetSide, baseFwd * wetForward);
        ApplyFriction(rl, baseSideRear * wetSide * rearSide, baseFwd * wetForward * rearForward);
        ApplyFriction(rr, baseSideRear * wetSide * rearSide, baseFwd * wetForward * rearForward);
    }

    void FixedUpdate()
    {
        EnsureWheels();
        if (!wheelsReady) return;
        float dt = Time.fixedDeltaTime;
        Vector3 vel = rb.linearVelocity;
        float fwdSpeed = Vector3.Dot(vel, transform.forward);   // m/s, sinal importa
        float latSpeed = Vector3.Dot(vel, transform.right);
        float speed = vel.magnitude;
        float kmh = Mathf.Abs(fwdSpeed) * 3.6f;

        // ---------- entrada suavizada (touch digital não "bate" o volante) ----------
        float throttleIn = 0f, steerIn = 0f;
        HandbrakeOn = false;
        if (playerDriving)
        {
            throttleIn = Mathf.Clamp(Input.GetAxis("Vertical") + TouchInput.Throttle, -1f, 1f);
            steerIn = Mathf.Clamp(Input.GetAxis("Horizontal") + TouchInput.Steer, -1f, 1f);
            HandbrakeOn = Input.GetKey(KeyCode.Space) || TouchInput.Handbrake;
        }
        UpdateSurfaceGrip();
        // Pedal: ataque com peso, soltura rápida. Volante: entra mais devagar
        // em velocidade, volta rápido (contra-esterço utilizável).
        float pedalRate = Mathf.Abs(throttleIn) > Mathf.Abs(throttleSmooth) ? 3.2f : 7f;
        throttleSmooth = Mathf.MoveTowards(throttleSmooth, throttleIn, pedalRate * dt);
        float steerRate = Mathf.Abs(steerIn) > Mathf.Abs(steerSmooth)
            ? Mathf.Lerp(2.6f, 1.5f, Mathf.Clamp01(kmh / 120f)) : 4.2f;
        steerSmooth = Mathf.MoveTowards(steerSmooth, steerIn, steerRate * dt);
        // Curva exponencial leve: precisão no analógico, curso total no digital.
        float steerShaped = Mathf.Sign(steerSmooth) * Mathf.Pow(Mathf.Abs(steerSmooth), 1.30f);

        // ---------- direção: limite cai com a velocidade + Ackermann ----------
        float limit = maxSteer * (kmh < 45f
            ? Mathf.Lerp(1f, 0.58f, kmh / 45f)
            : Mathf.Lerp(0.58f, 0.20f, Mathf.Clamp01((kmh - 45f) / 115f)));
        limit = Mathf.Max(limit, 5f);
        steer = steerShaped * limit + (playerDriving ? steeringPull : 0f);
        ApplySteer(fl, fr, steer);

        // ---------- rodas no chão ----------
        bool gFL = fl.isGrounded, gFR = fr.isGrounded, gRL = rl.isGrounded, gRR = rr.isGrounded;
        int grounded = (gFL ? 1 : 0) + (gFR ? 1 : 0) + (gRL ? 1 : 0) + (gRR ? 1 : 0);
        bool driveGrounded = frontDriveShare > 0.6f ? (gFL || gFR) : (gRL || gRR);

        // ---------- motor / freio / ré (máquina de estados do pedal) ----------
        float motor = 0f;        // torque por roda (antes da divisão de tração)
        float brakeFront = 0f, brakeRear = 0f;
        float brakeScale = brakeTorque * Mathf.Clamp(brakeEfficiency, 0.35f, 1f);

        if (!playerDriving)
        {
            // Estacionado: segura em ladeira; se ainda rola (pulo do carro em
            // movimento), desacelera suave em vez de travar de uma vez.
            float hold = speed < 3f ? 0.60f : 0.16f;
            brakeFront = brakeScale * 0.55f * hold / 0.60f;
            brakeRear = brakeScale * 0.38f * hold / 0.60f;
        }
        else if (HandbrakeOn)
        {
            brakeRear = brakeScale * 1.15f; // trava a traseira; frente livre p/ girar
        }
        else if (throttleSmooth > 0.04f)
        {
            if (fwdSpeed < -1.2f)
                (brakeFront, brakeRear) = BrakeTorques(brakeScale, throttleSmooth); // freia a ré
            else
                motor = DriveTorque(throttleSmooth, fwdSpeed, driveGrounded);
        }
        else if (throttleSmooth < -0.04f)
        {
            if (fwdSpeed > 1.2f)
                (brakeFront, brakeRear) = BrakeTorques(brakeScale, -throttleSmooth); // freio de verdade
            else
                motor = DriveTorque(throttleSmooth, fwdSpeed, driveGrounded); // ré limitada
        }
        else
        {
            // Soltou o pedal: freio-motor leve rolando, segura parado.
            // (Antes: 40% de freio sempre — o carro nunca rolava livre.)
            if (speed > 0.6f) { brakeFront = brakeScale * 0.05f; brakeRear = brakeScale * 0.04f; }
            else { brakeFront = brakeScale * 0.30f; brakeRear = brakeScale * 0.22f; }
        }

        float share = Mathf.Clamp01(frontDriveShare);
        fl.motorTorque = fr.motorTorque = motor * share;
        rl.motorTorque = rr.motorTorque = motor * (1f - share);
        fl.brakeTorque = AbsBrake(fl, brakeFront, speed);
        fr.brakeTorque = AbsBrake(fr, brakeFront, speed);
        rl.brakeTorque = HandbrakeOn ? brakeRear : AbsBrake(rl, brakeRear, speed);
        rr.brakeTorque = HandbrakeOn ? brakeRear : AbsBrake(rr, brakeRear, speed);

        if (grounded > 0)
        {
            AntiRoll(fl, fr, gFL, gFR);
            AntiRoll(rl, rr, gRL, gRR);

            // Assistência de aderência: amortece o deslize lateral (sensação
            // GTA de carro "plantado"), quase some no freio de mão p/ drift.
            float gripAssist = HandbrakeOn ? 0.10f : 0.55f;
            float latForce = Mathf.Clamp(-latSpeed * rb.mass * gripAssist,
                -rb.mass * 4.5f, rb.mass * 4.5f);
            rb.AddForce(transform.right * latForce, ForceMode.Force);

            // Amortecimento de guinada + ajuda a iniciar o drift com volante.
            float yawDamp = HandbrakeOn ? 0.10f : 0.38f;
            rb.AddTorque(Vector3.up * (-rb.angularVelocity.y * rb.mass * yawDamp), ForceMode.Force);
            if (HandbrakeOn && playerDriving && speed > 5f && Mathf.Abs(steerShaped) > 0.25f)
            {
                float kick = steerShaped * rb.mass * Mathf.Clamp(speed * 0.055f, 0f, 1.5f);
                rb.AddTorque(Vector3.up * kick, ForceMode.Force);
            }

            // Downforce progressivo (estabilidade em alta, sem colar no chão).
            float down = rb.mass * Mathf.Min(speed * speed * 0.004f, 4.5f);
            rb.AddForceAtPosition(Vector3.down * down,
                transform.position - transform.forward * 0.25f, ForceMode.Force);
        }
        else
        {
            // No ar: sem torque maluco nem giro infinito.
            rb.angularVelocity *= 1f - 0.6f * dt;
        }

        // Arrasto aerodinâmico + resistência ao rolamento (top speed e
        // desaceleração coerentes; ré também limitada pelo arrasto).
        Vector3 flatVel = vel; flatVel.y = 0f;
        if (flatVel.sqrMagnitude > 0.01f)
        {
            float drag = rb.mass * 0.00065f * flatVel.magnitude;
            float rolling = speed > 0.4f ? rb.mass * 0.10f : 0f;
            rb.AddForce(-flatVel.normalized * (drag * flatVel.magnitude + rolling), ForceMode.Force);
        }

        // Capotou e parou: endireita devagar (sem softlock de cabeça p/ baixo).
        if (transform.up.y < 0.25f && speed < 2.5f)
        {
            upsideDownTime += dt;
            if (upsideDownTime > 1.1f)
            {
                Vector3 torque = Vector3.Cross(transform.up, Vector3.up) * rb.mass * 4.2f;
                rb.AddTorque(torque, ForceMode.Force);
                rb.AddForce(Vector3.up * rb.mass * 1.6f, ForceMode.Force);
            }
        }
        else upsideDownTime = 0f;
    }

    // Torque com curva: forte em baixa, cai perto da velocidade máxima
    // (derivada do motorTorque p/ o tuning da Economy continuar valendo).
    float DriveTorque(float pedal, float fwdSpeed, bool driveGrounded)
    {
        float vTop = Mathf.Clamp(30f + motorTorque * 0.0085f, 32f, 52f); // principal: ~48,7 m/s ≈ 175 km/h
        float v = pedal > 0f ? fwdSpeed : -fwdSpeed;
        float vLimit = pedal > 0f ? vTop : 11f;                            // ré: ~40 km/h
        float curve = Mathf.Clamp01(1f - Mathf.Pow(Mathf.Clamp01(v / vLimit), 2f) * 0.88f);
        if (v > vLimit) curve = 0f;                                        // corte suave no limite
        float launch = Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(Mathf.Abs(fwdSpeed) / 8f)); // sem patinar parado
        float reverseFactor = pedal > 0f ? 1f : 0.55f;
        float airFactor = driveGrounded ? 1f : 0.25f;
        return pedal * motorTorque * curve * launch * reverseFactor * airFactor;
    }

    // Viés dianteiro: traseira trava menos (não gira o carro ao frear forte).
    static (float, float) BrakeTorques(float brakeScale, float pedalMag)
    {
        float p = Mathf.Clamp01(pedalMag);
        return (brakeScale * 0.55f * p, brakeScale * 0.32f * p);
    }

    // Anti-travamento simples: roda parada com o carro andando solta o freio.
    static float AbsBrake(WheelCollider col, float brake, float speed)
    {
        if (brake <= 0f || speed < 7f || !col.isGrounded) return brake;
        return Mathf.Abs(col.rpm) < 12f ? brake * 0.35f : brake;
    }

    void ApplySteer(WheelCollider left, WheelCollider right, float avgAngle)
    {
        if (Mathf.Abs(avgAngle) < 0.05f || track < 0.35f)
        {
            left.steerAngle = right.steerAngle = avgAngle; // moto / reto
            return;
        }
        // Ackermann: roda interna esterça mais que a externa.
        float radius = wheelbase / Mathf.Tan(Mathf.Abs(avgAngle) * Mathf.Deg2Rad);
        float inner = Mathf.Atan(wheelbase / Mathf.Max(0.4f, radius - track * 0.5f)) * Mathf.Rad2Deg;
        float outer = Mathf.Atan(wheelbase / (radius + track * 0.5f)) * Mathf.Rad2Deg;
        float s = Mathf.Sign(avgAngle);
        left.steerAngle = s * (avgAngle > 0f ? outer : inner);
        right.steerAngle = s * (avgAngle > 0f ? inner : outer);
    }

    // Barra anti-rolagem: transfere força entre as rodas do eixo conforme a
    // compressão da suspensão (menos rolagem/capotamento em curva).
    void AntiRoll(WheelCollider left, WheelCollider right, bool gL, bool gR)
    {
        float travelL = SuspensionTravel(left, gL);
        float travelR = SuspensionTravel(right, gR);
        // Lado comprimido é empurrado p/ cima, o estendido p/ baixo.
        float force = (travelL - travelR) * rb.mass * 6f;
        if (gL) rb.AddForceAtPosition(transform.up * force, left.transform.position, ForceMode.Force);
        if (gR) rb.AddForceAtPosition(-transform.up * force, right.transform.position, ForceMode.Force);
    }

    static float SuspensionTravel(WheelCollider col, bool grounded)
    {
        if (!grounded || !col.GetGroundHit(out WheelHit hit)) return 0f; // estendida
        float extension = -col.transform.InverseTransformPoint(hit.point).y - col.radius;
        return Mathf.Clamp01(1f - extension / Mathf.Max(0.05f, col.suspensionDistance));
    }

    void LateUpdate()
    {
        // Meshes sincronizados depois da interpolação do Rigidbody (sem tremida).
        Sync(fl, flMesh); Sync(fr, frMesh); Sync(rl, rlMesh); Sync(rr, rrMesh);
    }

    void Sync(WheelCollider col, Transform mesh)
    {
        if (!col || !mesh) return;
        col.GetWorldPose(out Vector3 pos, out Quaternion rot);
        mesh.SetPositionAndRotation(pos, rot);
    }
}
