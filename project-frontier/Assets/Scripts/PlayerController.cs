using UnityEngine;

// Personagem terceira pessoa fluido: aceleração suave, giro progressivo,
// corrida, pulo com coyote time. Escala real: 1,8 m de altura.
[RequireComponent(typeof(CharacterController))]
public class PlayerController : MonoBehaviour
{
    public float walkSpeed = 2.2f;
    public float runSpeed = 6.5f;
    public float acceleration = 10f;
    public float turnSpeed = 12f;
    public float jumpHeight = 1.1f;
    public Transform cameraRig;

    CharacterController cc;
    Vector3 velocity;
    float coyote;
    public bool controlEnabled = true;

    void Awake() { cc = GetComponent<CharacterController>(); }

    void Update()
    {
        if (!controlEnabled) return;
        float h = Input.GetAxisRaw("Horizontal") + TouchInput.Move.x;
        float v = Input.GetAxisRaw("Vertical") + TouchInput.Move.y;
        bool run = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) || TouchInput.RunHeld || TouchInput.Move.magnitude > 0.92f;
        Vector3 input = new Vector3(h, 0, v);
        if (input.sqrMagnitude > 1f) input.Normalize();

        Vector3 camF = cameraRig ? cameraRig.forward : Vector3.forward;
        Vector3 camR = cameraRig ? cameraRig.right : Vector3.right;
        camF.y = 0; camR.y = 0; camF.Normalize(); camR.Normalize();
        Vector3 move = camF * input.z + camR * input.x;
        float speed = run ? runSpeed : walkSpeed;
        Vector3 target = move * speed;
        velocity.x = Mathf.MoveTowards(velocity.x, target.x, acceleration * Time.deltaTime * speed);
        velocity.z = Mathf.MoveTowards(velocity.z, target.z, acceleration * Time.deltaTime * speed);

        if (move.sqrMagnitude > 0.01f)
        {
            Quaternion look = Quaternion.LookRotation(move);
            transform.rotation = Quaternion.Slerp(transform.rotation, look, turnSpeed * Time.deltaTime);
        }

        if (cc.isGrounded) { coyote = 0.12f; if (velocity.y < 0) velocity.y = -2f; }
        else coyote -= Time.deltaTime;
        if ((Input.GetButtonDown("Jump") || TouchInput.JumpPressed) && coyote > 0f)
            velocity.y = Mathf.Sqrt(jumpHeight * -2f * Physics.gravity.y);
        velocity.y += Physics.gravity.y * Time.deltaTime;
        cc.Move(velocity * Time.deltaTime);
        TouchInput.JumpPressed = false;
    }
}
