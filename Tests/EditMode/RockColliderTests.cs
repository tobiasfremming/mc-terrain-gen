using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // RockColliderStreamer driven by a fake instance source (species 0 Stone, 1 Boulder, 2 Block), so no
    // scatter or terrain is needed. One fixed arrangement per test.
    public class RockColliderTests
    {
        readonly List<Object> _made = new List<Object>();
        readonly List<PlantInstanceRef> _world = new List<PlantInstanceRef>();
        RockColliderStreamer _s;
        RockPrototypeSet[] _sets;

        [SetUp]
        public void SetUp()
        {
            _sets = new[] { Set(RockSizeClass.Stone), Set(RockSizeClass.Boulder), Set(RockSizeClass.Block) };
            var go = new GameObject("RockColliderTest") { hideFlags = HideFlags.HideAndDontSave };
            _made.Add(go);
            _s = go.AddComponent<RockColliderStreamer>();
            _s.prototypeLookup = i => _sets[i];
            _s.instanceSource = (box, into) => into.AddRange(_world);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
            _world.Clear();
        }

        RockPrototypeSet Set(RockSizeClass c)
        {
            var set = ScriptableObject.CreateInstance<RockPrototypeSet>();
            set.hideFlags = HideFlags.HideAndDontSave;
            set.style = RockStylePresets.Create("Granite");
            set.sizeClass = c;
            set.variantCount = 2;
            set.seed = 3;
            set.Ensure(true);
            _made.Add(set); _made.Add(set.style);
            return set;
        }

        void Add(int species, Vector3 pos, float scale, int variant = 0)
            => _world.Add(new PlantInstanceRef { species = species, variant = variant, matrix = Matrix4x4.TRS(pos, Quaternion.identity, Vector3.one * scale) });

        [Test]
        public void CollidersOnlyForBouldersInRange()
        {
            Add(0, new Vector3(5, 0, 0), 0.4f);     // a Stone, close: never
            Add(1, new Vector3(10, 0, 0), 1f);      // a Boulder in range
            Add(1, new Vector3(50, 0, 0), 1f);      // a Boulder past 40 m
            Add(2, new Vector3(50, 0, 0), 4f);      // a Block at 46 m from the surface: in range
            Add(2, new Vector3(80, 0, 0), 4f);      // a Block at 76 m: out

            _s.Poll(Vector3.zero);
            _s.ProcessPending();

            Assert.AreEqual(2, _s.ActiveCount);
            Assert.AreEqual(2, _s.CreatedCount);
            foreach (var c in _s.GetComponentsInChildren<MeshCollider>())
            {
                Assert.IsTrue(c.convex, "rock colliders are convex hulls");
                Assert.IsNotNull(c.sharedMesh);
            }
        }

        [Test]
        public void Pool_ReusesColliders()
        {
            Add(1, new Vector3(10, 0, 0), 1f);
            _s.Poll(Vector3.zero);
            _s.ProcessPending();
            Assert.AreEqual(1, _s.CreatedCount);

            _s.Poll(new Vector3(500, 0, 0));        // out of range: released to the pool
            _s.ProcessPending();
            Assert.AreEqual(0, _s.ActiveCount);

            _s.Poll(Vector3.zero);                  // back: the pooled collider is reused
            _s.ProcessPending();
            Assert.AreEqual(1, _s.ActiveCount);
            Assert.AreEqual(1, _s.CreatedCount, "no second collider was made");
        }

        [Test]
        public void NoGcAfterWarmup()
        {
            for (int i = 0; i < 5; i++) Add(1, new Vector3(5 + i * 3, 0, 0), 1f, i % 2);
            for (int i = 0; i < 3; i++) { _s.Poll(Vector3.zero); _s.ProcessPending(); }
            Assert.AreEqual(5, _s.ActiveCount);

            GcAllocs.AssertCounterWorks();
            int allocs = GcAllocs.Count(() => { _s.Poll(Vector3.zero); _s.ProcessPending(); });
            Assert.AreEqual(0, allocs, "a steady-state poll allocates nothing");
        }

        [Test]
        public void Budget_AtMost8NewCollidersPerFrame()
        {
            for (int i = 0; i < 20; i++) Add(1, new Vector3(2 + i, 0, 0), 1f, i % 2);
            _s.Poll(Vector3.zero);

            Assert.AreEqual(8, _s.ProcessPending());
            Assert.AreEqual(8, _s.ActiveCount);
            Assert.AreEqual(8, _s.ProcessPending());
            Assert.AreEqual(4, _s.ProcessPending());
            Assert.AreEqual(20, _s.ActiveCount);
        }
    }
}
