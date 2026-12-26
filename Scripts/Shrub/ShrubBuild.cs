using System;
using System.Collections.Generic;
using System.Threading;
using LSystems;
using UnityEngine;
using UnityEngine.Rendering;
using Stopwatch = System.Diagnostics.Stopwatch;

// ShrubSpecies + seed -> ShrubData: branch table, leaf volumes, leaf records,
// bark mesh. Built once per variant; nothing here runs per frame.
//
//   grammar --rewrite/turtle--> LSkeleton
//     segments            -> working segments (fit to the height range)
//     V(r, e) markers     -> leaf volumes on the twig they end, plus a few thin
//                            twigs run into each volume (a leader and side twigs
//                            off it) so the leaves have something to sit on
//     leaves              -> placed ALONG those twigs, alternate, inside the
//                            ellipsoid, capped to the species budget
//   then every segment is sorted by chain depth (parents first), and the bark
//   is swept along the axes.
//
// BARK. One tube per AXIS (a run of segments that continue each other at the
// same level), not per segment and not per node: rings along an axis share a
// rotation-minimising frame, so the bark never twists, and every axis keeps
// one ring size so rings stitch. Thick axes are swept along a Hermite curve
// through the nodes (kinks stay, joints are rounded); thin ones straight, so
// anything placed on the segment LINE sits on the bark. A lateral axis does
// NOT reuse its parent's ring (PlantMeshBuilder does, which makes the child a
// cone from the parent's width): it starts with its own ring sunk inside the
// parent, then a collar - wider at the joint, easing to its own radius over a
// couple of radii - so a fork reads as one piece of wood with a bark ridge,
// and stays closed when the child sways about its pivot. Radius gets a smooth
// lump noise along the axis and a slight two-lobe ovality. UVs are metres
// (isotropic), see ShrubBarkGeometry.
//
// Managed only below Build/CreateBarkMesh (no Quaternion.AngleAxis /
// LookRotation / Mesh), so BuildFromSkeleton(createMesh: false) runs in an
// offline harness too.
public static class ShrubBuild
{
    public const char VolumeSymbol = 'V';

    // The leaf shell + volume core A/B (shrub shell-core plan 2026-12-22; GrassLab key 7 / the F4 row "7 shell+core on"):
    // false builds every species as before the plan (no shell placement, no cores) whatever its shellInner. Read at build
    // time only: a change takes a rebuild (GrassLab respawns its shrubs). Default OFF since the user's look pass
    // (2026-12-22: the cores read as dark random clumps; their lighting pass waits on the user): true is the comparison.
    public static bool ShellCoreEnabled = false;

    // Clump cards A/B (GPU trees plan 2026-12-23, Task 7b): false builds every species without cards (the loose leaves at
    // maxLeaves, placed as before) whatever its clumpCards. Read at build time only.
    public static bool ClumpCardsEnabled = true;
    // Task 7c A/B: frond cards on the pines (off = the 7b clump cards), the merged crown on the oak (off = cards per pad)
    public static bool FrondCardsEnabled = true;
    public static bool CrownFieldEnabled = true;
    // Task 7h A/B: the oak's leafy-twig cards (off = the merged crown's round cards)
    public static bool TwigCardsEnabled = true;
    // Task 7j cloud clumps A/B: false = the cards along the twigs whatever the species' cloudClumps. Read at build time only.
    public static bool CloudClumpsEnabled = true;
    // the twig cards are built and drawn: ShrubLook.UsesTwigs and HideTwigBark (fix round 1: twig bark only hides when
    // the sprays that carry the twig are there - not with the clump-card A/B off, nor when fronds take over)
    public static bool TwigsDrawn(ShrubBuildSettings s) =>
        s != null && s.clumpCards && s.twigCards && !(s.frondCards && FrondCardsEnabled) && ClumpCardsEnabled && TwigCardsEnabled;

    // Trunk sections A/B (GPU trees plan 2026-12-23, Task 2; ShrubTrunk): false sweeps every ring round (the old
    // arithmetic) whatever the species' ridge / buttress / fork-swell knobs. Read at build time only.
    public static bool TrunkSectionsEnabled = true;

    // Gnarl deformers A/B (GPU trees plan 2026-12-23, Task 3; ShrubGnarl): false leaves the swept bark as it is whatever
    // the species' twist / noise / knot / sinew knobs. Read at build time only.
    public static bool GnarlEnabled = true;

    // Trunk spline A/B (GPU trees plan 2026-12-23, Task 3c; ShrubSpline): false builds the unbent skeleton whatever the
    // species' trunk curve / coil / lean knobs. Read at build time only.
    public static bool TrunkSplineEnabled = true;

    // Bark damage A/B (GPU trees plan 2026-12-23, Task 4; ShrubDamage): false sweeps undamaged bark whatever the species'
    // shari knobs. Read at build time only.
    public static bool DamageEnabled = true;

    // Task 7i A/B (ShrubForces, ShrubRingOpt): false builds without geometry forces / collision, or without adaptive rings,
    // whatever the species' knobs. Read at build time only (the harness and the plots compare with them).
    public static bool ForcesEnabled = true;
    public static bool RingOptEnabled = true;

    public static TurtleSettings Turtle
    {
        get
        {
            TurtleSettings t = TurtleSettings.Default;
            t.initialWidth = 0.03f;
            return t;
        }
    }

    // groundAt: the ground under this variant in its OBJECT space (height at object x, z; ShrubGround.ObjectGround makes
    // one from a world height function and the instance's transform); null = flat y = 0. Only tipClearance uses it.
    // Synchronous (tests, the harness, one-off builds): Job + BuildMaths + CreateMeshes, the same steps BuildMany runs.
    public static ShrubData Build(ShrubSpecies species, uint seed, Func<float, float, float> groundAt = null)
    {
        BuildJob job = Job(species, seed, groundAt);
        ShrubData d = BuildMaths(in job);
        CreateMeshes(d, job.name);
        return d;
    }

    // ---- threaded builds (GPU trees plan Task 7e) -----------------------------------------------------------------
    // One build's inputs as plain managed data, read from the species on the MAIN thread: a worker never touches the
    // ScriptableObject (its name, its == null, its lazily parsed grammar). The grammar is parsed here (EnsureParsed is
    // locked, but parsing first keeps the workers to pure maths), the build settings object is shared read-only.
    public struct BuildJob
    {
        public LSystemGrammar grammar;
        public int iterations;
        public ShrubBuildSettings settings;
        public ShrubLeafShape leafShape;
        public uint seed;
        public Func<float, float, float> groundAt;   // must be thread-safe if the job runs on a worker (BuildMany)
        public string name;                          // the species' name, for the mesh names
        public ShrubForces.Shape[] shapes;           // Task 7i: external force shapes (object space; read-only on a worker)
        public float barkPad;                        // Task 7i: the shader's max bark displacement (barkDisplace x max(mean, 1 - mean)), metres
    }

    public static BuildJob Job(ShrubSpecies species, uint seed, Func<float, float, float> groundAt = null)
    {
        if (species == null) throw new ArgumentNullException(nameof(species));
        if (species.grammar == null) throw new ArgumentException("ShrubSpecies '" + species.name + "' has no grammar", nameof(species));
        LSystemGrammar g = species.grammar.Grammar;
        if (g == null || !species.grammar.IsValid)
            throw new InvalidOperationException("Shrub grammar '" + species.grammar.name + "' does not parse: " + string.Join("; ", species.grammar.Errors));
        return new BuildJob
        {
            grammar = g,
            iterations = species.iterationsOverride >= 0 ? species.iterationsOverride : species.grammar.EffectiveIterations,
            settings = species.build ?? new ShrubBuildSettings(),
            leafShape = species.leafShape,
            seed = seed,
            groundAt = groundAt,
            name = species.name,
            barkPad = Mathf.Max(0f, species.barkDisplace) * (species.barkHeightMean > 0f ? Mathf.Max(species.barkHeightMean, 1f - species.barkHeightMean) : 1f),
        };
    }

    // Grammar -> turtle -> BuildFromSkeleton(createMesh: false): managed maths only (the turtle's Quaternion.AngleAxis /
    // LookRotation are IsThreadSafe natives), so it runs on any thread. No Mesh: CreateMeshes on the main thread.
    public static ShrubData BuildMaths(in BuildJob job)
    {
        long t0 = Stopwatch.GetTimestamp();
        var rw = new LSystemRewriter();
        LModuleString word = rw.Rewrite(job.grammar, job.iterations, job.seed, 0u);
        LSkeleton skel = TurtleInterpreter.Build(word, Turtle);
        long t1 = Stopwatch.GetTimestamp();
        ShrubData d = BuildFromSkeleton(skel, job.settings, job.seed, false, job.groundAt, job.leafShape, job.shapes);
        d.Truncated = rw.Truncated;
        d.BarkPad = job.barkPad;
        d.Times.grammar += t1 - t0;
        d.Times.total = Stopwatch.GetTimestamp() - t0;   // the whole maths (BuildFromSkeleton's own total is inside it)
        return d;
    }

    // The bark meshes from the build's streams (main thread: Mesh is a Unity object). name: the species', for the mesh
    // name (null = unnamed, as BuildFromSkeleton(createMesh: true) leaves them).
    // near false: without the finest bark (ShrubSystem draws the next one until SetNearBark brings it)
    public static void CreateMeshes(ShrubData d, string name = null, bool near = true)
    {
        if (d == null || d.BarkGeometry == null) return;
        long t0 = Stopwatch.GetTimestamp();
        d.Bark = near || d.BarkLodGeometry.Length == 0 ? CreateBarkMesh(d.BarkGeometry) : null;
        d.BarkLods = new Mesh[d.BarkLodGeometry.Length];
        for (int l = 0; l < d.BarkLodGeometry.Length; l++) d.BarkLods[l] = CreateBarkMesh(d.BarkLodGeometry[l]);
        if (name != null && d.Bark != null) d.Bark.name = "ShrubBark " + name + " #" + d.Seed;
        long dt = Stopwatch.GetTimestamp() - t0;
        d.Times.mesh += dt;
        d.Times.total += dt;
    }

    // The maths of every job on dedicated worker Threads (NOT Task.Run: a blocking threadpool worker has crashed Mono in
    // this project, see PlantScatter), the caller's thread waiting; results in job order, so the outcome does not depend
    // on which worker took which job (each build is a pure function of its job: bit-identical to BuildMaths in a loop).
    // No meshes: call CreateMeshes per result on the main thread. A job that throws leaves null and its exception in
    // errors[i]. threads <= 0: ProcessorCount - 1 (at least 1, at most the job count); 1 = on the caller's thread.
    // a worker's stack, as deep as the main thread's (a deep grammar / recursive walk must not overflow only off-thread)
    const int WorkerStackBytes = 16 * 1024 * 1024;

