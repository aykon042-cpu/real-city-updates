using UnityEngine;

// Câmera terceira pessoa estilo RDR2/GTA V: sobre o ombro, órbita suave
// com mouse/toque, colisão com o cenário e FOV que abre com a velocidade.
public class CameraRig : MonoBehaviour
{
    public Transform target;
    public Vector3 offset = new Vector3(0.55f, 1.65f, 0f); // ombro direito
    public float distance = 4.2f;
    public float sensitivity = 2.4f;
    public float smooth = 14f;
    public LayerMask collisionMask = ~0;

    float yaw, pitch = 12f;
    Camera cam;

    void Awake()
    {
        cam = GetComponentInChildren<Camera>();
        if (target) yaw = target.eulerAngles.y;
    }

    void LateUpdate()
    {
        if (!target) return;
        if (Input.GetMouseButton(1) || Input.GetMouseButton(0))
        {
            yaw += Input.GetAxis("Mouse X") * sensitivity;
            pitch -= Input.GetAxis("Mouse Y") * sensitivity;
        }
        yaw += TouchInput.LookDelta.x * sensitivity * 0.6f;
        pitch -= TouchInput.LookDelta.y * sensitivity * 0.6f;
        pitch = Mathf.Clamp(pitch, -35f, 55f);
        Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 anchor = target.position + rot * offset;
        Vector3 desired = anchor - rot * Vector3.forward * distance;
        Vector3 dir = desired - anchor;
        float dist = dir.magnitude;
        if (Physics.SphereCast(anchor, 0.25f, dir.normalized, out RaycastHit hit, dist, collisionMask))
            desired = anchor + dir.normalized * Mathf.Max(hit.distance - 0.1f, 0.4f);
        transform.position = Vector3.Lerp(transform.position, desired, smooth * Time.deltaTime);
        transform.rotation = Quaternion.Slerp(transform.rotation, rot, smooth * Time.deltaTime);
    }
}
