using UnityEngine;

// Carro com física: WheelColliders, torque, freio, freio de mão (drift),
// direção progressiva e centro de massa baixo. Escala real (~4,8 m).
[RequireComponent(typeof(Rigidbody))]
public class CarController : MonoBehaviour
{
    public WheelCollider fl, fr, rl, rr;
    public Transform flMesh, frMesh, rlMesh, rrMesh;
    public float motorTorque = 2200f;
    public float brakeTorque = 3500f;
    public float maxSteer = 32f;
    public bool playerDriving;

    Rigidbody rb;
    float steer;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.mass = 1400f;
        rb.centerOfMass = new Vector3(0, -0.45f, 0);
    }

    void FixedUpdate()
    {
        float throttle = playerDriving ? Mathf.Clamp(Input.GetAxis("Vertical") + TouchInput.Throttle, -1f, 1f) : 0f;
        float steerInput = playerDriving ? Mathf.Clamp(Input.GetAxis("Horizontal") + TouchInput.Steer, -1f, 1f) : 0f;
        bool handbrake = playerDriving && Input.GetKey(KeyCode.Space);
        float speedKmh = rb.linearVelocity.magnitude * 3.6f;
        float steerLimit = Mathf.Lerp(maxSteer, 10f, Mathf.Clamp01(speedKmh / 140f));
        steer = Mathf.MoveTowards(steer, steerInput * steerLimit, 140f * Time.fixedDeltaTime);
        fl.steerAngle = fr.steerAngle = steer;

        float torque = throttle * motorTorque;
        rl.motorTorque = rr.motorTorque = torque;
        float brake = (throttle == 0f || Mathf.Sign(throttle) != Mathf.Sign(Vector3.Dot(rb.linearVelocity, transform.forward)) && speedKmh > 5f)
            ? brakeTorque * 0.4f : 0f;
        fl.brakeTorque = fr.brakeTorque = brake;
        rl.brakeTorque = rr.brakeTorque = handbrake ? brakeTorque : brake;
        Sync(fl, flMesh); Sync(fr, frMesh); Sync(rl, rlMesh); Sync(rr, rrMesh);
    }

    void Sync(WheelCollider col, Transform mesh)
    {
        if (!col || !mesh) return;
        col.GetWorldPose(out Vector3 pos, out Quaternion rot);
        mesh.SetPositionAndRotation(pos, rot);
    }
}
