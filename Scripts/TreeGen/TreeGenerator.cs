using System;
using System.Threading;
using LSystems;
using UnityEngine;

// A TreeRecipe -> a ShrubSpecies the whole plant pipeline takes (ShrubBuild, ShrubSystem, ShrubRenderer, wind, snow), made
// while the game runs. The template gives the materials, colours and build settings; it is copied, never changed.
public static class TreeGenerator
{
    // Main thread. The caller owns the result: Release it when no build or renderer uses it.
    public static ShrubSpecies CreateSpecies(ShrubSpecies template, TreeRecipe recipe, string name = "Generated tree")
    {
        return CreateSpecies(template, TreeGrammar.Compose(recipe), s => Tune(s, recipe), name);
    }

    // The same from any grammar text and build numbers (FrondGrammar)
    public static ShrubSpecies CreateSpecies(ShrubSpecies template, string source, Action<ShrubBuildSettings> tune, string name)
    {
        if (template == null) throw new ArgumentNullException(nameof(template));
        var grammar = ScriptableObject.CreateInstance<LSystemGrammarAsset>();
        grammar.name = name + " grammar";
        grammar.source = source;
        grammar.Invalidate();   // CreateInstance may have validated the default text
        var species = UnityEngine.Object.Instantiate(template);
        species.name = name;
        species.grammar = grammar;
        species.iterationsOverride = -1;
        tune(species.build);
        grammar.hideFlags = species.hideFlags = HideFlags.DontSave;
        return species;
    }

    // The species asset a recipe wants its bark, leaves and colours from (TreeRecipe.look), or the other one.
    public static ShrubSpecies Look(ShrubSpecies[] looks, string name, ShrubSpecies otherwise)
    {
        if (looks != null && !string.IsNullOrEmpty(name))
            foreach (ShrubSpecies s in looks) if (s != null && s.name == name) return s;
        return otherwise;
    }

    public static void Release(ShrubSpecies species)
    {
        if (species == null) return;
        Destroy(species.grammar);
        Destroy(species);
    }

    static void Destroy(UnityEngine.Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
    }

    // Separate leaves along every shoot, shaded by the crown, in place of the leaf-cluster cards. Numbers: ProcThreeTree's
    // oak (about 25 leaves on a shoot, 9 shoots on a fork, 38 000 leaves).
    static void LeafyShoots(ShrubBuildSettings s, TreeRecipe r)
    {
        s.clumpCards = s.crownField = s.cloudClumps = s.twigCards = false;
        s.leafCrownShade = 0.9f;
        s.leavesPerTwigMetre = 4.2f * r.leafDensity / (r.height * r.leafSize);
        s.maxLeaves = 45000;
        s.minLeavesPerVolume = 2;
        s.bladeLength = r.height * r.leafSize * new Vector2(0.69f, 1.31f);
        s.crownNormalBlend = 0.55f;
        s.crownNormalLocal = 0.5f;
        s.crownLobeRadius = 0f;
        if (r.twigs == TreeTwigs.Leafy) { s.twigsPerVolume = new Vector2Int(9, 11); s.volumeFlatten = 0.8f; }
        s.volumeTwigRadius = r.height * new Vector2(0.0012f, 0.0003f);
    }

    // The template's build settings fitted to the recipe. Any thread.
    public static void Tune(ShrubBuildSettings s, TreeRecipe recipe)
    {
        TreeRecipe r = recipe.Grown();
        s.heightRange = new Vector2(r.height * 0.9f, r.height * 1.1f);
        // many small foliage spots need a few twigs each, not the wide fan of a pad oak: this is most of the build time
        s.twigsPerVolume = r.twigs == TreeTwigs.Weeping ? new Vector2Int(1, 2) : r.twigs == TreeTwigs.Plates ? new Vector2Int(4, 6) : r.trunk == TreeTrunk.Spreading ? s.twigsPerVolume : new Vector2Int(3, 5);
        float size = Mathf.Clamp(r.height / 14f, 0.15f, 1.5f);
        s.volumeTwigRadius *= size;
        // the template is an old gnarled oak: 1 keeps its twisted, ridged trunk, 0 is a smooth young one
        float g = Mathf.Clamp01(r.gnarl);
        s.gnarlTwistTurnsPerMetre *= g; s.gnarlTwistBark *= g; s.gnarlNoise *= g; s.gnarlHollows *= g; s.ridgeDepth *= 0.3f + 0.7f * g;
        s.buttressFlare *= 0.4f + 0.6f * g; s.lumpAmplitude *= 0.4f + 0.6f * g;
        if (r.twigs == TreeTwigs.Weeping)
        {
            s.volumeLift = 0f;   // strands hang
            // up to 8 m long: the bend adds up along them, so per metre it has to be small, or a gust lifts them like flags
            s.windBendByLevel.w = 0.05f; s.windFrequencyByLevel.z = 0.5f; s.windFrequencyByLevel.w = 0.45f; s.windTurbulenceByLevel.z = 0.4f; s.windTurbulenceByLevel.w = 0.35f;
        }
        if (r.leafyShoots) LeafyShoots(s, r);
    }
}

// One tree built in the background: Start, look at Done every frame, then Take on the main thread. The frame never waits.
public sealed class TreeBuildTask
{
    readonly ShrubBuild.BuildJob _job;
    volatile bool _done;
    ShrubData _data;
    Exception _error;
    Action<ShrubData> _then;

    TreeBuildTask(ShrubBuild.BuildJob job) { _job = job; }

    public bool Done => _done;

    // then: more work on the finished build, on the same thread (no Unity objects there).
    public static TreeBuildTask Start(ShrubSpecies species, uint seed, Action<ShrubData> then = null)
    {
        var task = new TreeBuildTask(ShrubBuild.Job(species, seed)) { _then = then };
        // its own thread, not the pool: long builds on the pool have crashed Mono here (see ShrubBuild.BuildMany)
        new Thread(task.Run, 16 * 1024 * 1024) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Tree build" }.Start();
        return task;
    }

    void Run()
    {
        try { _data = ShrubBuild.BuildMaths(_job); _then?.Invoke(_data); }
        catch (Exception e) { _error = e; }
        _done = true;   // last: publishes the result
    }

    // Main thread, once, when Done. The caller owns the meshes. Rethrows a failed build.
    public ShrubData Take()
    {
        if (!_done) throw new InvalidOperationException("The tree is still being built");
        if (_error != null) throw new Exception("Tree build failed: " + _error.Message, _error);
        ShrubData d = _data;
        _data = null;
        if (d != null) ShrubBuild.CreateMeshes(d, _job.name);
        return d;
    }
}