    public static ShrubData[] BuildMany(IReadOnlyList<BuildJob> jobs, int threads, out Exception[] errors)
    {
        int n = jobs != null ? jobs.Count : 0;
        var results = new ShrubData[n];
        var errs = new Exception[n];
        errors = errs;
        if (n == 0) return results;
        if (threads <= 0) threads = Environment.ProcessorCount - 1;
        threads = Math.Max(1, Math.Min(threads, n));
        int next = -1;
        void Work()
        {
            for (int i = Interlocked.Increment(ref next); i < n; i = Interlocked.Increment(ref next))
            {
                try { results[i] = BuildMaths(jobs[i]); }
                catch (Exception e) { errs[i] = e; }
            }
        }
        if (threads == 1) { Work(); return results; }
        var workers = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            workers[t] = new Thread(Work, WorkerStackBytes) { IsBackground = true, Name = "ShrubBuild worker " + t };
            workers[t].Start();
        }
        foreach (Thread w in workers) w.Join();
        return results;
    }

    // Ground-aware tips: the shortest cut tip segment (metres); a shorter stub is dropped and the cane ends a node earlier.
    const float TipMinSegment = 0.03f;

    // Ground-aware tips: how far p is above the tip floor (the ground under it + clearance), object space.
    static float AboveTipFloor(Vector3 p, Func<float, float, float> groundAt, float clearance) =>
        p.y - ((groundAt != null ? groundAt(p.x, p.z) : 0f) + clearance);

    // Where the line a -> b (fa > 0 >= fb above the floor) meets the floor: bisection on the true ground (it is not
    // linear along the line), then the secant inside the last bracket. Deterministic (fixed iteration count).
    static float TipFloorCrossing(Vector3 a, Vector3 b, float fa, float fb, Func<float, float, float> groundAt, float clearance)
    {
        float lo = 0f, hi = 1f;
        for (int k = 0; k < 24; k++)
        {
            float m = 0.5f * (lo + hi);
            float fm = AboveTipFloor(Vector3.LerpUnclamped(a, b, m), groundAt, clearance);
            if (fm > 0f) { lo = m; fa = fm; } else { hi = m; fb = fm; }
        }
        return lo + (hi - lo) * (fa / Mathf.Max(1e-12f, fa - fb));
    }

    public static Mesh CreateBarkMesh(ShrubBarkGeometry g)
    {
        var mesh = new Mesh();
        mesh.hideFlags = HideFlags.DontSaveInEditor; // derived data, never into a scene
        mesh.indexFormat = g.Positions.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(g.Positions);
        mesh.SetNormals(g.Normals);
        mesh.SetTangents(g.Tangents);
        mesh.SetUVs(0, g.Uv0);
        mesh.SetUVs(1, g.Uv1);
        if (g.Uv2 != null) mesh.SetUVs(2, g.Uv2);   // joint fillets (ShrubJoint): other segment + weights
        if (g.Uv3 != null) mesh.SetUVs(3, g.Uv3);
        mesh.SetTriangles(g.Indices, 0, true);
        return mesh;
    }

    // ---- working data ----------------------------------------------------------------

    struct WSeg
    {
        public int from, to;      // into _p
        public float r0, r1;
        public int parent;        // -1 root
        public int level;
        public float attachT;     // on the parent; 1 for a continuation
        public bool cont;         // continues its parent's axis
        public bool volumeTwig;
        public int depth;         // chain depth
        // Task 5 (ShrubDamage.ChooseBreaks; all false without breaks)
        public bool dead;         // dry wood: a jin's subtree, the dead apex and its branches, a dead stub
        public bool deadRoot;     // the start of a dead lateral (a jin, a dead stub): its parent gets the wound
        public bool jin;          // a picked jin's start (ShrubData.JinAxes)
        public bool apex;         // the dead apex' first segment (ShrubData.DeadApex)
        public bool brokenTip;    // the cut end of a broken limb (the jagged cap)
    }

    struct WVolume
    {
        public Vector3 centre, radii, attach;
        public Quaternion rot;
        public int attachSeg;
        public float r;
        public uint hash;
        public int twigStart, twigCount;  // into _twigs
        public int wantLeaves;
        public float sizeT;
        public int pairs; public float angle, lift;   // placed leaves (ShrubBuildSettings.placedLeaves)
        public bool core;                 // shell + core volume (ShellCore)
        public bool clump;                // clump cards (Task 7b): its loose leaves sit in the band over the cards
    }

    struct WTwig
    {
        public int segStart, segCount;    // consecutive working segments
        public float length;
    }

    // leafShape (GPU trees plan Task 7; the species' look): NeedleCard records start on their twig (petiole 0), every other
    // shape builds as before (Blade and Lobed share the hazel's placement, bit for bit).
    public static ShrubData BuildFromSkeleton(LSkeleton skel, ShrubBuildSettings s, uint seed, bool createMesh,
                                              Func<float, float, float> groundAt = null, ShrubLeafShape leafShape = ShrubLeafShape.Blade,
                                              ShrubForces.Shape[] shapes = null)
    {
        if (skel == null) throw new ArgumentNullException(nameof(skel));
        if (s == null) s = new ShrubBuildSettings();
        ShrubBuildTimes times = default;   // Task 7e: per-stage ticks (diagnostics only)
        long tick, tStart = Stopwatch.GetTimestamp();

        var P = new List<Vector3>(skel.Nodes.Count + 1024);
        var W = new List<WSeg>(skel.Segments.Count + 1024);
        var V = new List<WVolume>();
        var tw = new List<WTwig>();

        float fit = FitScale(skel, s);
        // leaf shell + volume core (off: shellInner 0, or ShellCoreEnabled false: nothing below changes)
        bool shell = ShellCoreEnabled && s.shellInner > 0f;
        // clump cards (Task 7b; off: clumpCards false or ClumpCardsEnabled false: nothing below changes)
        bool clump = ClumpCardsEnabled && s.clumpCards;

        // -- grammar segments: parent, continuation, level ---------------------------
        for (int i = 0; i < skel.Nodes.Count; i++) P.Add(skel.Nodes[i].Position * fit);
        // Task 7c fix 1: the tree's height for the frond youth test, on the UNBENT skeleton (a swept trunk is lower)
        float rawTop = 0f;
        foreach (Vector3 p in P) rawTop = Mathf.Max(rawTop, p.y);
        // trunk spline (Task 3c): bend the fitted skeleton before anything is built from it; markerRot = the rotation each
        // node was carried with (null: off, nothing below changes)
        Quaternion[] markerRot = TrunkSplineEnabled && ShrubSpline.Active(s) ? ShrubSpline.Warp(skel, P, s, seed) : null;
        // olive braid (Task 13 round 2): strand stems (U markers) wound round one wandering axis; only with the species'
        // braid knob on (the pine grammars use U as a production symbol), else nothing changes
        if (TrunkSplineEnabled && ShrubBraid.Active(skel, s)) ShrubBraid.Apply(skel, P, s, seed, fit, ref markerRot);
        // wind bias (Task 3d, windswept): the grammar laterals turn toward the downwind side, after the trunk warp (same
        // switch: a skeleton-level bend); off = nothing below changes
        if (TrunkSplineEnabled && ShrubSpline.BiasActive(s)) ShrubSpline.Bias(skel, P, s, ref markerRot, seed);
        // geometry forces + branch collision (Task 7i items 3, 6; ShrubForces): limbs bent into the crown's lobes, around
        // external shapes and away from each other, the same skeleton-level way; off = nothing below changes
        if (ForcesEnabled && ShrubForces.Active(s, shapes)) ShrubForces.Apply(skel, P, s, fit, ref markerRot, seed, shapes);
        var endingAt = new int[skel.Nodes.Count];
        for (int i = 0; i < endingAt.Length; i++) endingAt[i] = -1;
        var contChild = new List<int>(skel.Segments.Count + 1024);
        float rs = 0.5f * s.radiusScale * fit;
        // Rooting canes (bramble; off for the hazel, where every segment is kept and W index = skeleton index): a level 0
        // axis that has risen tipMinRise and comes back down is cut where it passes tipBuryDepth below the ground; its
        // end node is dead, so its continuation, laterals and markers there and beyond are dropped.
        bool rootTips = s.rootCaneTips;
        float buryY = -Mathf.Max(0f, s.tipBuryDepth);
        // tipClearance > 0 (ground-aware tips, bramble plan 2026-12-22 Task 2): the cut is where the cane's own path first
        // comes down to the looked-up ground + tipClearance instead (the segment is shortened along its line: no kink).
        bool clearTips = rootTips && s.tipClearance > 0f;
        float clearY = clearTips ? s.tipClearance : 0f;
        float groundY0 = clearTips && groundAt != null ? groundAt(0f, 0f) : 0f;   // the rise is measured from the crown's ground
        // Broken branches and jin (Task 5, ShrubDamage.ChooseBreaks): skeleton picks; off (the hazel / bramble) = none, and
        // nothing below changes. A cut segment is shortened along its line and its end node is dead (as a rooted cane tip:
        // its continuation, laterals and markers there and beyond are dropped); a dead segment (a jin's subtree, the dead
        // apex) is thinned by jinThin and carries no foliage.
        // (Task 7c: a grammar's J-marked dead fork snag breaks too, whatever the chances)
        ShrubDamage.Breaks brk = DamageEnabled && (ShrubDamage.BreaksActive(s) || ShrubDamage.HasSnag(skel)) ? ShrubDamage.ChooseBreaks(skel, fit, s, seed) : new ShrubDamage.Breaks { apex = -1 };
        bool breaks = brk.Any;
        float[] cutAt = null; bool[] cutBroken = null, jinStart = null;
        if (breaks)
        {
            cutAt = new float[skel.Segments.Count]; cutBroken = new bool[skel.Segments.Count]; jinStart = new bool[skel.Segments.Count];
            for (int k = 0; k < brk.cutSeg.Length; k++) { cutAt[brk.cutSeg[k]] = brk.cutFrac[k]; cutBroken[brk.cutSeg[k]] = brk.cutBroken[k]; }
            foreach (int j in brk.jinAxes) jinStart[j] = true;
        }
        float jinThin = Mathf.Clamp(s.jinThin, 0.2f, 1f);
        bool[] deadNode = rootTips || breaks ? new bool[skel.Nodes.Count] : null;
        var gDepth = new List<int>(skel.Segments.Count);       // the skeleton Depth of each working segment
        var axisTop = rootTips ? new List<float>(skel.Segments.Count) : null;
        var grounded = new List<int>();
        for (int i = 0; i < skel.Segments.Count; i++)
        {
            LSkeletonSegment g = skel.Segments[i];
            if (deadNode != null && deadNode[g.From]) { deadNode[g.To] = true; continue; }
            var w = new WSeg
            {
                from = g.From, to = g.To,
                r0 = Mathf.Max(s.minRadius, g.WidthFrom * rs),
                r1 = Mathf.Max(s.minRadius, g.WidthTo * rs),
                parent = endingAt[g.From], attachT = 1f,
            };
            int wi = W.Count;
            if (w.parent >= 0 && gDepth[w.parent] == g.Depth && contChild[w.parent] < 0)
            {
                w.cont = true;
                w.level = W[w.parent].level;
                contChild[w.parent] = wi;
            }
            else
            {
                w.level = w.parent >= 0 ? W[w.parent].level + 1 : 0;
                if (s.placedLeaves && w.level > 0) w.level = Mathf.Clamp(w.level, 3, 4);   // leaf stalks: green, and as springy as twigs
                // The turtle's WidthFrom here is the PARENT's width at the node:
                // taken literally it would make the child a cone. Start from its
                // own width; the collar does the flare.
                w.r0 = w.r1 * 1.06f;
            }
            if (breaks)
            {
                bool pDead = w.parent >= 0 && W[w.parent].dead;
                if (pDead || jinStart[i] || i == brk.apex)
                {
                    w.dead = true;
                    w.jin = !pDead && jinStart[i];
                    w.apex = i == brk.apex;
                    w.deadRoot = w.jin;
                    if (!w.apex) w.r0 = Mathf.Max(s.minRadius, w.r0 * jinThin);   // the apex starts at the living leader's width
                    w.r1 = Mathf.Max(s.minRadius, w.r1 * jinThin);
                }
                if (cutAt[i] > 0f)
                {
                    float tc = cutAt[i];
                    P[g.To] = Vector3.LerpUnclamped(P[g.From], P[g.To], tc);
                    w.r1 = Mathf.Lerp(w.r0, w.r1, tc);
                    deadNode[g.To] = true;
                    w.brokenTip = cutBroken[i] && !w.dead;
                }
            }
            if (rootTips)
            {
                float top = Mathf.Max(w.cont ? axisTop[w.parent] : P[g.From].y, P[g.To].y);
                float ya = P[g.From].y, yb = P[g.To].y;
                if (clearTips)
                {
                    float fa = AboveTipFloor(P[g.From], groundAt, clearY), fb = AboveTipFloor(P[g.To], groundAt, clearY);
                    if (w.level == 0 && top - groundY0 >= s.tipMinRise && fa > 0f && fb <= 0f)
                    {
                        float tc = TipFloorCrossing(P[g.From], P[g.To], fa, fb, groundAt, clearY);
                        if (w.cont && tc * (P[g.To] - P[g.From]).magnitude < TipMinSegment)
                        {
                            // the cut would leave a stub: the wind's ground clamp turns a short tip segment fast (its turn
                            // per height change ~ 1 / length), so the previous segment is stretched to the cut point
                            // instead (its node moves < TipMinSegment; what sprouts there moves with it) and ends the cane
                            P[g.From] = Vector3.LerpUnclamped(P[g.From], P[g.To], tc);
                            deadNode[g.To] = true;
                            contChild[w.parent] = -1;   // set above: the parent is the axis end again
                            if (!grounded.Contains(w.parent)) grounded.Add(w.parent);
                            continue;
                        }
                        P[g.To] = Vector3.LerpUnclamped(P[g.From], P[g.To], tc);
                        w.r1 = Mathf.Lerp(w.r0, w.r1, tc);
                        deadNode[g.To] = true;
                        grounded.Add(wi);
                    }
                }
                else if (w.level == 0 && top >= s.tipMinRise && ya > buryY && yb <= buryY)
                {
                    float tc = (ya - buryY) / Mathf.Max(1e-6f, ya - yb);
                    P[g.To] = Vector3.LerpUnclamped(P[g.From], P[g.To], tc);
                    w.r1 = Mathf.Lerp(w.r0, w.r1, tc);
                    deadNode[g.To] = true;
                    grounded.Add(wi);
                }
                axisTop.Add(top);
            }
            endingAt[g.To] = wi;
            W.Add(w);
            gDepth.Add(g.Depth);
            contChild.Add(-1);
        }
        if (rootTips)
        {
            // a cane that ran out of segments after it had already passed below the ground counts as rooted too
            for (int wi = 0; wi < W.Count; wi++)
                if (W[wi].level == 0 && contChild[wi] < 0 && axisTop[wi] >= s.tipMinRise + groundY0 && !grounded.Contains(wi)
                    && (clearTips ? AboveTipFloor(P[W[wi].to], groundAt, 0f) < 0f : P[W[wi].to].y < 0f))
                    grounded.Add(wi);
        }
        int grammarSegs = W.Count;

        // -- leaf volumes and their twigs ----------------------------------------------
        List<int> bearing = s.placedLeaves ? new List<int>() : null;   // the segments whose tip carries flowers or fruit
        for (int m = 0; m < skel.Markers.Count; m++)
        {
            LSkeletonMarker mk = skel.Markers[m];
            if (bearing != null && mk.Symbol == 'W' && mk.Node >= 0 && mk.Node < endingAt.Length && endingAt[mk.Node] >= 0) bearing.Add(endingAt[mk.Node]);
            if (mk.Symbol != VolumeSymbol) continue;
            int a = mk.Node >= 0 && mk.Node < endingAt.Length ? endingAt[mk.Node] : -1;
            if (a < 0) continue; // a V with no segment under it: nothing to ride on
            if (deadNode != null && deadNode[mk.Node]) continue;                      // on a buried cane tip / past a cut
            if (W[a].dead) continue;                                                  // dead wood carries no foliage
            if (s.volumeMinHeight > 0f && P[W[a].to].y < s.volumeMinHeight) continue;   // too near the ground
            var rng = new LRandom(seed, 0x5A170000u + (uint)V.Count);

            Quaternion q = Normalized(mk.Orientation);
            if (markerRot != null) q = Normalized(markerRot[mk.Node] * q);
            Vector3 fwd = q * Vector3.forward, up = q * Vector3.up;
            float r = Mathf.Max(0.02f, skel.GetMarkerParam(mk, 0, 0.15f) * fit * s.volumeScale);
            float e = Mathf.Max(0.5f, skel.GetMarkerParam(mk, 1, 1.4f));
            var radii = new Vector3(r, r * s.volumeFlatten, r * e);
            Vector3 attach = P[W[a].to];
            var vol = new WVolume
            {
                attach = attach,
                radii = radii,
                rot = q,
                centre = attach + fwd * (radii.z * s.volumeAhead) + up * (radii.y * s.volumeLift),
                attachSeg = a,
                r = r,
                hash = Hash(seed, 0xB01u + (uint)V.Count),
                sizeT = Mathf.Clamp01((r - 0.08f) / 0.18f),
            };
            vol.twigStart = tw.Count;
            if (s.placedLeaves)
            {
                vol.pairs = Mathf.Max(0, Mathf.RoundToInt(skel.GetMarkerParam(mk, 2, 0f)));
                vol.angle = skel.GetMarkerParam(mk, 3, 55f) * Mathf.Deg2Rad;
                vol.lift = skel.GetMarkerParam(mk, 4, 0f);
                Vector3 foot = P[W[a].from];
                float forth = vol.pairs > 0 ? 0.5f * (attach - foot).magnitude + 0.5f * r * Mathf.Cos(vol.angle) : 0.55f * r, across = vol.pairs > 0 ? r * Mathf.Sin(vol.angle) : 0.45f * r;
                vol.radii = new Vector3(Mathf.Max(0.02f, across), Mathf.Max(0.02f, 0.3f * r), Mathf.Max(0.02f, forth));
                vol.centre = vol.pairs > 0 ? 0.5f * (attach + foot) + fwd * (0.5f * r * Mathf.Cos(vol.angle)) : attach + fwd * (0.5f * r);
                vol.wantLeaves = Mathf.Max(1, 2 * vol.pairs);
                V.Add(vol);
                continue;
            }
            vol.wantLeaves = Mathf.Max(s.minLeavesPerVolume, Mathf.RoundToInt(EllipsoidArea(radii) * s.leavesPerSquareMetre));
            vol.core = shell && vol.wantLeaves >= s.coreMinLeaves;
            vol.clump = clump && !vol.core;
            AddVolumeTwigs(ref vol, ref rng, s, P, W, contChild, tw, vol.core ? s.shellTwigReach : vol.clump ? ClumpTwigReach : 0f);
            vol.twigCount = tw.Count - vol.twigStart;
            if (s.leavesPerTwigMetre > 0f && !clump)
            {
                float shoots = 0f;
                for (int j = vol.twigStart; j < tw.Count; j++) shoots += tw[j].length;
                vol.wantLeaves = Mathf.Max(s.minLeavesPerVolume, Mathf.RoundToInt(shoots * s.leavesPerTwigMetre));
            }
            V.Add(vol);
        }

        // dead stubs (Task 5): a broken limb with no foliage left on it (nor on anything it still carries) dies - dry wood
        // from its base, the wound on its parent, its jagged end kept
        int deadStubs = 0;
        if (breaks)
        {
            var carries = new bool[W.Count];
            foreach (WVolume vol in V) for (int c = vol.attachSeg; c >= 0 && !carries[c]; c = W[c].parent) carries[c] = true;
            var stub = new bool[W.Count];
            for (int wi = 0; wi < W.Count; wi++)
            {
                if (!W[wi].brokenTip) continue;
                int st = wi;
                while (W[st].cont && W[st].parent >= 0) st = W[st].parent;
                if (carries[st] || W[st].parent < 0) continue;
                stub[st] = true; deadStubs++;
            }
            if (deadStubs > 0)
                for (int wi = 0; wi < W.Count; wi++)
                {
                    WSeg w = W[wi];
                    bool start = stub[wi], inside = !start && w.parent >= 0 && stub[w.parent];
                    if (!start && !inside) continue;
                    stub[wi] = true;
                    w.dead = true; w.deadRoot = start;
                    W[wi] = w;
                }
        }

        // -- leaf budget ---------------------------------------------------------------------
        int[] leafCount = s.placedLeaves ? V.ConvertAll(q => q.wantLeaves).ToArray() : AllocateLeaves(V, s, clump ? s.leavesOverClumps : s.maxLeaves);
        // shell volumes: decided on the plain allocation (fix round 1: a core needs enough leaves around it to hide it).
        // A candidate whose plain count reaches coreMinLeaves keeps shellLeafFraction of it, never fewer than
        // coreShellMinLeaves (nor more than the plain count); one below it is no core volume (plain placement, plain count,
        // on its pushed-out twigs).
        if (shell)
            for (int v = 0; v < V.Count; v++)
            {
                if (!V[v].core) continue;
                int plain = leafCount[v];
                if (plain < s.coreMinLeaves) { var w = V[v]; w.core = false; V[v] = w; continue; }
                int want = Mathf.RoundToInt(plain * Mathf.Clamp(s.shellLeafFraction, 0.05f, 1f));
                leafCount[v] = Mathf.Clamp(want, Mathf.Min(plain, Mathf.Max(1, s.coreShellMinLeaves)), plain);
            }
        if (Mathf.Max(s.leafletsPerLeaf.x, s.leafletsPerLeaf.y) > 1) TrimToWholeLeaves(leafCount, s);

        // -- chain depth, sort parents first --------------------------------------------
        int n = W.Count;
        int maxDepth = 0, maxLevel = 0;
        for (int i = 0; i < n; i++)
        {
            WSeg w = W[i];
            if (w.parent >= i) throw new InvalidOperationException("ShrubBuild: segment " + i + " has parent " + w.parent + " (must come first)");
            w.depth = w.parent < 0 ? 0 : W[w.parent].depth + 1;
            W[i] = w;
            if (w.depth > maxDepth) maxDepth = w.depth;
            if (w.level > maxLevel) maxLevel = w.level;
        }
        var depthStart = new int[maxDepth + 2];
        for (int i = 0; i < n; i++) depthStart[W[i].depth + 1]++;
        for (int d = 0; d <= maxDepth; d++) depthStart[d + 1] += depthStart[d];
        var newIdx = new int[n];
        var fill = (int[])depthStart.Clone();
        for (int i = 0; i < n; i++) newIdx[i] = fill[W[i].depth]++;   // stable within a depth
        var S = new WSeg[n];
        var cont = new int[n];
        for (int i = 0; i < n; i++)
        {
            WSeg w = W[i];
            if (w.parent >= 0) w.parent = newIdx[w.parent];
            S[newIdx[i]] = w;
            cont[newIdx[i]] = contChild[i] >= 0 ? newIdx[contChild[i]] : -1;
        }

        // -- branch table (side vectors are filled by the bark pass) ----------------------
        var segs = new ShrubSegment[n];
        var along = new float[n];
        var axisStart = new int[n];
        float maxR0 = 1e-6f;
        for (int i = 0; i < n; i++) maxR0 = Mathf.Max(maxR0, S[i].r0);
        for (int i = 0; i < n; i++)
        {
            WSeg w = S[i];
            Vector3 a = P[w.from], b = P[w.to];
            Vector3 d = b - a;
            float len = d.magnitude;
            Vector3 axis = len > 1e-6f ? d / len : (w.parent >= 0 ? (Vector3)segs[w.parent].axisRadius0 : Vector3.up);
            int p = w.parent;
            along[i] = p < 0 ? 0f : along[p] + segs[p].pivotLength.w * (w.cont ? 1f : w.attachT);
            axisStart[i] = w.cont && p >= 0 ? axisStart[p] : i;
            float stiff = w.r0 / maxR0;
            float windStiff = Mathf.Max(0.0005f, stiff * stiff);
            if (s.caneStiffness > 0f && w.level == 0) windStiff = Mathf.Max(windStiff, Mathf.Min(1f, s.caneStiffness));   // rooted canes
            segs[i] = new ShrubSegment
            {
                pivotLength = new Vector4(a.x, a.y, a.z, len),
                axisRadius0 = new Vector4(axis.x, axis.y, axis.z, w.r0),
                sideRadius1 = new Vector4(0f, 0f, 0f, w.r1),
                wind = new Vector4(windStiff, along[i], Hash01(Hash(seed, 0xA515u + (uint)axisStart[i])), w.cont ? 1f : w.attachT),
                parent = p,
                level = w.level,
                chainDepth = w.depth,
                axisStart = axisStart[i],
            };
        }

        // -- bark ----------------------------------------------------------------------------
        // Bark damage (Task 4, ShrubDamage): a damaged tree's strips live in its segments' frames (the LOD0 side vectors),
        // so a side pre-pass sweeps LOD0 once (geometry dropped; the real LOD0 sweep writes the same sides again) before
        // they are chosen. Undamaged: no pre-pass, shari null, every ring as before.
        // Broken branches and jin (Task 5): per axis its dead zone (a dead axis all dry; the leader dry from the dead apex
        // up; a broken limb's splintered end), and a wound strip on the parent of each dead lateral, after the strips (the
        // same pre-pass frames). No breaks: zones null, nothing changes.
        ShrubDamage.DeadZone[] zones = null;
        List<int> woundRoots = null;
        if (breaks)
        {
            zones = new ShrubDamage.DeadZone[n];
            woundRoots = new List<int>();
            for (int s0 = 0; s0 < n; s0++)
            {
                if (S[s0].cont && S[s0].parent >= 0) continue;   // not an axis start
                if (S[s0].dead)
                {
                    zones[s0] = ShrubDamage.AllDead();
                    if (S[s0].deadRoot && S[s0].parent >= 0) woundRoots.Add(s0);
                    continue;
                }
                int last = s0, apexSeg = -1;
                for (int c = s0; c >= 0; c = cont[c]) { last = c; if (apexSeg < 0 && S[c].dead) apexSeg = c; }
                if (apexSeg >= 0)
                {
                    float r = S[apexSeg].r0;
                    zones[s0] = ShrubDamage.DryFrom(along[apexSeg], 1.2f * r, 0.8f * r, s.callusLift, Hash(seed, 0xDEA5u));
                }
                else if (S[last].brokenTip)
                {
                    float r = Mathf.Max(s.minRadius, S[last].r1), end = along[last] + segs[last].pivotLength.w;
                    zones[s0] = ShrubDamage.DryFrom(end - (1f + 0.5f * Mathf.Max(0f, s.breakJag)) * r, 0.7f * r, 0.6f * r, s.callusLift, Hash(seed, 0xB4E5u + (uint)last));
                }
            }
        }
        ShrubDamage.Strip[] shari = null;
        int shariCount = 0;
        if (DamageEnabled && (ShrubDamage.Active(s) || breaks))
        {
            tick = Stopwatch.GetTimestamp();
            SweepBark(S, cont, segs, along, P, s, BarkLod.Full(s), seed);
            times.sweep += Stopwatch.GetTimestamp() - tick;
            bool[] deadAxis = null;
            if (breaks) { deadAxis = new bool[n]; for (int i = 0; i < n; i++) deadAxis[i] = S[i].dead; }
            shari = ShrubDamage.ChooseStrips(segs, cont, s, seed, deadAxis);
            shariCount = shari != null ? shari.Length : 0;
            if (breaks) shari = ShrubDamage.AddWounds(shari, segs, cont, woundRoots, s, seed);
        }
        // broken ends (Task 5): the sweep records each one's last ring; the caps are built after the gnarl deform, from the
        // deformed ring (null without breaks: nothing recorded)
        var caps = breaks ? new[] { new List<BreakCapReq>(), new List<BreakCapReq>(), new List<BreakCapReq>() } : null;
        // Joint fillets (Task 3e, ShrubJoint): which forks get one, and the densify windows LOD0 / LOD1 sweep with; off = null,
        // nothing below changes
        ShrubJoint.Plan joints = null;
        if (ShrubJoint.Active(s))
        {
            var eligible = new bool[n];
            for (int i = 0; i < n; i++)
            {
                WSeg w = S[i];
                if ((w.cont && w.parent >= 0) || w.parent < 0 || w.volumeTwig) continue;   // lateral axis starts only
                int pa = axisStart[w.parent];
                if (S[pa].volumeTwig || w.r0 < s.straightBelowRadius || S[pa].r0 < s.straightBelowRadius) continue;   // swept curved
                eligible[i] = true;
            }
            joints = ShrubJoint.Prepare(segs, cont, eligible, s);
        }
        tick = Stopwatch.GetTimestamp();
        ShrubBarkGeometry bark = SweepBark(S, cont, segs, along, P, s, BarkLod.Full(s), seed, shari, zones, caps?[0], joints);
        // Distance LODs (ShrubRenderer cross-fades them): fewer ring sides and rings, then the thinnest axes and the
        // twigs inside the leaf volumes dropped. Same UV1 (segment id, t) streams, so every LOD sways identically.
        var barkLods = new[] { SweepBark(S, cont, segs, along, P, s, BarkLod.Mid(s), seed, shari, zones, caps?[1], joints), SweepBark(S, cont, segs, along, P, s, BarkLod.Far(s), seed, shari, zones, caps?[2]) };
        times.sweep += Stopwatch.GetTimestamp() - tick;
        // Gnarl (twist, gnarl noise, knots, sinew; ShrubGnarl): one field, every bark LOD deformed alike; off = skipped.
        bool gnarl = ShrubGnarl.Active(s);
        ShrubGnarl.Field gfCaps = default;
        tick = Stopwatch.GetTimestamp();
        if (gnarl)
        {
            ShrubGnarl.Field gf = ShrubGnarl.Prepare(segs, cont, s, seed);
            ShrubGnarl.Deform(ref bark, in gf, segs);
            ShrubGnarl.Deform(ref barkLods[0], in gf, segs);
            ShrubGnarl.Deform(ref barkLods[1], in gf, segs);
            gfCaps = gf;
        }
        times.deform += Stopwatch.GetTimestamp() - tick;
        // Joint fillets (Task 3e): on the deformed LOD0 / LOD1 rings, before the caps (a dropped buried ring renumbers the
        // vertices: the recorded cap rings follow); the far LOD carries zero streams
        tick = Stopwatch.GetTimestamp();
        if (joints != null)
        {
            int[] rm0 = ShrubJoint.Apply(ref bark, joints, segs);
            int[] rm1 = ShrubJoint.Apply(ref barkLods[0], joints, segs);
            ShrubJoint.ZeroStreams(barkLods[1]);
            if (caps != null) { RemapCaps(caps[0], rm0); RemapCaps(caps[1], rm1); }
        }
        times.joint += Stopwatch.GetTimestamp() - tick;
        // adaptive rings (Task 7i item 5, ShrubRingOpt): LOD0 / LOD1 rings their neighbours interpolate go, on the finished
        // rings (gnarl, fillets), before the caps (renumbered vertices: the recorded cap rings follow); off = skipped
        if (RingOptEnabled && ShrubRingOpt.Active(s))
        {
            int[] ro0 = ShrubRingOpt.Apply(bark, segs, s, gfCaps, joints, false);
            int[] ro1 = ShrubRingOpt.Apply(barkLods[0], segs, s, gfCaps, joints, true);
            if (caps != null) { RemapCaps(caps[0], ro0); RemapCaps(caps[1], ro1); }
        }
        if (caps != null)
        {
            AppendBreakCaps(ref bark, caps[0], in gfCaps, segs, s, seed);
            AppendBreakCaps(ref barkLods[0], caps[1], in gfCaps, segs, s, seed);
            AppendBreakCaps(ref barkLods[1], caps[2], in gfCaps, segs, s, seed);
        }
        // Tube strands (ShrubSystem's _SHRUB_TUBE bark): after the LOD0 sweep, which recorded every seam side. A damaged
        // tree's strands carry each segment's dry share from the LOD0 bark (Task 6: a jin / dead apex drawn by tubes is
        // dry wood too); undamaged: null, pad 0 as before.
        float[] segDry = shari != null || zones != null ? SegmentDryShare(bark, n) : null;
        ShrubTube[] tubes = BuildTubes(S, cont, segs, along, s, segDry);

        // -- volumes and leaves, with sorted segment indices ------------------------------
        tick = Stopwatch.GetTimestamp();
        // Task 7c merged crown (the oak): the field first; the loose leaves on its surface, grouped by their twig's volume
        bool crown = clump && s.crownField && !shell && CrownFieldEnabled && !(s.frondCards && FrondCardsEnabled);
        ShrubCrownField crownField = null; TwigIndex twigIndex = null; List<ShrubLeaf>[] crownLeaves = null;
        if (crown)
        {
            crownField = BuildCrownField(V, P, W, tw, s, seed);
            twigIndex = new TwigIndex(V, P, W, tw);
            if (crownField.SurfaceVoxels == 0 || twigIndex.seg.Count == 0) crown = false;
            else
            {
                crownLeaves = PlaceCrownLeaves(crownField, twigIndex, V, Mathf.Max(0, s.leavesOverClumps), s, P, W, tw, newIdx, seed);
                for (int v = 0; v < V.Count; v++) leafCount[v] = crownLeaves[v].Count;
            }
        }
        var vols = new ShrubLeafVolume[V.Count];
        int total = 0;
        for (int v = 0; v < V.Count; v++) total += leafCount[v];
        var leaves = new ShrubLeaf[total];
        int li = 0;
        for (int v = 0; v < V.Count; v++)
        {
            WVolume wv = V[v];
            vols[v] = new ShrubLeafVolume
            {
                centreRadius = new Vector4(wv.centre.x, wv.centre.y, wv.centre.z, Mathf.Max(wv.radii.x, Mathf.Max(wv.radii.y, wv.radii.z))),
                radii = new Vector4(wv.radii.x, wv.radii.y, wv.radii.z, 1f),
                rotation = new Vector4(wv.rot.x, wv.rot.y, wv.rot.z, wv.rot.w),
                attachPoint = new Vector4(wv.attach.x, wv.attach.y, wv.attach.z, wv.r),
                attachSegment = newIdx[wv.attachSeg],
                firstLeaf = li,
                leafCount = leafCount[v],
                hash = wv.hash,
            };
            if (crown)
            {
                // the crown leaves of this volume: its thinning rank (golden ratio) and hash, as PlaceLeaves gives them
                float volHash01 = Hash01(wv.hash);
                List<ShrubLeaf> cl = crownLeaves[v];
                for (int j = 0; j < cl.Count; j++)
                {
                    ShrubLeaf l = cl[j];
                    float rank = (j * 0.61803399f + volHash01) % 1f;
                    l.volumeRank = ((uint)v & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16);
                    l.rollHash = (l.rollHash & 0xFFFFu) | (Hash(seed, 0x1EAFu + (uint)(li + j)) & 0xFFFF0000u);
                    leaves[li + j] = l;
                }
            }
            else
            {
                var rng = new LRandom(seed, 0x1EAF0000u + (uint)v);
                if (s.placedLeaves) PutLeaves(wv, v, leafCount[v], ref rng, s, P, W, newIdx, seed, leaves, li);
                else PlaceLeaves(wv, v, leafCount[v], ref rng, s, P, W, tw, newIdx, seed, leaves, li, leafShape == ShrubLeafShape.NeedleCard);
            }
            li += leafCount[v];
        }
        if (s.leafCrownShade > 0f && !clump) { if (s.placedLeaves) ShrubLeafShade.BakeFew(leaves, vols); else ShrubLeafShade.Bake(leaves, vols, seed); }
        // clump cards (Task 7b), each volume on its own random stream (nothing above moves); Task 7c: frond cards (pines)
        // or the merged crown's cards (oak) instead
        List<ShrubLeaf> clumpCards = null;
        ShrubCardKind cardKind = ShrubCardKind.None;
        float cardCover = 0f, frondGrown = 0f, cloudArea = 0f;
        bool cloud = false;
        if (clump)
        {
            clumpCards = new List<ShrubLeaf>(4096);
            bool fronds = s.frondCards && FrondCardsEnabled, twigs = !fronds && s.twigCards && TwigCardsEnabled;
            if ((fronds || twigs) && s.cloudClumps && CloudClumpsEnabled)
            {
                // Task 7j: the cards fill each clump's volume (the merged crown's field when there is one: its loose leaves
                // sit on that same surface; else the pads' cloud field), on their own stream
                cardKind = fronds ? ShrubCardKind.Frond : ShrubCardKind.Twig;
                if (fronds) frondGrown = FrondGrown(s, rawTop);
                ShrubCrownField cf = crown ? crownField : BuildCloudField(V, s, seed);
                TwigIndex ti = crown ? twigIndex : new TwigIndex(V, P, W, tw);
                if (cf.SurfaceVoxels > 0 && ti.seg.Count > 0)
                {
                    PlaceCloudTufts(cf, ti, V, s, P, W, newIdx, seed, FrondTreeDroop(s, rawTop), clumpCards, out float coverScale);
                    cloud = clumpCards.Count > 0;
                    cardCover = s.frondCoverage * coverScale;
                    cloudArea = cf.Area;
                }
            }
            if (cloud) { }
            else if (fronds)
            {
                cardKind = ShrubCardKind.Frond;
                FrondBudget(V, s, out float lenScale, out float coverScale);
                frondGrown = FrondGrown(s, rawTop);
                float droop = FrondTreeDroop(s, rawTop);
                for (int v = 0; v < V.Count; v++)
                    if (V[v].clump) PlaceFrondCards(V[v], v, s, P, W, tw, newIdx, seed, clumpCards, lenScale, coverScale, droop, frondGrown, false);
                cardCover = s.frondCoverage * coverScale;
            }
            else if (twigs)
            {
                // Task 7h: leafy-twig cards on the pads' own twigs (the frond placement, along the growth direction);
                // the merged crown's loose leaves above stay
                cardKind = ShrubCardKind.Twig;
                FrondBudget(V, s, out float lenScale, out float coverScale);
                float droop = FrondTreeDroop(s, rawTop);
                for (int v = 0; v < V.Count; v++)
                    if (V[v].clump) PlaceFrondCards(V[v], v, s, P, W, tw, newIdx, seed, clumpCards, lenScale, coverScale, droop, 1f, true);
                cardCover = s.frondCoverage * coverScale;
            }
            else if (crown)
            {
                cardKind = ShrubCardKind.Crown;
                PlaceCrownCards(crownField, twigIndex, V, s, P, W, newIdx, seed, clumpCards, out float coverScale);
                cardCover = s.clumpCoverage * coverScale;
            }
            else
            {
                cardKind = ShrubCardKind.Clump;
                ClumpBudget(V, s, out float sideScale, out float coverScale);
                for (int v = 0; v < V.Count; v++)
                    if (V[v].clump) PlaceClumpCards(V[v], v, s, P, W, tw, newIdx, seed, clumpCards, sideScale, coverScale);
                cardCover = s.clumpCoverage * coverScale;
            }
            // Task 7j: cloud clumps asked for but not built (no clump surface): the shader still reads hash bits 10-15 as
            // the AO, so the twig-lined cards carry a neutral CloudFallbackAo there (mid shade, not full light)
            if (!cloud && (fronds || twigs) && s.cloudClumps && CloudClumpsEnabled)
                for (int k = 0; k < clumpCards.Count; k++)
                {
                    ShrubLeaf c = clumpCards[k];
                    c.rollHash = (c.rollHash & ~(63u << 26)) | (ShrubLeafShapes.CloudAoBits(CloudFallbackAo) << 26);
                    clumpCards[k] = c;
                }
        }
        times.leaves += Stopwatch.GetTimestamp() - tick;

        // -- bounds ----------------------------------------------------------------------------
        Vector3 lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), hi = -lo;
        foreach (Vector3 p in bark.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        // a deformed LOD1 / LOD2 vertex can stand where LOD0 sampled the field lower (gnarl only: off = the old bounds)
        if (gnarl || joints != null)
            foreach (ShrubBarkGeometry lg in barkLods)
                foreach (Vector3 p in lg.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        foreach (ShrubLeafVolume vol in vols)
        {
            // Exact axis-aligned extent of the rotated ellipsoid.
            Quaternion q = vol.Rotation;
            Vector3 ex = q * new Vector3(vol.radii.x, 0f, 0f), ey = q * new Vector3(0f, vol.radii.y, 0f), ez = q * new Vector3(0f, 0f, vol.radii.z);
            Vector3 c = vol.Centre;
            var ext = new Vector3(Mathf.Sqrt(ex.x * ex.x + ey.x * ey.x + ez.x * ez.x),
                                  Mathf.Sqrt(ex.y * ex.y + ey.y * ey.y + ez.y * ez.y),
                                  Mathf.Sqrt(ex.z * ex.z + ey.z * ey.z + ez.z * ez.z));
            lo = Vector3.Min(lo, c - ext); hi = Vector3.Max(hi, c + ext);
        }
        if (bark.Positions.Length == 0 && vols.Length == 0) { lo = hi = Vector3.zero; }

        var data = new ShrubData
        {
            Segments = segs,
            DepthStart = depthStart,
            Volumes = vols,
            Leaves = leaves,
            BarkGeometry = bark,
            BarkLodGeometry = barkLods,
            Tubes = tubes,
            Bounds = new Bounds((lo + hi) * 0.5f, hi - lo),
            Height = hi.y,
            Width = Mathf.Max(hi.x - lo.x, hi.z - lo.z),
            FitScale = fit,
            MaxLevel = maxLevel,
            GrammarSegmentCount = grammarSegs,
            Seed = seed,
            Wind = ShrubWindResponse.From(s),
            ShariStrips = shariCount,
            DeadStubs = deadStubs,
            Times = times,
        };
        data.Times.total = Stopwatch.GetTimestamp() - tStart;   // CreateMeshes adds its own time to it (other never < 0)
        if (clumpCards != null)
        {
            data.Cards = clumpCards.ToArray();
            data.CardKind = cardKind;
            data.CardCoverTarget = cardCover;
            data.FrondGrown = frondGrown;
            data.LeafOffsets = crown;
            data.CrownArea = cloud ? cloudArea : crown ? crownField.Area : 0f;
            data.CloudClumps = cloud;
            data.Crown = cardKind == ShrubCardKind.Clump ? VolumesBox(vols) : CardsBox(vols, data.Cards, leaves, segs, crown);
        }
        // Task 7h crown normals: the centre per volume (the lobe's, or the crown box's); null when off (older digests stand)
        if (s.crownNormalBlend > 0f || s.crownPuffiness > 0f)
            data.VolumeLobes = CrownLobes(V, P, W, tw, s, seed, s.crownLobeRadius > 0f, crown,
                                          clumpCards != null ? data.Crown.center : VolumesBox(vols).center);
        if (breaks)
        {
            var bt = new List<int>(); var ja = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (S[i].brokenTip) bt.Add(i);
                if (S[i].jin) ja.Add(i);
                if (S[i].apex) data.DeadApex = i;
            }
            data.BrokenTips = bt.ToArray(); data.JinAxes = ja.ToArray();   // ascending (i order)
            data.BrokenBranches = bt.Count; data.JinBranches = ja.Count;
        }
        // berries and flowers at the side-shoot ends (bramble plan 2026-12-22 Task 3; off for the hazel), after the tubes:
        // each stalk base is put on the bark centreline (ShrubTubeCpu.RingAt = the bark sweep's rings)
        if (s.berryClusterChance > 0f && vols.Length > 0)
        {
            bool[] bears = null;
            if (bearing != null) { bears = new bool[n]; foreach (int w in bearing) bears[newIdx[w]] = true; }
            data.Parts = PlaceParts(data, S, cont, s, seed, groundAt, bears, out int berries, out int flowers);
            data.BerryCount = berries;
            data.FlowerCount = flowers;
        }
        // volume cores, after the parts (a core shrinks away from the berries and flowers in its volume)
        if (shell)
        {
            BuildCores(V, vols, leaves, segs, data.Parts, data, s, out ShrubLeaf[] cores, out uint[] coreBind);
            data.Cores = cores;
            data.CoreBind = coreBind;
        }
        else if (s.leafBlobs && s.leafCrownShade > 0f && !clump) ShrubBlobs.Build(data, s, seed);
        if (grounded.Count > 0)
        {
            var gt = new int[grounded.Count];
            for (int k = 0; k < gt.Length; k++) gt[k] = newIdx[grounded[k]];
            Array.Sort(gt);
            data.GroundedTips = gt;
        }
        for (int i = 0; i < n; i++) if (S[i].parent < 0) data.CaneCount++;
        if (createMesh) CreateMeshes(data);
        return data;
    }

    // ---- berries and flowers (bramble plan 2026-12-22 Task 3) ----------------------------------------------------
    // berriesOnTwigs: the twig ends in the outer half of the crown. The share that bears is lowered until the budget holds
    // them all: the cap in PlaceParts goes by segment order and would leave one side bare.
    static bool[] OuterTwigs(WSeg[] S, ShrubSegment[] segs, int[] cont, ShrubBuildSettings s, ref float often, out Vector3 mid)
    {
        var o = new bool[S.Length];
        Vector3 lo = Vector3.one * 1e9f, hi = -lo;
        for (int i = 0; i < S.Length; i++) if (S[i].volumeTwig && cont[i] < 0) { lo = Vector3.Min(lo, segs[i].End); hi = Vector3.Max(hi, segs[i].End); }
        mid = (lo + hi) * 0.5f; Vector3 half = Vector3.Max((hi - lo) * 0.5f, Vector3.one * 1e-3f);
        int n = 0;
        for (int i = 0; i < S.Length; i++)
        {
            if (!S[i].volumeTwig || cont[i] >= 0) continue;
            Vector3 p = segs[i].End - mid;
            o[i] = new Vector3(p.x / half.x, p.y / half.y, p.z / half.z).sqrMagnitude > 0.3f;
            if (o[i]) n++;
        }
        float each = Mathf.Max(1f, 0.5f * (s.berriesPerCluster.x + s.berriesPerCluster.y)), bloom = Mathf.Clamp01(s.flowerClusterChance);
        float room = Mathf.Min(bloom > 0f ? s.maxFlowers / (bloom * Mathf.Max(0.05f, s.flowerShare)) : 1e9f, bloom < 1f ? s.maxBerries / (1f - bloom) : 1e9f);
        often = Mathf.Min(often, 0.95f * room / (each * Mathf.Max(1, n)));
        return o;
    }

    // A cluster per side-shoot end (a level 1 axis tip that is not a volume twig; with berryMaxLevel 2 also level 2 spur
    // tips) with probability berryClusterChance
    // (the shoot's own RNG, keyed by seed + its sorted segment index, so nothing else's random stream moves): one
    // terminal item on the tip, the rest on their stalks along the last clusterLength of the shoot, alternating round
    // it by the golden angle, 35..65 degrees off the shoot. A fruiting cluster's berries take their ripeness from a
    // per-berry hash (ripenessMix: green / red / black) and hang lower the riper (heavier) they are; a flowering cluster
    // (flowerClusterChance) holds open flowers (flowerShare, facing out and up) and small green berries. Every stalk base
    // sits on its shoot's bark centreline at its (segment, t) (the segment line point + a stored offset; the shader moves
    // it by that segment's frame at t, as it moves the bark ring there, so it cannot come off); nothing of an item comes
    // within partGroundClearance of the ground (groundAt; flat y = 0 without it).
    static ShrubPart[] PlaceParts(ShrubData data, WSeg[] S, int[] cont, ShrubBuildSettings s, uint seed,
                                  Func<float, float, float> groundAt, bool[] bears, out int berries, out int flowers)
    {
        ShrubSegment[] segs = data.Segments;
        ShrubLeafVolume[] vols = data.Volumes;
        berries = flowers = 0;
        var list = new List<ShrubPart>();
        int kMin = Mathf.Max(1, Mathf.Min(s.berriesPerCluster.x, s.berriesPerCluster.y)), kMax = Mathf.Max(kMin, Mathf.Max(s.berriesPerCluster.x, s.berriesPerCluster.y));
        float mixG = Mathf.Max(0f, s.ripenessMix.x), mixR = Mathf.Max(0f, s.ripenessMix.y), mixB = Mathf.Max(0f, s.ripenessMix.z);
        float mixSum = Mathf.Max(1e-6f, mixG + mixR + mixB);
        float Ground(Vector3 p) => groundAt != null ? groundAt(p.x, p.z) : 0f;
        var chain = new List<int>();
        float often = s.berryClusterChance; Vector3 mid = Vector3.zero;
        bool[] outer = bears == null && s.berriesOnTwigs ? OuterTwigs(S, segs, cont, s, ref often, out mid) : null;   // bears: the tips the grammar named
        for (int i = 0; i < S.Length; i++)
        {
            if (bears != null) { if (!bears[i]) continue; }
            else if (outer != null) { if (!outer[i]) continue; }
            else if (S[i].level < 1 || S[i].level > Mathf.Clamp(s.berryMaxLevel, 1, 2) || S[i].volumeTwig || cont[i] >= 0) continue;   // a side-shoot (or spur, berryMaxLevel 2) tip
            if (S[i].dead || S[i].brokenTip) continue;   // Task 5: dead wood and broken ends bear nothing
            var rng = new LRandom(Hash(seed, 0xBE77u + (uint)i), 0xBE77u + (uint)i);
            if (rng.NextFloat() >= often) continue;
            Vector3 tip = segs[i].End;
            if (tip.y - Ground(tip) < s.partGroundClearance + 0.03f) continue;
            // the shoot behind the tip, tip first
            chain.Clear();
            for (int j = i; j >= 0; j = S[j].cont ? S[j].parent : -1) chain.Add(j);
            bool flowering = rng.NextFloat() < s.flowerClusterChance;
            int k = Mathf.Clamp(Mathf.FloorToInt(rng.Range(kMin, kMax + 0.999f)), kMin, kMax);
            float az0 = rng.Range(0f, 360f);
            for (int q = 0; q < k; q++)
            {
                // where on the shoot: the terminal at the tip, the others back along it
                float back = q == 0 ? 0f : s.clusterLength * Mathf.Pow(q / (float)Mathf.Max(1, k - 1), 0.85f) * rng.Range(0.85f, 1.1f);
                int seg = chain[0];
                float t = 1f;
                for (int c = 0; c < chain.Count; c++)
                {
                    seg = chain[c];
                    float len = segs[seg].pivotLength.w;
                    if (back <= len || c == chain.Count - 1) { t = Mathf.Clamp(len > 1e-6f ? 1f - back / len : 1f, 0.05f, 1f); break; }
                    back -= len;
                }
                t = ShrubPack.Unorm(t, 12) / 4095f;   // the record's t (unorm12): the line point and the bark offset are taken there
                Vector3 ax = segs[seg].Axis;
                Vector3 u = Vector3.ProjectOnPlane(Mathf.Abs(ax.y) < 0.9f ? Vector3.up : Vector3.right, ax).normalized;
                Vector3 v = Vector3.Cross(ax, u);
                float a = (q == 0 ? rng.Range(5f, 20f) : rng.Range(35f, 65f)) * Mathf.Deg2Rad;
                float az = (az0 + q * 137.5f + rng.Range(-20f, 20f)) * Mathf.Deg2Rad;
                Vector3 dir0 = ax * Mathf.Cos(a) + (u * Mathf.Cos(az) + v * Mathf.Sin(az)) * Mathf.Sin(a);
                bool flower = flowering && rng.NextFloat() < s.flowerShare;
                float hk = Hash01(Hash(seed ^ 0xB3E2A11Du, (uint)(i * 64 + q)));
                float ripe;
                if (flower || flowering) ripe = rng.Range(0f, 0.12f);
                else if (hk * mixSum < mixG) ripe = rng.Range(0f, 0.15f);
                else if (hk * mixSum < mixG + mixR) ripe = rng.Range(0.42f, 0.62f);
                else ripe = rng.Range(0.86f, 1f);
                Vector3 dir = flower ? (outer != null ? dir0 * 0.5f + (tip - mid).normalized * 0.8f + Vector3.up * 0.5f : dir0 + Vector3.up * 0.5f).normalized : (dir0 + Vector3.down * (0.35f + 0.9f * ripe)).normalized;
                float stalkLen = rng.Range(Mathf.Min(s.berryStalkLength.x, s.berryStalkLength.y), Mathf.Max(s.berryStalkLength.x, s.berryStalkLength.y)) * (q == 0 ? 0.7f : 1f);
                float r = flower ? rng.Range(Mathf.Min(s.flowerRadius.x, s.flowerRadius.y), Mathf.Max(s.flowerRadius.x, s.flowerRadius.y))
                                 : rng.Range(Mathf.Min(s.berryRadius.x, s.berryRadius.y), Mathf.Max(s.berryRadius.x, s.berryRadius.y)) * Mathf.Lerp(0.75f, 1f, Mathf.Clamp01(ripe * 2f));
                float reach = flower ? 1.15f * r : 2.6f * r;
                float roll = rng.NextFloat();
                float rank = rng.NextFloat();
                if (flower ? flowers >= s.maxFlowers : berries >= s.maxBerries) continue;
                // the base on the shoot's bark centreline at t (its offset from the segment line is stored)
                Vector3 lp = segs[seg].PointAt(t);
                ShrubTubeCpu.RingAt(data, s, seg, t, null, out Vector3 b, out _, out _);
                Vector3 off = b - lp;
                reach += off.magnitude;
                // nothing of it near the ground: the lowest point of the body (the berry's far end / the flower's rim)
                Vector3 end = b + dir * (stalkLen + (flower ? 0f : 1.2f * r));
                float bodyLow = end.y - (flower ? r : 1.2f * r);
                if (Mathf.Min(b.y, bodyLow) - Mathf.Max(Ground(b), Ground(end)) < s.partGroundClearance) continue;
                int vol = 0;
                float best = float.MaxValue;
                for (int w = 0; w < vols.Length; w++)
                {
                    float d2 = (vols[w].Centre - b).sqrMagnitude;
                    if (d2 < best) { best = d2; vol = w; }
                }
                list.Add(new ShrubPart
                {
                    volumeRank = (uint)vol | (ShrubPack.Unorm(rank, 16) << 16),
                    segmentT = (uint)seg | (ShrubPack.Unorm(t, 12) << 20),
                    baseXY = ShrubPack.FloatToHalf(off.x) | ((uint)ShrubPack.FloatToHalf(off.y) << 16),
                    baseZ = ShrubPack.FloatToHalf(off.z),
                    stalkOct = ShrubPack.OctEncode(dir),
                    reachStalk = ShrubPack.FloatToHalf(reach) | ((uint)ShrubPack.FloatToHalf(stalkLen) << 16),
                    kindRipeSize = (uint)(flower ? ShrubPart.KindFlower : ShrubPart.KindBerry) | (ShrubPack.Unorm(ripe, 8) << 8) | ((uint)ShrubPack.FloatToHalf(r) << 16),
                    rollHash = ShrubPack.Unorm(roll, 16) | (Hash(seed, 0xBE11u + (uint)(i * 64 + q)) & 0xFFFF0000u),
                });
                if (flower) flowers++; else berries++;
            }
        }
        return list.ToArray();
    }

    // Uniform scale that lands the shrub's height (bark nodes and an estimate
    // of the volume tops) inside the species range.
    static float FitScale(LSkeleton skel, ShrubBuildSettings s)
    {
        float top = 0f;
        for (int i = 0; i < skel.Nodes.Count; i++) top = Mathf.Max(top, skel.Nodes[i].Position.y);
        for (int m = 0; m < skel.Markers.Count; m++)
        {
            LSkeletonMarker mk = skel.Markers[m];
            if (mk.Symbol != VolumeSymbol) continue;
            float r = skel.GetMarkerParam(mk, 0, 0.15f) * s.volumeScale;
            float e = skel.GetMarkerParam(mk, 1, 1.4f);
            Vector3 fwd = Normalized(mk.Orientation) * Vector3.forward;
            top = Mathf.Max(top, mk.Position.y + Mathf.Max(0f, fwd.y) * r * e * (1f + s.volumeAhead) + r * s.volumeFlatten);
        }
        if (top < 1e-3f) return 1f;
        float lo = Mathf.Min(s.heightRange.x, s.heightRange.y), hi = Mathf.Max(s.heightRange.x, s.heightRange.y);
        if (top > hi) return hi / top;
        if (top < lo) return lo / top;
        return 1f;
    }

    // ---- volume twigs ----------------------------------------------------------------

    // reach > 0 (a shell volume): the leader's and the side twigs' ends are pushed out along their direction from the
    // centre to at least that fraction of the ellipsoid (no extra random draws), so the leaves on their outer parts reach
    // the shell band.
    static void AddVolumeTwigs(ref WVolume vol, ref LRandom rng, ShrubBuildSettings s,
                               List<Vector3> P, List<WSeg> W, List<int> contChild, List<WTwig> tw, float reach = 0f)
    {
        int tMin = Mathf.Max(1, Mathf.Min(s.twigsPerVolume.x, s.twigsPerVolume.y));
        int tMax = Mathf.Max(tMin, Mathf.Max(s.twigsPerVolume.x, s.twigsPerVolume.y));
        int count = Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(tMin, tMax, vol.sizeT) + rng.Range(-0.45f, 0.45f)), tMin, tMax);

        WSeg att = W[vol.attachSeg];
        float startR = Mathf.Max(s.minRadius, Mathf.Min(s.volumeTwigRadius.x, att.r1 * 0.9f));
        float endR = Mathf.Max(s.minRadius, Mathf.Min(s.volumeTwigRadius.y, startR));
        Vector3 rad = vol.radii;

        // Leader: from the attach point to the front of the volume.
        var leaderEnd = new Vector3(rng.Range(-0.15f, 0.15f) * rad.x, rng.Range(-0.25f, 0.05f) * rad.y, 0.72f * rad.z);
        if (reach > 0f) leaderEnd = PushOut(leaderEnd, rad, reach);
        int leaderSegs = vol.sizeT > 0.5f ? 3 : 2;
        int leaderStart = W.Count;
        // Levels: the leader is always 3 and its side twigs 4, whatever order
        // the volume sits on, so the renderer can treat "twig in a volume"
        // as one spring class.
        int leaderLevel = Mathf.Max(att.level + 1, 3);
        AddTwig(vol, vol.attach, vol.centre + vol.rot * leaderEnd, vol.attachSeg, 1f, leaderLevel,
                startR, endR, leaderSegs, ref rng, P, W, contChild, tw);

        // Side twigs off the leader, alternate sides, spread along it.
        WTwig leader = tw[tw.Count - 1];
        for (int j = 1; j < count; j++)
        {
            float f = Mathf.Lerp(0.12f, 0.7f, (j - 0.5f + rng.Range(-0.3f, 0.3f)) / Mathf.Max(1, count - 1));
            LocateOnTwig(leader, f * leader.length, P, W, out int segIdx, out float t);
            WSeg ls = W[segIdx];
            Vector3 start = Vector3.LerpUnclamped(P[ls.from], P[ls.to], t);
            Vector3 startLocal = Conjugate(vol.rot) * (start - vol.centre);
            float side = (j % 2 == 0) ? 1f : -1f;
            var local = new Vector3(side * rng.Range(0.45f, 0.85f) * rad.x,
                                    rng.Range(-0.3f, 0.25f) * rad.y * (s.leavesPerTwigMetre > 0f ? 2.6f : 1f),   // leafy shoots stand every way, not in a pad
                                    Mathf.Clamp(startLocal.z + rng.Range(0.15f, 0.55f) * rad.z, -0.5f * rad.z, 0.8f * rad.z));
            float qn = new Vector3(local.x / rad.x, local.y / rad.y, local.z / rad.z).magnitude;
            if (qn > 0.85f) local *= 0.85f / qn;
            // shell: out to between 0.9 and 1 x reach (the plain spread 0 .. 0.85 kept as the order)
            if (reach > 0f) local = PushOut(local, rad, reach * (0.9f + 0.1f * Mathf.Clamp01(qn / 0.85f)));
            float r0 = Mathf.Max(s.minRadius, Mathf.Min(Mathf.Lerp(ls.r0, ls.r1, t) * 0.8f, startR));
            AddTwig(vol, start, vol.centre + vol.rot * local, segIdx, t, leaderLevel + 1,
                    r0, endR, 2, ref rng, P, W, contChild, tw);
        }
    }

    // local (volume frame, from the centre) scaled along itself to ellipsoid norm >= reach
    static Vector3 PushOut(Vector3 local, Vector3 rad, float reach)
    {
        float qn = new Vector3(local.x / rad.x, local.y / rad.y, local.z / rad.z).magnitude;
        return qn > 1e-4f && qn < reach ? local * (reach / qn) : local;
    }

    static void AddTwig(in WVolume vol, Vector3 a, Vector3 b, int parentSeg, float attachT, int level,
                        float r0, float r1, int nseg, ref LRandom rng,
                        List<Vector3> P, List<WSeg> W, List<int> contChild, List<WTwig> tw)
    {
        Vector3 d = b - a;
        float len = d.magnitude;
        Vector3 dir = len > 1e-6f ? d / len : vol.rot * Vector3.forward;
        Vector3 up = vol.rot * Vector3.up;
        Vector3 perp = Vector3.Cross(up, dir);
        perp = perp.sqrMagnitude > 1e-8f ? perp.normalized : vol.rot * Vector3.right;

        var twig = new WTwig { segStart = W.Count, segCount = nseg };
        int prevNode = -1;
        // Start node: a fresh node at a (a parent's end for the leader, a point
        // on the leader's line for side twigs).
        P.Add(a); prevNode = P.Count - 1;
        float kinkSide = rng.Range(-1f, 1f);
        for (int k = 1; k <= nseg; k++)
        {
            float f = k / (float)nseg;
            Vector3 pt = a + d * f;
            if (k < nseg)
            {
                float bow = Mathf.Sin(f * Mathf.PI);
                pt += perp * (kinkSide * 0.07f * len * bow) + up * (rng.Range(-0.06f, 0.02f) * len * bow);
                pt += perp * (rng.Range(-0.03f, 0.03f) * len);
            }
            P.Add(pt);
            int node = P.Count - 1;
            var w = new WSeg
            {
                from = prevNode, to = node,
                r0 = Mathf.Lerp(r0, r1, (k - 1) / (float)nseg),
                r1 = Mathf.Lerp(r0, r1, f),
                parent = k == 1 ? parentSeg : W.Count - 1,
                level = level,
                attachT = k == 1 ? attachT : 1f,
                cont = k > 1,
                volumeTwig = true,
            };
            if (k > 1) contChild[W.Count - 1] = W.Count;
            twig.length += (P[node] - P[prevNode]).magnitude;
            W.Add(w);
            contChild.Add(-1);
            prevNode = node;
        }
        tw.Add(twig);
    }

    static void LocateOnTwig(in WTwig twig, float arc, List<Vector3> P, List<WSeg> W, out int seg, out float t)
    {
        float acc = 0f;
        for (int k = 0; k < twig.segCount; k++)
        {
            int i = twig.segStart + k;
            float l = (P[W[i].to] - P[W[i].from]).magnitude;
            if (arc <= acc + l || k == twig.segCount - 1)
            {
                seg = i;
                t = l > 1e-6f ? Mathf.Clamp01((arc - acc) / l) : 1f;
                return;
            }
            acc += l;
        }
        seg = twig.segStart; t = 0f;
    }

    // ---- leaves -----------------------------------------------------------------------

    static int[] AllocateLeaves(List<WVolume> V, ShrubBuildSettings s, int maxLeaves)
    {
        var counts = new int[V.Count];
        int want = 0;
        for (int v = 0; v < V.Count; v++) want += V[v].wantLeaves;
        int cap = Mathf.Max(0, maxLeaves);
        int minPer = Mathf.Max(1, s.minLeavesPerVolume);
        float k = want > cap && want > 0 ? cap / (float)want : 1f;
        int total = 0;
        for (int v = 0; v < V.Count; v++) { counts[v] = Mathf.Max(minPer, Mathf.FloorToInt(V[v].wantLeaves * k)); total += counts[v]; }
        // The per-volume floor can push past the cap: trim the fullest volumes.
        while (total > cap)
        {
            int best = -1;
            for (int v = 0; v < V.Count; v++) if (counts[v] > 1 && (best < 0 || counts[v] > counts[best])) best = v;
            if (best < 0) break;
            counts[best]--; total--;
        }
        return counts;
    }

    static void PlaceLeaves(in WVolume vol, int volIndex, int count, ref LRandom rng, ShrubBuildSettings s,
                            List<Vector3> P, List<WSeg> W, List<WTwig> tw, int[] newIdx, uint seed,
                            ShrubLeaf[] leaves, int first, bool cards = false)
    {
        if (count <= 0) return;
        if (Mathf.Max(s.leafletsPerLeaf.x, s.leafletsPerLeaf.y) > 1)
        {
            PlaceCompoundLeaves(vol, volIndex, count, ref rng, s, P, W, tw, newIdx, seed, leaves, first);
            return;
        }
        // Share the leaves among the twigs by length (largest remainder); a shell volume by the length of each twig's
        // part in the shell band.
        int nt = vol.twigCount;
        float[] f0 = vol.core ? ShellStarts(vol, s.shellInner, P, W, tw) : vol.clump ? ShellStarts(vol, ClumpShellInner, P, W, tw) : null;
        int twigStart0 = vol.twigStart;   // (a local function cannot capture the in parameter)
        float TwigShare(int j) => Mathf.Max(1e-4f, tw[twigStart0 + j].length * (f0 != null ? 1f - f0[j] : 1f));
        var per = new int[nt];
        float totalLen = 0f;
        for (int j = 0; j < nt; j++) totalLen += TwigShare(j);
        int given = 0;
        var frac = new float[nt];
        for (int j = 0; j < nt; j++)
        {
            float exact = count * TwigShare(j) / totalLen;
            per[j] = Mathf.FloorToInt(exact);
            frac[j] = exact - per[j];
            given += per[j];
        }
        while (given < count)
        {
            int best = 0;
            for (int j = 1; j < nt; j++) if (frac[j] > frac[best]) best = j;
            per[best]++; frac[best] = -1f; given++;
        }

        Vector3 up = vol.rot * Vector3.up;
        Vector3 rad = vol.radii;
        Quaternion inv = Conjugate(vol.rot);
        float volHash01 = Hash01(vol.hash);
        int li = first, jInVol = 0;
        bool spiral = s.leavesPerTwigMetre > 0f && !cards && !vol.clump && !vol.core;
        for (int j = 0; j < nt; j++)
        {
            WTwig twig = tw[vol.twigStart + j];
            int m = per[j];
            float sign = rng.NextFloat() < 0.5f ? -1f : 1f;
            float phase = spiral ? rng.Range(0f, 2f * Mathf.PI) : 0f;
            for (int q = 0; q < m; q++, jInVol++, li++)
            {
                if (spiral)
                {
                    leaves[li] = SpiralLeaf(vol, volIndex, twig, q, m, phase, (jInVol * 0.61803399f + volHash01) % 1f, ref rng, s, P, W, newIdx, Hash(seed, 0x1EAFu + (uint)li));
                    continue;
                }
                bool terminal = q == m - 1;
                float f = terminal ? 0.97f : 0.15f + 0.8f * (q + 0.5f + rng.Range(-0.25f, 0.25f)) / Mathf.Max(1, m - 1 + 0.5f);
                if (f0 != null) f = ShellF(f, f0[j], 0.15f);
                LocateOnTwig(twig, Mathf.Clamp01(f) * twig.length, P, W, out int seg, out float t);
                WSeg ws = W[seg];
                Vector3 a = P[ws.from], b = P[ws.to];
                Vector3 basePos = Vector3.LerpUnclamped(a, b, t);
                Vector3 tdir = (b - a).sqrMagnitude > 1e-12f ? (b - a).normalized : vol.rot * Vector3.forward;
                Vector3 side = Vector3.Cross(up, tdir);
                side = side.sqrMagnitude > 1e-8f ? side.normalized : vol.rot * Vector3.right;

                // a needle card (GPU trees plan Task 9: a pine tuft) turns UP from its twig where a blade droops; the same
                // draws either way, so the stream (and every other number of the seed) is the blade's
                float upSign = cards ? 1f : -1f;
                Vector3 tip;
                if (terminal)
                    tip = (tdir + up * (upSign * rng.Range(0.05f, 0.25f)) + side * rng.Range(-0.15f, 0.15f)).normalized;
                else
                {
                    float ang = rng.Range(s.leafSpread.x, s.leafSpread.y) * Mathf.Deg2Rad;
                    float drop = rng.Range(0f, 0.3f);
                    tip = (tdir * Mathf.Cos(ang) + side * (sign * Mathf.Sin(ang)) + up * (cards ? 0.1f + drop : -drop)).normalized;
                    sign = -sign; // alternate
                }
                if (vol.core || vol.clump) tip = ShellTip(tip, basePos, vol, s);

                float pet = rng.Range(s.petioleLength.x, s.petioleLength.y);
                // a needle card starts on its twig (its own twig runs up the card's middle): no petiole, the stream
                // unchanged (the draw is still taken), so cards and blades of one seed share every other number
                if (cards) pet = 0f;
                float len = Mathf.Lerp(s.bladeLength.x, s.bladeLength.y, Mathf.Clamp01(0.35f * vol.sizeT + 0.65f * rng.NextFloat()));

                // Keep the blade inside its volume: turn it toward the centre,
                // then shrink it, if it pokes out.
                float qn = EllipsoidNorm(basePos + tip * (pet + len * 0.5f), vol.centre, inv, rad);
                if (qn > 1.12f)
                {
                    Vector3 toC = vol.centre - basePos;
                    if (toC.sqrMagnitude > 1e-10f) tip = Vector3.Lerp(tip, toC.normalized, 0.5f).normalized;
                    qn = EllipsoidNorm(basePos + tip * (pet + len * 0.5f), vol.centre, inv, rad);
                    if (qn > 1.2f) len = Mathf.Max(len * 1.2f / qn, s.bladeLength.x * 0.5f);
                }

                // Face: the sky, turned partly outward, jittered; then made
                // perpendicular to the tip.
                Vector3 outward = basePos - vol.centre;
                outward = outward.sqrMagnitude > 1e-10f ? outward.normalized : up;
                Vector3 n0 = Vector3.Lerp(Vector3.up, outward, s.faceOutward).normalized;
                float jit = Mathf.Tan(Mathf.Clamp(s.faceJitter, 0f, 80f) * Mathf.Deg2Rad);
                n0 += new Vector3(rng.Range(-1f, 1f), rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * jit;
                Vector3 nrm = n0 - tip * Vector3.Dot(n0, tip);
                if (nrm.sqrMagnitude < 1e-8f) { ShrubPack.RollFrame(tip, out _, out nrm); }
                nrm.Normalize();

                uint h = Hash(seed, 0x1EAFu + (uint)li);
                float roll = ShrubPack.EncodeRoll(tip, nrm);
                float rank = (jInVol * 0.61803399f + volHash01) % 1f;
                Vector3 local = basePos - vol.attach;
                leaves[li] = new ShrubLeaf
                {
                    volumeRank = ((uint)volIndex & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16),
                    segmentT = ((uint)newIdx[seg] & 0xFFFFFu) | (ShrubPack.Unorm(t, 12) << 20),
                    localPos = local,
                    sizePetiole = ShrubPack.FloatToHalf(len) | ((uint)ShrubPack.FloatToHalf(pet) << 16),
                    tipOct = ShrubPack.OctEncode(tip),
                    rollHash = ShrubPack.Unorm(roll / (2f * Mathf.PI), 16) | (h & 0xFFFF0000u),
                };
            }
        }
    }

    // Leafy shoots (ShrubBuildSettings.leavesPerTwigMetre): leaf q of m on its twig, a golden angle round from the last, a
    // little up and along the shoot, its face toward the sky but rolled up to 55 degrees either way. The numbers are
    // ProcThreeTree's spray() (MIT, Scripts/TreeGen/THIRD_PARTY.md).
    static ShrubLeaf SpiralLeaf(in WVolume vol, int volIndex, in WTwig twig, int q, int m, float phase, float rank, ref LRandom rng,
                                ShrubBuildSettings s, List<Vector3> P, List<WSeg> W, int[] newIdx, uint h)
    {
        float f = 0.045f + 0.955f * (q + rng.NextFloat()) / m;
        LocateOnTwig(twig, f * twig.length, P, W, out int seg, out float t);
        Vector3 a = P[W[seg].from], b = P[W[seg].to];
        Vector3 tdir = (b - a).sqrMagnitude > 1e-12f ? (b - a).normalized : vol.rot * Vector3.forward;
        float az = q * 2.39996f + phase + rng.Range(-0.45f, 0.45f);
        Vector3 tip = (new Vector3((float)Math.Cos(az), rng.Range(-0.74f, 0.74f) + 0.27f, (float)Math.Sin(az)) + tdir * 0.47f).normalized;
        Vector3 nrm = Vector3.up - tip * tip.y;
        if (nrm.sqrMagnitude < 1e-6f) ShrubPack.RollFrame(tip, out _, out nrm);
        nrm.Normalize();
        float roll = rng.Range(-0.97f, 0.97f);
        nrm = nrm * (float)Math.Cos(roll) + Vector3.Cross(tip, nrm) * (float)Math.Sin(roll);
        float len = Mathf.Lerp(s.bladeLength.x, s.bladeLength.y, rng.NextFloat()), pet = rng.Range(s.petioleLength.x, s.petioleLength.y);
        return new ShrubLeaf
        {
            volumeRank = ((uint)volIndex & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16),
            segmentT = ((uint)newIdx[seg] & 0xFFFFFu) | (ShrubPack.Unorm(t, 12) << 20),
            localPos = Vector3.LerpUnclamped(a, b, t) - vol.attach,
            sizePetiole = ShrubPack.FloatToHalf(len) | ((uint)ShrubPack.FloatToHalf(pet) << 16),
            tipOct = ShrubPack.OctEncode(tip),
            rollHash = ShrubPack.Unorm(ShrubPack.EncodeRoll(tip, nrm) / (2f * Mathf.PI), 16) | (h & 0xFFFF0000u),
        };
    }

    // The leaves of one V where the grammar put them (ShrubBuildSettings.placedLeaves): one at the end of its stalk, or pairs of
    // leaflets along the piece of stalk that ends there.
    static void PutLeaves(in WVolume vol, int volIndex, int count, ref LRandom rng, ShrubBuildSettings s, List<Vector3> P, List<WSeg> W, int[] newIdx, uint seed, ShrubLeaf[] leaves, int first)
    {
        WSeg ws = W[vol.attachSeg];
        Vector3 a = P[ws.from], b = P[ws.to], fwd = vol.rot * Vector3.forward, up = vol.rot * Vector3.up, right = vol.rot * Vector3.right;
        float start = Hash01(vol.hash);
        for (int i = 0; i < count; i++)
        {
            float t = 1f, len = vol.r;
            Vector3 tip = fwd;
            if (vol.pairs > 0)
            {
                t = Mathf.Clamp01((i / 2 + 0.5f + rng.Range(-0.12f, 0.12f)) / vol.pairs);
                float ang = vol.angle * rng.Range(0.94f, 1.06f);
                tip = (fwd * Mathf.Cos(ang) + right * ((i & 1) == 0 ? Mathf.Sin(ang) : -Mathf.Sin(ang)) + up * (vol.lift + rng.Range(-0.06f, 0.06f))).normalized;
                len *= rng.Range(0.93f, 1.05f);
            }
            Vector3 nrm = up - tip * Vector3.Dot(up, tip);
            if (nrm.sqrMagnitude < 1e-8f) ShrubPack.RollFrame(tip, out _, out nrm);
            nrm.Normalize();
            uint tq = ShrubPack.Unorm(t, 12);
            leaves[first + i] = new ShrubLeaf
            {
                volumeRank = ((uint)volIndex & 0xFFFFu) | (ShrubPack.Unorm((i * 0.61803399f + start) % 1f, 16) << 16),
                segmentT = ((uint)newIdx[vol.attachSeg] & 0xFFFFFu) | (tq << 20),
                localPos = Vector3.LerpUnclamped(a, b, tq / 4095f) - vol.attach,
                sizePetiole = ShrubPack.FloatToHalf(len) | ((uint)ShrubPack.FloatToHalf(len * s.placedStalk) << 16),
                tipOct = ShrubPack.OctEncode(tip),
                rollHash = ShrubPack.Unorm(ShrubPack.EncodeRoll(tip, nrm) / (2f * Mathf.PI), 16) | (Hash(seed, 0x1EAFu + (uint)(first + i)) & 0xFFFF0000u),
            };
        }
    }

    // Compound leaves (ShrubBuildSettings.leafletsPerLeaf > 1, the bramble): the volume's leaf budget is spent as palmate
    // leaves of k leaflets each. A leaf is placed like a hazel leaf (alternate along its twig, the last at the tip, its face
    // toward the sky turned outward); its leaflets are ordinary leaf records that all start at that one petiole base on
    // the twig (so every leaflet is pinned exactly like a hazel leaf) and fan out around the face normal, leafletSpread
    // apart, the terminal one along the leaf on a longer stalk, the outer ones smaller and drooping a little. The
    // leaflets of a leaf share one thinning rank, so distance thinning drops whole leaves, not single leaflets.
    static void PlaceCompoundLeaves(in WVolume vol, int volIndex, int count, ref LRandom rng, ShrubBuildSettings s,
                                    List<Vector3> P, List<WSeg> W, List<WTwig> tw, int[] newIdx, uint seed,
                                    ShrubLeaf[] leaves, int first)
    {
        int kMin = Mathf.Max(1, Mathf.Min(s.leafletsPerLeaf.x, s.leafletsPerLeaf.y));
        int kMax = Mathf.Max(kMin, Mathf.Max(s.leafletsPerLeaf.x, s.leafletsPerLeaf.y));
        // leaflets per leaf: the odd sizes in [kMin, kMax] (palmate 3 / 5; all sizes when the range holds no odd one).
        // count was trimmed (TrimToWholeLeaves) to a sum of them, so every leaf is whole: pick sizes at random among
        // those that still leave a reachable remainder.
        int[] sizes = LeafletSizes(kMin, kMax);
        bool[] reach = ReachableSums(count, sizes);
        var groups = new List<int>();
        for (int left = count; left > 0;)
        {
            int k = 0, opts = 0;
            foreach (int z in sizes) if (z <= left && reach[left - z]) opts++;
            if (opts == 0) { groups.Add(left); break; }          // not reachable (cannot happen after the trim)
            int pick = Mathf.Min(opts - 1, (int)(rng.NextFloat() * opts));
            foreach (int z in sizes) if (z <= left && reach[left - z] && pick-- == 0) { k = z; break; }
            groups.Add(k);
            left -= k;
        }

        // leaves among the twigs by length (largest remainder), as the simple path shares leaves (a shell volume: by
        // the length in the shell band)
        int nt = vol.twigCount, ng = groups.Count;
        float[] f0 = vol.core ? ShellStarts(vol, s.shellInner, P, W, tw) : vol.clump ? ShellStarts(vol, ClumpShellInner, P, W, tw) : null;
        int twigStart0 = vol.twigStart;   // (a local function cannot capture the in parameter)
        float TwigShare(int j) => Mathf.Max(1e-4f, tw[twigStart0 + j].length * (f0 != null ? 1f - f0[j] : 1f));
        var per = new int[nt];
        var frac = new float[nt];
        float totalLen = 0f;
        for (int j = 0; j < nt; j++) totalLen += TwigShare(j);
        int given = 0;
        for (int j = 0; j < nt; j++)
        {
            float exact = ng * TwigShare(j) / totalLen;
            per[j] = Mathf.FloorToInt(exact);
            frac[j] = exact - per[j];
            given += per[j];
        }
        while (given < ng)
        {
            int best = 0;
            for (int j = 1; j < nt; j++) if (frac[j] > frac[best]) best = j;
            per[best]++; frac[best] = -1f; given++;
        }

        Vector3 up = vol.rot * Vector3.up;
        Vector3 rad = vol.radii;
        Quaternion inv = Conjugate(vol.rot);
        float volHash01 = Hash01(vol.hash);
        float spread = Mathf.Clamp(s.leafletSpread, 0f, 120f) * Mathf.Deg2Rad;
        int li = first, gi = 0;
        for (int j = 0; j < nt; j++)
        {
            WTwig twig = tw[vol.twigStart + j];
            int m = per[j];
            float sign = rng.NextFloat() < 0.5f ? -1f : 1f;
            for (int q = 0; q < m; q++, gi++)
            {
                bool terminal = q == m - 1;
                float f = terminal ? 0.97f : 0.2f + 0.75f * (q + 0.5f + rng.Range(-0.25f, 0.25f)) / Mathf.Max(1, m - 1 + 0.5f);
                if (f0 != null) f = ShellF(f, f0[j], 0.2f);
                LocateOnTwig(twig, Mathf.Clamp01(f) * twig.length, P, W, out int seg, out float t);
                WSeg ws = W[seg];
                Vector3 a = P[ws.from], b = P[ws.to];
                Vector3 basePos = Vector3.LerpUnclamped(a, b, t);
                Vector3 tdir = (b - a).sqrMagnitude > 1e-12f ? (b - a).normalized : vol.rot * Vector3.forward;
                Vector3 side = Vector3.Cross(up, tdir);
                side = side.sqrMagnitude > 1e-8f ? side.normalized : vol.rot * Vector3.right;

                Vector3 tip;
                if (terminal)
                    tip = (tdir - up * rng.Range(0.05f, 0.25f) + side * rng.Range(-0.15f, 0.15f)).normalized;
                else
                {
                    float ang = rng.Range(s.leafSpread.x, s.leafSpread.y) * Mathf.Deg2Rad;
                    tip = (tdir * Mathf.Cos(ang) + side * (sign * Mathf.Sin(ang)) - up * rng.Range(0f, 0.3f)).normalized;
                    sign = -sign;
                }
                if (vol.core || vol.clump) tip = ShellTip(tip, basePos, vol, s);
                float pet = rng.Range(s.petioleLength.x, s.petioleLength.y);
                float len = Mathf.Lerp(s.bladeLength.x, s.bladeLength.y, Mathf.Clamp01(0.35f * vol.sizeT + 0.65f * rng.NextFloat()));

                // the leaf's face, as a simple leaf's
                Vector3 outward = basePos - vol.centre;
                outward = outward.sqrMagnitude > 1e-10f ? outward.normalized : up;
                Vector3 n0 = Vector3.Lerp(Vector3.up, outward, s.faceOutward).normalized;
                float jit = Mathf.Tan(Mathf.Clamp(s.faceJitter, 0f, 80f) * Mathf.Deg2Rad);
                n0 += new Vector3(rng.Range(-1f, 1f), rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * jit;
                Vector3 face = n0 - tip * Vector3.Dot(n0, tip);
                if (face.sqrMagnitude < 1e-8f) { ShrubPack.RollFrame(tip, out _, out face); }
                face.Normalize();
                Vector3 across = Vector3.Cross(face, tip);   // in the leaf plane, perpendicular to the terminal leaflet

                int k = groups[gi];
                float half = 0.5f * (k - 1);
                float rank = (gi * 0.61803399f + volHash01) % 1f;
                for (int e = 0; e < k; e++, li++)
                {
                    float o = e - half;                      // 0 = terminal; the leaflets either side alternate outward
                    float ao = Mathf.Abs(o);
                    float ang = o * spread + rng.Range(-0.1f, 0.1f);
                    Vector3 lt = tip * Mathf.Cos(ang) + across * Mathf.Sin(ang) - up * (0.08f * ao);
                    lt = lt.sqrMagnitude > 1e-10f ? lt.normalized : tip;
                    float sc = half > 0f ? Mathf.Lerp(1f, s.leafletOuterScale, ao / half) : 1f;
                    float lLen = len * sc * rng.Range(0.92f, 1.08f);
                    float lPet = ao < 0.25f ? pet * 1.6f : pet * 0.45f;
                    float qn = EllipsoidNorm(basePos + lt * (lPet + lLen * 0.5f), vol.centre, inv, rad);
                    if (qn > 1.35f) lLen = Mathf.Max(lLen * 1.35f / qn, s.bladeLength.x * 0.4f);
                    Vector3 nrm = face - lt * Vector3.Dot(face, lt);
                    if (nrm.sqrMagnitude < 1e-8f) { ShrubPack.RollFrame(lt, out _, out nrm); }
                    nrm.Normalize();

                    uint h = Hash(seed, 0x1EAFu + (uint)li);
                    float roll = ShrubPack.EncodeRoll(lt, nrm);
                    leaves[li] = new ShrubLeaf
                    {
                        volumeRank = ((uint)volIndex & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16),
                        segmentT = ((uint)newIdx[seg] & 0xFFFFFu) | (ShrubPack.Unorm(t, 12) << 20),
                        localPos = basePos - vol.attach,
                        sizePetiole = ShrubPack.FloatToHalf(lLen) | ((uint)ShrubPack.FloatToHalf(lPet) << 16),
                        tipOct = ShrubPack.OctEncode(lt),
                        rollHash = ShrubPack.Unorm(roll / (2f * Mathf.PI), 16) | (h & 0xFFFF0000u),
                    };
                }
            }
        }
    }

    // ---- leaf shell + volume core (shrub shell-core plan 2026-12-22) -------------------------------------------------
    // Per twig of a shell volume: the arc fraction where its line first reaches 0.9 x shellInner of the ellipsoid (the
    // petiole bases sit from there out; the blades, turned outward, then lie in the band). A twig that never gets there
    // starts its leaves at its outermost point (at most 0.85 along it).
    // (clump cards, Task 7b: inner = ClumpShellInner, the band over the cards)
    static float[] ShellStarts(in WVolume vol, float inner, List<Vector3> P, List<WSeg> W, List<WTwig> tw)
    {
        const int Samples = 24;
        var f0 = new float[vol.twigCount];
        Quaternion inv = Conjugate(vol.rot);
        float thr = 0.9f * inner;
        for (int j = 0; j < vol.twigCount; j++)
        {
            WTwig twig = tw[vol.twigStart + j];
            float best = -1f, bestU = 0f, first = -1f;
            for (int k = 0; k <= Samples; k++)
            {
                float u = k / (float)Samples;
                LocateOnTwig(twig, u * twig.length, P, W, out int seg, out float t);
                Vector3 p = Vector3.LerpUnclamped(P[W[seg].from], P[W[seg].to], t);
                float qn = EllipsoidNorm(p, vol.centre, inv, vol.radii);
                if (qn > best) { best = qn; bestU = u; }
                if (first < 0f && qn >= thr) first = u;
            }
            f0[j] = Mathf.Min(first >= 0f ? first : bestU, 0.85f);
        }
        return f0;
    }

    // A plain-build arc fraction f (from lo to 0.97) remapped into [f0, 0.98]: same order, same terminal leaf at the end.
    static float ShellF(float f, float f0, float lo) => f0 + (0.98f - f0) * Mathf.Clamp01((f - lo) / (0.97f - lo));

    // The tip turned shellOutward toward the outward direction from the volume centre (the blade lies in the band).
    static Vector3 ShellTip(Vector3 tip, Vector3 basePos, in WVolume vol, ShrubBuildSettings s)
    {
        Vector3 o = basePos - vol.centre;
        if (o.sqrMagnitude < 1e-10f) return tip;
        Vector3 t = Vector3.Lerp(tip, o.normalized, Mathf.Clamp01(s.shellOutward));
        return t.sqrMagnitude > 1e-10f ? t.normalized : tip;
    }

    // ---- clump cards (GPU trees plan 2026-12-23 Task 7b; research 2026-12-23-foliage-clumps §4.1) ----------------------
    const float ClumpTwigReach = 1.0f;    // a clump volume's twigs run out to its ellipsoid (their leaves lie over the cards)
    const float ClumpShellInner = 1.0f;   // its loose leaves' petiole bases from 0.9 r out (ShellStarts: 0.9 x inner)
    public const float ClumpRadiusMin = 0.75f, ClumpRadiusMax = 0.95f;
    public const float ClumpShellRadius = 0.5f * (ClumpRadiusMin + ClumpRadiusMax);   // the card shell, in pad radii
    const float GoldenAngle = 2.39996323f;

    // The cards of one volume (its own random stream: seed + 0xC1A70000 + volume). Sides are drawn from clumpCardSize
    // until their opaque area (side^2 x clumpCardFill) reaches the card shell's surface (ellipsoid x 0.85) x clumpCoverage. Centres on the
    // ellipsoid scaled 0.75-0.95, spread by systematic sampling along a Fibonacci sphere weighted by the ellipsoid's area
    // stretch x the underside factor (clumpUnderside facing straight down .. 1 from the equator up), jittered so the spiral
    // does not show. Each card is tied to its nearest twig point (t quantised first: the stored offset is from the point the
    // shader rebuilds), lies in the pad's tangent plane there, rolled at random, and bends back along its normal by the
    // hull's mean sag at its four corners (at most its half-size).
    // The card budget (as maxLeaves is the leaves'): the expected card count of the whole crown at clumpCardSize is
    // compared with maxClumpCards. Over it, every card side grows by up to ClumpMaxSideScale (1.5; a big crown gets bigger
    // clusters: the same cover from fewer cards), and past that the cover itself drops (count capped) - as a big tree's
    // leaves thin under maxLeaves. Within the budget both scales are 1.
    public const float ClumpMaxSideScale = 1.5f;

    static void ClumpBudget(List<WVolume> V, ShrubBuildSettings s, out float sideScale, out float coverScale)
    {
        sideScale = 1f; coverScale = 1f;
        if (s.maxClumpCards <= 0) return;
        float lo = Mathf.Max(0.05f, Mathf.Min(s.clumpCardSize.x, s.clumpCardSize.y)), hi = Mathf.Max(lo, Mathf.Max(s.clumpCardSize.x, s.clumpCardSize.y));
        float meanSide2 = (lo * lo + lo * hi + hi * hi) / 3f;
        float area = 0f;
        foreach (var vol in V) if (vol.clump) area += EllipsoidArea(vol.radii * ClumpShellRadius);
        float want = area * Mathf.Max(0f, s.clumpCoverage) / (Mathf.Clamp(s.clumpCardFill, 0.1f, 1f) * meanSide2);
        if (want <= s.maxClumpCards) return;
        sideScale = Mathf.Min(Mathf.Sqrt(want / s.maxClumpCards), ClumpMaxSideScale);
        coverScale = Mathf.Min(1f, s.maxClumpCards * sideScale * sideScale / want);
    }

    static void PlaceClumpCards(in WVolume vol, int volIndex, ShrubBuildSettings s, List<Vector3> P, List<WSeg> W,
                                List<WTwig> tw, int[] newIdx, uint seed, List<ShrubLeaf> cards, float sideScale, float coverScale)
    {
        var rng = new LRandom(seed, 0xC1A70000u + (uint)volIndex);
        Vector3 rad = vol.radii;
        // the surface the cards lie on: the card shell at the mean placement radius (0.72x the hull's area)
        float target = EllipsoidArea(rad * ClumpShellRadius) * Mathf.Max(0f, s.clumpCoverage) * coverScale;
        float fill = Mathf.Clamp(s.clumpCardFill, 0.1f, 1f);
        float lo = sideScale * Mathf.Max(0.05f, Mathf.Min(s.clumpCardSize.x, s.clumpCardSize.y)), hi = Mathf.Max(lo, sideScale * Mathf.Max(s.clumpCardSize.x, s.clumpCardSize.y));
        var sides = new List<float>();
        float acc = 0f;
        while (acc < target && sides.Count < 4096) { float side = rng.Range(lo, hi); sides.Add(side); acc += side * side * fill; }
        int n = sides.Count;
        if (n == 0) return;

        int m = Mathf.Max(64, 8 * n);
        var dirs = new Vector3[m];
        var cum = new float[m];
        float total = 0f, spin = rng.NextFloat() * 2f * Mathf.PI, under0 = Mathf.Clamp01(s.clumpUnderside);
        for (int k = 0; k < m; k++)
        {
            float y = 1f - 2f * (k + 0.5f) / m, rr = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)), a = spin + k * GoldenAngle;
            var d = new Vector3(Mathf.Cos(a) * rr, y, Mathf.Sin(a) * rr);
            var g = new Vector3(d.x / rad.x, d.y / rad.y, d.z / rad.z);   // along the ellipsoid normal at d (x) rad
            float stretch = g.magnitude * rad.x * rad.y * rad.z;          // its area per unit sphere area
            float ny = (vol.rot * g).normalized.y;
            float w = stretch * Mathf.Lerp(under0, 1f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((ny + 0.7f) / 0.7f)));
            dirs[k] = d; total += w; cum[k] = total;
        }

        Quaternion inv = Conjugate(vol.rot);
        float step = total / n, u = rng.NextFloat() * step, jit = 1f / Mathf.Sqrt(n);
        float volHash01 = Hash01(vol.hash ^ 0xC1A7C1A7u);
        int kc = 0;
        for (int c = 0; c < n; c++, u += step)
        {
            while (kc < m - 1 && cum[kc] < u) kc++;
            Vector3 d = (dirs[kc] + new Vector3(rng.Range(-jit, jit), rng.Range(-jit, jit), rng.Range(-jit, jit))).normalized;
            float sr = rng.Range(ClumpRadiusMin, ClumpRadiusMax);
            Vector3 centre = vol.centre + vol.rot * (Vector3.Scale(d, rad) * sr);
            Vector3 nrm = (vol.rot * new Vector3(d.x / rad.x, d.y / rad.y, d.z / rad.z)).normalized;
            ShrubPack.RollFrame(nrm, out Vector3 bx, out Vector3 by);
            float ra = rng.NextFloat() * 2f * Mathf.PI;
            Vector3 up = (bx * Mathf.Cos(ra) + by * Mathf.Sin(ra)).normalized;
            Vector3 across = Vector3.Cross(nrm, up);
            float h = 0.5f * sides[c];

            // the bend: the hull (the ellipsoid scaled sr) below each corner of the tangent plane, radially
            float sag = 0f;
            for (int q = 0; q < 4; q++)
            {
                Vector3 corner = centre + (((q & 1) == 0 ? up : -up) + ((q & 2) == 0 ? across : -across)) * h;
                float qn = EllipsoidNorm(corner, vol.centre, inv, rad);
                Vector3 onHull = vol.centre + (corner - vol.centre) * (sr / Mathf.Max(qn, 1e-4f));
                sag += Mathf.Max(0f, Vector3.Dot(centre - onHull, nrm));
            }
            sag = Mathf.Min(0.25f * sag, h);

            // the nearest twig point (else the attach segment's end)
            int bestSeg = vol.attachSeg; float bestT = 1f, bestD = float.MaxValue;
            for (int j = 0; j < vol.twigCount; j++)
            {
                WTwig twig = tw[vol.twigStart + j];
                for (int k = 0; k < twig.segCount; k++)
                {
                    int i = twig.segStart + k;
                    Vector3 a = P[W[i].from], ab = P[W[i].to] - a;
                    float t = ab.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(centre - a, ab) / ab.sqrMagnitude) : 0f;
                    float dd = (a + ab * t - centre).sqrMagnitude;
                    if (dd < bestD) { bestD = dd; bestSeg = i; bestT = t; }
                }
            }
            uint tq = ShrubPack.Unorm(bestT, 12);
            Vector3 basePos = Vector3.LerpUnclamped(P[W[bestSeg].from], P[W[bestSeg].to], tq / 4095f);
            float off = (centre - basePos).magnitude;

            uint hsh = Hash(seed, 0xC1A70000u + (uint)cards.Count);
            float rank = (c * 0.61803399f + volHash01) % 1f;
            cards.Add(new ShrubLeaf
            {
                volumeRank = ((uint)volIndex & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16),
                segmentT = ((uint)newIdx[bestSeg] & 0xFFFFFu) | (tq << 20),
                localPos = centre - vol.attach,
                sizePetiole = ShrubPack.FloatToHalfUp(off + h * ShrubLeafShapes.Sqrt2) | ((uint)ShrubPack.FloatToHalfUp(sag) << 16),
                tipOct = ShrubPack.OctEncode(up),
                rollHash = ShrubPack.Unorm(ShrubPack.EncodeRoll(up, nrm) / (2f * Mathf.PI), 16) | (hsh & 0xFFFF0000u),
            });
        }
    }

    // ---- frond cards (Task 7c, pines; design docs/research/2026-12-23-foliage-redo-design.md §2.3) --------------------
    // Per pad (its own stream: seed + 0xF20D0000 + volume) tall branchlet cards laid ALONG the pad's own twigs: anchored
    // at arc positions spaced so the pad's plane area (pi rx rz, from above) gets frondCoverage of opaque frond, each card
    // lying in the pad plane (levelled toward horizontal by frondLevel: tidy tiers), along its twig's flattened tangent
    // fanned +-frondFan alternately, rolled +-frondRoll about its spine, its base 0.12 L behind the anchor (consecutive
    // cards shingle: each starts on the previous one's needles); every twig end gets a tip card with its base 0.55 L back
    // (the foliage overhangs the wood). Length frondLength by the pad's size (small pads shorter), width L / 2.
    // Droop: the tree's (frondDroop, blended toward frondYoungDroop for the youngest trees) x 0.6-1.4 per card.
    public const float FrondMaxGrow = 1.3f;
    const float FrondPitchKeep = 0.2f;   // share of the twig's pitch out of the pad plane a (young) frond keeps

    static float FrondPadArea(in WVolume vol) => Mathf.PI * vol.radii.x * vol.radii.z;

    static float FrondBaseLength(in WVolume vol, ShrubBuildSettings s)
    {
        float lo = Mathf.Max(0.05f, Mathf.Min(s.frondLength.x, s.frondLength.y)), hi = Mathf.Max(lo, Mathf.Max(s.frondLength.x, s.frondLength.y));
        return Mathf.Lerp(lo, hi, vol.sizeT) * Mathf.Min(1f, 0.25f + 0.75f * Mathf.Min(vol.radii.x, vol.radii.z) / 0.9f);
    }

    static float FrondWant(in WVolume vol, ShrubBuildSettings s, float lenScale)
    {
        float L = FrondBaseLength(vol, s) * lenScale;
        return Mathf.Max(0f, s.frondCoverage) * FrondPadArea(vol) / (L * L * ShrubLeafShapes.FrondAspect * Mathf.Clamp(s.frondFill, 0.1f, 1f));
    }

    // The frond budget (as ClumpBudget): over maxFrondCards the fronds grow (up to FrondMaxGrow long), then the cover drops.
    static void FrondBudget(List<WVolume> V, ShrubBuildSettings s, out float lenScale, out float coverScale)
    {
        lenScale = 1f; coverScale = 1f;
        if (s.maxFrondCards <= 0) return;
        float want = 0f;
        foreach (var vol in V) if (vol.clump) want += FrondWant(vol, s, 1f);
        if (want <= s.maxFrondCards) return;
        lenScale = Mathf.Min(Mathf.Sqrt(want / s.maxFrondCards), FrondMaxGrow);
        coverScale = Mathf.Min(1f, s.maxFrondCards * lenScale * lenScale / want);
    }

    // How grown the tree is for its fronds: 0 at the bottom of heightRange .. 1 from frondYoungShare of the range up
    // (smoothstep), measured on the unbent skeleton's height.
    internal static float FrondGrown(ShrubBuildSettings s, float height)
    {
        float lo = Mathf.Min(s.heightRange.x, s.heightRange.y), hi = Mathf.Max(s.heightRange.x, s.heightRange.y);
        float g = hi > lo && s.frondYoungShare > 1e-4f ? Mathf.Clamp01((height - lo) / ((hi - lo) * s.frondYoungShare)) : 1f;
        return g * g * (3f - 2f * g);
    }

    // The tree's frond droop: frondDroop, blended toward frondYoungDroop for a tree in the lowest frondYoungShare of its
    // heightRange (young pine shoots turn up; grown trees' fronds lie level or hang).
    internal static float FrondTreeDroop(ShrubBuildSettings s, float height) =>
        Mathf.Lerp(s.frondYoungDroop, s.frondDroop, FrondGrown(s, height));

    static void PlaceFrondCards(in WVolume vol, int volIndex, ShrubBuildSettings s, List<Vector3> P, List<WSeg> W,
                                List<WTwig> tw, int[] newIdx, uint seed, List<ShrubLeaf> cards, float lenScale, float coverScale, float droop,
                                float grown, bool twigCard)
    {
        var rng = new LRandom(seed, 0xF20D0000u + (uint)volIndex);
        float L0 = FrondBaseLength(vol, s) * lenScale;
        float need = FrondWant(vol, s, lenScale) * coverScale;
        float total = 0f;
        for (int j = 0; j < vol.twigCount; j++) total += tw[vol.twigStart + j].length;
        if (need <= 0f || total <= 1e-4f || L0 <= 1e-4f) return;
        // every twig end gets its tip card; the rest of the pad's count is shared by twig length (the remainder carried
        // from twig to twig, so the pad gets its count: per-pad cover, not per-twig rounding)
        float body = Mathf.Max(0f, need - vol.twigCount), carry = 0.5f;
        Vector3 padUp = vol.rot * Vector3.up;
        if (padUp.y < 0f) padUp = -padUp;
        // Task 7c fix 1: a grown tree's pads are levelled fully (frondLevel only for the young: tidy, never tilted up)
        Vector3 planeUp = Vector3.Lerp(padUp, Vector3.up, Mathf.Lerp(Mathf.Clamp01(s.frondLevel), 1f, grown)).normalized;
        Vector3 fwd0 = vol.rot * Vector3.forward;
        float fanLo = Mathf.Min(s.frondFan.x, s.frondFan.y) * Mathf.Deg2Rad, fanHi = Mathf.Max(s.frondFan.x, s.frondFan.y) * Mathf.Deg2Rad;
        float rollMax = Mathf.Abs(s.frondRoll) * Mathf.Deg2Rad, fold = Mathf.Clamp(s.frondFold, 0f, 0.5f);
        float volHash01 = Hash01(vol.hash ^ 0xF20DF20Du);
        float side = rng.NextFloat() < 0.5f ? -1f : 1f;
        int c = 0;
        for (int j = 0; j < vol.twigCount; j++)
        {
            WTwig twig = tw[vol.twigStart + j];
            carry += body * twig.length / total;
            int n = Mathf.Clamp(Mathf.FloorToInt(carry), 0, 1024);
            carry -= n;
            for (int k = 0; k <= n; k++, c++)
            {
                bool tip = k == n;
                float u = rng.Range(0.2f, 0.8f), fanR = rng.Range(fanLo, fanHi), rollR = rng.Range(-1f, 1f), lenR = rng.Range(0.85f, 1.15f), dr = rng.Range(0.6f, 1.4f);
                uint hsh = Hash(seed, 0xF20D0000u + (uint)cards.Count);
                float arc = tip ? twig.length : (k + u) / n * twig.length;
                LocateOnTwig(twig, arc, P, W, out int seg, out float t);
                uint tq = ShrubPack.Unorm(t, 12);
                Vector3 a = P[W[seg].from], b = P[W[seg].to];
                Vector3 anchor = Vector3.LerpUnclamped(a, b, tq / 4095f);
                Vector3 d = (b - a).sqrMagnitude > 1e-12f ? (b - a).normalized : fwd0;
                // along: the twig flattened into the pad plane (FrondPitchKeep of its pitch kept), fanned in-plane
                Vector3 A = d - planeUp * (Vector3.Dot(d, planeUp) * (1f - FrondPitchKeep));
                if (twigCard)
                {
                    // Task 7h leafy-twig card: along the twig's own growth direction (its pitch kept), turned twigOutward
                    // toward outward from the pad's centre; its face plane holds the world up as far as it can (below)
                    Vector3 o = anchor - vol.centre;
                    A = d + (o.sqrMagnitude > 1e-8f ? o.normalized : Vector3.zero) * Mathf.Clamp01(s.twigOutward);
                }
                // Task 7c fix 1: a grown tree's fronds keep only DOWNWARD pitch (the spine never rises; the sag then hangs
                // the tip): the rise fades out with the growth
                if (A.y > 0f && !twigCard) A.y *= 1f - grown;
                if (A.sqrMagnitude < 1e-8f) A = fwd0 - planeUp * Vector3.Dot(fwd0, planeUp);
                if (A.sqrMagnitude < 1e-8f) ShrubPack.RollFrame(planeUp, out A, out _);
                A.Normalize();
                float fan = tip ? 0f : side * fanR;
                if (!tip) side = -side;
                Vector3 X0 = Vector3.Cross(planeUp, A).normalized;
                A = (A * Mathf.Cos(fan) + X0 * Mathf.Sin(fan)).normalized;
                // the card normal: the plane's up, rolled about the spine
                Vector3 nUp = twigCard ? Vector3.up : planeUp;
                Vector3 N = nUp - A * Vector3.Dot(nUp, A);
                N = N.sqrMagnitude > 1e-8f ? N.normalized : X0;
                float ra = rollR * rollMax;
                Vector3 Xr = Vector3.Cross(N, A);
                N = (N * Mathf.Cos(ra) + Xr * Mathf.Sin(ra)).normalized;
                float L = L0 * lenR;
                Vector3 basePos = anchor - A * (L * (tip ? 0.55f : 0.12f));
                uint dq = ShrubLeafShapes.FrondDroopBits(droop * dr);
                float dDec = ShrubLeafShapes.FrondDroop(dq << 4);
                float off = (basePos - anchor).magnitude;
                float extra = fold * ShrubLeafShapes.FrondAspect * L + Mathf.Abs(dDec) * L;
                uint h16 = ((hsh >> 16) & ~0x3F0u) | (dq << 4);
                float rank = (c * 0.61803399f + volHash01) % 1f;
                cards.Add(new ShrubLeaf
                {
                    volumeRank = ((uint)volIndex & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16),
                    segmentT = ((uint)newIdx[seg] & 0xFFFFFu) | (tq << 20),
                    localPos = basePos - vol.attach,
                    sizePetiole = ShrubPack.FloatToHalfUp(off + L * ShrubLeafShapes.FrondReach) | ((uint)ShrubPack.FloatToHalfUp(extra) << 16),
                    tipOct = ShrubPack.OctEncode(A),
                    rollHash = ShrubPack.Unorm(ShrubPack.EncodeRoll(A, N) / (2f * Mathf.PI), 16) | (h16 << 16),
                });
            }
        }
    }

    // ---- the merged crown (Task 7c, oak; design §3 option B): cards and loose leaves on ShrubCrownField's surface ------
    // The field: every clump pad (x PadShrink) + a lumpy blob at every volume twig's end (crownTwigBlob radius, squashed
    // 0.6-0.9 in y, jittered 0.25 m, weight 0.8-1.1; stream seed + 0xC20E0000).
    static ShrubCrownField BuildCrownField(List<WVolume> V, List<Vector3> P, List<WSeg> W, List<WTwig> tw, ShrubBuildSettings s, uint seed) =>
        ShrubCrownField.Build(CrownBlobs(V, P, W, tw, s, seed), Mathf.Clamp01(s.crownNoise), seed);

    // Task 7h crown normals: per volume the centre its leaves turn away from. Lobes (the merged crown): from the pad's
    // centre, 4 mean-shift steps over the crown field's blobs (weight x the blob's volume, Gaussian kernel of
    // crownLobeRadius m): the centre of the lobe of the crown the pad sits in. Otherwise every volume gets `crown`.
    static Vector4[] CrownLobes(List<WVolume> V, List<Vector3> P, List<WSeg> W, List<WTwig> tw, ShrubBuildSettings s, uint seed,
                                bool lobes, bool mergedCrown, Vector3 crown)
    {
        var o = new Vector4[V.Count];
        for (int v = 0; v < V.Count; v++) o[v] = new Vector4(crown.x, crown.y, crown.z, 1f);
        if (!lobes) return o;
        // the merged crown's blobs, or (no crown field: the pines' clumps) the leaf volumes themselves, so each foliage
        // clump of nearby pads shades round its own centre (the controller's "one lobe centre per clump")
        List<ShrubCrownField.Blob> blobs = mergedCrown ? CrownBlobs(V, P, W, tw, s, seed) : VolumeBlobs(V);
        float k = -0.5f / (s.crownLobeRadius * s.crownLobeRadius);
        for (int v = 0; v < V.Count; v++)
        {
            Vector3 c = V[v].centre;
            for (int it = 0; it < 4; it++)
            {
                Vector3 sum = Vector3.zero; float ws = 0f;
                foreach (var b in blobs)
                {
                    float w = b.weight * b.radii.x * b.radii.y * b.radii.z * Mathf.Exp(k * (b.centre - c).sqrMagnitude);
                    sum += b.centre * w; ws += w;
                }
                if (ws > 1e-12f) c = sum / ws;
            }
            o[v] = new Vector4(c.x, c.y, c.z, 1f);
        }
        return o;
    }

    static List<ShrubCrownField.Blob> VolumeBlobs(List<WVolume> V)
    {
        var blobs = new List<ShrubCrownField.Blob>(V.Count);
        foreach (var v in V) blobs.Add(new ShrubCrownField.Blob { centre = v.centre, rot = Quaternion.identity, radii = v.radii, weight = 1f });
        return blobs;
    }

    // the crown field's blobs (stream seed + 0xC20E0000; BuildCrownField's, unchanged)
    static List<ShrubCrownField.Blob> CrownBlobs(List<WVolume> V, List<Vector3> P, List<WSeg> W, List<WTwig> tw, ShrubBuildSettings s, uint seed)
    {
        var blobs = new List<ShrubCrownField.Blob>();
        var rng = new LRandom(seed, 0xC20E0000u);
        float bLo = Mathf.Max(0.1f, Mathf.Min(s.crownTwigBlob.x, s.crownTwigBlob.y)), bHi = Mathf.Max(bLo, Mathf.Max(s.crownTwigBlob.x, s.crownTwigBlob.y));
        foreach (WVolume vol in V)
        {
            if (!vol.clump) continue;
            blobs.Add(new ShrubCrownField.Blob { centre = vol.centre, rot = vol.rot, radii = vol.radii * ShrubCrownField.PadShrink, weight = ShrubCrownField.PadWeight });
            for (int j = 0; j < vol.twigCount; j++)
            {
                WTwig twig = tw[vol.twigStart + j];
                Vector3 end = P[W[twig.segStart + twig.segCount - 1].to];
                float r = rng.Range(bLo, bHi), sq = rng.Range(0.6f, 0.9f);
                var jit = new Vector3(rng.Range(-0.25f, 0.25f), rng.Range(-0.25f, 0.25f), rng.Range(-0.25f, 0.25f));
                blobs.Add(new ShrubCrownField.Blob { centre = end + jit, rot = Quaternion.identity, radii = new Vector3(r, r * sq, r), weight = rng.Range(0.8f, 1.1f) });
            }
        }
        return blobs;
    }

    // every clump volume's twig segments (working index, volume): the cards' and leaves' nearest-twig search, on a
    // uniform grid (cell TwigCell m; each segment listed in every cell its AABB touches) searched in growing shells
    sealed class TwigIndex
    {
        const float TwigCell = 0.6f;
        public readonly List<int> seg = new List<int>(), vol = new List<int>();
        public readonly List<Vector3> a = new List<Vector3>(), ab = new List<Vector3>();
        readonly Dictionary<long, List<int>> _grid = new Dictionary<long, List<int>>();
        Vector3Int _lo, _hi;
        static long Key(int x, int y, int z) => ((long)(x + 4096) << 26) | ((long)(y + 4096) << 13) | (long)(z + 4096);
        static Vector3Int CellOf(Vector3 p) => new Vector3Int(Mathf.FloorToInt(p.x / TwigCell), Mathf.FloorToInt(p.y / TwigCell), Mathf.FloorToInt(p.z / TwigCell));
        public TwigIndex(List<WVolume> V, List<Vector3> P, List<WSeg> W, List<WTwig> tw)
        {
            for (int v = 0; v < V.Count; v++)
            {
                if (!V[v].clump) continue;
                for (int j = 0; j < V[v].twigCount; j++)
                {
                    WTwig twig = tw[V[v].twigStart + j];
                    for (int k = 0; k < twig.segCount; k++)
                    {
                        int i = twig.segStart + k;
                        seg.Add(i); vol.Add(v); a.Add(P[W[i].from]); ab.Add(P[W[i].to] - P[W[i].from]);
                    }
                }
            }
            _lo = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue); _hi = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
            for (int k = 0; k < seg.Count; k++)
            {
                Vector3Int c0 = CellOf(Vector3.Min(a[k], a[k] + ab[k])), c1 = CellOf(Vector3.Max(a[k], a[k] + ab[k]));
                _lo = Vector3Int.Min(_lo, c0); _hi = Vector3Int.Max(_hi, c1);
                for (int z = c0.z; z <= c1.z; z++)
                    for (int y = c0.y; y <= c1.y; y++)
                        for (int x = c0.x; x <= c1.x; x++)
                        {
                            long key = Key(x, y, z);
                            if (!_grid.TryGetValue(key, out var list)) _grid[key] = list = new List<int>(4);
                            list.Add(k);
                        }
            }
        }
        // the nearest twig point to p: (working segment, t, volume); false when there is no twig
        // exact: shells of cells round p's cell until the next shell's nearest possible point is farther than the best
        // (ties go to the lowest list index, as a linear scan: deterministic)
        public bool Nearest(Vector3 p, out int wseg, out float t, out int v)
        {
            wseg = -1; t = 0f; v = -1;
            if (seg.Count == 0) return false;
            float best = float.MaxValue; int bestK = -1;
            Vector3Int c = CellOf(p);
            int maxR = Mathf.Max(Mathf.Max(Mathf.Abs(c.x - _lo.x), Mathf.Abs(c.x - _hi.x)),
                                 Mathf.Max(Mathf.Max(Mathf.Abs(c.y - _lo.y), Mathf.Abs(c.y - _hi.y)), Mathf.Max(Mathf.Abs(c.z - _lo.z), Mathf.Abs(c.z - _hi.z))));
            for (int r = 0; r <= maxR; r++)
            {
                if (bestK >= 0)
                {
                    float reach = (r - 1) * TwigCell;   // every point in shell r is at least this far from p
                    if (reach > 0f && reach * reach > best) break;
                }
                for (int z = c.z - r; z <= c.z + r; z++)
                    for (int y = c.y - r; y <= c.y + r; y++)
                        for (int x = c.x - r; x <= c.x + r; x++)
                        {
                            if (Mathf.Max(Mathf.Abs(x - c.x), Mathf.Max(Mathf.Abs(y - c.y), Mathf.Abs(z - c.z))) != r) continue;
                            if (!_grid.TryGetValue(Key(x, y, z), out var list)) continue;
                            foreach (int k in list)
                            {
                                Vector3 d = ab[k];
                                float tt = d.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(p - a[k], d) / d.sqrMagnitude) : 0f;
                                float dd = (a[k] + d * tt - p).sqrMagnitude;
                                if (dd < best || (dd == best && k < bestK)) { best = dd; bestK = k; t = tt; }
                            }
                        }
            }
            wseg = seg[bestK]; v = vol[bestK];
            return true;
        }
    }

    // Cards on the merged crown (stream seed + 0xC20C0000): sides from clumpCardSize until their opaque area reaches the
    // crown surface's area x clumpCoverage (the 7b count rule on the merged area; the budget grows the sides, then drops
    // the cover); centres on the surface (uniform, the underside thinned by clumpUnderside), 0.05-0.3 m inward; the card
    // plane = the BLURRED crown normal (the crown lights as one mass), rolled at random; tied to the nearest twig point of
    // any pad (t quantised first), so it rides that pad in the wind; the crown AO in hash bits 4-9.
    static void PlaceCrownCards(ShrubCrownField cf, TwigIndex ti, List<WVolume> V, ShrubBuildSettings s, List<Vector3> P,
                                List<WSeg> W, int[] newIdx, uint seed, List<ShrubLeaf> cards, out float coverScale)
    {
        coverScale = 1f;
        var rng = new LRandom(seed, 0xC20C0000u);
        float lo = Mathf.Max(0.05f, Mathf.Min(s.clumpCardSize.x, s.clumpCardSize.y)), hi = Mathf.Max(lo, Mathf.Max(s.clumpCardSize.x, s.clumpCardSize.y));
        float fill = Mathf.Clamp(s.clumpCardFill, 0.1f, 1f);
        float area = cf.Area, cov = Mathf.Max(0f, s.clumpCoverage);
        float want = area * cov / (fill * (lo * lo + lo * hi + hi * hi) / 3f);
        float sideScale = 1f;
        if (s.maxClumpCards > 0 && want > s.maxClumpCards)
        {
            sideScale = Mathf.Min(Mathf.Sqrt(want / s.maxClumpCards), ClumpMaxSideScale);
            coverScale = Mathf.Min(1f, s.maxClumpCards * sideScale * sideScale / want);
        }
        float target = area * cov * coverScale, acc = 0f;
        float under0 = Mathf.Clamp01(s.clumpUnderside);
        float rank0 = Hash01(Hash(seed, 0xC20CC20Cu));
        int guard = 0;
        while (acc < target && cards.Count < 8192 && guard++ < 200000)
        {
            float side = rng.Range(lo, hi) * sideScale;
            float pick = rng.NextFloat(), depth = rng.Range(0.05f, 0.3f), ra = rng.NextFloat() * 2f * Mathf.PI;
            if (!cf.SurfacePoint(ref rng, out Vector3 sp, out Vector3 fn)) continue;
            Vector3 nb = cf.CrownNormal(sp);
            float keep = Mathf.Lerp(under0, 1f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((nb.y + 0.7f) / 0.7f)));
            if (pick >= keep) continue;
            Vector3 centre = sp - fn * depth;
            if (!ti.Nearest(centre, out int wseg, out float t, out int v)) break;
            ShrubPack.RollFrame(nb, out Vector3 bx, out Vector3 by);
            Vector3 up = (bx * Mathf.Cos(ra) + by * Mathf.Sin(ra)).normalized;
            float h = 0.5f * side, bend = 0.1f * h;
            uint tq = ShrubPack.Unorm(t, 12);
            Vector3 basePos = Vector3.LerpUnclamped(P[W[wseg].from], P[W[wseg].to], tq / 4095f);
            float off = (centre - basePos).magnitude;
            uint hsh = Hash(seed, 0xC20C0000u + (uint)cards.Count);
            uint h16 = ((hsh >> 16) & ~0x3F0u) | (ShrubLeafShapes.CrownAoBits(cf.CrownAo(centre)) << 4);
            float rank = (cards.Count * 0.61803399f + rank0) % 1f;
            cards.Add(new ShrubLeaf
            {
                volumeRank = ((uint)v & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16),
                segmentT = ((uint)newIdx[wseg] & 0xFFFFFu) | (tq << 20),
                localPos = centre - V[v].attach,
                sizePetiole = ShrubPack.FloatToHalfUp(off + h * ShrubLeafShapes.Sqrt2) | ((uint)ShrubPack.FloatToHalfUp(bend) << 16),
                tipOct = ShrubPack.OctEncode(up),
                rollHash = ShrubPack.Unorm(ShrubPack.EncodeRoll(up, nb) / (2f * Mathf.PI), 16) | (h16 << 16),
            });
            acc += side * side * fill;
        }
    }

    // ---- Task 7j cloud clumps (option (c), one card kind): tufts filling each foliage clump's volume ---------------------
    // The pads' cloud field: every clump pad's ellipsoid, its vertical radius raised to cloudThickness x its mean horizontal
    // radius, all x cloudInflate / CloudIsoShare (a lone blob's iso surface sits at CloudIsoShare of its radii), weight 1,
    // x crownNoise (ShrubCrownField's noise: bumps, billows); stream seed ^ 0xC10D0F1E. Pads closer than about their size
    // merge into one mass; separate limbs stay separate masses with sky between them.
    // Task 7m (traced from a Scots pine photo, Tools~/TreeTrace; all off by default): cloudFlatBase turns each pad's blob
    // to world up (heading kept) and squashes its underside to (1 - cloudFlatBase) x its upper half - flat-bottomed,
    // domed shelves; cloudLayerGap cuts seeded, tilted, broken horizontal sky gaps through the field
    // (ShrubCrownField.LayerGaps) so the masses stand apart as layers, each with a flat underside.
    public const float CloudIsoShare = 0.5745f;   // (1 - d^2)^3 = ShrubCrownField.Iso at weight 1
    public const float CloudFallbackAo = 0.6f;    // the baked AO of twig-lined cards when a cloud build falls back (no clump surface)
    public const float CloudMaxRoll = 30f;        // degrees: a tuft's roll off the surface (frondRoll, capped: the skin faces out)
    public const float CloudRaggedTilt = 70f;     // degrees: Task 7m cloudRagged, the rise a rim spray is pulled toward (x0.85)
    static ShrubCrownField BuildCloudField(List<WVolume> V, ShrubBuildSettings s, uint seed)
    {
        var blobs = new List<ShrubCrownField.Blob>();
        float k = Mathf.Clamp(s.cloudInflate, 0.4f, 1.6f) / CloudIsoShare, thick = Mathf.Clamp(s.cloudThickness, 0.1f, 1.5f);
        float flat = Mathf.Clamp(s.cloudFlatBase, 0f, 0.9f);
        float yLo = float.MaxValue, yHi = float.MinValue;
        foreach (WVolume vol in V)
        {
            if (!vol.clump) continue;
            float rh = 0.5f * (vol.radii.x + vol.radii.z);
            var r = new Vector3(vol.radii.x, Mathf.Max(vol.radii.y, thick * rh), vol.radii.z) * k;
            if (flat > 0f)
            {
                // Task 7m cloudFlatBase: the pad's heading kept, turned to world up; the underside squashed
                blobs.Add(new ShrubCrownField.Blob { centre = vol.centre, rot = YawOnly(vol.rot), radii = r, weight = 1f, under = 1f - flat });
                yLo = Mathf.Min(yLo, vol.centre.y - r.y * (1f - flat)); yHi = Mathf.Max(yHi, vol.centre.y + r.y);
            }
            else
            {
                blobs.Add(new ShrubCrownField.Blob { centre = vol.centre, rot = vol.rot, radii = r, weight = 1f });
                yLo = Mathf.Min(yLo, vol.centre.y - r.y); yHi = Mathf.Max(yHi, vol.centre.y + r.y);
            }
        }
        System.Func<Vector3, float> gaps = s.cloudLayerGap > 0f && blobs.Count > 0
            ? ShrubCrownField.LayerGaps(yLo, yHi, Mathf.Max(0.5f, s.cloudLayerGap), seed ^ 0x1A7E2u) : null;
        return ShrubCrownField.Build(blobs, Mathf.Clamp01(s.crownNoise), seed ^ 0xC10D0F1Eu, gaps);
    }

    // Task 7m: a rotation's heading only (its forward projected on the ground; its right when it points straight up/down)
    static Quaternion YawOnly(Quaternion q)
    {
        Vector3 f = q * Vector3.forward;
        Vector2 h = new Vector2(f.x, f.z);
        if (h.sqrMagnitude < 1e-6f) { Vector3 rgt = q * Vector3.right; h = new Vector2(-rgt.z, rgt.x); }
        if (h.sqrMagnitude < 1e-12f) return Quaternion.identity;
        float yaw = Mathf.Atan2(h.x, h.y);
        return new Quaternion(0f, Mathf.Sin(0.5f * yaw), 0f, Mathf.Cos(0.5f * yaw));
    }

    // Tufts in the clump field (stream seed + 0xC10D0000), frond / twig cards (ShrubFrondVertex's record, unchanged):
    //   count   skin tufts until their opaque area (L^2 x FrondAspect x frondFill) reaches the field's surface area x
    //           frondCoverage (the underside thinned by cloudUnderside); a cloudShell share of all tufts are skin, the rest
    //           inner; over maxFrondCards the tufts grow (up to FrondMaxGrow), then the cover drops (as FrondBudget)
    //   skin    the card's middle 0.05-0.35 m under a uniform surface point; its spine runs along the surface (a random
    //           tangent, cloudUpBias up the slope) and rises cloudTilt (x0.6-1.4) out of it; its face = the surface normal
    //           (rolled +-frondRoll, at most CloudMaxRoll): a shingle that bristles at the silhouette
    //   inner   the middle 0.5-1.6 m inward (kept inside the field), tilted twice as steeply
    //   tie     the nearest pad twig point to the card's base (t quantised first); rejected if farther than
    //           ShrubClumps.MaxCrownOffset (no floaters); the card rides that twig's frame (and its volume) in the wind
    //   AO      baked in hash bits 10-15: (1 - cloudInnerDark x depth / 1.2 m) x (1 - cloudUnderDark x (1 - e^(-above / 1 m)))
    //           with depth = the middle's distance to the surface along the normal and above = the foliage straight above it
    //           (both marched in the field); droop in bits 4-9 as every frond's
    //   ragged  Task 7m cloudRagged (0 = off, no draw changes): a skin tuft on the rim (|normal.y| < 0.75, full below 0.25)
    //           is, with chance cloudRagged x rim (hashed, no extra draws), pulled to rise CloudRaggedTilt x 0.85 out of the
    //           surface, up to 1.4 x as long, its middle 0.1 L outside the skin: a spray poking past the outline
    static void PlaceCloudTufts(ShrubCrownField cf, TwigIndex ti, List<WVolume> V, ShrubBuildSettings s, List<Vector3> P,
                                List<WSeg> W, int[] newIdx, uint seed, float droop, List<ShrubLeaf> cards, out float coverScale)
    {
        coverScale = 1f;
        var rng = new LRandom(seed, 0xC10D0000u);
        float lo = Mathf.Max(0.05f, Mathf.Min(s.frondLength.x, s.frondLength.y)), hi = Mathf.Max(lo, Mathf.Max(s.frondLength.x, s.frondLength.y));
        float fill = Mathf.Clamp(s.frondFill, 0.1f, 1f), asp = ShrubLeafShapes.FrondAspect;
        float shell = Mathf.Clamp(s.cloudShell, 0.3f, 1f);
        float area = cf.Area, cov = Mathf.Max(0f, s.frondCoverage);
        float meanL2 = (lo * lo + lo * hi + hi * hi) / 3f;
        float want = area * cov / (fill * asp * meanL2) / shell;   // all tufts at the base length
        float lenScale = 1f;
        if (s.maxFrondCards > 0 && want > s.maxFrondCards)
        {
            lenScale = Mathf.Min(Mathf.Sqrt(want / s.maxFrondCards), FrondMaxGrow);
            coverScale = Mathf.Min(1f, s.maxFrondCards * lenScale * lenScale / want);
        }
        int cap = s.maxFrondCards > 0 ? Mathf.Min(s.maxFrondCards, 8192) : 8192;
        float target = area * cov * coverScale, acc = 0f;
        float under0 = Mathf.Clamp01(s.cloudUnderside), tilt0 = Mathf.Clamp(s.cloudTilt, 0f, 80f) * Mathf.Deg2Rad;
        float upBias = Mathf.Clamp01(s.cloudUpBias), rollMax = Mathf.Min(Mathf.Abs(s.frondRoll), CloudMaxRoll) * Mathf.Deg2Rad, fold = Mathf.Clamp(s.frondFold, 0f, 0.5f);
        float innerDark = Mathf.Clamp01(s.cloudInnerDark), underDark = Mathf.Clamp01(s.cloudUnderDark);
        float rag = Mathf.Clamp01(s.cloudRagged);
        float rank0 = Hash01(Hash(seed, 0xC10DC10Du));
        int guard = 0;
        while (acc < target && cards.Count < cap && guard++ < 400000)
        {
            bool inner = rng.NextFloat() >= shell;
            float L = rng.Range(lo, hi) * lenScale;
            float pick = rng.NextFloat(), tiltR = rng.Range(0.6f, 1.4f), dr = rng.Range(0.6f, 1.4f), rollR = rng.Range(-1f, 1f);
            float dIn = inner ? rng.Range(0.5f, 1.6f) : rng.Range(0.05f, 0.35f);
            var r3 = new Vector3(rng.Range(-1f, 1f), rng.Range(-1f, 1f), rng.Range(-1f, 1f));
            if (!cf.SurfacePoint(ref rng, out Vector3 sp, out Vector3 fn)) continue;
            Vector3 nb = cf.CrownNormal(sp);
            float keep = Mathf.Lerp(under0, 1f, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((nb.y + 0.7f) / 0.7f)));
            if (pick >= keep) continue;
            // the card's middle under the skin (an inner one stays inside the field: halved toward the skin until it is)
            Vector3 mid = sp - fn * dIn;
            for (int it = 0; it < 4 && cf.Sample(mid) < ShrubCrownField.Iso; it++) { dIn *= 0.5f; mid = sp - fn * dIn; }
            Vector3 n = (fn + nb).sqrMagnitude > 1e-8f ? (fn + nb).normalized : fn;
            Vector3 upT = Vector3.up - n * Vector3.Dot(Vector3.up, n);
            Vector3 T = r3 - n * Vector3.Dot(r3, n);
            if (T.sqrMagnitude < 1e-6f) ShrubPack.RollFrame(n, out T, out _);
            T = T.normalized + upT * upBias;
            T -= n * Vector3.Dot(T, n);
            if (T.sqrMagnitude < 1e-8f) ShrubPack.RollFrame(n, out T, out _);
            T.Normalize();
            float th = Mathf.Min(tilt0 * tiltR * (inner ? 2f : 1f), 80f * Mathf.Deg2Rad);
            if (rag > 0f && !inner)
            {
                // Task 7m cloudRagged: a rim tuft (the surface facing sideways) stands out and reaches past the outline
                float rim = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((0.75f - Mathf.Abs(n.y)) / 0.5f));
                if (Hash01(Hash(seed, 0xC10DA000u + (uint)guard)) < rag * rim)
                {
                    th = Mathf.Lerp(th, CloudRaggedTilt * Mathf.Deg2Rad, 0.85f);
                    L *= 1f + 0.4f * Hash01(Hash(seed, 0xC10DB000u + (uint)guard));
                    mid = sp + fn * (0.1f * L);
                }
            }
            Vector3 A = (T * Mathf.Cos(th) + n * Mathf.Sin(th)).normalized;
            Vector3 N = n - A * Vector3.Dot(n, A);
            N = N.sqrMagnitude > 1e-8f ? N.normalized : T;
            float ra = rollR * rollMax;
            Vector3 Xr = Vector3.Cross(N, A);
            N = (N * Mathf.Cos(ra) + Xr * Mathf.Sin(ra)).normalized;
            Vector3 basePos = mid - A * (0.5f * L);
            if (!ti.Nearest(basePos, out int wseg, out float t, out int v)) break;
            uint tq = ShrubPack.Unorm(t, 12);
            Vector3 anchor = Vector3.LerpUnclamped(P[W[wseg].from], P[W[wseg].to], tq / 4095f);
            float off = (basePos - anchor).magnitude;
            if (off > ShrubClumps.MaxCrownOffset - 0.05f) continue;
            // the baked AO: depth to the skin along the normal, foliage straight above (0.1 m / 0.25 m steps)
            float depth = 0f;
            while (depth < 2.5f && cf.Sample(mid + fn * depth) >= ShrubCrownField.Iso) depth += 0.1f;
            float above = 0f;
            for (float y = 0.25f; y <= 8f; y += 0.25f) if (cf.Sample(mid + Vector3.up * y) >= ShrubCrownField.Iso) above += 0.25f;
            float ao = (1f - innerDark * Mathf.Clamp01(depth / 1.2f)) * (1f - underDark * (1f - Mathf.Exp(-above / 1.0f)));
            uint dq = ShrubLeafShapes.FrondDroopBits(droop * dr);
            float dDec = ShrubLeafShapes.FrondDroop(dq << 4);
            float extra = fold * asp * L + Mathf.Abs(dDec) * L;
            uint hsh = Hash(seed, 0xC10D0000u + (uint)cards.Count);
            uint h16 = ((hsh >> 16) & 0xFu) | (dq << 4) | (ShrubLeafShapes.CloudAoBits(ao) << 10);
            float rank = (cards.Count * 0.61803399f + rank0) % 1f;
            cards.Add(new ShrubLeaf
            {
                volumeRank = ((uint)v & 0xFFFFu) | (ShrubPack.Unorm(rank, 16) << 16),
                segmentT = ((uint)newIdx[wseg] & 0xFFFFFu) | (tq << 20),
                localPos = basePos - V[v].attach,
                sizePetiole = ShrubPack.FloatToHalfUp(off + L * ShrubLeafShapes.FrondReach) | ((uint)ShrubPack.FloatToHalfUp(extra) << 16),
                tipOct = ShrubPack.OctEncode(A),
                rollHash = ShrubPack.Unorm(ShrubPack.EncodeRoll(A, N) / (2f * Mathf.PI), 16) | (h16 << 16),
            });
            if (!inner) acc += L * L * asp * fill;
        }
    }

    // Task 7l crownLeafReach: the slack over petiole + blade a pulled-in crown leaf may sit from its twig point, metres;
    // and the last build's (pulled, dropped) counts (report only; [ThreadStatic]: BuildMany runs builds on workers)
    public const float CrownLeafReachSlack = 0.02f;
    [System.ThreadStatic] public static (int pulled, int dropped) CrownLeafReachLast;

    // Loose leaves on the merged crown (the hybrid near layer; stream seed + 0xC20D0000): count leaves in the
    // crownLeafBand round the surface (outside included: a ragged edge), each tied to its nearest twig point and riding a
    // fixed rest offset from it (ShrubData.LeafOffsets); the tip runs along the surface, drooping a little; the face toward
    // the sky turned faceOutward toward the blurred crown normal, jittered. Grouped by the volume of their twig. A pad
    // that got none (buried inside the crown) keeps minLeavesPerVolume leaves on its own twigs (offset 0).
    static List<ShrubLeaf>[] PlaceCrownLeaves(ShrubCrownField cf, TwigIndex ti, List<WVolume> V, int count, ShrubBuildSettings s,
                                              List<Vector3> P, List<WSeg> W, List<WTwig> tw, int[] newIdx, uint seed)
    {
        var per = new List<ShrubLeaf>[V.Count];
        for (int v = 0; v < V.Count; v++) per[v] = new List<ShrubLeaf>();
        var rng = new LRandom(seed, 0xC20D0000u);
        float bLo = Mathf.Min(s.crownLeafBand.x, s.crownLeafBand.y), bHi = Mathf.Max(s.crownLeafBand.x, s.crownLeafBand.y);
        float jit = Mathf.Tan(Mathf.Clamp(s.faceJitter, 0f, 80f) * Mathf.Deg2Rad);
        int placed = 0, guard = 0;
        CrownLeafReachLast = default;
        int reachPulled = 0, reachDropped = 0;
        while (placed < count && guard++ < count * 4 + 64)
        {
            float u = rng.Range(bLo, bHi), droop = rng.Range(0f, 0.3f), lenR = rng.NextFloat(), pet = rng.Range(s.petioleLength.x, s.petioleLength.y);
            var r3 = new Vector3(rng.Range(-1f, 1f), rng.Range(-1f, 1f), rng.Range(-1f, 1f));
            var j3 = new Vector3(rng.Range(-1f, 1f), rng.Range(-1f, 1f), rng.Range(-1f, 1f)) * jit;
            if (!cf.SurfacePoint(ref rng, out Vector3 sp, out Vector3 fn)) continue;
            Vector3 b = sp + fn * u;
            if (!ti.Nearest(b, out int wseg, out float t, out int v)) break;
            float len = Mathf.Lerp(s.bladeLength.x, s.bladeLength.y, lenR);
            if (s.crownLeafReach)
            {
                // Task 7l: pull the base in to petiole + blade (+ slack) of its twig point (t quantised as CrownLeaf's);
                // drop it if that buries it deeper inside the crown than the band's inner edge
                Vector3 anchor = Vector3.LerpUnclamped(P[W[wseg].from], P[W[wseg].to], ShrubPack.Unorm(t, 12) / 4095f);
                Vector3 d = b - anchor;
                float off = d.magnitude, reach = pet + len + CrownLeafReachSlack;
                if (off > reach)
                {
                    b = anchor + d * (reach / off);
                    float depth = 0f;
                    while (depth <= -bLo + 0.05f && cf.Sample(b + fn * depth) >= ShrubCrownField.Iso) depth += 0.05f;
                    if (depth > -bLo) { reachDropped++; continue; }
                    reachPulled++;
                }
            }
            Vector3 nb = cf.CrownNormal(sp);
            Vector3 tan = r3 - nb * Vector3.Dot(r3, nb);
            if (tan.sqrMagnitude < 1e-6f) ShrubPack.RollFrame(nb, out tan, out _);
            Vector3 tip = (tan.normalized - Vector3.up * droop).normalized;
            Vector3 n0 = Vector3.Lerp(Vector3.up, nb, s.faceOutward).normalized + j3;
            Vector3 nrm = n0 - tip * Vector3.Dot(n0, tip);
            if (nrm.sqrMagnitude < 1e-8f) ShrubPack.RollFrame(tip, out _, out nrm);
            nrm.Normalize();
            per[v].Add(CrownLeaf(V[v], wseg, t, b, tip, nrm, len, pet, P, W, newIdx));
            placed++;
        }
        CrownLeafReachLast = (reachPulled, reachDropped);
        int minPer = Mathf.Max(1, s.minLeavesPerVolume);
        for (int v = 0; v < V.Count; v++)
        {
            if (per[v].Count > 0 || V[v].twigCount == 0) continue;
            var rv = new LRandom(seed, 0xC20D8000u + (uint)v);
            WTwig twig = tw[V[v].twigStart];
            for (int q = 0; q < minPer; q++)
            {
                LocateOnTwig(twig, (0.3f + 0.7f * (q + 0.5f) / minPer) * twig.length, P, W, out int seg, out float t);
                Vector3 a = P[W[seg].from], d = P[W[seg].to] - a;
                Vector3 tdir = d.sqrMagnitude > 1e-12f ? d.normalized : V[v].rot * Vector3.forward;
                Vector3 side = Vector3.Cross(Vector3.up, tdir);
                side = side.sqrMagnitude > 1e-8f ? side.normalized : V[v].rot * Vector3.right;
                Vector3 tip = (tdir * 0.5f + side * ((q & 1) == 0 ? 1f : -1f) - Vector3.up * 0.2f).normalized;
                Vector3 nrm = Vector3.up - tip * Vector3.Dot(Vector3.up, tip);
                if (nrm.sqrMagnitude < 1e-8f) ShrubPack.RollFrame(tip, out _, out nrm);
                nrm.Normalize();
                uint tq = ShrubPack.Unorm(t, 12);
                per[v].Add(CrownLeaf(V[v], seg, tq / 4095f, Vector3.LerpUnclamped(a, a + d, tq / 4095f), tip, nrm,
                                     Mathf.Lerp(s.bladeLength.x, s.bladeLength.y, rv.NextFloat()), rv.Range(s.petioleLength.x, s.petioleLength.y), P, W, newIdx));
            }
        }
        return per;
    }

    // a crown leaf record (volume rank and hash filled in when the volumes' leaves are laid out): petiole base b, tied to
    // (wseg, t) with t quantised first; the petiole slot holds |b - twig point| + the petiole, rounded up
    static ShrubLeaf CrownLeaf(in WVolume vol, int wseg, float t, Vector3 b, Vector3 tip, Vector3 nrm, float len, float pet,
                               List<Vector3> P, List<WSeg> W, int[] newIdx)
    {
        uint tq = ShrubPack.Unorm(t, 12);
        Vector3 anchor = Vector3.LerpUnclamped(P[W[wseg].from], P[W[wseg].to], tq / 4095f);
        float off = (b - anchor).magnitude;
        return new ShrubLeaf
        {
            segmentT = ((uint)newIdx[wseg] & 0xFFFFFu) | (tq << 20),
            localPos = b - vol.attach,
            sizePetiole = ShrubPack.FloatToHalf(len) | ((uint)ShrubPack.FloatToHalfUp(off + pet) << 16),
            tipOct = ShrubPack.OctEncode(tip),
            rollHash = ShrubPack.Unorm(ShrubPack.EncodeRoll(tip, nrm) / (2f * Mathf.PI), 16),
        };
    }

    // The cards' (and with leaf offsets the leaves') rest reach box: every record's cull sphere at rest, plus the volumes.
    static Bounds CardsBox(ShrubLeafVolume[] vols, ShrubLeaf[] cards, ShrubLeaf[] leaves, ShrubSegment[] segs, bool withLeaves)
    {
        Bounds b = VolumesBox(vols);
        void Add(in ShrubLeaf l)
        {
            Vector3 p = segs[l.Segment].PointAt(l.T);
            float r = l.BladeLength + l.PetioleLength;
            b.Encapsulate(new Bounds(p, 2f * new Vector3(r, r, r)));
        }
        foreach (var c in cards) Add(c);
        if (withLeaves) foreach (var l in leaves) Add(l);
        return b;
    }

    // The volumes' rest AABB (each rotated ellipsoid exactly): the clump cards' crown.
    static Bounds VolumesBox(ShrubLeafVolume[] vols)
    {
        if (vols.Length == 0) return new Bounds();
        Vector3 lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), hi = -lo;
        foreach (ShrubLeafVolume vol in vols)
        {
            Quaternion q = vol.Rotation;
            Vector3 ex = q * new Vector3(vol.radii.x, 0f, 0f), ey = q * new Vector3(0f, vol.radii.y, 0f), ez = q * new Vector3(0f, 0f, vol.radii.z);
            var ext = new Vector3(Mathf.Sqrt(ex.x * ex.x + ey.x * ey.x + ez.x * ez.x),
                                  Mathf.Sqrt(ex.y * ex.y + ey.y * ey.y + ez.y * ez.y),
                                  Mathf.Sqrt(ex.z * ex.z + ey.z * ey.z + ez.z * ez.z));
            lo = Vector3.Min(lo, vol.Centre - ext); hi = Vector3.Max(hi, vol.Centre + ext);
        }
        return new Bounds((lo + hi) * 0.5f, hi - lo);
    }

    // One core record per shell volume and its vertex binding (ShrubCore): each core vertex rides on the pin of the
    // volume's leaf whose petiole base is nearest it (that leaf's segment and quantised t), so the wind moves it with
    // exactly the frame that leaf's base and blade move by: relative to that leaf it only turns rigidly about the base,
    // as the blade does, and the core can neither lag behind the shell nor push out through it. reach = the longest
    // twig-chain arc from the attach point to a binding point + that vertex's offset from it (at the larger of coreScale /
    // coreFarScale): the cull sphere around the moved attach point holds the core in every pose (rotations about the
    // chain's pivots never carry a point farther than the chain's length).
    // The core radius per volume (fix round 1): coreScale x the shell's cover k = clamp(sqrt(2 x sum of blade areas (0.5 L^2)
    // / ellipsoid surface), 0.4, 1) (a thin shell hides a smaller core), then shrunk so every berry / flower body near it
    // stays outside (0.9 x its ellipsoid norm minus its radius, at least 0.2). A volume of a shell build without a core
    // gets attachPoint.w = -r: both CSLeafCulls exempt its leaves from the takeover and the shadow thinning (they never
    // vanish; nothing stands in for them).
    static void BuildCores(List<WVolume> V, ShrubLeafVolume[] vols, ShrubLeaf[] leaves, ShrubSegment[] segs, ShrubPart[] parts,
                           ShrubData data, ShrubBuildSettings s, out ShrubLeaf[] cores, out uint[] bind)
    {
        for (int v = 0; v < V.Count; v++)
            if (!(V[v].core && vols[v].leafCount > 0)) vols[v].attachPoint.w = -Mathf.Abs(vols[v].attachPoint.w) - 1e-6f;
        int nc = 0;
        for (int v = 0; v < V.Count; v++) if (V[v].core && vols[v].leafCount > 0) nc++;
        cores = new ShrubLeaf[nc];
        bind = new uint[nc * ShrubCore.Vertices];
        float scale = Mathf.Clamp(s.coreScale, 0.05f, 1.5f), far = Mathf.Max(scale, Mathf.Clamp(s.coreFarScale, 0.05f, 1.5f));
        float lump = Mathf.Clamp(s.coreLump, 0f, 0.9f);
        int c = 0;
        for (int v = 0; v < V.Count; v++)
        {
            if (!V[v].core || vols[v].leafCount <= 0) continue;
            ShrubLeafVolume vol = vols[v];
            int att = vol.attachSegment;
            float reach = 0f;
            float blade = 0f;
            for (int li = vol.firstLeaf; li < vol.firstLeaf + vol.leafCount; li++) blade += 0.5f * leaves[li].BladeLength * leaves[li].BladeLength;
            float k = Mathf.Clamp(Mathf.Sqrt(2f * blade / Mathf.Max(EllipsoidArea(vol.Radii), 1e-6f)), 0.4f, 1f);
            float cs = scale * k;
            Quaternion inv = Conjugate(vol.Rotation);
            if (parts != null)
                foreach (var pt in parts)
                {
                    Vector3 pc = pt.Kind == ShrubPart.KindBerry ? ShrubWindModel.BerryCentre(data, null, pt) : ShrubWindModel.PartCalyx(data, null, pt);
                    float qn = EllipsoidNorm(pc, vol.Centre, inv, vol.Radii);
                    float rr = (pt.Kind == ShrubPart.KindBerry ? ShrubPart.BerryElongation : 1f) * pt.Radius / Mathf.Min(vol.radii.x, Mathf.Min(vol.radii.y, vol.radii.z));
                    if (qn - rr < cs / 0.9f) cs = Mathf.Max(0.2f * scale, 0.9f * (qn - rr));
                }
            for (int vid = 0; vid < ShrubCore.Vertices; vid++)
            {
                Vector3 x = ShrubCore.RestVertex(vol, vid, cs, lump);
                int best = vol.firstLeaf; float bd = float.MaxValue;
                for (int li = vol.firstLeaf; li < vol.firstLeaf + vol.leafCount; li++)
                {
                    float dd = (vol.AttachPoint + leaves[li].localPos - x).sqrMagnitude;
                    if (dd < bd) { bd = dd; best = li; }
                }
                ShrubLeaf L = leaves[best];
                bind[c * ShrubCore.Vertices + vid] = L.segmentT;
                // the chain arc from the attach point to the pin (a leaf sits on a volume twig of this volume)
                int sg = L.Segment;
                float arc = segs[sg].Length * L.T;
                for (int q = sg; segs[q].parent >= 0 && segs[q].parent != att; q = segs[q].parent)
                    arc += segs[segs[q].parent].Length * segs[q].wind.w;
                Vector3 pin = segs[sg].PointAt(L.T);
                Vector3 xf = ShrubCore.RestVertex(vol, vid, far, lump);
                reach = Mathf.Max(reach, arc + (xf - pin).magnitude);
            }
            cores[c] = new ShrubLeaf
            {
                volumeRank = (uint)v & 0xFFFFu,
                segmentT = ((uint)att & 0xFFFFFu) | (ShrubPack.Unorm(1f, 12) << 20),
                localPos = new Vector3(cs, lump, k),
                sizePetiole = ShrubPack.FloatToHalf(reach * 1.02f + 0.005f),
                tipOct = 0u,
                rollHash = vol.hash,
            };
            c++;
        }
    }

    static int[] LeafletSizes(int kMin, int kMax)
    {
        var odd = new List<int>();
        for (int k = kMin; k <= kMax; k++) if ((k & 1) == 1) odd.Add(k);
        if (odd.Count == 0) for (int k = kMin; k <= kMax; k++) odd.Add(k);
        return odd.ToArray();
    }

    static bool[] ReachableSums(int n, int[] sizes)
    {
        var r = new bool[Mathf.Max(0, n) + 1];
        r[0] = true;
        for (int i = 1; i <= n; i++) foreach (int z in sizes) if (z <= i && r[i - z]) { r[i] = true; break; }
        return r;
    }

    // Compound leaves: each volume's leaflet count goes down to the nearest sum of whole leaves (e.g. 3s and 5s: 4 -> 3,
    // 7 -> 6), so no leaf is left with a remainder of 1, 2 or 4 leaflets. Only ever lowers a count (the budget holds).
    static void TrimToWholeLeaves(int[] counts, ShrubBuildSettings s)
    {
        int kMin = Mathf.Max(1, Mathf.Min(s.leafletsPerLeaf.x, s.leafletsPerLeaf.y));
        int kMax = Mathf.Max(kMin, Mathf.Max(s.leafletsPerLeaf.x, s.leafletsPerLeaf.y));
        int[] sizes = LeafletSizes(kMin, kMax);
        int most = 0;
        foreach (int c in counts) most = Mathf.Max(most, c);
        bool[] reach = ReachableSums(most, sizes);
        for (int v = 0; v < counts.Length; v++)
        {
            int c = counts[v];
            while (c > 0 && !reach[c]) c--;
            counts[v] = c > 0 ? c : Mathf.Min(counts[v], sizes[0]);   // never empty a volume
        }
    }

    static float EllipsoidNorm(Vector3 p, Vector3 centre, Quaternion inv, Vector3 rad)
    {
        Vector3 l = inv * (p - centre);
        return new Vector3(l.x / rad.x, l.y / rad.y, l.z / rad.z).magnitude;
    }

    // Knud Thomsen's approximation, within ~1%.
    static float EllipsoidArea(Vector3 r)
    {
        const float p = 1.6075f;
        float ab = Mathf.Pow(r.x * r.y, p), ac = Mathf.Pow(r.x * r.z, p), bc = Mathf.Pow(r.y * r.z, p);
        return 4f * Mathf.PI * Mathf.Pow((ab + ac + bc) / 3f, 1f / p);
    }

    // ---- bark -------------------------------------------------------------------------

    sealed class BarkBuffers
    {
        public float age = 1f;   // Task 13: the tree's age (ShrubOlive.Age), once per sweep (1 with ageRadius off)
        public readonly List<Vector3> pos = new List<Vector3>(), nrm = new List<Vector3>();
        public readonly List<Vector4> tan = new List<Vector4>(), uv0 = new List<Vector4>(), uv1 = new List<Vector4>();
        public readonly List<int> idx = new List<int>();
        public readonly List<float> ts = new List<float>();   // per-segment ring t's (per build: Build stays reentrant)
        public readonly List<float> extraTs = new List<float>(); // joint fillets: the t's ShrubJoint.Densify added (Task 3e)
        public List<BreakCapReq> caps;                         // broken ends to cap after the deform (Task 5); null: none
    }

    // A broken end's last ring as swept (Task 5): its first vertex, sides, T and seam direction u (the slots' rest
    // frame, which the gnarl deform keeps), the segment, level, end along and end radius.
    struct BreakCapReq
    {
        public int ring, sides, seg, level;
        public Vector3 T, u;
        public float alongEnd, r;
    }

    static readonly float[] _collarRings = { 0.8f, 2f, 4f };   // in own radii from the pivot

    // How finely one bark LOD is swept. Full = the settings (and the only sweep that records each segment's seam side).
    struct BarkLod
    {
        public int[] sides;             // per level; null = the settings' ringSidesByLevel
        public float ringScale;         // x the ring spacing
        public int maxRings;            // per segment; 0 = the settings'
        public int twistMaxRings;       // the cap ShrubGnarl.TwistRings works to (it may add up to 2 x this); 0 = maxRings
        public bool collars;            // the extra collar rings at a fork
        public bool writeSides;         // record segs[].sideRadius1 (LOD0 only)
        public bool dropSideVolumeTwigs; // the side twigs off a volume's leader (level >= 4 volume twigs)
        public bool dropVolumeTwigs;    // every twig inside a leaf volume
        public float dropBelowRadius;   // side axes (level >= 1) thinner than this at their base
        public float straightBelowRadius; // swept straight when thinner (max with the settings')
        public bool thorns;             // the settings' prickles (LOD0 only: sub-pixel past ~10 m)
        public int splitSidesPerStrand; // split stems get at least this many ring sides per strand (ShrubTrunk.SplitSides; 0 = none)
        public bool smooth;             // smoothCentreline applies (LOD0, LOD1; Far hands over to tubes and keeps its 1 ring)
        public float twistTurn;         // TwistRings' bound per ring (share of half a lobe period); 0 = ShrubGnarl.AliasTurn

        public static BarkLod Full(ShrubBuildSettings s) => new BarkLod { ringScale = 1f, collars = true, writeSides = true, thorns = true, splitSidesPerStrand = 8, smooth = true,
                                                                       twistTurn = ShrubGnarl.NearTwistTurn,   // look round 1: no twist bands up close
                                                                       dropVolumeTwigs = HideTwigBark(s) };
        // Task 7h look round: twig-card species draw no bark on the leaf volumes' twigs (the sprays carry their own)
        public static bool HideTwigBark(ShrubBuildSettings s) => s != null && s.twigHideBark && TwigsDrawn(s);
        // LOD1's per-segment ring cap on a twisted species (see Mid).
        public const int MidTwistRings = 6;
        // ~1/3 of LOD0's triangles (ShrubBuildTests.Build_BarkLodsShrink: < 1/2)
        // the species' ringSidesLod1 / ringSidesLod2 when set (trees: more sides on the trunk so its section reads)
        public static BarkLod Mid(ShrubBuildSettings s) => new BarkLod
        {
            sides = s != null && s.ringSidesLod1 != null && s.ringSidesLod1.Length > 0 ? s.ringSidesLod1 : new[] { 6, 5, 3, 3, 3 }, ringScale = 2.5f, maxRings = 2,
            // GPU trees Task 8 fix round 1: only the twist's extra rings get the higher cap (TwistRings, lobed twisted
            // sections), so LOD1's turn per ring stays under half a lobe period on a tree; no twist / round: unchanged
            twistMaxRings = MidTwistRings, dropSideVolumeTwigs = true, dropVolumeTwigs = HideTwigBark(s), straightBelowRadius = 0.006f,
            smooth = true,
            splitSidesPerStrand = 4,   // a split stem keeps its strands as a full flute at mid distance
        };
        // ~1/10 (test: < 1/6)
        public static BarkLod Far(ShrubBuildSettings s) => new BarkLod
        {
            sides = s != null && s.ringSidesLod2 != null && s.ringSidesLod2.Length > 0 ? s.ringSidesLod2 : new[] { 4, 3, 3, 3, 3 }, ringScale = 6f, maxRings = 1, dropVolumeTwigs = true, dropBelowRadius = 0.0022f,
            straightBelowRadius = 0.05f,
        };
    }

    // ---- tube strands (shrub GPU system plan, Task 6) ---------------------------------------------------------------
    // Every axis chain (as SweepBark walks them, LOD0: nothing dropped) cut into strands of <= ShrubTubeCpu.MaxStrandSegments
    // consecutive segments, in chain order. A strand carries the axis constants SweepAxis uses (root, straight, level, sink,
    // parent radius, the axis start) and its neighbours' ids for the end tangents, so the vertex shader rebuilds the same
    // rings (ShrubTubeCpu) from the segment table alone; maxRadius is a build-time bound of everything the strand draws
    // around its moved centreline end points (CSTubeCull's box pad).
    static ShrubTube[] BuildTubes(WSeg[] S, int[] cont, ShrubSegment[] segs, float[] along, ShrubBuildSettings s, float[] segDry = null)
    {
        var tubes = new List<ShrubTube>();
        var chain = new List<int>();
        int n = S.Length;
        const int M = ShrubTubeCpu.MaxStrandSegments;
        for (int s0 = 0; s0 < n; s0++)
        {
            if (S[s0].cont && S[s0].parent >= 0) continue;   // not an axis start
            chain.Clear();
            for (int c = s0; c >= 0; c = cont[c]) chain.Add(c);
            WSeg first = S[s0];
            bool isRoot = first.parent < 0;
            bool straight = first.volumeTwig || first.r0 < s.straightBelowRadius;   // = SweepAxis at LOD0
            float parentR = 0f;
            if (!isRoot)
            {
                ShrubSegment ps = segs[first.parent];
                parentR = Mathf.Lerp(ps.axisRadius0.w, ps.sideRadius1.w, first.attachT);
            }
            float sink = isRoot ? RootSink(s, segs[s0].Axis, first.r0) : 0.6f * parentR;
            float flare = isRoot ? s.rootFlare : s.collar;
            float ownR = Mathf.Max(s.minRadius, first.r1);
            int level = Mathf.Clamp(first.level, 0, 7);
            int nc = chain.Count;
            for (int k0 = 0; k0 < nc; k0 += M)
            {
                int count = Mathf.Min(M, nc - k0);
                bool firstOfAxis = k0 == 0, ends = k0 + count >= nc;
                var ids = new uint[M];
                for (int k = 0; k < M; k++) ids[k] = k < count ? (uint)chain[k0 + k] : ShrubTube.None;
                uint next = ends ? ShrubTube.None : (uint)chain[k0 + count];
                uint prev = firstOfAxis ? ShrubTube.None : (uint)chain[k0 - 1];

                // reach around the moved end points: the thickest ring (flare at the strand's start, lumps, ovality),
                // the Hermite bulge off the chord (<= 4/27 len (|m0/len - axis| + |m1/len - axis|)), the wind's arc
                // between a segment's moved ends (a point at t turns with nlerp(q0, q1, t): off the chord by up to
                // len x theta / 4, theta = its own spring + volume deformation <= ~0.75 rad: 0.2 len), the sunk ring, the tip cap
                float rMax = 0f, bulge = 0f, lenMax = 0f;
                for (int k = 0; k < count; k++)
                {
                    int si = chain[k0 + k];
                    ShrubSegment g = segs[si];
                    rMax = Mathf.Max(rMax, Mathf.Max(g.axisRadius0.w, g.sideRadius1.w));
                    lenMax = Mathf.Max(lenMax, g.pivotLength.w);
                    if (straight) continue;
                    Vector3 ax = g.axisRadius0;
                    Vector3 axP = k0 + k > 0 ? (Vector3)segs[chain[k0 + k - 1]].axisRadius0 : ax;
                    Vector3 axN = k0 + k + 1 < nc ? (Vector3)segs[chain[k0 + k + 1]].axisRadius0 : ax;
                    Vector3 t0 = (axP + ax).sqrMagnitude > 1e-8f ? (axP + ax).normalized : ax;
                    Vector3 t1 = (ax + axN).sqrMagnitude > 1e-8f ? (ax + axN).normalized : ax;
                    bulge = Mathf.Max(bulge, 4f / 27f * g.pivotLength.w * ((t0 - ax).magnitude + (t1 - ax).magnitude));
                }
                float dStart = Mathf.Max(0f, along[chain[k0]] - along[s0]);
                float f = 1f + flare * Mathf.Exp(-dStart / Mathf.Max(1e-4f, s.collarLength * ownR));
                // ground-aware tips (tipClearance > 0): the wind's ground clamp turns a segment further than its spring (its
                // turn is capped at 1 rad on top of the spring's <= 0.45 + volume deformation; harness max bend, TUBEBOX
                // clamped poses), so the arc term covers ~1.8 rad (0.45 len); the hazel keeps 0.2 len (~0.75 rad)
                float arc = s.rootCaneTips && s.tipClearance > 0f ? 0.45f : 0.2f;
                float reach = Mathf.Max(s.minRadius, rMax * f) * (1f + s.lumpAmplitude) * (1f + s.ovality) + bulge + arc * lenMax;
                if (firstOfAxis) reach += sink;
                if (ends) reach += 1.3f * Mathf.Max(s.minRadius, segs[chain[nc - 1]].sideRadius1.w);

                uint flags = (uint)level | ((uint)count << 6);
                if (isRoot) flags |= ShrubTube.FlagRoot;
                if (straight) flags |= ShrubTube.FlagStraight;
                if (firstOfAxis && !straight) flags |= ShrubTube.FlagCollar;   // the collar rings (SweepAxis: !straight)
                if (firstOfAxis) flags |= ShrubTube.FlagFirst;
                if (ends) flags |= ShrubTube.FlagEnds;
                tubes.Add(new ShrubTube
                {
                    segs01 = ids[0] | (ids[1] << 16),
                    segs23 = ids[2] | (ids[3] << 16),
                    nextPrev = next | (prev << 16),
                    sinkParentR = ShrubPack.FloatToHalf(sink) | ((uint)ShrubPack.FloatToHalf(parentR) << 16),
                    flags = flags,
                    maxRadius = reach,
                    axisStart = (uint)s0,
                    pad = TubeDryPack(segDry, ids, count),
                });
            }
        }
        return tubes.ToArray();
    }

    // Per segment the share of its LOD0 bark ring vertices that are dry wood (UV1.w >= ShrubDamage.DryAt); caps excluded.
    internal static float[] SegmentDryShare(ShrubBarkGeometry bark, int n)
    {
        var all = new int[n];
        var dry = new int[n];
        if (bark != null && bark.Uv0 != null && bark.Uv1 != null)
            for (int i = 0; i < bark.Uv1.Length; i++)
            {
                if (!ShrubBarkGeometry.IsRingVertex(bark.Uv0[i])) continue;
                int sg = (int)(bark.Uv1[i].x + 0.5f);
                if (sg < 0 || sg >= n) continue;
                all[sg]++;
                if (bark.Uv1[i].w >= ShrubDamage.DryAt) dry[sg]++;
            }
        var share = new float[n];
        for (int i = 0; i < n; i++) share[i] = all[i] > 0 ? (float)dry[i] / all[i] : 0f;
        return share;
    }

    // ShrubTube.pad (Task 6): unorm8 dry share of the strand's segment k in bits 8k..8k+7 (0 unused / living / no damage).
    internal static uint TubeDryPack(float[] segDry, uint[] ids, int count)
    {
        if (segDry == null) return 0u;
        uint pad = 0u;
        for (int k = 0; k < count && k < 4; k++)
        {
            uint id = ids[k];
            float d = id < (uint)segDry.Length ? segDry[id] : 0f;
            pad |= (uint)Mathf.Clamp(Mathf.RoundToInt(d * 255f), 0, 255) << (8 * k);
        }
        return pad;
    }

    static ShrubBarkGeometry SweepBark(WSeg[] S, int[] cont, ShrubSegment[] segs, float[] along,
                                       List<Vector3> P, ShrubBuildSettings s, BarkLod lod, uint seed,
                                       ShrubDamage.Strip[] shari = null, ShrubDamage.DeadZone[] zones = null, List<BreakCapReq> caps = null,
                                       ShrubJoint.Plan joints = null)
    {
        var B = new BarkBuffers();
        B.caps = caps;
        B.age = ShrubOlive.AgeOn(s) ? ShrubOlive.Age(s, segs) : 1f;
        int n = S.Length;
        var chain = new List<int>();
        var dropped = new bool[n];   // parents first: an axis off a dropped one is dropped too
        for (int s0 = 0; s0 < n; s0++)
        {
            if (S[s0].cont && S[s0].parent >= 0) continue; // not an axis start
            chain.Clear();
            for (int c = s0; c >= 0; c = cont[c]) chain.Add(c);
            WSeg f = S[s0];
            bool drop = (f.parent >= 0 && dropped[f.parent])
                     || (lod.dropVolumeTwigs && f.volumeTwig)
                     || (lod.dropSideVolumeTwigs && f.volumeTwig && f.level >= 4)
                     || (f.level >= 1 && f.r0 < lod.dropBelowRadius);
            if (drop) { foreach (int c in chain) dropped[c] = true; continue; }
            List<Vector3> jw = null;
            if (joints != null) joints.windows.TryGetValue(s0, out jw);
            SweepAxis(chain, S, segs, along, P, s, B, lod, seed, ShrubDamage.ForAxis(shari, s0), zones != null ? zones[s0] : default, cont, jw);
        }
        return new ShrubBarkGeometry
        {
            Positions = B.pos.ToArray(), Normals = B.nrm.ToArray(), Tangents = B.tan.ToArray(),
            Uv0 = B.uv0.ToArray(), Uv1 = B.uv1.ToArray(), Indices = B.idx.ToArray(),
        };
    }

    static void SweepAxis(List<int> chain, WSeg[] S, ShrubSegment[] segs, float[] along,
                          List<Vector3> P, ShrubBuildSettings s, BarkBuffers B, BarkLod lod, uint seed,
                          ShrubDamage.Strip[] dmg = null, ShrubDamage.DeadZone dz = default, int[] cont = null,
                          List<Vector3> jointWins = null)
    {
        int s0 = chain[0];
        WSeg first = S[s0];
        int level = first.level;
        int[] sidesTable = lod.sides != null && lod.sides.Length > 0 ? lod.sides
                         : s.ringSidesByLevel != null && s.ringSidesByLevel.Length > 0 ? s.ringSidesByLevel : new[] { 6 };
        int sides = Mathf.Clamp(sidesTable[Mathf.Min(level, sidesTable.Length - 1)], 3, 32);
        bool isRoot = first.parent < 0;
        bool straight = first.volumeTwig || first.r0 < Mathf.Max(s.straightBelowRadius, lod.straightBelowRadius);
        float axisHash = segs[s0].wind.z;
        bool gnarlTwist = ShrubGnarl.MaxRate(s) > 0f;

        // Node tangents: segment direction at the ends, the mean of the two
        // adjacent directions inside (rounds the joint, keeps the kink).
        int nc = chain.Count;
        var tang = new Vector3[nc + 1];
        for (int k = 0; k <= nc; k++)
        {
            Vector3 dPrev = k > 0 ? (Vector3)segs[chain[k - 1]].axisRadius0 : (Vector3)segs[chain[0]].axisRadius0;
            Vector3 dNext = k < nc ? (Vector3)segs[chain[k]].axisRadius0 : dPrev;
            Vector3 m = dPrev + dNext;
            tang[k] = m.sqrMagnitude > 1e-8f ? m.normalized : dNext;
        }

        // Parent radius where this axis sprouts (collar clamp, sink depth).
        float parentR = 0f;
        if (!isRoot)
        {
            ShrubSegment ps = segs[first.parent];
            parentR = Mathf.Lerp(ps.axisRadius0.w, ps.sideRadius1.w, first.attachT);
            // the parent narrows into a break there (Task 5): its narrowed radius
            if (cont != null)
            {
                int e = first.parent;
                while (cont[e] >= 0) e = cont[e];
                if (S[e].brokenTip) parentR *= BreakNarrow(along[s0], along[e] + segs[e].pivotLength.w, Mathf.Max(s.minRadius, S[e].r1));
            }
        }
        float flare = isRoot ? s.rootFlare : s.collar;
        float ownR = Mathf.Max(s.minRadius, first.r1);
        float sink = isRoot ? RootSink(s, segs[chain[0]].Axis, first.r0) : 0.6f * parentR;

        // Initial seam direction: the underside; for an upright axis, the side
        // facing the shrub's centre.
        Vector3 T0 = tang[0];
        Vector3 u = Vector3.ProjectOnPlane(Vector3.down, T0);
        if (u.sqrMagnitude < 0.04f)
        {
            Vector3 p0 = P[first.from];
            u = Vector3.ProjectOnPlane(new Vector3(-p0.x, 0f, -p0.z), T0);
            if (u.sqrMagnitude < 1e-6f) u = Vector3.ProjectOnPlane(Vector3.right, T0);
            if (u.sqrMagnitude < 1e-6f) u = Vector3.ProjectOnPlane(Vector3.forward, T0);
        }
        u.Normalize();
        Vector3 prevT = T0;
        float axisAlong0 = along[s0];

        // Trunk section (ridges, buttresses, fork swell; ShrubTrunk): built once per axis; inactive = the old rings.
        ShrubTrunk.AxisSection sec = default;
        if (ShrubTrunk.Active(s))
        {
            float[] forkAlong = null, forkRadius = null;
            if (s.forkSwell > 0f)
            {
                // the grammar laterals (levels <= 2, not volume twigs) leaving this axis: where along it (from its
                // start) and how thick; foliage twigs on a trunk raise no bulges
                var inChain = new HashSet<int>(chain);
                var fa = new List<float>(); var fr = new List<float>();
                for (int j = 0; j < S.Length; j++)
                    if (!S[j].cont && !S[j].volumeTwig && S[j].level <= 2 && S[j].parent >= 0 && inChain.Contains(S[j].parent))
                    {
                        fa.Add(along[j] - axisAlong0);
                        fr.Add(S[j].r0);
                    }
                forkAlong = fa.ToArray(); forkRadius = fr.ToArray();
            }
            float axisLen = 0f;
            foreach (int c in chain) axisLen += segs[c].pivotLength.w;
            sec = ShrubTrunk.For(s, level, isRoot, axisHash, first.r0, forkAlong, forkRadius, axisLen,
                                 B.age);   // Task 13: the tree's age
            sides = ShrubTrunk.SplitSides(in sec, sides, lod.splitSidesPerStrand);   // split stems: >= 8 / 4 sides per strand at LOD0 / LOD1
        }

        int prevRing = -1;
        // Sunk start ring (inside the parent, or under the ground).
        {
            Vector3 c = P[first.from] - T0 * sink;
            float r = RingRadius(first.r0, 0f, -sink, flare, ownR, parentR, isRoot, axisAlong0 - sink, axisHash, s);
            prevRing = EmitRing(B, c, T0, u, r, 0f, sides, axisAlong0 - sink, axisHash, s0, 0f, level, s, in sec, -sink, dmg, segs[s0].sideRadius1, in dz);
        }

        for (int k = 0; k < nc; k++)
        {
            int si = chain[k];
            WSeg w = S[si];
            Vector3 a = P[w.from], b = P[w.to];
            float len = segs[si].pivotLength.w;
            Vector3 ta = tang[k] * len, tb = tang[k + 1] * len;

            // Record this segment's rest side vector (the seam direction at its pivot).
            Vector3 ax = segs[si].axisRadius0;
            Vector3 side = Vector3.ProjectOnPlane(u, ax);
            if (side.sqrMagnitude < 1e-8f) side = Vector3.ProjectOnPlane(Vector3.right, ax);
            if (side.sqrMagnitude < 1e-8f) side = Vector3.ProjectOnPlane(Vector3.forward, ax);
            side.Normalize();
            if (lod.writeSides) segs[si].sideRadius1 = new Vector4(side.x, side.y, side.z, segs[si].sideRadius1.w);

            float rAvg = 0.5f * (w.r0 + w.r1);
            // A straight axis gains nothing from extra rings but lumps it is
            // too thin to show.
            int maxRings = lod.maxRings > 0 ? Mathf.Min(lod.maxRings, Mathf.Max(1, s.maxRingsPerSegment)) : Mathf.Max(1, s.maxRingsPerSegment);
            float spacing = Mathf.Max(s.ringSpacingMin, s.ringSpacingRadii * rAvg) * Mathf.Max(1f, lod.ringScale);
            int m = straight ? 1 : Mathf.Clamp(Mathf.CeilToInt(len / spacing), 1, maxRings);
            if (!straight && GnarlEnabled && gnarlTwist)   // twist on: rings dense enough that lobes spiral, not alias
                m = ShrubGnarl.TwistRings(s, level, isRoot, w.r0, sides, len, m,
                                          lod.twistMaxRings > 0 ? Mathf.Max(maxRings, Mathf.Min(lod.twistMaxRings, Mathf.Max(1, s.maxRingsPerSegment))) : maxRings,
                                          sec.splitStrands > 0 && along[si] + len - axisAlong0 > sec.splitA0 && along[si] - axisAlong0 < sec.splitA1,
                                          // irregular twist: this segment's own fastest stretch (the sunk start ring too)
                                          s.gnarlTwistVariation > 0f ? ShrubGnarl.AxisRateMax(s, seed, s0, along[si] - (k == 0 ? sink : 0f), along[si] + len) : -1f,
                                          lod.twistTurn > 0f ? lod.twistTurn : ShrubGnarl.AliasTurn);
            B.ts.Clear();
            if (k == 0)
            {
                B.ts.Add(0f);
                // Collar rings, where a collar is big enough to see.
                if (!straight && lod.collars)
                {
                    float rc = ownR;
                    foreach (float sd in _collarRings)
                    {
                        float tt = len > 1e-6f ? sd * rc / len : 1f;
                        if (tt < 0.6f) B.ts.Add(tt);
                    }
                }
            }
            // smooth centreline (Task 3d): extra rings where the Hermite bends, placed by its turn, so no ring-to-ring step
            // turns more than ~6 deg (x sqrt(ringScale) at the coarser LODs) and a joint never shows as a polyline corner
            bool smoothHere = s.smoothCentreline && lod.smooth && !straight && len > 1e-6f;
            int nFixed = B.ts.Count;   // t = 0 and the collar rings
            if (smoothHere)
                SmoothRingTs(B.ts, a, b, ta, tb, m, SmoothTurn * Mathf.Sqrt(Mathf.Max(1f, lod.ringScale)), 2 * maxRings);   // the LOD's own budget
            else for (int q = 1; q <= m; q++) B.ts.Add(q / (float)m);
            // smooth: a collar ring a sliver (< CollarMergeRadii x radius) from a regular ring is dropped - the thin band
            // between two near-coincident rings shades as a horizontal crease (seen low on the trunk)
            if (smoothHere && nFixed > 1) DropNearCollarRings(B.ts, nFixed, CollarMergeRadii * ownR / len);
            // a broken limb (Task 5) narrows into its tear over the last BreakNarrowRadii end radii: two extra rings there
            // (over the axis' last BreakNarrowRadii end radii, whichever segments they fall on)
            int lastSeg = chain[nc - 1];
            bool narrowing = S[lastSeg].brokenTip;
            float endAl = along[lastSeg] + segs[lastSeg].pivotLength.w, endR = Mathf.Max(s.minRadius, S[lastSeg].r1);
            if (narrowing && len > 1e-6f)
                foreach (float back in new[] { 0.75f * BreakNarrowRadii * endR, 0.3f * BreakNarrowRadii * endR })
                {
                    float tt = (endAl - back - along[si]) / len;
                    if (tt > 0.02f && tt < 0.98f) B.ts.Add(tt);
                }
            B.ts.Sort();
            // joint fillets (Task 3e, ShrubJoint): extra rings around the sprouts on this axis / over its own emergence
            // zone; they take the sweep's frame without moving it on (u and prevT advance on the other rings only), so
            // every other ring is exactly as without them
            B.extraTs.Clear();
            if (jointWins != null) ShrubJoint.Densify(B.ts, jointWins, along[si], len, lod.ringScale, B.extraTs);

            float lastT = -1f;
            foreach (float t in B.ts)
            {
                if (t - lastT < 1e-4f) continue;
                lastT = t;
                Vector3 c, T;
                if (straight || len < 1e-6f)
                {
                    c = Vector3.LerpUnclamped(a, b, t);
                    T = len > 1e-6f ? ax : prevT;
                }
                else
                {
                    Hermite(a, b, ta, tb, t, out c, out T);
                    if (T.sqrMagnitude < 1e-10f) T = ax; else T.Normalize();
                }
                Vector3 uR = RotateFromTo(prevT, T, u);
                uR = Vector3.ProjectOnPlane(uR, T);
                if (uR.sqrMagnitude < 1e-10f) uR = Vector3.ProjectOnPlane(Vector3.right, T);
                uR.Normalize();
                bool extraRing = B.extraTs.Count > 0 && B.extraTs.Contains(t);
                if (!extraRing) { u = uR; prevT = T; }

                float al = along[si] + t * len;
                float baseR = Mathf.Lerp(w.r0, w.r1, t);
                float r = RingRadius(baseR, t, al - axisAlong0, flare, ownR, parentR, isRoot, al, axisHash, s);
                if (narrowing) r *= BreakNarrow(al, endAl, endR);
                // dr/ds along the axis (taper, collar, flare, lumps), so the
                // normals tilt with the surface instead of staying radial.
                float slope = 0f;
                if (len > 1e-5f)
                {
                    float dt = Mathf.Min(0.05f, 0.004f / len), ds = dt * len;
                    float rA = RingRadius(Mathf.LerpUnclamped(w.r0, w.r1, t + dt), t + dt, al + ds - axisAlong0, flare, ownR, parentR, isRoot, al + ds, axisHash, s);
                    float rB = RingRadius(Mathf.LerpUnclamped(w.r0, w.r1, t - dt), t - dt, al - ds - axisAlong0, flare, ownR, parentR, isRoot, al - ds, axisHash, s);
                    if (narrowing) { rA *= BreakNarrow(al + ds, endAl, endR); rB *= BreakNarrow(al - ds, endAl, endR); }
                    slope = Mathf.Clamp((rA - rB) / (2f * ds), -2f, 2f);
                }
                int ring = EmitRing(B, c, T, uR, r, slope, sides, al, axisHash, si, t, level, s, in sec, al - axisAlong0, dmg, segs[si].sideRadius1, in dz);
                Stitch(B, prevRing, ring, sides);
                prevRing = ring;
            }
        }

        // Tip cap (Task 5: a broken limb's jagged splintered end instead; a dead tip - a jin, the dead apex - a long sharp
        // point of jinTipTaper end radii, dry).
        if (S[chain[nc - 1]].brokenTip)
        {
            // recorded; built after the deform (AppendBreakCaps) from the deformed ring. The side pre-pass records none.
            int sl = chain[nc - 1];
            B.caps?.Add(new BreakCapReq
            {
                ring = prevRing, sides = sides, seg = sl, level = level, T = prevT, u = u,
                alongEnd = along[sl] + segs[sl].pivotLength.w, r = Mathf.Max(s.minRadius, S[sl].r1),
            });
        }
        else
        {
            int sl = chain[nc - 1];
            WSeg w = S[sl];
            Vector3 c = P[w.to];
            float r = Mathf.Max(s.minRadius, w.r1);
            float point = w.dead ? Mathf.Max(1.3f, s.jinTipTaper) : 1.3f;
            Vector3 tip = c + prevT * (r * point);
            int tv = B.pos.Count;
            B.pos.Add(tip);
            B.nrm.Add(prevT);
            B.tan.Add(new Vector4(u.x, u.y, u.z, 1f));
            B.uv0.Add(new Vector4(0f, along[sl] + segs[sl].pivotLength.w + r * point, 0f, 0f));
            B.uv1.Add(new Vector4(sl, 1f, level, w.dead ? 1f : 0f));
            for (int k = 0; k < sides; k++)
            {
                B.idx.Add(prevRing + k); B.idx.Add(prevRing + k + 1); B.idx.Add(tv);
            }
        }

        if (lod.thorns && s.thornsPerMetre > 0f && level <= s.thornMaxLevel)
            EmitThorns(chain, S, segs, along, P, s, B, tang, straight, flare, ownR, parentR, isRoot, axisAlong0, axisHash, level, seed);
    }

    // Prickles (bramble): small 3-sided cones on the bark, appended after the axis (after its tip cap, so every ring
    // stays one contiguous run of vertices). Each carries its segment's UV1 (id, t) and so moves with the bark in the
    // wind; the tip vertex carries level 3 in UV1.z, so the shader's young-bark tint pales the prickle toward its point.
    // UV0.z (girth) = 0 marks them as non-ring vertices, like the tip cap. Deterministic per segment id.
    static void EmitThorns(List<int> chain, WSeg[] S, ShrubSegment[] segs, float[] along, List<Vector3> P, ShrubBuildSettings s,
                           BarkBuffers B, Vector3[] tang, bool straight, float flare, float ownR, float parentR, bool isRoot,
                           float axisAlong0, float axisHash, int level, uint seed)
    {
        for (int k = 0; k < chain.Count; k++)
        {
            int si = chain[k];
            WSeg w = S[si];
            float len = segs[si].pivotLength.w;
            if (len < 1e-4f) continue;
            var rng = new LRandom(Hash(seed, 0x7404u + (uint)si), 0x7404u + (uint)si);
            int n = Mathf.FloorToInt(s.thornsPerMetre * len + rng.NextFloat());
            Vector3 a = P[w.from], b = P[w.to], ax = segs[si].axisRadius0;
            Vector3 ta = tang[k] * len, tb = tang[k + 1] * len;
            for (int q = 0; q < n; q++)
            {
                float t = Mathf.Clamp01((q + rng.Range(0.1f, 0.9f)) / n);
                float phi = rng.Range(0f, 2f * Mathf.PI);
                float L = rng.Range(Mathf.Min(s.thornLength.x, s.thornLength.y), Mathf.Max(s.thornLength.x, s.thornLength.y));
                Vector3 c, T;
                if (straight) { c = Vector3.LerpUnclamped(a, b, t); T = ax; }
                else
                {
                    Hermite(a, b, ta, tb, t, out c, out T);
                    T = T.sqrMagnitude > 1e-10f ? T.normalized : ax;
                }
                float al = along[si] + t * len;
                float r = RingRadius(Mathf.Lerp(w.r0, w.r1, t), t, al - axisAlong0, flare, ownR, parentR, isRoot, al, axisHash, s);
                if (r < s.thornMinAxisRadius) continue;
                Vector3 u = Vector3.ProjectOnPlane(Mathf.Abs(T.y) < 0.9f ? Vector3.up : Vector3.right, T).normalized;
                Vector3 v = Vector3.Cross(T, u);
                Vector3 dir = u * Mathf.Cos(phi) + v * Mathf.Sin(phi);
                Vector3 e1 = Vector3.Cross(dir, T);                       // around the axis
                float bR = Mathf.Min(s.thornBaseRadius, 0.8f * r);
                Vector3 bc = c + dir * (0.8f * r);                        // the base sits a little inside the bark
                Vector3 tipDir = (dir - T * 0.6f).normalized;             // hooked back toward the base of the axis
                Vector3 tip = c + dir * r + tipDir * L;
                int b0 = B.pos.Count;
                for (int j = 0; j < 3; j++)
                {
                    float th = j * (2f * Mathf.PI / 3f);
                    Vector3 rd = e1 * Mathf.Cos(th) + T * Mathf.Sin(th);
                    B.pos.Add(bc + rd * bR);
                    B.nrm.Add((rd + tipDir * 0.35f).normalized);
                    B.tan.Add(new Vector4(tipDir.x, tipDir.y, tipDir.z, 1f));
                    B.uv0.Add(new Vector4(phi * r + rd.x * bR, al, 0f, 0f));
                    B.uv1.Add(new Vector4(si, t, w.level, 0f));
                }
                B.pos.Add(tip);
                B.nrm.Add(tipDir);
                B.tan.Add(new Vector4(e1.x, e1.y, e1.z, 1f));
                B.uv0.Add(new Vector4(phi * r, al + L, 0f, 0f));
                B.uv1.Add(new Vector4(si, t, 3f, 0f));
                for (int j = 0; j < 3; j++)
                {
                    int i0 = b0 + j, i1 = b0 + (j + 1) % 3, i2 = b0 + 3;
                    Vector3 gn = Vector3.Cross(B.pos[i1] - B.pos[i0], B.pos[i2] - B.pos[i0]);
                    if (Vector3.Dot(gn, B.nrm[i0] + B.nrm[i1] + B.nrm[i2]) < 0f) { int sw = i0; i0 = i1; i1 = sw; }
                    B.idx.Add(i0); B.idx.Add(i1); B.idx.Add(i2);
                }
            }
        }
    }

    // How far a root axis' start ring sinks along its first tangent: rootSink; with the trunk spline on (Task 3c fix 3), a
    // tilted root (a long bole takes the lean / curve at its middle) sinks further by R tan(theta), R = r0 (1 + rootFlare)
    // (1 + lumpAmplitude) the largest start-ring radius, theta its tilt off +Y (capped at 75 deg), so the ring's highest
    // point stays at -rootSink cos(theta) whatever the bole length and the trunk radius. Spline off: rootSink exactly.
    // Task 3d: R also bounds the trunk section (ovality, ridges, root buttresses up to buttressFlare, fork swell, the split's
    // swell) and the gnarl push (<= 0.6 of the base radius after the soft clamp), + 5 % for the twist's band-limited resample.
    static float RootSink(ShrubBuildSettings s, Vector3 axis, float r0)
    {
        if (!(TrunkSplineEnabled && ShrubSpline.Active(s))) return s.rootSink;
        float c = Mathf.Clamp(axis.y, 0.2588f, 1f), sn = Mathf.Sqrt(Mathf.Max(0f, 1f - c * c));
        return s.rootSink + r0 * RootRingBound(s) * sn / c;
    }

    // the largest start-ring radius of a root axis, in base radii (RootSink)
    internal static float RootRingBound(ShrubBuildSettings s)
    {
        float k = (1f + s.rootFlare) * (1f + Mathf.Max(0f, s.lumpAmplitude)) * (1f + Mathf.Max(0f, s.ovality));
        if (ShrubTrunk.Active(s))
        {
            if (s.ridgeDepth > 0f) k *= 1f + s.ridgeDepth;
            k *= 1f + Mathf.Max(0f, s.buttressFlare) + Mathf.Max(0f, s.forkSwell);
            if (s.splitDepth > 0f) k *= 1.35f;
            if (ShrubOlive.SectionActive(s)) k *= ShrubOlive.RootBound(s);   // Task 13: bosses, cords, lumps
        }
        if (ShrubGnarl.Active(s)) k += 0.6f;
        if (DamageEnabled && (ShrubDamage.Active(s) || ShrubDamage.BreaksActive(s))) k *= 1f + Mathf.Clamp(s.callusLift, 0f, 0.5f);   // a callus lip (Task 4; Task 5 wounds)
        return 1.05f * k;
    }

    internal static float RingRadius(float baseR, float t, float distFromPivot, float flare, float ownR, float parentR,
                            bool isRoot, float alongM, float axisHash, ShrubBuildSettings s)
    {
        float d = Mathf.Max(0f, distFromPivot);
        float f = 1f + flare * Mathf.Exp(-d / Mathf.Max(1e-4f, s.collarLength * ownR));
        float r = baseR * f;
        if (!isRoot && parentR > 0f) r = Mathf.Min(r, Mathf.Max(baseR, 0.75f * parentR));
        float lump = 1f + s.lumpAmplitude * (2f * ValueNoise(alongM / Mathf.Max(1e-3f, s.lumpLength) + axisHash * 97.31f) - 1f);
        return Mathf.Max(s.minRadius, r * lump);
    }

    // slope = dr/ds of the ring radius along T; the normal leans back by it
    // (plus the ovality's own along-axis change), so collars, the stool flare
    // and lumps shade as the slopes they are.
    // sec: the axis' trunk section (ShrubTrunk); inactive = the old arithmetic below, untouched (bit-identical builds).
    // alongFromStart = metres from the axis start (the section's buttress and fork-swell coordinate).
    static int EmitRing(BarkBuffers B, Vector3 c, Vector3 T, Vector3 u, float r, float slope, int sides,
                        float alongM, float axisHash, int seg, float t, int level, ShrubBuildSettings s,
                        in ShrubTrunk.AxisSection sec, float alongFromStart, ShrubDamage.Strip[] dmg, Vector3 side, in ShrubDamage.DeadZone dz)
    {
        if (sec.active || dmg != null || dz.on) return EmitSectionRing(B, c, T, u, r, slope, sides, alongM, axisHash, seg, t, level, s, in sec, alongFromStart, dmg, side, in dz);
        int start = B.pos.Count;
        Vector3 v = Vector3.Cross(T, u);
        float girth = 2f * Mathf.PI * r;
        float phase = alongM * 5.3f + axisHash * 6.2831853f;
        for (int k = 0; k <= sides; k++)
        {
            int kk = k == sides ? 0 : k;         // the seam vertex repeats k = 0 exactly
            float ang = kk * (2f * Mathf.PI / sides);
            float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
            Vector3 dir = u * ca + v * sa;
            float ov = 1f + s.ovality * Mathf.Cos(2f * ang + phase);
            B.pos.Add(c + dir * (r * ov));
            float sk = slope * ov - r * s.ovality * Mathf.Sin(2f * ang + phase) * 5.3f;
            B.nrm.Add((dir - T * sk).normalized);
            Vector3 tg = Vector3.Cross(T, dir);   // still perpendicular to the tilted normal
            B.tan.Add(new Vector4(tg.x, tg.y, tg.z, 1f));
            B.uv0.Add(new Vector4(k / (float)sides * girth, alongM, girth, 0f));
            B.uv1.Add(new Vector4(seg, Mathf.Clamp01(t), level, 0f));
        }
        return start;
    }

    // EmitRing with a trunk section: radius r x ovality x ShrubTrunk.RadiusScale per vertex; the normal from the section's
    // derivatives around and along (n = dir - T dR/ds - tg (dR/dang) / R), the tangent made perpendicular to it; U runs
    // along the ring's true perimeter (buttress lobes do not stretch the bark), UV0.z = that perimeter (the shader's
    // seam period). The ovality fades out like a 2-lobe pattern where the ring has too few sides for it (<= 4: none).
    static int EmitSectionRing(BarkBuffers B, Vector3 c, Vector3 T, Vector3 u, float r, float slope, int sides,
                               float alongM, float axisHash, int seg, float t, int level, ShrubBuildSettings s,
                               in ShrubTrunk.AxisSection sec, float alongFromStart, ShrubDamage.Strip[] dmg, Vector3 side, in ShrubDamage.DeadZone dz)
    {
        int start = B.pos.Count;
        Vector3 v = Vector3.Cross(T, u);
        float phase = alongM * 5.3f + axisHash * 6.2831853f;
        float ovA = s.ovality * ShrubTrunk.LobeFade(2, sides);
        const float dA = 1e-3f;
        float dS = Mathf.Max(1e-4f, 0.05f * r);
        var ring = new Vector3[sides];
        // bark damage (Task 4): slot angle -> pre-twist angle in the segment frame (u and the frame share T, so a constant
        // offset); the section scale x the damage scale, d into UV1.w
        bool damaged = dmg != null || dz.on;
        float dOff = damaged ? ShrubDamage.AngleOf(side, T, u) : 0f;
        for (int k = 0; k < sides; k++)
        {
            float ang = k * (2f * Mathf.PI / sides);
            float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
            Vector3 dir = u * ca + v * sa;
            Vector3 tg = Vector3.Cross(T, dir);   // d dir / d ang
            float ov = 1f + ovA * Mathf.Cos(2f * ang + phase);
            float sn = Mathf.Sin(2f * ang + phase);
            float sc, scA, scS, dmgD = 0f;
            if (!damaged)
            {
                sc = ShrubTrunk.RadiusScale(in sec, ang, alongFromStart, r, sides);
                scA = (ShrubTrunk.RadiusScale(in sec, ang + dA, alongFromStart, r, sides) - ShrubTrunk.RadiusScale(in sec, ang - dA, alongFromStart, r, sides)) / (2f * dA);
                scS = (ShrubTrunk.RadiusScale(in sec, ang, alongFromStart + dS, r, sides) - ShrubTrunk.RadiusScale(in sec, ang, alongFromStart - dS, r, sides)) / (2f * dS);
            }
            else
            {
                float a2 = ang + dOff;
                dmgD = Mathf.Max(dmg != null ? ShrubDamage.AmountMax(dmg, a2, alongM) : 0f, ShrubDamage.DeadAmount(in dz, a2, alongM));
                sc = DamagedScale(in sec, dmg, in dz, ang, a2, alongFromStart, alongM, r, sides);
                scA = (DamagedScale(in sec, dmg, in dz, ang + dA, a2 + dA, alongFromStart, alongM, r, sides) - DamagedScale(in sec, dmg, in dz, ang - dA, a2 - dA, alongFromStart, alongM, r, sides)) / (2f * dA);
                scS = (DamagedScale(in sec, dmg, in dz, ang, a2, alongFromStart + dS, alongM + dS, r, sides) - DamagedScale(in sec, dmg, in dz, ang, a2, alongFromStart - dS, alongM - dS, r, sides)) / (2f * dS);
            }
            float R = r * ov * sc;
            ring[k] = c + dir * R;
            float dRds = (slope * ov - r * ovA * sn * 5.3f) * sc + r * ov * scS;
            float dRda = r * (-2f * ovA * sn * sc + ov * scA);
            Vector3 nrm = (dir - T * dRds - tg * (dRda / Mathf.Max(R, 1e-6f))).normalized;
            Vector3 tt = tg - nrm * Vector3.Dot(tg, nrm);
            tt = tt.sqrMagnitude > 1e-12f ? tt.normalized : tg;
            B.pos.Add(ring[k]);
            B.nrm.Add(nrm);
            B.tan.Add(new Vector4(tt.x, tt.y, tt.z, 1f));
            B.uv0.Add(Vector4.zero);   // U filled below
            B.uv1.Add(new Vector4(seg, Mathf.Clamp01(t), level, dmgD));
        }
        float perim = 0f;
        var us = new float[sides + 1];
        for (int k = 0; k < sides; k++) { us[k] = perim; perim += (ring[(k + 1) % sides] - ring[k]).magnitude; }
        us[sides] = perim;
        for (int k = 0; k < sides; k++) B.uv0[start + k] = new Vector4(us[k], alongM, perim, 0f);
        // the seam vertex repeats k = 0 exactly (U = the perimeter)
        B.pos.Add(B.pos[start]); B.nrm.Add(B.nrm[start]); B.tan.Add(B.tan[start]);
        B.uv0.Add(new Vector4(perim, alongM, perim, 0f));
        B.uv1.Add(B.uv1[start]);
        return start;
    }

    // the trunk section's scale (1 off) x the bark damage's (ShrubDamage: sunk dry core, rolled callus lip; Task 5: the
    // dead zone's lip) at slot angle ang / pre-twist angle a2
    static float DamagedScale(in ShrubTrunk.AxisSection sec, ShrubDamage.Strip[] dmg, in ShrubDamage.DeadZone dz, float ang, float a2,
                              float alongFromStart, float alongM, float r, int sides)
    {
        float sc = sec.active ? ShrubTrunk.RadiusScale(in sec, ang, alongFromStart, r, sides) : 1f;
        float dS = 0f;
        if (dmg != null) { dS = ShrubDamage.AmountMax(dmg, a2, alongM); sc *= ShrubDamage.RadiusFromAmount(dS, dmg[0].depth, dmg[0].lift); }
        if (dz.on) sc *= ShrubDamage.DeadRadius(in dz, ShrubDamage.DeadAmount(in dz, a2, alongM), dS);
        return sc;
    }

    // A broken limb narrows into its tear (Task 5): x 1 .. BreakNarrowEnd over the last BreakNarrowRadii end radii
    const float BreakNarrowRadii = 2f, BreakNarrowEnd = 0.7f;
    static float BreakNarrow(float al, float endAl, float endR)
    {
        float x = (al - (endAl - BreakNarrowRadii * endR)) / (BreakNarrowRadii * endR);
        x = Mathf.Clamp01(x);
        return 1f - (1f - BreakNarrowEnd) * x * x * (3f - 2f * x);
    }

    // Teeth round a broken end, on a fixed grid in the segment frame (the same on every LOD: the cap's silhouette does not
    // pop in the cross-fade).
    internal const int BreakTeeth = 24;

    // The tear of a broken limb (Task 5): per tooth j (angle j x 2 pi / BreakTeeth in the segment frame, pre-twist) its
    // height above the cut (metres) and how far its tip is pulled in (radial fraction). A limb tears on one side: 2-3
    // wedge-shaped slivers there (the tooth L, its neighbours 0.55 L, the next 0.2 L), >= 3 teeth apart, each L =
    // 2.5-5 x breakJag end radii (the 2nd / 3rd x 0.75), never under 2.5 x breakJag (2 r at the default 0.8); a torn lip
    // rising toward them; the whole rim ragged (0.125-0.44) x breakJag end radii (0.1-0.35 r at 0.8). Everything scales
    // with breakJag: 0 = a flat cut. Hashed per segment only, so every LOD reads the same teeth.
    internal static void BreakTooth(uint seed, int seg, float r, float breakJag, int j, out float height, out float inset)
    {
        uint h = Hash(seed, 0xB4EAu + (uint)seg);
        float jag = Mathf.Max(0f, breakJag) * r;
        int n = BreakTeeth;
        int tear = (int)(Hash01(Hash(h, 0xFFFFu)) * n) % n;
        int slivers = 2 + (Hash01(Hash(h, 0xFFFEu)) < 0.5f ? 1 : 0);
        int side = Hash01(Hash(h, 0xFFFDu)) < 0.5f ? 1 : -1;
        float best = 0f;
        for (int q = 0; q < slivers; q++)
        {
            // sliver 0 on the tear, 1 three or four teeth to one side, 2 three or four to the other
            int gap = 3 + (Hash01(Hash(h, 0xFF00u + (uint)q)) < 0.5f ? 0 : 1);
            int off = q == 0 ? 0 : (q == 1 ? side : -side) * gap;
            int at = ((tear + off) % n + n) % n;
            float L = jag * Mathf.Max(2.5f, (2.5f + 2.5f * Hash01(Hash(h, 0xFF10u + (uint)q))) * (q == 0 ? 1f : 0.75f));
            int dj = Mathf.Abs(j - at); dj = Mathf.Min(dj, n - dj);
            float f = dj == 0 ? 1f : dj == 1 ? 0.55f : dj == 2 ? 0.2f : 0f;   // a wedge
            best = Mathf.Max(best, L * f);
        }
        float ang = (j - tear) * (2f * Mathf.PI / n);
        float lip = Mathf.Max(0f, Mathf.Cos(ang));
        float rim = jag * (0.125f + 0.3125f * Hash01(Hash(h, (uint)j)) + 0.35f * lip * lip);
        height = Mathf.Max(best, rim);
        inset = Mathf.Lerp(0.95f, 0.7f, Mathf.Clamp01(height / Mathf.Max(1e-6f, 2f * jag)));
    }

    // Broken ends (Task 5), built after the gnarl deform from each one's deformed last ring (BreakCapReq): a collar of
    // BreakTeeth points on the ring's outline, stitched to the ring by angle (a zipper: the ring has the LOD's sides, the
    // collar the fixed grid), the teeth on it (BreakTooth: a one-sided tear with wedge slivers, a ragged rim), and the
    // torn cross-section on its own vertices: a fan from copies of the teeth through a ring of fibre ridges at half
    // radius down to a recessed centre.
    // Twist: the deform keeps every ring slot at its rest angle and brings the wood of pre-twist angle a - theta there, so
    // tooth j (segment-frame angle j x 2 pi / BreakTeeth, the wood's) stands at ring angle j x step - dOff + theta: the
    // zipper joins matching angles and the tear turns with the wood.
    // UVs: each tooth column (collar point, tooth, fan copy, ridge) takes the deformed ring's U at its collar point
    // (linear between the two slots: the bark-follow shift and a counter-twist's mirror included), V = along; the columns
    // run in ring order with a seam column repeating the first at U + the ring's U span, and the zipper starts from a copy
    // of the last collar point at U - that span. UV0.z = the ring's girth (Shrub.shader's seam blend covers the cap as it
    // does the ring), UV0.w = -1 - the ring's low-end U marks the cap and still carries that low end (decode: lowU =
    // w < -0.5 ? -1 - w : w; Task 6's seam packing U - lowU then spans [-1 collar step, girth + 1 step] on the cap as
    // [0, girth] on the ring; ring scans: IsRingVertex, w > -0.5; a ring's w is its low-end U >= 0).
    // UV1 = (segment, 1, level, 1: dry wood). Normals from the cap's own faces (seam copies share theirs, the fan centre
    // is smooth). Appended at the end of the mesh.
    static void AppendBreakCaps(ref ShrubBarkGeometry g, List<BreakCapReq> reqs, in ShrubGnarl.Field gf, ShrubSegment[] segs,
                                ShrubBuildSettings s, uint seed)
    {
        if (reqs == null || reqs.Count == 0) return;
        var B = new BarkBuffers();
        B.pos.AddRange(g.Positions); B.nrm.AddRange(g.Normals); B.tan.AddRange(g.Tangents);
        B.uv0.AddRange(g.Uv0); B.uv1.AddRange(g.Uv1); B.idx.AddRange(g.Indices);
        foreach (BreakCapReq q in reqs)
        {
            float theta = gf.active && gf.on != null && gf.on[q.seg] ? ShrubGnarl.TwistAt(in gf, segs, q.seg, 1f, 0f) : 0f;
            EmitBreakCap(B, q, segs[q.seg].sideRadius1, theta, s, seed);
        }
        Vector4[] uv2 = g.Uv2, uv3 = g.Uv3;
        g = new ShrubBarkGeometry
        {
            Positions = B.pos.ToArray(), Normals = B.nrm.ToArray(), Tangents = B.tan.ToArray(),
            Uv0 = B.uv0.ToArray(), Uv1 = B.uv1.ToArray(), Indices = B.idx.ToArray(),
        };
        // joint fillets (Task 3e): the caps carry no fillet data (zeros), the rings keep theirs
        if (uv2 != null) { g.Uv2 = new Vector4[g.Positions.Length]; Array.Copy(uv2, g.Uv2, uv2.Length); }
        if (uv3 != null) { g.Uv3 = new Vector4[g.Positions.Length]; Array.Copy(uv3, g.Uv3, uv3.Length); }
    }

    // joint fillets (Task 3e): a recorded cap ring after ShrubJoint dropped buried rings (null: nothing moved)
    static void RemapCaps(List<BreakCapReq> reqs, int[] remap)
    {
        if (reqs == null || remap == null) return;
        for (int i = reqs.Count - 1; i >= 0; i--)
        {
            BreakCapReq q = reqs[i];
            int m = q.ring >= 0 && q.ring < remap.Length ? remap[q.ring] : -1;
            if (m < 0) { reqs.RemoveAt(i); continue; }   // its ring was clipped (buried in a parent): no cap to draw
            q.ring = m;
            reqs[i] = q;
        }
    }

    static void EmitBreakCap(BarkBuffers B, in BreakCapReq q0, Vector3 side, float theta, ShrubBuildSettings s, uint seed)
    {
        int n = BreakTeeth, ring = q0.ring, sides = q0.sides, seg = q0.seg, level = q0.level;
        Vector3 T = q0.T, u = q0.u, c = Vector3.zero;
        for (int k = 0; k < sides; k++) c += B.pos[ring + k];
        c /= sides;   // the deformed ring's centre (the swept one, P[to], when nothing moved it off)
        float r = q0.r, alongEnd = q0.alongEnd;
        float jag = Mathf.Max(0f, s.breakJag) * r;
        uint h = Hash(seed, 0xB4EAu + (uint)seg);
        Vector3 v = Vector3.Cross(T, u);
        float dOff = ShrubDamage.AngleOf(side, T, u);   // segment-frame angle = ring angle + dOff (at rest)
        float step = 2f * Mathf.PI / sides;
        float span = B.uv0[ring + sides].x - B.uv0[ring].x;   // the ring's U span (the perimeter; negative when mirrored)
        float girth = B.uv0[ring].z;
        float capW = -1f - Mathf.Max(0f, B.uv0[ring].w);   // the cap marker, carrying the ring's low-end U
        float tw = span < 0f ? -1f : 1f;   // a mirrored ring's U runs against the angle: its tangents are flipped (xyz, w)
        int o0 = B.pos.Count, idx0 = B.idx.Count;
        int Add(Vector3 p, float U, float alongM)
        {
            B.pos.Add(p); B.nrm.Add(T);
            B.tan.Add(new Vector4(u.x, u.y, u.z, tw));
            B.uv0.Add(new Vector4(U, alongM, girth, capW));
            B.uv1.Add(new Vector4(seg, 1f, level, 1f));
            return B.pos.Count - 1;
        }
        // columns in ascending ring angle from 0: q -> tooth j = order[q]
        var ringAng = new float[n]; var order = new int[n];
        for (int j = 0; j < n; j++) { ringAng[j] = Mathf.Repeat(j * (2f * Mathf.PI / n) - dOff + theta, 2f * Mathf.PI); order[j] = j; }
        System.Array.Sort(order, (a, b) => ringAng[a].CompareTo(ringAng[b]));
        var P0 = new Vector3[n]; var U = new float[n + 1]; var rho = new float[n]; var dirs = new Vector3[n];
        var hs = new float[n]; var ins = new float[n];
        for (int q = 0; q < n; q++)
        {
            int j = order[q];
            float fk = ringAng[j] / step; int k = Mathf.Min(sides - 1, (int)fk); float fr = fk - k;
            P0[q] = Vector3.LerpUnclamped(B.pos[ring + k], B.pos[ring + k + 1], fr);
            U[q] = Mathf.LerpUnclamped(B.uv0[ring + k].x, B.uv0[ring + k + 1].x, fr);
            Vector3 rel = P0[q] - c, rad = rel - T * Vector3.Dot(rel, T);
            rho[q] = rad.magnitude;
            dirs[q] = rho[q] > 1e-9f ? rad / rho[q] : (u * Mathf.Cos(ringAng[j]) + v * Mathf.Sin(ringAng[j]));
            BreakTooth(seed, seg, r, s.breakJag, j, out hs[q], out ins[q]);
        }
        U[n] = U[0] + span;
        int Col(int q) => q < n ? q : 0;   // column n repeats column 0 (at U + span)
        var baseV = new int[n + 1]; var tipV = new int[n + 1]; var fanT = new int[n + 1]; var fanM = new int[n + 1];
        for (int q = 0; q <= n; q++)
        {
            int c0 = Col(q);
            Vector3 tip = P0[c0] + T * hs[c0] - dirs[c0] * (rho[c0] * (1f - ins[c0]));
            baseV[q] = Add(P0[c0], U[q], alongEnd);
            tipV[q] = Add(tip, U[q], alongEnd + hs[c0]);
        }
        int pre = Add(P0[n - 1], U[n - 1] - span, alongEnd);   // the zipper's start: the last collar point, wrapped back
        // zipper: ring (k = 0 .. sides, ascending angle) -> collar columns 0 .. n-1 (ascending angle), from the wrapped copy
        {
            int i = 0, cq = 0, cur = pre;
            while (i < sides || cq < n)
            {
                float nextR = i < sides ? (i + 1) * step : float.MaxValue;
                float nextC = cq < n ? ringAng[order[cq]] : float.MaxValue;
                if (nextC <= nextR) { B.idx.Add(ring + i); B.idx.Add(baseV[cq]); B.idx.Add(cur); cur = baseV[cq]; cq++; }
                else { B.idx.Add(ring + i); B.idx.Add(ring + i + 1); B.idx.Add(cur); i++; }
            }
        }
        // outer wall: collar -> teeth
        for (int q = 0; q < n; q++)
        {
            B.idx.Add(baseV[q]); B.idx.Add(tipV[q + 1]); B.idx.Add(tipV[q]);
            B.idx.Add(baseV[q]); B.idx.Add(baseV[q + 1]); B.idx.Add(tipV[q + 1]);
        }
        // torn cross-section on its own vertices: teeth copies -> fibre ridges at half radius -> recessed centre (one
        // centre copy per wedge, at the wedge's middle U; one shared normal)
        for (int q = 0; q <= n; q++)
        {
            int c0 = Col(q), j = order[c0];
            fanT[q] = Add(B.pos[tipV[q]], U[q], alongEnd + hs[c0]);
            float ridge = (Hash01(Hash(h, 0xF1B0u + (uint)j)) < 0.35f ? 0.22f : 0f) * jag;   // a few fibre ridges
            float hm = 0.25f * Mathf.Min(hs[c0], 1.5f * jag) + ridge;
            fanM[q] = Add(c + T * hm + dirs[c0] * (0.45f * rho[c0]), U[q], alongEnd + hm);
        }
        var centre = new int[n];
        for (int q = 0; q < n; q++)
        {
            int cv = centre[q] = Add(c - T * (0.06f * jag), 0.5f * (U[q] + U[q + 1]), alongEnd - 0.06f * jag);
            B.idx.Add(fanT[q]); B.idx.Add(fanT[q + 1]); B.idx.Add(fanM[q + 1]);
            B.idx.Add(fanT[q]); B.idx.Add(fanM[q + 1]); B.idx.Add(fanM[q]);
            B.idx.Add(fanM[q]); B.idx.Add(fanM[q + 1]); B.idx.Add(cv);
        }
        // normals and tangents of the cap's own vertices from its faces (the ring keeps its own); seam copies and the
        // centre copies share one normal (summed)
        var acc = new Vector3[B.pos.Count - o0];
        for (int k = idx0; k + 2 < B.idx.Count; k += 3)
        {
            int a = B.idx[k], b = B.idx[k + 1], d = B.idx[k + 2];
            Vector3 fn = Vector3.Cross(B.pos[b] - B.pos[a], B.pos[d] - B.pos[a]);
            if (a >= o0) acc[a - o0] += fn; if (b >= o0) acc[b - o0] += fn; if (d >= o0) acc[d - o0] += fn;
        }
        foreach (int[] col in new[] { baseV, tipV, fanT, fanM })
        {
            Vector3 sum = acc[col[0] - o0] + acc[col[n] - o0];
            acc[col[0] - o0] = sum; acc[col[n] - o0] = sum;
        }
        { Vector3 sum = acc[baseV[n - 1] - o0] + acc[pre - o0]; acc[baseV[n - 1] - o0] = sum; acc[pre - o0] = sum; }
        { Vector3 sum = Vector3.zero; foreach (int cv in centre) sum += acc[cv - o0]; foreach (int cv in centre) acc[cv - o0] = sum; }
        for (int k = 0; k < acc.Length; k++)
        {
            Vector3 nn = acc[k].sqrMagnitude > 1e-20f ? acc[k].normalized : T;
            B.nrm[o0 + k] = nn;
            Vector3 tg = Vector3.Cross(T, nn); if (tg.sqrMagnitude < 1e-10f) tg = u; tg = tg.normalized * tw;
            B.tan[o0 + k] = new Vector4(tg.x, tg.y, tg.z, tw);
        }
    }

    // Wound so the outside is the front face (same convention as PlantMeshBuilder).
    static void Stitch(BarkBuffers B, int a, int b, int sides)
    {
        if (a < 0) return;
        for (int k = 0; k < sides; k++)
        {
            int a0 = a + k, a1 = a + k + 1, b0 = b + k, b1 = b + k + 1;
            B.idx.Add(a0); B.idx.Add(b1); B.idx.Add(b0);
            B.idx.Add(a0); B.idx.Add(a1); B.idx.Add(b1);
        }
    }

    const float CollarMergeRadii = 0.25f;

    // ts[1 .. nFixed) are collar rings, ts[nFixed ..) the regular ones: removes the collar rings within minDt of a regular
    static void DropNearCollarRings(List<float> ts, int nFixed, float minDt)
    {
        for (int i = nFixed - 1; i >= 1; i--)
        {
            for (int j = nFixed; j < ts.Count; j++)
            {
                if (Mathf.Abs(ts[i] - ts[j]) >= minDt) continue;
                ts.RemoveAt(i);
                nFixed--;
                break;
            }
        }
    }

    // smooth centreline: the largest ring-to-ring turn of the centreline at LOD0 (radians)
    internal const float SmoothTurn = 6f * Mathf.Deg2Rad;

    // The ring t's (0, 1] of one segment with the smooth centreline: mU rings' worth of even spacing (the ring spacing /
    // twist count) plus mT = ceil(turn / maxTurn) rings' worth of the Hermite's turn, N = mU + mT rings at equal steps of
    // that cost - so every interval is <= 1 / mU in t AND turns <= turn / mT <= maxTurn (rings gather where the curve
    // bends, which with the averaged node tangents is often at a segment's end). N is capped at `cap` (then the turn
    // bound loosens, the even part never does). A segment turning < maxTurn / 2 keeps its even rings.
    internal static void SmoothRingTs(List<float> ts, Vector3 a, Vector3 b, Vector3 ta, Vector3 tb, int mU, float maxTurn, int cap)
    {
        const int S = 32;
        var cum = new float[S + 1];
        Hermite(a, b, ta, tb, 0f, out _, out Vector3 dPrev);
        for (int q = 1; q <= S; q++)
        {
            Hermite(a, b, ta, tb, q / (float)S, out _, out Vector3 d);
            float c = Vector3.Dot(dPrev, d) / Mathf.Max(1e-12f, Mathf.Sqrt(dPrev.sqrMagnitude * d.sqrMagnitude));
            cum[q] = cum[q - 1] + Mathf.Acos(Mathf.Clamp(c, -1f, 1f));
            dPrev = d;
        }
        float turn = cum[S];
        if (turn < 0.5f * maxTurn)
        {
            for (int q = 1; q <= mU; q++) ts.Add(q / (float)mU);
            return;
        }
        int mT = Mathf.CeilToInt(turn / maxTurn - 1e-4f);
        int N = Mathf.Min(mU + mT, Mathf.Max(cap, mU));
        // capped: the turn gets only the rings left over (N - mU), so every step still advances <= 1 / mU in t and the
        // twist's per-ring bound (TwistRings) holds; N == mU = even rings
        mT = N - mU;
        float total = N;
        int s = 0;
        for (int j = 1; j < N; j++)
        {
            float target = total * j / N;
            // cost(t) = mU t + mT cum(t) / turn, piecewise linear over the samples
            while (s < S && mU * (s + 1) / (float)S + mT * cum[s + 1] / turn < target) s++;
            float c0 = mU * s / (float)S + mT * cum[s] / turn, c1 = mU * (s + 1) / (float)S + mT * cum[Mathf.Min(S, s + 1)] / turn;
            float f = c1 > c0 ? Mathf.Clamp01((target - c0) / (c1 - c0)) : 0f;
            ts.Add((s + f) / S);
        }
        ts.Add(1f);
    }

    internal static void Hermite(Vector3 p0, Vector3 p1, Vector3 m0, Vector3 m1, float t, out Vector3 p, out Vector3 d)
    {
        float t2 = t * t, t3 = t2 * t;
        p = (2f * t3 - 3f * t2 + 1f) * p0 + (t3 - 2f * t2 + t) * m0 + (-2f * t3 + 3f * t2) * p1 + (t3 - t2) * m1;
        d = (6f * t2 - 6f * t) * p0 + (3f * t2 - 4f * t + 1f) * m0 + (-6f * t2 + 6f * t) * p1 + (3f * t2 - 2f * t) * m1;
    }

    // ---- small managed math (no Unity native calls) -------------------------------

    // Rotate v by the smallest rotation taking unit a onto unit b.
    static Vector3 RotateFromTo(Vector3 a, Vector3 b, Vector3 v)
    {
        float c = Vector3.Dot(a, b);
        if (c > 0.999999f) return v;
        Vector3 k = Vector3.Cross(a, b);
        if (c < -0.9999f)
        {
            // Half turn about any axis perpendicular to a.
            Vector3 ax = Vector3.Cross(a, Mathf.Abs(a.x) < 0.9f ? Vector3.right : Vector3.up).normalized;
            return 2f * Vector3.Dot(ax, v) * ax - v;
        }
        return v * c + Vector3.Cross(k, v) + k * (Vector3.Dot(k, v) / (1f + c));
    }

    // Inverse of a unit quaternion (Quaternion.Inverse is a native call).
    static Quaternion Conjugate(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);

    static Quaternion Normalized(Quaternion q)
    {
        float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return m > 1e-8f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : new Quaternion(0f, 0f, 0f, 1f);
    }

    static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
        h ^= h >> 15; h *= 0x2C1B3C6Du;
        h ^= h >> 12; h *= 0x297A2D39u;
        h ^= h >> 15;
        return h;
    }

    static float Hash01(uint h) => (h >> 8) * (1f / 16777216f);

    static float ValueNoise(float x)
    {
        float fl = Mathf.Floor(x);
        float f = x - fl;
        int i = (int)fl;
        float a = Hash01(Hash((uint)i, 0x10A0u)), b = Hash01(Hash((uint)(i + 1), 0x10A0u));
        float sm = f * f * (3f - 2f * f);
        return a + (b - a) * sm;
    }
}
