using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// The tone curve and the exposure the sky brings with it into any scene.
public class SkyPostTests
{
    static SkySettings Sky => AssetDatabase.LoadAssetAtPath<SkySettings>("Assets/TerrainGen/Config/Sky/Sky.asset");

    [Test]
    public void TheSkyHasItsProfile_WithOneCurveAndItsExposure()
    {
        Assert.IsNotNull(Sky.post); int curves = 0;
        foreach (var c in Sky.post.components) if (c is Tonemapping && c.active) curves++;
        Assert.AreEqual(1, curves);
        Assert.IsTrue(Sky.post.TryGet(out ColorAdjustments grade)); Assert.AreEqual(2.45f, grade.postExposure.value, 1e-4f);
    }

    [Test]
    public void ItLiesOverTheScenesOwn_AndLeavesNothing()
    {
        var profile = ScriptableObject.CreateInstance<VolumeProfile>(); var go = new GameObject("scene's") { hideFlags = HideFlags.HideAndDontSave }; Volume sky = null;
        var stack = VolumeManager.instance.CreateStack();
        try
        {
            profile.Add<Tonemapping>().mode.Override(TonemappingMode.Neutral); profile.Add<Vignette>().intensity.Override(0.2f);
            var own = go.AddComponent<Volume>(); own.isGlobal = true; own.priority = 0f; own.sharedProfile = profile;
            Assert.AreEqual(TonemappingMode.Neutral, Curve(stack, out float ev, out _)); Assert.AreEqual(0f, ev, 1e-4f);
            sky = SkySystem.MakePost(Sky.post);
            Assert.AreEqual(TonemappingMode.ACES, Curve(stack, out ev, out float vignette)); Assert.AreEqual(2.45f, ev, 1e-4f); Assert.AreEqual(0.2f, vignette, 1e-4f);     // what it says nothing about stays
            Object.DestroyImmediate(sky.gameObject);
            Assert.AreEqual(TonemappingMode.Neutral, Curve(stack, out ev, out _)); Assert.AreEqual(0f, ev, 1e-4f);
        }
        finally { if (sky != null) Object.DestroyImmediate(sky.gameObject); Object.DestroyImmediate(go); Object.DestroyImmediate(profile); VolumeManager.instance.DestroyStack(stack); }
    }

    [Test]
    public void ASceneThatHasIt_IsFound_WhileItIsOn()
    {
        var post = ScriptableObject.CreateInstance<VolumeProfile>(); Volume hidden = null; var own = new GameObject("scene's").AddComponent<Volume>();
        try
        {
            own.isGlobal = true; own.sharedProfile = post;
            Assert.IsTrue(SkySystem.SceneHas(post));
            own.enabled = false; Assert.IsFalse(SkySystem.SceneHas(post));
            hidden = SkySystem.MakePost(post); Assert.IsFalse(SkySystem.SceneHas(post));     // the sky's own is not the scene's
            Assert.IsNull(SkySystem.MakePost(null));
        }
        finally { if (hidden != null) Object.DestroyImmediate(hidden.gameObject); Object.DestroyImmediate(own.gameObject); Object.DestroyImmediate(post); }
    }

    static TonemappingMode Curve(VolumeStack stack, out float exposure, out float vignette)
    {
        VolumeManager.instance.Update(stack, null, 1);
        exposure = stack.GetComponent<ColorAdjustments>().postExposure.value; vignette = stack.GetComponent<Vignette>().intensity.value;
        return stack.GetComponent<Tonemapping>().mode.value;
    }
}
