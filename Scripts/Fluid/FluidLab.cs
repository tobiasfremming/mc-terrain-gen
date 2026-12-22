using UnityEngine;

// Scenes/FluidLab.unity: the 2D fluid (FluidSim2D) full screen, to stir and look at. Left mouse stirs and colours, right mouse draws walls.
public sealed class FluidLab : MonoBehaviour
{
    public enum Setup { StirredBox, RisingSmoke, WindPastObstacles }

    public ComputeShader fluid;
    public Setup setup = Setup.RisingSmoke;
    [Tooltip("Cells along the height of the picture.")]
    [Range(64, 1024)] public int cellsHigh = 288;
    [Tooltip("Metres from bottom to top.")]
    [Min(0.1f)] public float metresHigh = 6f;
    public FluidSim2D.Settings settings = new FluidSim2D.Settings();

    FluidSim2D _sim; RenderTexture _view; Texture2D _walls; Color[] _wallCells; bool _wallsChanged, _paused, _help = true;
    FluidSim2D.View _show; float _time, _late; Vector2 _mouse;

    public FluidSim2D Sim => _sim;

    void OnEnable() => Begin(setup);
    void OnDisable()
    {
        _sim?.Dispose(); _sim = null;
        if (_view != null) { _view.Release(); Destroy(_view); }
        if (_walls != null) Destroy(_walls);
    }

