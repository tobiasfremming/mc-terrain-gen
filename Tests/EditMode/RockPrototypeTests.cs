using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class RockPrototypeTests
    {
        static RockPrototypeSet Make(RockSizeClass c)
        {
            var style = ScriptableObject.CreateInstance<RockStyle>(); // field initialisers = a plain style
            var set = ScriptableObject.CreateInstance<RockPrototypeSet>();
            set.style = style; set.sizeClass = c; set.variantCount = 3; set.seed = 7;
            set.Ensure(true);
            return set;
        }

        [Test]
        public void Ensure_BuildsVariantsWithThreeLods()
        {
            var set = Make(RockSizeClass.Boulder);
            Assert.AreEqual(3, set.variants.Length);
            Assert.AreEqual(3, set.LodCount);
            foreach (var v in set.variants)
            {
                Assert.AreEqual(3, v.lods.Length);
                foreach (var m in v.lods) Assert.IsTrue(m != null && m.vertexCount > 0);
                Assert.Greater(v.lods[0].triangles.Length, v.lods[2].triangles.Length);
            }
            Object.DestroyImmediate(set);
        }

        [Test]
        public void ScaleRange_MatchesSizeClass()
        {
            var set = Make(RockSizeClass.Block);
            var sp = new PlantSpecies();
            set.ConfigureSpecies(sp);
            Assert.AreEqual(0.5f * RockSizeClassInfo.SizeRange(RockSizeClass.Block), sp.scaleRange);   // diameter 4-12 m -> scale (radius) 2-6
            Assert.AreSame(set, sp.prototypes);
            Object.DestroyImmediate(set);
        }

        [Test]
        public void NoImpostor_CullsAtDrawDistance()
        {
            var set = Make(RockSizeClass.Stone);
            var sp = new PlantSpecies();
            set.ConfigureSpecies(sp);
            Assert.IsFalse(set.HasImpostor);
            Assert.IsNull(set.variants[0].impostor);
            Assert.AreEqual(45f, sp.cullDistance);
            Assert.AreEqual(sp.cullDistance, sp.impostorDistance);
            Object.DestroyImmediate(set);
        }
    }
}
