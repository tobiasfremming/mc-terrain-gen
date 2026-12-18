using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // TAA on the view cameras the project configures, never on its helper cameras (CameraAntialiasing).
    public class CameraAntialiasingTests
    {
        GameObject _root;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
        }

        [Test]
        public void ConfigureMain_SetsTemporal_WithItsPrerequisites()
        {
            _root = new GameObject("cam");
            var cam = _root.AddComponent<Camera>();
            cam.allowMSAA = true;
            CameraAntialiasing.ConfigureMain(cam);
            Assert.That(CameraAntialiasing.IsTemporal(cam), Is.True);
            Assert.That(cam.allowMSAA, Is.False, "URP skips TAA on an MSAA camera");
            Assert.That(cam.allowDynamicResolution, Is.False, "URP skips TAA with dynamic resolution");
        }

        [Test]
        public void ConfigureMain_KeepExplicitChoice_UpgradesACameraWithNoAa()
        {
            _root = new GameObject("cam");
            var cam = _root.AddComponent<Camera>();
            Assert.That(CameraAntialiasing.IsNone(cam), Is.True, "a fresh camera has no AA");
            CameraAntialiasing.ConfigureMain(cam, keepExplicitChoice: true);
            Assert.That(CameraAntialiasing.IsTemporal(cam), Is.True);
        }

        [Test]
        public void ConfigureViewCameras_TaaOnTheViewCamera_NoneOnATargetTextureCamera()
        {
            _root = new GameObject("Player");
            var view = new GameObject("Main Camera").AddComponent<Camera>();
            view.transform.SetParent(_root.transform);
            var rt = new RenderTexture(16, 16, 16);
            try
            {
                var helper = new GameObject("Bake Camera").AddComponent<Camera>();
                helper.transform.SetParent(_root.transform);
                helper.targetTexture = rt;
                CameraAntialiasing.ConfigureViewCameras(_root);
                Assert.That(CameraAntialiasing.IsTemporal(view), Is.True, "the view camera");
                Assert.That(CameraAntialiasing.IsNone(helper), Is.True, "a camera rendering into a texture");
                helper.targetTexture = null;
            }
            finally { Object.DestroyImmediate(rt); }
        }

        [Test]
        public void WaterReflectionCamera_HasNoAntialiasing()
        {
            Camera refl = WaterSystem.CreateReflectionCamera();
            try
            {
                Assert.That(CameraAntialiasing.IsNone(refl), Is.True, "planar reflection: no TAA history, jitter would shimmer");
                Assert.That(CameraAntialiasing.IsTemporal(refl), Is.False);
            }
            finally { Object.DestroyImmediate(refl.gameObject); }
        }
    }
}
