using UnityEngine;

// GemsWater, the beach: the waves that run in on it (GemsShore), and the colour of the ground that the surface mirrors from below.
public sealed partial class GemsWater
{
    [Header("Beach")]
    [Tooltip("Height of the waves that run in on a beach, break and run up the sand. 1 = as high as the sea they come from.")]
    [Range(0f, 2f)] public float surf = 1f;
    [Tooltip("The colour of the ground under the water. Only for the mirror you see from below, where that ground is not on the screen itself.")]
    public Color bedColour = new Color(0.53f, 0.475f, 0.395f);

    static readonly int kShore = Id("_GemsShore"), kSurf = Id("_GemsSurf"), kBed = Id("_GemsBed");
    GemsShore _shore, _shoreNext; Texture2D _shoreMap; System.Threading.Thread _shoreThread; float _shoreDue = -1f; double _came;

    // x how high at sea (m), y how many a second, z how many have come
    Vector3 SurfLook => new Vector3(surf * Mathf.Min(1.4f * SeaLook.ampOverLen * waves.medianLength, 0.6f), 1f / Mathf.Clamp(1.35f * Mathf.Sqrt(GemsWaves.TwoPi * 1.8f * waves.medianLength / GemsWaves.Gravity), 2.5f, 9f), (float)(_came % 4096.0));

    void ReadShore()
    {
        var ground = new float[_gd.Length]; var sea = new bool[_gd.Length]; var runs = new float[_gd.Length]; for (int q = 0; q < ground.Length; q++) { ground[q] = _gd[q].x; sea[q] = ground[q] < seaLevel && Mathf.Abs(_lv[q].x - seaLevel) < 0.08f; runs[q] = Mathf.Abs(ground[q] - seaLevel) > 3f ? 0f : new Vector2(Mathf.HalfToFloat(_fl[q * 4]), Mathf.HalfToFloat(_fl[q * 4 + 1])).magnitude; }
        int n = _n; float level = seaLevel, cell = _cell; var corner = new Vector2(_groundRect.x, _groundRect.y); GemsShore made = null;
        _shoreThread = new System.Threading.Thread(() => { try { made = new GemsShore(ground, sea, level, n, cell, corner, runs); } catch (System.Exception e) { Debug.LogException(e); } _shoreNext = made; }) { IsBackground = true, Name = "Gems shore" };
        _shoreThread.Start();
    }
    void StartShore()
    {
        EndShore(); if (seaLevel >= NoSea) return;
        _shoreMap = new Texture2D(_n, _n, TextureFormat.RGFloat, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave }; ReadShore(); _shoreThread.Join(); TakeShore();
    }
    void TakeShore()
    {
        _shoreThread = null; if (_shoreStale) { _shoreStale = false; _shoreNext = null; } if (_shoreNext == null) return;
        _shore = _shoreNext; _shoreNext = null; _shoreMap.SetPixelData(_shore.Map, 0); _shoreMap.Apply(false);
    }
    void EndShore() { _shoreThread?.Join(); _shoreThread = null; _shore = _shoreNext = null; _shoreDue = -1f; Kill(_shoreMap); _shoreMap = null; }

    // Somebody has dug near the sea: a while later the shore is looked at again, on a thread of its own.
    void Reshore(float ground) { if (_shoreMap != null && _shoreDue < 0f && Mathf.Abs(ground - seaLevel) < 2.5f) _shoreDue = 1.5f; }
    void StepShore(float dt)
    {
        _came += dt * SurfLook.y; if (_shoreThread != null) { if (!_shoreThread.IsAlive) TakeShore(); return; }
        if (_shoreDue < 0f) return; _shoreDue -= dt; if (_shoreDue < 0f) ReadShore();
    }
    void FillShore(Material m)
    {
        m.SetTexture(kShore, _shoreMap != null ? _shoreMap : (Texture)Texture2D.blackTexture); m.SetVector(kSurf, _shore != null ? (Vector4)SurfLook : Vector4.zero); m.SetVector(kBed, bedColour.linear);
    }
}
