using UnityEngine;

// First-person controller for walking on the marching-cubes terrain.
// Uses the classic Input API (the project has activeInputHandler = Both).
// WASD move, mouse look, Space jump, LeftShift sprint, Escape releases the cursor.
// (opt-in flyMode, the creature labs) Q up, E down, no gravity: hover anywhere to look at a creature from every angle.
//
// Deliberately only owns HORIZONTAL input and look -- orientation ("which
// way is up") is GravityAligner's job, and vertical velocity/ground-snap/
// jump-impulse/fall-safety is CharacterGravity's job (see its header
// comment). This class just reads Up from the former and the vertical
// displacement from the latter each frame, and does one CharacterController.
// Move() combining them with its own horizontal move vector -- gravity stays
// completely independent of whatever the movement script does.
[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(GravityAligner))]
[RequireComponent(typeof(CharacterGravity))]
public class SimplePlayerController : MonoBehaviour
{
    [Header("Movement")]
    public float walkSpeed = 6f;
    public float sprintSpeed = 60f;

    [Header("Fly (opt-in)")]
    [Tooltip("Q flies up, E down, and gravity is off (VesperLab turns it on)")]
    public bool flyMode;
    public float flySpeed = 4f;

    [Header("Look")]
    public Transform cameraTransform;
    public float mouseSensitivity = 2.5f;
    public float pitchLimit = 85f;

    // Set by whoever has water to swim in: the height of the water over a place, float.NegativeInfinity = none there. Q up, E down, Space out of it.
    public System.Func<Vector3, float> waterOver;
    public bool Swimming => _swimmer.Swimming;
    Swimmer _swimmer;

    CharacterController _cc;
    GravityAligner _gravity;
    CharacterGravity _characterGravity;
    float _pitch;

    void Awake()
    {
        _cc = GetComponent<CharacterController>();
        _gravity = GetComponent<GravityAligner>();
        _characterGravity = GetComponent<CharacterGravity>();
    }

    void Start()
    {
        if (!cameraTransform && Camera.main) cameraTransform = Camera.main.transform;
        LockCursor(true);
    }

    void Update()
    {
        HandleCursor();
        if (Cursor.lockState == CursorLockMode.Locked) HandleLook();
        _gravity.Apply(); // rebuild this frame's orientation before movement/gravity read it
        HandleMove();
        _characterGravity.CheckKillThreshold();
    }

    void HandleCursor()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) LockCursor(false);
        else if (Input.GetMouseButtonDown(0) && Cursor.lockState != CursorLockMode.Locked && !GrassLabController.OnPanel(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y))) LockCursor(true);
    }

    static void LockCursor(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }

    // Sets the camera pitch (degrees, down positive), e.g. after a teleport. Yaw is the body's, set by the caller.
    public void SetPitch(float degrees)
    {
        _pitch = Mathf.Clamp(degrees, -pitchLimit, pitchLimit);
        if (cameraTransform) cameraTransform.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
    }

    void HandleLook()
    {
        float mx = Input.GetAxis("Mouse X") * mouseSensitivity;
        float my = Input.GetAxis("Mouse Y") * mouseSensitivity;

        _gravity.Yaw(mx); // turning is a yaw around Up, applied on the next Apply()
        _pitch = Mathf.Clamp(_pitch - my, -pitchLimit, pitchLimit);
        if (cameraTransform) cameraTransform.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
    }

    void HandleMove()
    {
        if (!_cc.enabled) return;   // a lab holds the player until its ground is there
        Vector2 input = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
        if (input.sqrMagnitude > 1f) input.Normalize();

        float speed = Input.GetKey(KeyCode.LeftShift) ? sprintSpeed : walkSpeed;
        bool jumpPressed = Input.GetKeyDown(KeyCode.Space);

        if (flyMode)
        {
            // hover: Q up, E down along this frame's up, no gravity (sprint speeds both up)
            float v = (Input.GetKey(KeyCode.Q) ? 1f : 0f) - (Input.GetKey(KeyCode.E) ? 1f : 0f);
            float k = Input.GetKey(KeyCode.LeftShift) ? sprintSpeed / walkSpeed : 1f;
            Vector3 fly = (transform.right * input.x + transform.forward * input.y) * speed + transform.up * (v * flySpeed * k);
            _cc.Move(fly * Time.deltaTime);
            return;
        }

        if (waterOver != null)
        {
            Vector3 feet = transform.TransformPoint(_cc.center) + Vector3.down * (0.5f * _cc.height); float deep = waterOver(feet) - feet.y;
            float eye = cameraTransform ? cameraTransform.position.y - feet.y : 1.6f; Vector3 look = cameraTransform ? cameraTransform.forward : transform.forward;
            float dive = (Input.GetKey(KeyCode.Q) ? 1f : 0f) - (Input.GetKey(KeyCode.E) ? 1f : 0f);   // Q up, E down, as in flyMode
            if (_swimmer.Step(deep, eye, input, transform.right, transform.forward, look, dive, jumpPressed, Input.GetKey(KeyCode.LeftShift), _characterGravity.VerticalVelocity, Time.deltaTime, out Vector3 swim, out float leap))
            {
                _characterGravity.SetVertical(0f); _cc.Move(swim); return;
            }
            if (leap > 0f) { _characterGravity.SetVertical(leap); jumpPressed = false; }
            speed = Mathf.Lerp(speed, Mathf.Min(speed, Input.GetKey(KeyCode.LeftShift) ? Swimmer.Fast : Swimmer.Speed), Swimmer.Wade(deep, eye));
        }

        Vector3 verticalDelta = _characterGravity.Tick(jumpPressed);

        Vector3 move = _characterGravity.SuppressMovement
            ? Vector3.zero
            : (transform.right * input.x + transform.forward * input.y) * speed;

        _cc.Move(move * Time.deltaTime + verticalDelta);
    }
}