    public void Begin(Setup which)
    {
        OnDisable();
        setup = which; _time = _late = 0f;
        if (fluid == null) { Debug.LogError("FluidLab: no compute shader set.", this); enabled = false; return; }
        int h = cellsHigh, w = Mathf.RoundToInt(h * 16f / 9f);
        settings.openEdges = which == Setup.WindPastObstacles; settings.inflow = new Vector2(1.6f, 0f);
        settings.buoyancy = which == Setup.RisingSmoke ? 0.12f : 0f; settings.weight = which == Setup.RisingSmoke ? 0.15f : 0f;
        _sim = new FluidSim2D(fluid, w, h, metresHigh / h, settings);
        if (settings.openEdges) _sim.Clear(settings.inflow);
        _view = new RenderTexture(1280, 720, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { enableRandomWrite = true, hideFlags = HideFlags.HideAndDontSave };
        _view.Create();
        _walls = new Texture2D(w, h, TextureFormat.RGBAHalf, false, true) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        _wallCells = new Color[w * h];
        Vector2 size = _sim.Size;
        if (which == Setup.RisingSmoke) Wall(new Vector2(size.x * 0.5f, size.y * 0.52f), size.y * 0.09f);
        if (which == Setup.WindPastObstacles)
        {
            Wall(new Vector2(size.x * 0.22f, size.y * 0.52f), size.y * 0.08f);
            Wall(new Vector2(size.x * 0.52f, size.y * 0.27f), size.y * 0.06f);
            Wall(new Vector2(size.x * 0.55f, size.y * 0.76f), size.y * 0.05f);
        }
        _wallsChanged = true;
    }

    void Wall(Vector2 at, float radius)
    {
        int w = _sim.width, h = _sim.height; float c = _sim.cell; int r = Mathf.CeilToInt(radius / c), ci = (int)(at.x / c), cj = (int)(at.y / c);
        for (int j = Mathf.Max(0, cj - r); j <= Mathf.Min(h - 1, cj + r); j++)
            for (int i = Mathf.Max(0, ci - r); i <= Mathf.Min(w - 1, ci + r); i++)
                if ((new Vector2((i + 0.5f) * c, (j + 0.5f) * c) - at).sqrMagnitude <= radius * radius) _wallCells[j * w + i] = new Color(1f, 0f, 0f, 1f);
        _wallsChanged = true;
    }

    void Update()
    {
        for (int i = 0; i < 3; i++) if (Input.GetKeyDown(KeyCode.Alpha1 + i)) { Begin((Setup)i); break; }
        if (_sim == null) return;
        if (Input.GetKeyDown(KeyCode.N)) _show = (FluidSim2D.View)(((int)_show + 1) % 4);
        if (Input.GetKeyDown(KeyCode.Space)) _paused = !_paused;
        if (Input.GetKeyDown(KeyCode.R)) Begin(setup);
        if (Input.GetKeyDown(KeyCode.C)) { System.Array.Clear(_wallCells, 0, _wallCells.Length); _wallsChanged = true; }
        if (Input.GetKeyDown(KeyCode.H)) _help = !_help;
        Vector2 size = _sim.Size, m = Scale(Input.mousePosition, size);
        if (Input.GetMouseButton(1)) Wall(m, 0.12f);
        if (_wallsChanged) { _wallsChanged = false; _walls.SetPixels(_wallCells); _walls.Apply(false); _sim.SetSolid(_walls); }

        const float dt = 1f / 60f;   // fixed steps: the same fluid at any frame rate
        _late = Mathf.Min(_late + Time.deltaTime, 3f * dt);
        if (Input.GetMouseButton(0) && !_paused)
        {
            Vector2 v = Input.GetMouseButtonDown(0) ? Vector2.zero : (m - _mouse) / Mathf.Max(Time.deltaTime, 1e-3f);
            Color c = Color.HSVToRGB(Mathf.Repeat(_time * 0.07f, 1f), 0.75f, 1f) * 0.12f;
            _sim.Add(m, 0.22f, Vector2.ClampMagnitude(v, 8f) * 0.35f, c, setup == Setup.RisingSmoke ? 1.5f : 0f);
        }
        _mouse = m;
        for (; _late >= dt && !_paused; _late -= dt) { Sources(size); _sim.Step(dt); _time += dt; }
        _sim.Draw(_view, _show, _show == FluidSim2D.View.Dye ? 1.3f : _show == FluidSim2D.View.Velocity ? 0.4f : _show == FluidSim2D.View.Pressure ? 1.2f : 0.08f);
    }

    static Vector2 Scale(Vector3 mouse, Vector2 size) => new Vector2(mouse.x / Mathf.Max(1, Screen.width) * size.x, mouse.y / Mathf.Max(1, Screen.height) * size.y);

    // What each setup lets in, per step of 1/60 s.
    void Sources(Vector2 size)
    {
        if (setup == Setup.RisingSmoke)
        {
            float sway = 0.12f * Mathf.Sin(_time * 1.3f) + 0.07f * Mathf.Sin(_time * 3.1f);
            _sim.Add(new Vector2(size.x * 0.5f + sway, 0.35f), 0.28f, new Vector2(sway * 0.3f, 0.02f), new Color(0.045f, 0.043f, 0.04f), 0.9f);
        }
        else if (setup == Setup.StirredBox)
        {
            for (int k = 0; k < 2; k++)
            {
                float a = _time * 0.5f + Mathf.PI * k; var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                _sim.Add(size * 0.5f + new Vector2(d.x * 2.6f, d.y * 1.6f), 0.25f, new Vector2(-d.y, d.x) * 0.12f, k == 0 ? new Color(0.03f, 0.012f, 0.004f) : new Color(0.004f, 0.016f, 0.03f));
            }
        }
        else
            for (int k = 0; k < 9; k++)
                _sim.Add(new Vector2(0.15f, size.y * (k + 0.5f) / 9f), 0.09f, Vector2.zero, Color.HSVToRGB(0.5f + 0.045f * k, 0.6f, 1f) * 0.16f);
    }

    void OnGUI()
    {
        if (_view == null) return;
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _view, ScaleMode.StretchToFill, false);
        if (!_help) return;
        GUI.Box(new Rect(10, 10, 470, 172), GUIContent.none);
        GUI.Label(new Rect(18, 14, 454, 80), $"{setup}   showing {_show}   {_sim.width} x {_sim.height} cells   {1f / Mathf.Max(1e-4f, Time.smoothDeltaTime):F0} fps\n" +
            "1 box   2 smoke   3 wind past obstacles     N picture   R restart\nLeft mouse stirs, right mouse draws walls, C clears them\nSpace pause   H hide this");
        Row(0, "swirls", ref settings.vorticity, 0f, 3f); Row(1, "thickness", ref settings.viscosity, 0f, 0.05f);
        float it = settings.pressureIterations; Row(2, "pressure steps", ref it, 1f, 100f); settings.pressureIterations = Mathf.RoundToInt(it);
    }

    static void Row(int k, string name, ref float v, float lo, float hi)
    {
        float y = 92 + k * 26;
        GUI.Label(new Rect(18, y, 110, 22), name); v = GUI.HorizontalSlider(new Rect(130, y + 6, 250, 18), v, lo, hi); GUI.Label(new Rect(390, y, 80, 22), v.ToString("0.###"));
    }
}
