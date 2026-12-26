using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// A burning campfire in a ring of stones, dry sticks to light at it, and bottles to throw, in a corner of SmashLab. Comes by itself when a scene with a SmashLab is played, and is put back with the rest of it (BreakWorld.Swept):
// all goes out and the hand is emptied at once, the new things are made while the old still lie there, then they change places. Never more than `most` ms and one thing a frame.
[DefaultExecutionOrder(60)]
public sealed class SmashCamp : MonoBehaviour
{
    public static bool byItself = true; public Vector3 place = new Vector3(-3.2f, 0f, -4.6f), row = new Vector3(-1.9f, 0f, -4.2f); [Range(0, 8)] public int bottles = 4; [Tooltip("ms a frame while it is put back.")] public float most = 8f;
    [Tooltip("The longest single step of the last time, ms, and which.")] public float longest; public string longestStep = "";
    struct New { public Item it; public Vector3 at; public Quaternion turn; }
    ItemWorld _items; FireSiteLink _fire; Hands _hands; readonly HashSet<Item> _mine = new HashSet<Item>(); readonly List<New> _new = new List<New>(); readonly List<Item> _gone = new List<Item>(); readonly System.Diagnostics.Stopwatch _clock = new System.Diagnostics.Stopwatch(); Coroutine _putting; bool _again; int _wait = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Begin() { var lab = FindFirstObjectByType<SmashLab>(); if (byItself && lab != null && FindFirstObjectByType<SmashCamp>() == null) new GameObject("Smash camp").AddComponent<SmashCamp>(); }

    void Start()
    {
        _items = ItemWorld.Ensure(); if (_items.fire == null) { _fire = new FireSiteLink(); _items.fire = _fire; } else _fire = _items.fire as FireSiteLink; if (_items.held == null) _items.held = new HeldFire(_items, _fire?.made);
        if (BottleFires.Instance == null) BottleFires.Ensure(_items, _fire?.made).wind = () => Vector3.zero;      // its flames take the scene's wind themselves
        var all = Parts(); while (all.MoveNext()) { }
    }
    void OnEnable() => BreakWorld.Swept += Swept;
    void OnDisable() { BreakWorld.Swept -= Swept; _putting = null; Drop(); }
    void Swept() => _again = true;
    void LateUpdate()
    {
        if (_again) { _again = false; _wait = -1; longest = 0f; if (_putting != null) StopCoroutine(_putting); Step("putting out", Out); _putting = StartCoroutine(Parts()); return; }
        // a moment later: by then all of it has been handed to the fire
        if (_wait >= 0 && --_wait < 0 && FireSite.Near(place, 1.2f) is FireSite s) s.Kindle(true);
    }
    void Step(string what, Action a)
    {
        long t = System.Diagnostics.Stopwatch.GetTimestamp(); try { a(); } catch (Exception e) { Debug.LogError("SmashCamp, putting back: " + what + " failed", this); Debug.LogException(e, this); }
        float ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000f / System.Diagnostics.Stopwatch.Frequency; if (ms > longest) { longest = ms; longestStep = what; }
    }

    // Mine, wherever it lies now, every bottle, and all loose wood and grass: the trees it came from stand again. A stone that was worked stays, and so does what StoneWork has in hand.
    bool Goes(Item it)
    {
        if (Charge.Of(it) != null) return false; if (it.Burns || it.wick != null) return true; if (!_mine.Contains(it) || _hands != null && _hands.lent) return false; var s = StonePiece.Of(it); return s == null || !s.worked;
    }
    void Out()
    {
        if (_hands == null) _hands = FindFirstObjectByType<Hands>(); Step("the hands", () => { if (_hands != null) _hands.Empty(Goes, _gone); }); Step("the fire in the hand", () => (_items.held as HeldFire)?.Clear());
        Step("the bottles", () => BottleFires.Instance?.Clear()); Step("the campfires", () => _fire?.PutOut()); Step("fuel", () => FireGround.Douse(place, 1000f));
    }
    // Made and never set down: a second Backspace came.
    void Drop() { foreach (var n in _new) ItemWorld.Discard(n.it); _new.Clear(); foreach (var i in _gone) ItemWorld.Discard(i); _gone.Clear(); }

