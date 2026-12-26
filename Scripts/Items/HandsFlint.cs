using UnityEngine;
using UnityEngine.Rendering;

// Lighting the bottle in the hand with the flint, as one chips a stone (StoneWork): the same key takes it up before the eyes and ends it, the mouse aims, a click strikes. The rules are FlintStrike and Flint.Cloth.
public sealed partial class Hands
{
    static readonly Vector3 kBefore = new Vector3(-0.01f, -0.03f, 0.42f);       // where the cloth is meanwhile, in the space of the eye
    readonly FlintStrike _flint = new FlintStrike(); bool _flinting; float _stillLab, _stillPlayer; StoneWork _stone; Item _flintItem; int _flintOf = -1;
    float _quiet;       // until then a click is one blow too many, not a wish to put the burning bottle down

    static bool Unlit(Item it) => it != null && it.wick != null && !it.wick.Lit && !it.wick.Spent;
    KeyCode WorkKey { get { if (_stone == null) TryGetComponent(out _stone); return _stone != null ? _stone.work : keys.work; } }
    int StrikeButton => _stone != null ? _stone.strikeButton : keys.use;
    Item FlintInBag()
    {
        if (_flintOf == bag.Version) return _flintItem; _flintOf = bag.Version; _flintItem = null; for (int s = 0; s < Bag.Slots; s++) if (bag.Top(s) is Item i && i.kind == ItemKind.Flint) { _flintItem = i; break; } return _flintItem;
    }

    // True while the flint is out: the hands do nothing else then.
    bool Flinting(Item it)
    {
        bool key = Input.GetKeyDown(WorkKey);
        if (!_flinting)
        {
            if (!key || !Unlit(it) || _arm.on || _toFire || _drawing) return false; if (FlintInBag() == null) { Say("you need a flint"); return false; }
            if (it.wick.Wet > 0.4f) { Say("the cloth is too wet"); return false; } _flinting = true; _flint.Begin(); _pressed = _ghost = false; _dropAt = -1f; _tilt = 0f; Still(true); return true;
        }
        if (key || !Unlit(it) || FlintInBag() == null) { FlintDone(); return false; }
        _flint.Aim(new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y"))); if (Input.GetMouseButtonDown(StrikeButton) && !_swallow && _arm.toward > 0.9f) _flint.Strike();
        if (_flint.Step(Time.deltaTime)) Lands(it.wick); if (it.wick.Lit) { FlintDone(); _quiet = Time.time + 0.6f; } return _flinting;
    }
    void FlintDone() { if (!_flinting) return; _flinting = false; Still(false); }
    Vector3 ClothNow => _at + _q * Bottle.Cloth;
    Vector3 Struck => ClothNow + transform.right * _flint.aim.x + transform.up * _flint.aim.y - transform.forward * 0.012f;

    void Lands(Wick w)
    {
        Vector3 at = Struck, to = ClothNow; Fly(at, _flint.Hits ? to : at + (at - to) + transform.forward * 0.1f, 18); if (!_flint.Hits) { Say("strike at the cloth", 1.5f); return; }
        var air = _world.fire != null ? _world.fire.Air(to) : default; float chance = Flint.Cloth(w.Wet, air.wind.magnitude, air.rain, 1f, out var why); Say(UnityEngine.Random.value < chance && w.Light() ? "the cloth burns" : Flint.Say(why));
    }

    // The view stands still, as in chipping: the mouse aims.
    void Still(bool on)
    {
        if (on) View(false); if (_lab != null) { if (on) { _stillLab = _lab.lookSensitivity; _lab.lookSensitivity = 0f; } else _lab.lookSensitivity = _stillLab; }
        if (_player != null) { if (on) { _stillPlayer = _player.mouseSensitivity; _player.mouseSensitivity = 0f; } else _player.mouseSensitivity = _stillPlayer; }
    }
    // The flint waits beside the place it will strike, and comes down on it. It rises into the picture with the bottle.
    void FlintLook()
    {
        var f = FlintInBag(); if (f == null || !_flinting) return; ItemMeshes.Dress(f); ItemBody.Fill(_block, f, 0f, 0f); float near = _flint.Near, up = _arm.toward; Vector3 hit = Struck + transform.right * (0.6f * f.radius), rest = hit + transform.right * 0.07f + transform.up * (0.06f - 0.3f * (1f - up));
        Graphics.RenderMesh(new RenderParams(_world.MaterialOf(f)) { matProps = _block, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true }, f.mesh, 0, Matrix4x4.TRS(Vector3.Lerp(rest, hit, near), transform.rotation * Quaternion.Euler(20f, 40f, 35f * (1f - near)), Vector3.one));
    }
}
