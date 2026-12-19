using UnityEngine;

// The underwater view for the live water field (2026-12-19 caustics/underwater diagnosis, part 1). The old view was
// built on WaterSystem's registered bodies, and field water registers none, so since the labs switched to the field the
// camera never went "under water". This feeds the same machinery from the field:
//   every frame, WaterField.SampleColumn(camera) (the field's small column probe around the camera's column, NOT the
//   129 x 129 query gather, which this no longer keeps alive: final review Important 2) says
//   whether the camera is under the water of its own layer (a cave layer under a lake column answers for the cave);
//   under = within the near plane's half-height of the surface or below it, as WaterSystem.FindUnderwaterBody.
//   The answer publishes the globals WaterSystem/WaterUnderwater use (_UnderwaterActive, _UnderwaterPlane = flat plane
//   at the surface, absorption / scatter / turbidity = the surface renderer's look; cave layers' scatter scaled by its
//   cave ambient), so the existing fog quad (WaterUnderwater.shader) and the surface's underside (WaterFieldSurface
//   FragBelow) work unchanged. With a WaterSystem in the scene, WaterSystem.UpdateUnderwater publishes it (it runs after
//   this and owns the camera's fog component); without one, this component does both.
//   The probe answers 1-3 frames behind the camera and has a gap when it (re)starts or the camera leaves the probed
//   columns: the last answer is held for holdSeconds, so the fog does not drop out and come back.
// Caveat: the fog's plane is one flat level for the whole screen (the surface at the camera's column), while field water
// is a height field (rivers slope); fine within a few metres of one surface.
[DefaultExecutionOrder(9990)]   // after camera controllers, before WaterSystem (10000) and WaterUnderwater (10010)
[RequireComponent(typeof(WaterField))]
public sealed class WaterFieldUnderwater : MonoBehaviour
{
    public struct View { public bool active, sky; public float level; }

    [Tooltip("Seconds the last answer is kept while the field has no query data for the camera's column (the gather's restart gap).")]
    public float holdSeconds = 0.5f;
    [Tooltip("The fog shader (MarchingCubes/WaterUnderwater) when there is no WaterSystem. Found by name when unset.")]
    public Shader underwaterShader;

    // The enabled instance (the labs run one field).
    public static WaterFieldUnderwater Active { get; private set; }

    WaterField _field;
    WaterFieldSurfaceRenderer _surface;
    View _view;
    float _lastDataAt = float.NegativeInfinity;
    WaterUnderwater _fog;
    bool _published;
    int _logged = -1;

    public View Current => _view;
    WaterField Field => _field != null ? _field : (_field = GetComponent<WaterField>());

    void OnEnable() => Active = this;

    void OnDisable()
    {
        if (Active == this) Active = null;
        _view = default;
        if (_published) { WaterSystem.PublishUnderwaterGlobals(false, default, default, default, default); _published = false; }
        if (_fog != null) _fog.enabled = false;
    }

    void LateUpdate()
    {
        var ws = WaterSystem.Instance;
        bool viaSystem = ws != null && ws.isActiveAndEnabled;
        Camera cam = viaSystem && ws.viewCamera != null ? ws.viewCamera : Camera.main;
        if (cam == null) { _view = default; }
        else UpdateFor(cam.transform.position, WaterSystem.NearPlaneHalfHeight(cam), Time.realtimeSinceStartup);
        int state = _view.active ? 1 : 0;
        if (state != _logged)
        {
            _logged = state;
            if (_view.active) Debug.Log($"[WaterFieldUnderwater] Camera under field water: level {_view.level:F2}, {(_view.sky ? "open sky" : "cave")} layer, camera {cam.transform.position}");
        }
        if (viaSystem) return;   // WaterSystem.UpdateUnderwater publishes it and switches the fog (it runs after this)
        PublishNow();
        if (cam == null) return;
        if (_view.active)
        {
            if (_fog == null || _fog.gameObject != cam.gameObject)
            {
                if (_fog != null) _fog.enabled = false;
                _fog = cam.GetComponent<WaterUnderwater>();
                if (_fog == null) _fog = cam.gameObject.AddComponent<WaterUnderwater>();
            }
            if (_fog.shader == null) _fog.shader = underwaterShader;
            _fog.enabled = true;
        }
        else if (_fog != null) _fog.enabled = false;
    }

    // The camera test for one frame at `now` (s): asks the field's column probe for the camera's column (never the query
    // gather) and decides with Decide.
    public View UpdateFor(Vector3 camPos, float nearMargin, float now)
    {
        var f = Field;
        if (f == null || f.Sim == null) { _view = default; _lastDataAt = float.NegativeInfinity; return _view; }
        var s = f.SampleColumn(camPos);
        _view = Decide(_view, f.HasColumnData(camPos), s, camPos.y, nearMargin, now, ref _lastDataAt, holdSeconds);
        return _view;
    }

    // The decision, pure (tests): with query data, under = the camera's layer has water whose surface is at most
    // nearMargin under the camera; without data (the probe's restart gap) the previous answer stands for holdSeconds.
    public static View Decide(View prev, bool hasData, WaterField.WaterSample s, float camY, float nearMargin, float now,
                              ref float lastDataAt, float holdSeconds)
    {
        if (hasData)
        {
            lastDataAt = now;
            return s.valid && camY <= s.surface + nearMargin ? new View { active = true, sky = s.sky, level = s.surface } : default;
        }
        return now - lastDataAt <= holdSeconds ? prev : default;
    }

    // Writes the underwater globals for the current answer (WaterSystem calls this when it owns the camera's fog).
    public void PublishNow()
    {
        if (!_view.active)
        {
            WaterSystem.PublishUnderwaterGlobals(false, default, default, default, default);
            _published = false;
            return;
        }
        if (_surface == null) _surface = GetComponent<WaterFieldSurfaceRenderer>();
        Vector3 abs = _surface != null ? _surface.absorption : new Vector3(0.35f, 0.08f, 0.05f);
        Color sc = _surface != null ? _surface.scatterColor : new Color(0.04f, 0.16f, 0.18f, 1f);
        Color tc = _surface != null ? _surface.turbidityColor : new Color(0.1f, 0.2f, 0.14f, 1f);
        float turb = _surface != null ? _surface.turbidity : 0.05f;
        // a cave layer's water is lit by its dim ambient only (the surface shader's _CaveAmbient), not the sky's SH
        float lit = _view.sky ? 1f : (_surface != null ? _surface.caveAmbient : 0.02f);
        // raw vectors, as the surface's material values (SetColor would convert sRGB -> linear)
        WaterSystem.PublishUnderwaterGlobals(true, new Vector4(0f, 1f, 0f, _view.level), new Vector4(abs.x, abs.y, abs.z, 0f),
                                             new Vector4(sc.r * lit, sc.g * lit, sc.b * lit, sc.a),
                                             new Vector4(tc.r * lit, tc.g * lit, tc.b * lit, Mathf.Max(0f, turb)));
        _published = true;
    }
}
