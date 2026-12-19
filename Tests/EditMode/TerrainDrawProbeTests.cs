using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Vertex pulling, Task 4 probes, run once in the plan's Task 7 Editor
    // session. They decide two things the terrain's indirect draws rely on:
    //   - what GetCommandID(0) returns inside
    //     RenderPrimitivesIndexedIndirect(commandCount, startCommand) on this
    //     platform (TerrainDrawList.CommandIds must equal it);
    //   - that a draw issued from beginCameraRendering reaches that camera's
    //     render (MCChunkManager.OnBeginCameraRendering), and is consumed by it.
    // Shaders/TerrainCommandIdProbe.shader: command c covers pixel column c of
    // a 4x1 RFloat target and writes GetCommandID(0) + _TerrainCommandBase.
    // Rendered through a URP SingleCameraRequest, as the water's planar
    // reflection is (WaterSystem.RenderReflection). Written offline: UNRUN.
    [Explicit, Category("GPU")]
    public class TerrainDrawProbeTests
    {
        const string kShader = "Hidden/MarchingCubes/Tests/CommandIdProbe";
        static readonly int kProbeVerts = Shader.PropertyToID("_ProbeVerts");
        static readonly int kCommandBase = Shader.PropertyToID("_TerrainCommandBase");

        Camera _cam;
        RenderTexture _rt;
        Material _mat;
        GraphicsBuffer _verts, _indices, _args;
        MaterialPropertyBlock _mpb;
        Action<ScriptableRenderContext, Camera> _hook;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var shader = Shader.Find(kShader);
            Assert.IsNotNull(shader, kShader);
            Assert.IsTrue(shader.isSupported, kShader + " is not supported here");
            _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _mpb = new MaterialPropertyBlock();

            _rt = new RenderTexture(4, 1, 0, RenderTextureFormat.RFloat) { filterMode = FilterMode.Point, name = "CommandIdProbe" };
            Assert.IsTrue(_rt.Create(), "RFloat target");

            // The water's request camera: rendered only by request, no
            // shadows, post or anti-aliasing (nothing may filter the ids).
            _cam = WaterSystem.CreateReflectionCamera();
            _cam.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.75f, 0.75f, 0.75f, 1f); // never an integer, gamma or linear
            _cam.allowHDR = true;  // an LDR intermediate would clamp the ids to 1
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = 100f;
            _cam.cullingMask = ~0;

            // Command c: a clip-space quad over column c (x in [-1 + c/2, -1 + (c+1)/2]), z mid-range.
            var v = new Vector4[16];
            var idx = new int[24];
            for (int c = 0; c < 4; c++)
            {
                float x0 = -1f + 0.5f * c, x1 = x0 + 0.5f;
                v[c * 4 + 0] = new Vector4(x0, -1f, 0.5f, 1f);
                v[c * 4 + 1] = new Vector4(x0, 1f, 0.5f, 1f);
                v[c * 4 + 2] = new Vector4(x1, 1f, 0.5f, 1f);
                v[c * 4 + 3] = new Vector4(x1, -1f, 0.5f, 1f);
                int[] quad = { 0, 1, 2, 0, 2, 3 };
                for (int k = 0; k < 6; k++) idx[c * 6 + k] = c * 4 + quad[k];
            }
            _verts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 16, 16);
            _verts.SetData(v);
            _indices = new GraphicsBuffer(GraphicsBuffer.Target.Index, 24, 4);
            _indices.SetData(idx);
            var args = new GraphicsBuffer.IndirectDrawIndexedArgs[4];
            for (int c = 0; c < 4; c++)
                args[c] = new GraphicsBuffer.IndirectDrawIndexedArgs { indexCountPerInstance = 6, instanceCount = 1, startIndex = (uint)(c * 6) };
            _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 4, GraphicsBuffer.IndirectDrawIndexedArgs.size);
            _args.SetData(args);
        }

        [TearDown]
        public void TearDown()
        {
            if (_hook != null) RenderPipelineManager.beginCameraRendering -= _hook;
            _hook = null;
            if (_cam != null) UnityEngine.Object.DestroyImmediate(_cam.gameObject);
            if (_rt != null) { _rt.Release(); UnityEngine.Object.DestroyImmediate(_rt); }
            if (_mat != null) UnityEngine.Object.DestroyImmediate(_mat);
            _verts?.Dispose();
            _indices?.Dispose();
            _args?.Dispose();
        }

        void Issue(int startCommand, int commandCount, int commandBase)
        {
            _mpb.SetBuffer(kProbeVerts, _verts);
            _mpb.SetInteger(kCommandBase, commandBase);
            var rp = new RenderParams(_mat)
            {
                camera = _cam,
                layer = 0,
                worldBounds = new Bounds(new Vector3(0f, 0f, 5f), Vector3.one * 20f), // in front of the camera
                matProps = _mpb,
            };
            Graphics.RenderPrimitivesIndexedIndirect(rp, MeshTopology.Triangles, _indices, _args, commandCount, startCommand);
        }

        float[] Render()
        {
            Assert.IsTrue(TerrainDrawList.RenderSingleCameraForTest(_cam, _rt), "the pipeline refused the render request");
            var req = AsyncGPUReadback.Request(_rt, 0, TextureFormat.RFloat);
            req.WaitForCompletion();
            Assert.IsFalse(req.hasError, "readback");
            return req.GetData<float>().ToArray();
        }

        static bool IsId(float x) => x >= 0f && x <= 3f && x == Mathf.Round(x);

        static string Show(float[] px) => $"({px[0]}, {px[1]}, {px[2]}, {px[3]})";

        // Four commands, drawn with startCommand 2, commandCount 2, base 0.
        // Columns 2 and 3 read (2, 3): Absolute (expected: InitIndirectDrawArgs
        // indexes the whole args buffer with GetCommandID); (0, 1): Relative;
        // (0, 0): PerDraw.
        [Test]
        public void CommandId_StartCommand_Mode()
        {
            Issue(2, 2, 0);
            float[] px = Render();
            Assert.IsTrue(IsId(px[2]) && IsId(px[3]), $"commands 2 and 3 were not drawn: {Show(px)}");
            Assert.IsFalse(IsId(px[0]) || IsId(px[1]), $"commands 0 and 1 were drawn but are outside the range: {Show(px)}");

            TerrainDrawList.CommandIdMode found;
            if (px[2] == 2f && px[3] == 3f) found = TerrainDrawList.CommandIdMode.Absolute;
            else if (px[2] == 0f && px[3] == 1f) found = TerrainDrawList.CommandIdMode.Relative;
            else if (px[2] == 0f && px[3] == 0f) found = TerrainDrawList.CommandIdMode.PerDraw;
            else { Assert.Fail($"unrecognised command ids {Show(px)}"); return; }
            Debug.Log($"[TerrainDrawProbe] GetCommandID(0) mode on {SystemInfo.graphicsDeviceType}: {found} {Show(px)}");
            Assert.AreEqual(TerrainDrawList.CommandIds, found, "set TerrainDrawList.CommandIds to the mode found (plan Task 7 step 3)");
        }

        // A draw issued inside beginCameraRendering for the camera shows in
        // that camera's own render (how MCChunkManager draws pulled terrain).
        [Test]
        public void BeginCameraRendering_DrawReachesCamera()
        {
            int calls = 0;
            _hook = (ctx, c) =>
            {
                if (c != _cam) return;
                calls++;
                Issue(0, 4, 0);
            };
            RenderPipelineManager.beginCameraRendering += _hook;
            float[] px = Render();
            Assert.AreEqual(1, calls, "beginCameraRendering fired once for the camera");
            for (int c = 0; c < 4; c++)
                Assert.IsTrue(IsId(px[c]), $"column {c} not drawn by the beginCameraRendering draw: {Show(px)}");
        }

        // A camera rendered twice in one frame (the water reflection, a Scene
        // view repaint) must not draw the first render's terrain again in the
        // second: TerrainDrawList re-issues every render, and its per-camera
        // buffers already hold the second render's commands.
        [Test]
        public void SecondRender_SameFrame_DoesNotRedraw()
        {
            Issue(0, 4, 0);
            float[] first = Render();
            for (int c = 0; c < 4; c++) Assert.IsTrue(IsId(first[c]), $"first render: column {c} not drawn {Show(first)}");
            float[] second = Render();
            for (int c = 0; c < 4; c++)
                Assert.IsFalse(IsId(second[c]), $"the draw was consumed by the first render, yet column {c} shows in the second: {Show(second)}. " +
                                               "TerrainDrawList would then double-draw a camera that renders twice in a frame.");
        }
    }
}
