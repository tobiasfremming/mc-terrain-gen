using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

// What every part of the sky gets, made once a frame by SkySystem. Mirrors the globals of Shaders/Sky/SkyShared.hlsl.
public struct SkyFrame
{
    public SkySettings settings;
    public double clock;            // world seconds (WindSystem.Clock when there is one)
    public double days;             // days of the world, whole at local midnight; never leaps as dayOfYear does. A day or an hour set by hand is in it
    public float dt, worldDt;       // s since the last frame: real, and on the world clock
    public float hour, dayOfYear, latitude;   // latitude in degrees, + north
    public Vector3 toSun, toMoon;
    public float moonLit;           // 0..1
    public float exposure;          // radiance -> scene brightness
    public Vector3 camera;          // world, m
    public float cameraKm, seaLevel;   // altitude (km), world y of the sea (m)
    public bool jumped;             // the clock or the camera jumped: throw histories away
}

// One part of the sky (atmosphere, clouds, aurora, weather, air). SkySystem owns them and calls them in order.
public interface ISkyModule
{
    // Once a frame from SkySystem.LateUpdate: simulation, global textures and constants. Not per camera.
    void Tick(in SkyFrame f, CommandBuffer cmd);
    // Per game or scene camera, inside the render graph, after opaques and before transparents. State that belongs to a camera is kept per camera.
    void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f);
    void Dispose();
}
