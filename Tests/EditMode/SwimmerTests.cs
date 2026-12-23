using NUnit.Framework;
using UnityEngine;

public class SwimmerTests
{
    const float Eye = 1.6f, Dt = 1f / 60f;
    // Swims for some seconds in water whose surface is at 0; returns the height of the feet.
    static float Swim(ref Swimmer s, float feet, float seconds, Vector2 input, Vector3 look, float dive, float falling = 0f)
    {
        for (float t = 0f; t < seconds; t += Dt) { if (!s.Step(-feet, Eye, input, Vector3.right, Vector3.forward, look, dive, false, false, falling, Dt, out Vector3 m, out _)) break; feet += m.y; }
        return feet;
    }

    [Test] public void You_float_with_your_eyes_over_the_water() { var s = new Swimmer(); Assert.AreEqual(0.45f, Swim(ref s, -4f, 12f, Vector2.zero, Vector3.forward, 0f) + Eye, 0.03f); Assert.IsTrue(s.Swimming); }

    [Test] public void Falling_in_takes_you_under_and_you_come_up()
    {
        var s = new Swimmer(); float feet = Swim(ref s, -1.2f, 0.5f, Vector2.zero, Vector3.forward, 0f, -8f); Assert.Less(feet + Eye, -0.3f); Assert.AreEqual(0.45f, Swim(ref s, feet, 12f, Vector2.zero, Vector3.forward, 0f) + Eye, 0.03f);
    }

    [Test] public void Down_dives_and_forward_goes_where_you_look()
    {
        var s = new Swimmer(); float feet = Swim(ref s, -1.3f, 2f, Vector2.zero, Vector3.forward, -1f); Assert.Less(feet, -4f);
        var down = new Vector3(0f, -0.8f, 0.6f); Assert.Less(Swim(ref s, feet, 1f, Vector2.up, down, 0f), feet - 1f);
        s = new Swimmer(); Assert.AreEqual(-1.15f, Swim(ref s, -1.3f, 4f, Vector2.up, new Vector3(0f, -0.3f, 0.95f), 0f), 0.03f, "looking a little down at the surface is not diving");
    }

    [Test] public void In_shallow_water_you_walk_and_space_takes_you_out()
    {
        var s = new Swimmer(); Assert.IsFalse(s.Step(0.8f, Eye, Vector2.up, Vector3.right, Vector3.forward, Vector3.forward, 0f, false, false, 0f, Dt, out _, out float leap)); Assert.AreEqual(0f, leap);
        Assert.IsTrue(s.Step(1.2f, Eye, Vector2.up, Vector3.right, Vector3.forward, Vector3.forward, 0f, false, false, 0f, Dt, out _, out _));
        Assert.IsFalse(s.Step(1.2f, Eye, Vector2.up, Vector3.right, Vector3.forward, Vector3.forward, 0f, true, false, 0f, Dt, out _, out leap)); Assert.Greater(leap, 5f);
        Assert.IsFalse(s.Step(1.2f, Eye, Vector2.up, Vector3.right, Vector3.forward, Vector3.forward, 0f, false, false, leap, Dt, out _, out _), "the leap must not be caught again on its way up");
    }
}
