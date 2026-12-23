using UnityEngine;

// How a walking player swims, one step at a time. Plain maths; the controller asks it before it lets gravity have its way.
// Floating, the eyes stay a little over the water. Down dives, up rises; once under, forward goes where you look, and let go you come up slowly.
public struct Swimmer
{
    public const float Speed = 2.6f, Fast = 5f, Leap = 6.5f;   // m/s; Leap: out of the water, to get up on a shore
    const float kEyesOver = 0.45f;                             // m the eyes are over the water when you float

    public bool Swimming { get; private set; }
    float _up;   // m/s

    // deep: m of water over the feet. eye: m from the feet to the eyes. look: the way you look. dive: +1 up, -1 down. falling: m/s, up is positive, as gravity had it.
    // false = this is walking (or jumping): leave it to gravity, which gets `leap` as its speed if that is not 0.
    public bool Step(float deep, float eye, Vector2 input, Vector3 right, Vector3 ahead, Vector3 look, float dive, bool jump, bool fast, float falling, float dt, out Vector3 move, out float leap)
    {
        move = Vector3.zero; leap = 0f; float afloat = eye - kEyesOver;
        if (!Swimming)
        {
            if (deep < afloat || falling > 0.5f) return false;   // (on the way up out of a leap)
            Swimming = true; _up = Mathf.Clamp(falling, -9f, 0f);
        }
        else if (deep < afloat - 0.15f) { Swimming = false; return false; }
        bool under = deep > eye + 0.1f; float speed = fast ? Fast : Speed;
        if (jump && !under) { Swimming = false; leap = Leap; return false; }

        float want; bool steer = under || look.y < -0.6f;   // at the surface you only go under when you look well down
        if (dive != 0f) want = dive * 2.2f;
        else if (steer && input.y != 0f) want = input.y * speed * look.y;
        else want = Mathf.Clamp((deep - afloat) * 2f, -1f, 0.9f);
        _up = Mathf.Lerp(want, _up, Mathf.Exp(-4f * dt));
        if (_up > 0f) _up = Mathf.Min(_up, Mathf.Max(deep - afloat, 0f) / Mathf.Max(dt, 1e-4f));   // no higher than floating
        float along = steer ? Mathf.Sqrt(Mathf.Max(1f - look.y * look.y, 0f)) : 1f;
        move = ((right * input.x + ahead * (input.y * along)) * speed + Vector3.up * _up) * dt; return true;
    }

    // Wading: 0 = dry, 1 = about to swim.
    public static float Wade(float deep, float eye) => Mathf.InverseLerp(0.3f, eye - kEyesOver, deep);
}