    bool Late => _clock.Elapsed.TotalMilliseconds > most;
    IEnumerator Parts()
    {
        yield return null; _clock.Restart(); Drop(); Step("planning", Plan);
        for (int i = 0; i < _new.Count; i++) { var it = _new[i].it; Step("making " + it.name, () => ItemMeshes.Dress(it)); if (Late) { yield return null; _clock.Restart(); } Step("the collider of " + it.name, () => ItemMeshes.Hull(it)); if (Late) { yield return null; _clock.Restart(); } }
        var all = _items.bodies; for (int i = all.Count - 1; i >= 0; i--)
        {
            if (i >= all.Count || all[i] == null || !Goes(all[i].item)) continue; var b = all[i]; if (_items.looked == b) _items.looked = null; Step("taking away " + b.name, () => ItemWorld.Discard(_items.Lift(b))); if (Late) { yield return null; _clock.Restart(); }
        }
        _mine.RemoveWhere(i => i.mesh == null); Step("ash", _items.ClearAsh); Step("old fireplaces", () => _fire?.Leave(place));
        while (_new.Count > 0) { var n = _new[0]; _new.RemoveAt(0); _mine.Add(n.it); Step("setting down " + n.it.name, () => _items.Spawn(n.it, n.at, n.turn)); if (Late) { yield return null; _clock.Restart(); } }
        Step("the fire", () => _items.BeginFire(place)); _wait = 3; _putting = null;
    }
    void Put(Item it, Vector3 at, Quaternion q) => _new.Add(new New { it = it, at = at, turn = q });
    void Plan()
    {
        Put(Item.Flintstone(5u), row + new Vector3(-0.25f, 0.025f, 0f), Quaternion.identity);      // for the cloth: R with a bottle in the hand
        const float r = 0.045f; const int ring = 9;
        for (int i = 0; i < ring; i++) { float a = i * 2f * Mathf.PI / ring, k = 0.9f + 0.25f * ItemMath.Hash01((uint)i, 4u); var it = Item.Stone(new Vector3(0.11f, 0.075f, 0.09f) * k, (uint)(40 + i)); Put(it, place + new Vector3(0.52f * Mathf.Sin(a), it.half.y + 0.003f, 0.52f * Mathf.Cos(a)), ItemMath.Turn(Vector3.up, a * Mathf.Rad2Deg)); }
        // two layers of logs, crossed: they stand by themselves
        for (int i = 0; i < 4; i++) { bool low = i < 2; float off = (i % 2 == 0 ? -1f : 1f) * 0.12f; Put(Item.Wood(0.55f, r, 0.92f * r, 0.12f, (uint)(70 + i)), place + (low ? new Vector3(0f, r + 0.002f, off) : new Vector3(off, 3f * r + 0.004f, 0f)), ItemMath.Along(low ? Vector3.right : Vector3.forward, 0f, 0f)); }
        // spare ones, far enough off not to belong to the fire
        for (int i = 0; i < 4; i++) Put(Item.Wood(0.62f, 0.014f, 0.009f, 0.11f, (uint)(90 + i)), place + new Vector3(-2f - 0.09f * i, 0.017f, 0.1f), ItemMath.Along(new Vector3(0.05f * i, 0f, 1f).normalized, 0f, 0f));
        for (int i = 0; i < bottles; i++) Put(Item.GlassBottle((uint)i + 1u, i == 2 ? 0.5f : -1f), row + new Vector3(0.3f * i, 0.5f * Bottle.Height + 0.003f, 0f), ItemMath.Turn(Vector3.up, 70f * i));
    }
}
