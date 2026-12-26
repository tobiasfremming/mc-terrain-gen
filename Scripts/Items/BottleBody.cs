using UnityEngine;

// Beside ItemBody on a bottle in the world: remembers how it flew before the hit, and says when it breaks.
public sealed class BottleBody : MonoBehaviour
{
    public ItemBody body; Transform _fuel; Vector3 _v, _w; Quaternion _q; Vector3 _at; bool _done;
    // "liquid": an empty object that others switch off for a bottle without fuel (SmashTools).
    public void Begin(ItemBody b) { body = b; _fuel = new GameObject("liquid").transform; _fuel.SetParent(transform, false); }
    void LateUpdate() { Vector3 at = transform.position; Quaternion q = transform.rotation; var l = body.item.liquid; l.Step(at, q, PlanetGravity.UpAt(at), Time.deltaTime); BottleMeshes.Draw(body.item, at, q, 1f, _fuel.gameObject.activeSelf); }
    void FixedUpdate() { var rb = body.rb; _v = rb.linearVelocity; _w = rb.angularVelocity; _at = rb.position; _q = rb.rotation; }
    void OnCollisionEnter(Collision c)
    {
        if (_done || BottleFires.Instance == null || c.contactCount == 0) return; int best = 0; float most = -1f; for (int i = 0; i < c.contactCount; i++) { float j = c.GetContact(i).impulse.sqrMagnitude; if (j > most) { most = j; best = i; } }
        var k = c.GetContact(best); float against = Mathf.Abs(Vector3.Dot(c.relativeVelocity, k.normal)); var o = ItemWorld.Of(c.collider); bool stone = o != null && (o.item.kind == ItemKind.Stone || o.item.kind == ItemKind.Flint); if (!Bottle.Breaks(against, stone, Mathf.Sqrt(Mathf.Max(0f, c.relativeVelocity.sqrMagnitude - against * against)))) return;
        _done = true; BottleFires.Instance.Broken(body, new BottleBlow { at = _at, turn = _q, velocity = _v, spin = _w, point = k.point, normal = k.normal, speed = against, on = c.collider });
    }
}
