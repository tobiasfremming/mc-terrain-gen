using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // The renderer runs SSAO from depth + normals (PC_Renderer), so URP builds _CameraDepthTexture from the
    // DepthNormals prepass. A shader with a DepthOnly pass but no DepthNormals pass is then missing from the
    // depth texture: water over it looks infinitely deep (opaque from above, black underwater) and SSAO
    // ignores it. This pins that every project shader that writes depth also has the DepthNormals pass.
    public class DepthNormalsPassTests
    {
        [Test]
        public void EveryDepthOnlyShader_AlsoHasDepthNormals()
        {
            var missing = new List<string>();
            var lightMode = new ShaderTagId("LightMode");
            foreach (string guid in AssetDatabase.FindAssets("t:Shader", new[] { "Assets/TerrainGen/Shaders" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null) continue;
                bool depthOnly = false, depthNormals = false;
                for (int i = 0; i < shader.passCount; i++)
                {
                    string mode = shader.FindPassTagValue(i, lightMode).name;
                    if (mode == "DepthOnly") depthOnly = true;
                    if (mode == "DepthNormals") depthNormals = true;
                }
                if (depthOnly && !depthNormals) missing.Add(path);
            }
            Assert.That(missing, Is.Empty, "shaders that write depth but are missing from the DepthNormals prepass");
        }
    }
}
