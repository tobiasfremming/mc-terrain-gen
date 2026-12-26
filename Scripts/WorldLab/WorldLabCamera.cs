using UnityEngine;

// Walk and fly over WorldLab's world: speeds from a stroll to 3 km/s, on the wheel. The angles are read from the camera, so SkyLab's presets may turn it.
[DefaultExecutionOrder(-205)]   // after WorldLab has moved the origin, before the wind and the sky see the camera
public class WorldLabCamera : MonoBehaviour
{
    [Range(2f, 3000f)] public float flySpeed = 150f;
    public float walkSpeed = 5f, runSpeed = 25f, eyeHeight = 1.7f, look = 2f;
    public bool flying = true;
    float _fall;

    public string Describe => flying ? $"flying, {flySpeed:F0} m/s" : "walking";

    public void Put(Vector3 at, bool fly) { transform.position = at; flying = fly; _fall = 0f; }

    static float Axis(KeyCode a, KeyCode b) => (Input.GetKey(a) ? 1f : 0f) - (Input.GetKey(b) ? 1f : 0f);

    void Update()
    {
        var w = WorldLab.Active; if (w == null || w.Data == null) return;
        Vector3 mouse = Input.mousePosition; bool panel = GrassLabController.OnPanel(new Vector2(mouse.x, Screen.height - mouse.y)), held = Cursor.lockState == CursorLockMode.Locked;
        if (Input.GetMouseButtonDown(0) && !held && !panel) Cursor.lockState = CursorLockMode.Locked;
        if (Input.GetKeyDown(KeyCode.Escape)) Cursor.lockState = CursorLockMode.None;
        if (Input.GetKeyDown(KeyCode.F)) { flying = !flying; _fall = 0f; }
        if (held || !panel) flySpeed = Mathf.Clamp(flySpeed * Mathf.Exp(Input.mouseScrollDelta.y * 0.2f), 2f, 3000f);

        var a = transform.eulerAngles; float yaw = a.y, pitch = a.x > 180f ? a.x - 360f : a.x;
        if (held) { yaw += Input.GetAxis("Mouse X") * look; pitch = Mathf.Clamp(pitch - Input.GetAxis("Mouse Y") * look, -89f, 89f); }
        var turn = Quaternion.Euler(pitch, yaw, 0f);

        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); bool fast = Input.GetKey(KeyCode.LeftShift); var go = new Vector3(Axis(KeyCode.D, KeyCode.A), 0f, Axis(KeyCode.W, KeyCode.S)); var p = transform.position;
        if (flying)
        {
            var d = turn * go + Vector3.up * Axis(KeyCode.E, KeyCode.Q); p += Vector3.ClampMagnitude(d, 1f) * (flySpeed * (fast ? 4f : 1f) * dt); p.y = Mathf.Max(p.y, w.GroundOrSea(p.x, p.z) + eyeHeight);
        }
        else
        {
            p += Quaternion.Euler(0f, yaw, 0f) * Vector3.ClampMagnitude(go, 1f) * ((fast ? runSpeed : walkSpeed) * dt); float floor = w.GroundOrSea(p.x, p.z) + eyeHeight;
            _fall += 9.81f * dt; p.y -= _fall * dt; if (p.y <= floor + 0.3f) { p.y = floor; _fall = 0f; }      // it follows the ground downhill
        }
        transform.SetPositionAndRotation(p, turn);
    }
}
