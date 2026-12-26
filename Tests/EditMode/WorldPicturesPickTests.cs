using NUnit.Framework;
using UnityEngine;

// Pictures of far trees the graphics card chooses (WorldPick.compute, PickPictures). Runs in Unity only
public class WorldPicturesPickTests
{
    [Test] public void Card_ChoosesWhatIsInTheView()
    {
        ComputeShader c = null;
#if UNITY_EDITOR
        c = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/WorldPick.compute");
#endif
        if (!WorldPick<WorldTreePictures.Spot>.Can(c, "PickPictures")) Assert.Ignore("no compute shaders here"); var all = new WorldTreePictures.Spot[90]; for (int i = 0; i < 90; i++) all[i] = new WorldTreePictures.Spot { at = new Vector3(i % 10, 0f, i < 60 ? 50f : i < 80 ? -50f : 900f), scale = 1f, what = 0u }; var view = new Plane[6]; for (int i = 0; i < 6; i++) view[i] = new Plane { normal = Vector3.forward, distance = 0f }; var frame = new Vector4[64]; frame[0] = new Vector4(3f, 5f, 10f, 0f);
        using var pick = new WorldPick<WorldTreePictures.Spot>(c, "PickPictures", 20, 1, "Spot"); pick.Begin(); var blocks = pick.Put(all, 0, 90, s => s.at); pick.Ask(blocks, 0u); pick.Make(0, 90); int Go() { Assert.IsTrue(pick.Pick(null, Vector3.zero, view, false, 0f, g => 6, (cmd, cs, k) => { cmd.SetComputeVectorArrayParam(cs, "_Frame", frame); cmd.SetComputeFloatParam(cs, "_Reach", 500f); })); UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests(); return pick.Got(0); }
        Assert.AreEqual(60, Go()); Assert.AreEqual(30, pick.Outside); var one = all[7]; one.what |= 1u << 31; pick.Change(blocks, 7, one); Assert.AreEqual(59, Go()); pick.Change(blocks, 7, all[7]); Assert.AreEqual(60, Go());
    }
}
