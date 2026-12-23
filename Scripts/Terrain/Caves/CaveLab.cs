using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public enum CaveSiteKind { Cavern, Entrance, Skylight, Lake, Waterfall, Crystal }

// One thing worth visiting in the cave network: a lattice node and what it is.
public struct CaveSite
{
    public CaveSiteKind kind;
    public CaveNode node;
    public float distance;   // horizontal distance from the search centre (m)
    public CaveMouth mouth;  // Entrance only: the node's cliff mouth
    public bool great;       // Task 7C: a great cavern (node: a stand-in on its dry floor)
    public GreatCavern greatCavern;
    public CaveFall fall;    // Waterfall only: the fall (CaveNetwork.StreamPaths)
    public bool cavernicHall;   // the Cavernic hall under a rift (greatCavern: that rift): stand on a rock over its water
}

// The cave look scene's driver (Scenes/CaveLab.unity, built by CaveLabSceneBuilder). The caves are carved into the
// generated terrain by the world's CaveSettings; nothing is placed by hand. On Play the lab enumerates the network's
// sites around the origin (CaveNetwork.TryGetNode, deterministic, flat frame) and puts the player inside the nearest
// cavern, standing on its floor. Until the site enumeration of Task 7 exists this scan is the enumeration.
// Entrances are the network's cliff mouths (Task 5): only nodes whose mouth was placed at a cliff foot are listed, and
// F6 stands the player on the ground outside the mouth, facing in. Every placement is checked against the density
// field (air at the feet and the head); a site with no such spot near it is skipped, never entered inside rock.
//
//   F5   next cavern             F6  next entrance           F7  next skylight cavern
//   F8   next lake cavern        F9  next waterfall (the cave falls of CaveNetwork.StreamPaths, from the pool rim)
//   F2   next crystal cave (a quartz chamber, searched out to 6 km: CaveNetwork.CrystalCavernsNear)
//   F10  fly to the surface straight above the player
//   F4   lantern on/off (caves are dark: CaveLight, Task 7A); hold Y brighter, U dimmer (reach follows)
//   Shift + F2, F5..F9 goes to the previous site of that kind.
// The label at the top left reads "Cavern 3/12 - 140 m below the surface, 78 x 90 m, 28 m high".
// Keys avoid the player's own (R digs, X builds up, WASD, Q/E, Space, Shift) and the other labs' brackets.
//
// Water (useWaterField, the default): the live water field (WaterField + WaterFieldSurfaceRenderer; WaterFieldDebugRenderer holds the lab keys) replaces the old
// cave water (pour lakes, stream ribbons, fall sheets, drips: not built). Springs at the stream heads and fall tops;
// the window follows the sites you go to. K spring where you look, J rain, H fast-forward, F11 next spring, F12 debug tiles /
// surface; R digs and the water follows. Turn useWaterField off for the old water.
//
// The player has a CharacterController: teleporting disables it first. CharacterGravity's kill plane (y = -80) would
// snap a player in a deep cavern back to the surface, and its 6 s hold (no collider yet) would too, so the lab lifts
// both on Start. Optional headlamp: a small point light on the camera, until the cave atmosphere's lantern exists.
public class CaveLab : MonoBehaviour
{
    [Tooltip("The world's cave settings (the builder sets Config/CaveSettings.asset). Empty: read from the BiomeDensityField, if any.")]
    public CaveSettings caves;
    [Tooltip("Sites within this horizontal distance of `searchCentre` are listed.")]
    public float searchRadius = 1500f;
    public Vector2 searchCentre = Vector2.zero;
    [Tooltip("A point light on the camera so a cavern is not pitch dark.")]
    public bool headlamp = true;
    public float headlampRange = 90f;      // round 6: a fault rift's 80-90 m reads without brightening (Y / U still adjust)
    public float headlampIntensity = 8f;   // ~3 x (90 / 55)^2: the same brightness at the old range
    [Tooltip("Water of the listed lake caverns and great cavern lakes (CaveLake preset); none: dry basins.")]
    public WaterPreset caveLake;
    [Tooltip("Task 7D: the small dripstones' material (Config/Rocks/Rock.mat, GPU instancing on); none: no instanced dripstones.")]
    public Material dripstoneMaterial;
    [Tooltip("The quartz crystals' material (Config/CaveCrystal.mat). None: CaveCrystals finds the shader by name.")]
    public Material crystalMaterial;

    [Header("Water field (unified water sim, Phase 1)")]
    [Tooltip("Run the live water field instead of the old water (pour lakes, stream ribbons, fall sheets, drips - not built, the code stays). " +
             "Its window starts on the search centre and moves to a site outside it when you go there; springs sit at the cave stream heads and fall tops. " +
             "Keys: K spring where you look, J rain, H fast-forward, R digs.")]
    public bool useWaterField = true;
    [Tooltip("The Gems water (GemsCaveLake) in the lake nearest you, or round the stretch of stream nearest you, in place of all the other water here. One such place has water at a time. Off: the older water. Read at Start.")]
    public bool gemsLake = true;
    public ComputeShader waterFieldSim, waterFieldColumns;
    public Shader waterFieldShader;
    [Tooltip("The water field's surface (null: by name / path).")]
    public Shader waterSurfaceShader;
    public ComputeShader waterCornersShader;
    [Tooltip("Start with the water field's debug tiles instead of the surface renderer (F12 swaps them in play).")]
    public bool debugTiles;
    [Tooltip("Fall sheets (WaterFieldFalls) where the field's water drops over a lip: sheet, spray, splash, mist.")]
    public bool fallSheets = true;
    public float waterFieldWindow = 512f;
    [Tooltip("m^3/s of each spring at a cave stream head or fall top.")]
    public float caveSpringRate = 0.05f;
    public float waterFieldWarmUp = 60f;

    public KeyCode cavernKey = KeyCode.F5, entranceKey = KeyCode.F6, skylightKey = KeyCode.F7, lakeKey = KeyCode.F8,
                   waterfallKey = KeyCode.F9, surfaceKey = KeyCode.F10, lanternKey = KeyCode.F4,
                   lanternBrighterKey = KeyCode.Y, lanternDimmerKey = KeyCode.U, streamKey = KeyCode.F11,
                   crystalKey = KeyCode.F2;   // (F1: the Grass and Rock labs; F3: CreatureDebugView)
    [Tooltip("Lantern brightness change per second while Y/U is held (a factor: 2 = doubles each second).")]
    public float lanternRampPerSecond = 2.5f;
    public float lanternMinIntensity = 0.1f, lanternMaxIntensity = 400f;

    public const float SurfaceScanTop = 700f, SurfaceScanStep = 2f;
    public const float TerraceSearchRadius = 6000f;   // feedback C9: F5 reaches the nearest terrace cavern this far out
    public const float CrystalSearchRadius = 6000f;   // F2 reaches the nearest crystal cave this far out
    public const float StandClearance = CaveCrystalStand.StandClearance;   // the player's centre this far above the floor (CharacterController height 2)

    readonly List<CaveSite>[] _sites = new List<CaveSite>[6];
    readonly int[] _index = new int[6];
    CaveCrystals _crystals;
    Vector3Int? _crystalCell;   // the crystal cave the label describes (its count lands when its site is built)
    const string CrystalCountToken = "\u0001";
    DensityField _field;
    CaveNetwork _siteNet;   // the network the sites were listed from (the crystal stand needs it before RegisterLakes)
    string _label = "Caves: searching...";
    GUIStyle _style;
    CaveSiteKind _current = CaveSiteKind.Cavern;
    CharacterGravity _cg;
    float _savedKill, _savedHold;
    GameObject _lamp;

    public IReadOnlyList<CaveSite> Sites(CaveSiteKind kind) => _sites[(int)kind];

    IEnumerator Start()
    {
        for (int i = 0; i < 30 && FieldNow() == null; i++) yield return null;
        _field = FieldNow();
        if (_field == null) { Debug.LogWarning("[CaveLab] No density field (MCChunkManager) in the scene."); _label = "CaveLab: no density field"; yield break; }

        if (caves == null && _field is BiomeDensityField bf) caves = bf.caves;
        if (caves == null || !caves.enabled)
        {
            Debug.LogWarning("[CaveLab] The world has no enabled CaveSettings: nothing is carved.");
            _label = "CaveLab: the world has no (enabled) CaveSettings";
            yield break;
        }

        // the network the world carves with (the same ground, so the same cached instance and its mouths)
        var ground = WorldGround();
        var net = caves.Network(CaveFrame.Flat, ground);
        _siteNet = net;
        for (int k = 0; k < _sites.Length; k++) _sites[k] = new List<CaveSite>();
        yield return ListSites(net, ground);
        int greatCount = _sites[0].FindAll(x => x.great).Count;
        Debug.Log($"[CaveLab] Within {searchRadius:F0} m: {greatCount} great caverns, {_sites[0].Count - greatCount} caverns, {_sites[1].Count} entrances, " +
                  $"{_sites[2].Count} skylights, {_sites[3].Count} lake caverns, {_sites[4].Count} waterfalls, {_sites[5].Count} crystal caves.");
        if (_sites[0].Count == 0) { _label = "CaveLab: no cavern within " + searchRadius.ToString("F0") + " m"; yield break; }

        // wait for the player (PlayerBootstrap builds it on the first frames)
        SimplePlayerController ctrl = null;
        for (int i = 0; i < 120 && (ctrl = FindFirstObjectByType<SimplePlayerController>()) == null; i++) yield return null;
        if (ctrl == null) { _label = "CaveLab: no player"; yield break; }

        var cg = ctrl.GetComponent<CharacterGravity>();
        if (cg != null)   // see the class comment
        {
            _cg = cg; _savedKill = cg.killDepth; _savedHold = cg.maxHoldSeconds;
            cg.killDepth = -100000f; cg.maxHoldSeconds = 30f;
        }
        if (headlamp) AddHeadlamp(ctrl);

        yield return null;
        GoTo(CaveSiteKind.Cavern, 0, 1);
    }

    // The site lists, without stalling the Editor (review M8): the cliff mouths in range are queued for the
    // network's background thread and waited for, a frame at a time; then the lists are built (cache hits only), and
    // the entrances are cut down to the mouths that really breach (review M3: the axis walk of MouthBreaches, three
    // mouths a frame).
    IEnumerator ListSites(CaveNetwork net, ICaveGround ground)
    {
        var pending = new List<CaveNode>();
        float cs = Mathf.Max(1f, caves.cellSize);
        // one cell wider than FindSites: the breach walks sample keys whose neighbourhoods reach past it (re-review N7)
        int x0 = Mathf.FloorToInt((searchCentre.x - searchRadius) / cs) - 1, x1 = Mathf.FloorToInt((searchCentre.x + searchRadius) / cs) + 1;
        int z0 = Mathf.FloorToInt((searchCentre.y - searchRadius) / cs) - 1, z1 = Mathf.FloorToInt((searchCentre.y + searchRadius) / cs) + 1;
        int yMid = Mathf.RoundToInt(caves.shellAlt / cs);
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
                for (int y = yMid - 2; y <= yMid + 2; y++)
                    if (net.TryGetNode(new Vector3Int(x, y, z), out CaveNode n) && n.entrance) pending.Add(n);
        int total = pending.Count;
        float give = Time.realtimeSinceStartup + 120f;   // re-review N3: never wait forever
        while (true)
        {
            pending.RemoveAll(n => net.MouthReady(n));
            if (pending.Count == 0) break;
            if (Time.realtimeSinceStartup > give)
            {
                Debug.LogWarning($"[CaveLab] {pending.Count} cliff mouths still unresolved after 120 s; listing without waiting for them.");
                break;
            }
            _label = $"Caves: finding cliff mouths ({total - pending.Count}/{total})...";
            yield return null;
        }

        FindSites(caves, net, searchCentre, searchRadius, _sites);
        FindCrystalSites(net, searchCentre, searchRadius, _sites[(int)CaveSiteKind.Crystal]);
        // feedback C9: a terrace cavern listed beyond the lab's radius: resolve the cliff mouths round it on the
        // background worker too, so jumping there samples no unresolved mouth on the main thread
        foreach (var site in _sites[(int)CaveSiteKind.Cavern])
        {
            if (!site.great || site.greatCavern.style != 3 || site.distance <= searchRadius) continue;
            var g = site.greatCavern;
            float rr = Mathf.Max(g.radii.x, g.radii.z) + 2f * cs;
            int tx0 = Mathf.FloorToInt((g.centre.x - rr) / cs), tx1 = Mathf.FloorToInt((g.centre.x + rr) / cs);
            int tz0 = Mathf.FloorToInt((g.centre.z - rr) / cs), tz1 = Mathf.FloorToInt((g.centre.z + rr) / cs);
            var far = new List<CaveNode>();
            for (int z = tz0; z <= tz1; z++)
                for (int x = tx0; x <= tx1; x++)
                    for (int y = yMid - 2; y <= yMid + 2; y++)
                        if (net.TryGetNode(new Vector3Int(x, y, z), out CaveNode n) && n.entrance) far.Add(n);
            int farTotal = far.Count;
            float farGive = Time.realtimeSinceStartup + 60f;
            while (true)
            {
                far.RemoveAll(n => net.MouthReady(n));
                if (far.Count == 0 || Time.realtimeSinceStartup > farGive) break;
                _label = $"Caves: finding cliff mouths round the terrace cavern ({farTotal - far.Count}/{farTotal})...";
                yield return null;
            }
        }
        RegisterLakes(net);
        if (dripstoneMaterial != null)
        {
            var drip = GetComponent<CaveDripstones>();
            if (drip == null) drip = gameObject.AddComponent<CaveDripstones>();
            drip.material = dripstoneMaterial;
            var cam = Camera.main;
            drip.Init(_field, net, cam != null ? cam.transform : transform);
        }
        {   // the quartz (CaveCrystals): the PHYSICS field (_field), so only real digs take a crystal out; with or without dripstones
            _crystals = GetComponent<CaveCrystals>();
            if (_crystals == null) _crystals = gameObject.AddComponent<CaveCrystals>();
            _crystals.material = crystalMaterial;
            var cam = Camera.main;
            _crystals.Init(_field, net, cam != null ? cam.transform : transform);
        }

        var entrances = _sites[(int)CaveSiteKind.Entrance];
        if (ground == null || entrances.Count == 0) yield break;
        var keep = new List<CaveSite>();
        for (int i = 0; i < entrances.Count; i++)
        {
            var m = entrances[i].mouth;
            if (MouthBreaches(net, m, q => _field.Sample(q), q => ground.SampleUncarved(q, 0f), out int inRock, out int outside, out Vector3 rock))
                keep.Add(entrances[i]);
            else
                Debug.Log($"[CaveLab] Cliff mouth at {m.face} does not breach ({inRock} axis samples in rock, {outside} outside, rock at {rock}): not listed.");
            if (i % 3 == 2) { _label = $"Caves: checking cliff mouths ({i + 1}/{entrances.Count})..."; yield return null; }
        }
        entrances.Clear();
        entrances.AddRange(keep);
    }

    // Walks a mouth's first segment from `openLength` in (inside the cliff) out to its start (over the foot), on the
    // axis as the warp places it, at 0.5 m. It breaches when every carved sample is air and the walk runs from
    // uncarved rock (inRock > 0) into the uncarved open air (outside > 0). firstRock: the first carved rock met.
    public static bool MouthBreaches(CaveNetwork net, CaveMouth m, System.Func<Vector3, float> carved, System.Func<Vector3, float> uncarved,
                                     out int inRock, out int outside, out Vector3 firstRock)
    {
        inRock = 0;
        outside = 0;
        firstRock = default;
        float len = (m.inner - m.start).magnitude;
        if (len < 1e-3f) return false;
        Vector3 d = (m.inner - m.start) / len;
        bool open = true;
        for (float u = Mathf.Min(m.openLength, len); u >= 0f; u -= 0.5f)
        {
            Vector3 p = net.Unwarped(m.start + d * u, m.warpShare);
            if (carved(p) >= 0f) { if (open) firstRock = p; open = false; }
            if (uncarved(p) > 0f) inRock++; else outside++;
        }
        return open && inRock > 0 && outside > 0;
    }

    // The crystal caves (CaveNetwork.CrystalCavernsNear, flat worlds only) within `radius` of `centre`, nearest first;
    // none there: the nearest one within CrystalSearchRadius (so F2 finds one even when the lab's radius holds none).
    public static void FindCrystalSites(CaveNetwork net, Vector2 centre, float radius, List<CaveSite> into)
    {
        var nodes = new List<CaveNode>();
        net.CrystalCavernsNear(centre, radius, nodes);
        if (nodes.Count == 0 && CrystalSearchRadius > radius)
        {
            net.CrystalCavernsNear(centre, CrystalSearchRadius, nodes);
            if (nodes.Count > 1) nodes.RemoveRange(1, nodes.Count - 1);   // nearest first
        }
        foreach (var n in nodes)
            into.Add(new CaveSite { kind = CaveSiteKind.Crystal, node = n, distance = Vector2.Distance(new Vector2(n.pos.x, n.pos.z), centre) });
    }

    // ---- enumeration (pure: settings + network in, sites out; used by the tests) --------------------------------

    // Appends to into[kind] every site of the flat-frame network within `radius` of `centre`, nearest first. A node
    // can be in several lists (a skylight cavern is also a cavern). into must hold five lists (the sixth, crystal caves: FindCrystalSites) (CaveSiteKind order).
    // Entrances: only nodes with a cliff mouth (the network must be the one built with the world's ground).
    public static void FindSites(CaveSettings s, CaveNetwork net, Vector2 centre, float radius, List<CaveSite>[] into)
    {
        float cs = Mathf.Max(1f, s.cellSize);
        int x0 = Mathf.FloorToInt((centre.x - radius) / cs), x1 = Mathf.FloorToInt((centre.x + radius) / cs);
        int z0 = Mathf.FloorToInt((centre.y - radius) / cs), z1 = Mathf.FloorToInt((centre.y + radius) / cs);
        int yMid = Mathf.RoundToInt(s.shellAlt / cs);
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
                for (int y = yMid - 2; y <= yMid + 2; y++)
                {
                    if (!net.TryGetNode(new Vector3Int(x, y, z), out CaveNode n)) continue;
                    float d = Vector2.Distance(new Vector2(n.pos.x, n.pos.z), centre);
                    if (d > radius) continue;
                    if (n.cavern) into[(int)CaveSiteKind.Cavern].Add(new CaveSite { kind = CaveSiteKind.Cavern, node = n, distance = d });
                    if (n.entrance && net.TryGetMouth(n, out CaveMouth m))
                        into[(int)CaveSiteKind.Entrance].Add(new CaveSite
                        {
                            kind = CaveSiteKind.Entrance, node = n, mouth = m,
                            distance = Vector2.Distance(new Vector2(m.face.x, m.face.z), centre),
                        });
                    if (n.skylight) into[(int)CaveSiteKind.Skylight].Add(new CaveSite { kind = CaveSiteKind.Skylight, node = n, distance = d });
                    if (n.lake) into[(int)CaveSiteKind.Lake].Add(new CaveSite { kind = CaveSiteKind.Lake, node = n, distance = d });
                }
        // Task 7C: great caverns, as a cavern site whose stand-in node sits on the dry floor beside the lake
        var greats = new List<GreatCavern>();
        net.GreatCavernsNear(centre, radius, greats);
        foreach (var g in greats)
        {
            float dryX = g.lakeRadii.x > 0f ? 0.5f * (g.lakeRadii.x + g.radii.x) : 0f;
            var n = new CaveNode
            {
                cavern = true, pos = g.centre + Vector3.right * dryX,
                radii = new Vector3(0.25f * g.radii.x, g.radii.y, 0.25f * g.radii.z), floorAlt = g.floorAlt,
            };
            // a terrace cavern: stand in its top chamber, looking down the staircase
            if (g.style == 3) n = new CaveNode { cavern = true, pos = g.terraceTop + Vector3.up * 6f, radii = new Vector3(4f, 11f, 6f), floorAlt = g.terraceTop.y };
            // a fault rift (round 4): on its ledge (the middle is the chasm)
            if (g.style == 1)
            {
                var ledge = net.Unwarped(g.ledge, 1f);   // (the ledge is rock in the warped field: where it lands)
                n = new CaveNode { cavern = true, pos = ledge + Vector3.up * 3f, radii = new Vector3(4f, 6f, 1.5f), floorAlt = ledge.y };
            }
            into[(int)CaveSiteKind.Cavern].Add(new CaveSite
            {
                kind = CaveSiteKind.Cavern, node = n, great = true, greatCavern = g,
                distance = Vector2.Distance(new Vector2(g.centre.x, g.centre.z), centre),
            });
            // a rift's Cavernic hall, right after its ledge in the F5 cycle
            if (g.style == 1 && g.cavernic)
                into[(int)CaveSiteKind.Cavern].Add(new CaveSite
                {
                    kind = CaveSiteKind.Cavern, great = true, greatCavern = g, cavernicHall = true,
                    node = new CaveNode { cavern = true, pos = g.cavernicOrigin + Vector3.up * (0.5f * g.cavernicScale), radii = new Vector3(4f, 6f, 4f), floorAlt = g.cavernicOrigin.y },
                    distance = Vector2.Distance(new Vector2(g.centre.x, g.centre.z), centre) + 0.01f,
                });
        }
        // waterfalls: the cave falls of the stream API (the ones the water track renders), each with its pool
        var streams = new List<CaveStream>();
        var falls = new List<CaveFall>();
        net.StreamPaths(new Vector3(centre.x, s.shellAlt, centre.y), radius, streams, falls);
        var seenFalls = new HashSet<Vector3>();
        foreach (var f in falls)
        {
            // terrace flows carry a default (empty) fall at the origin: not a waterfall (it was the first F9 site, d = 0);
            // a drop under WaterFieldFalls' minDrop (1.5 m) draws no sheet, so it is no waterfall to visit either
            if (f.width <= 0f || f.top.y - f.bottom.y < WaterFieldFalls.DefaultMinDrop || !seenFalls.Add(f.top)) continue;
            float d = Vector2.Distance(new Vector2(f.bottom.x, f.bottom.z), centre);
            if (d <= radius) into[(int)CaveSiteKind.Waterfall].Add(new CaveSite { kind = CaveSiteKind.Waterfall, fall = f, distance = d, node = new CaveNode { pos = f.bottom, floorAlt = f.bottom.y } });
        }
        foreach (var list in into) list.Sort((a, b) => a.distance.CompareTo(b.distance));
        // feedback C9: the nearest terrace cavern even beyond the lab's radius (they are rare: one every few km), so F5
        // can reach it; its label gives the distance
        if (!into[(int)CaveSiteKind.Cavern].Exists(x => x.great && x.greatCavern.style == 3))
        {
            var far = new List<GreatCavern>();
            net.GreatCavernsNear(centre, TerraceSearchRadius, far);
            GreatCavern best = default;
            float bd = float.MaxValue;
            foreach (var g in far)
            {
                if (g.style != 3) continue;
                float d = Vector2.Distance(new Vector2(g.centre.x, g.centre.z), centre);
                if (d < bd) { bd = d; best = g; }
            }
            if (bd < float.MaxValue)
                into[(int)CaveSiteKind.Cavern].Add(new CaveSite
                {
                    kind = CaveSiteKind.Cavern, great = true, greatCavern = best, distance = bd,
                    node = new CaveNode { cavern = true, pos = best.terraceTop + Vector3.up * 6f, radii = new Vector3(4f, 11f, 6f), floorAlt = best.terraceTop.y },
                });
        }
        // great caverns first (Task 7C), terrace caverns first of all (feedback C9)
        int Rank(CaveSite x) => !x.great ? 2 : x.greatCavern.style == 3 ? 0 : 1;
        into[(int)CaveSiteKind.Cavern].Sort((a, b) => Rank(a) != Rank(b) ? Rank(a).CompareTo(Rank(b)) : a.distance.CompareTo(b.distance));
        // grottos (Task 5c) first, each group nearest first
        into[(int)CaveSiteKind.Entrance].Sort((a, b) => a.mouth.grotto != b.mouth.grotto ? (a.mouth.grotto ? -1 : 1) : a.distance.CompareTo(b.distance));
    }

    // Standing point inside the node's carved air: from a few columns around the node, the first one that is air at
    // the node's height, marched down to the floor (first solid). Returns the player-centre position.
    // A dry rock in a Cavernic hall: the first column (rings round the lane under the abyss) whose first solid
    // below his camera path (1 unit over the water, open all along the lane) stands 0.5 m or more over the water, with head room.
    public static bool FindCavernicStand(DensityField f, GreatCavern g, out Vector3 pos)
    {
        pos = default;
        Vector3 o = g.cavernicOrigin;
        float top = o.y + g.cavernicScale;
        float[] rings = { 0f, 15f, 30f, 50f, 75f, 105f, 140f };
        foreach (float r in rings)
            for (int k = 0; k < (r == 0f ? 1 : 16); k++)
            {
                float a = k * 0.3926991f;
                float x = o.x + Mathf.Cos(a) * Mathf.Min(r, g.cavernicHalf.x), z = o.z + Mathf.Sin(a) * Mathf.Min(r, g.cavernicHalf.z);
                if (f.Sample(new Vector3(x, top, z)) > 0f) continue;
                if (!SurfaceAt(q => f.Sample(q), x, z, top, o.y - 2f, out float y) || y < o.y + 0.5f) continue;
                if (f.Sample(new Vector3(x, y + 2.2f, z)) > 0f) continue;
                pos = new Vector3(x, y + StandClearance, z);
                return true;
            }
        return false;
    }

    public static bool FindStandPoint(DensityField f, CaveNode n, out Vector3 pos)
    {
        // a lake cavern's centre is the deepest part of the basin: take the highest floor on a wider ring instead
        float frac = n.lake ? 0.7f : 0.35f;
        float reach = n.cavern ? frac * Mathf.Min(n.radii.x, n.radii.z) : 0f;
        float topY = n.pos.y + (n.cavern ? 0.3f * n.radii.y : 1f);
        float bottom = n.floorAlt - 12f;
        bool found = false;
        pos = default;
        for (int ring = 0; ring < (reach > 0f ? 9 : 1); ring++)
        {
            Vector2 off = ring == 0 ? Vector2.zero
                : new Vector2(Mathf.Cos(ring * 0.785398f), Mathf.Sin(ring * 0.785398f)) * reach;
            float x = n.pos.x + off.x, z = n.pos.z + off.y;
            if (f.Sample(new Vector3(x, topY, z)) > 0f) continue;   // the roof column starts inside rock
            float airY = topY;
            for (float y = topY; y >= bottom; y -= 1f)
            {
                if (f.Sample(new Vector3(x, y, z)) > 0f)
                {
                    float lo = y, hi = airY;
                    for (int i = 0; i < 10; i++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (f.Sample(new Vector3(x, mid, z)) > 0f) lo = mid; else hi = mid;
                    }
                    var c = new Vector3(x, 0.5f * (lo + hi) + StandClearance, z);
                    if (!found || c.y > pos.y) { pos = c; found = true; }
                    if (!n.lake) return true;   // otherwise take the highest of the columns
                    break;
                }
                airY = y;
            }
        }
        return found;
    }

    // Terrain surface straight above/below (x, z): the first solid scanning down from the top. False if none.
    public static bool SurfaceAt(DensityField f, float x, float z, out float y)
        => SurfaceAt(q => f.Sample(q), x, z, SurfaceScanTop, -300f, out y);

    public static bool SurfaceAt(System.Func<Vector3, float> density, float x, float z, float top, float bottom, out float y)
    {
        float airY = top;
        for (float yy = top; yy >= bottom; yy -= SurfaceScanStep)
        {
            if (density(new Vector3(x, yy, z)) > 0f)
            {
                float lo = yy, hi = airY;
                for (int i = 0; i < 12; i++)
                {
                    float mid = 0.5f * (lo + hi);
                    if (density(new Vector3(x, mid, z)) > 0f) lo = mid; else hi = mid;
                }
                y = 0.5f * (lo + hi);
                return true;
            }
            airY = yy;
        }
        y = 0f;
        return false;
    }

    // ---- navigation ------------------------------------------------------------------------------------------

    void Update()
    {
        HoldPinned();
        if (_field == null) return;
        bool back = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        int dir = back ? -1 : 1;
        if (Input.GetKeyDown(cavernKey)) Cycle(CaveSiteKind.Cavern, dir);
        if (Input.GetKeyDown(entranceKey)) Cycle(CaveSiteKind.Entrance, dir);
        if (Input.GetKeyDown(skylightKey)) Cycle(CaveSiteKind.Skylight, dir);
        if (Input.GetKeyDown(lakeKey)) Cycle(CaveSiteKind.Lake, dir);
        if (Input.GetKeyDown(waterfallKey)) Cycle(CaveSiteKind.Waterfall, dir);
        if (Input.GetKeyDown(crystalKey)) Cycle(CaveSiteKind.Crystal, dir);
        if (Input.GetKeyDown(streamKey)) GoToStream();
        if (Input.GetKeyDown(surfaceKey)) FlyToSurface();
        if (Input.GetKeyDown(lanternKey) && _lamp != null) _lamp.SetActive(!_lamp.activeSelf);
        int ramp = (Input.GetKey(lanternBrighterKey) ? 1 : 0) - (Input.GetKey(lanternDimmerKey) ? 1 : 0);
        if (ramp != 0 && _lamp != null) AdjustLantern(ramp);
    }

    void Cycle(CaveSiteKind kind, int dir)
    {
        var list = _sites[(int)kind];
        if (list == null || list.Count == 0) return;   // no-op until the kind exists
        int i = _current == kind ? _index[(int)kind] + dir : _index[(int)kind];
        GoTo(kind, ((i % list.Count) + list.Count) % list.Count, dir);
    }

    // Goes to site i of the kind; a site with no standable spot is skipped (logged) for the next one in direction
    // dir (so Shift steps back past it). Entrances go to the surface just outside the mouth, facing in.
    void GoTo(CaveSiteKind kind, int i, int dir)
    {
        var list = _sites[(int)kind];
        for (int t = 0; t < list.Count; t++)
        {
            int idx = (((i + dir * t) % list.Count) + list.Count) % list.Count;
            var site = list[idx];
            Vector3 pos, look;
            bool mouth = kind == CaveSiteKind.Entrance;
            float pitch = 0f;
            bool ok;
            if (kind == CaveSiteKind.Waterfall)
            {
                ok = FindFallStand(_field, site.fall, out pos, out look);
                Vector3 eye = pos + Vector3.up * 0.7f;
                float run = new Vector2(look.x - eye.x, look.z - eye.z).magnitude;
                pitch = Mathf.Clamp(Mathf.Atan2(eye.y - look.y, Mathf.Max(run, 1f)) * Mathf.Rad2Deg, -45f, 25f);
            }
            else if (mouth)
            {
                ok = FindMouthStand(_field, site.mouth, out pos, out look);
                // look at the middle of the opening from eye height
                Vector3 eye = pos + Vector3.up * 0.7f;
                float run = new Vector2(look.x - eye.x, look.z - eye.z).magnitude;
                pitch = Mathf.Clamp(Mathf.Atan2(eye.y - look.y, Mathf.Max(run, 1f)) * Mathf.Rad2Deg, -25f, 25f);
            }
            else if (site.cavernicHall)
            {
                // the Cavernic hall: on a rock over the water, looking along the hall
                var gc = site.greatCavern;
                ok = FindCavernicStand(_field, gc, out pos) && MakeStandable(_field, ref pos);
                float dirX = pos.x < gc.cavernicOrigin.x ? 1f : -1f;
                look = new Vector3(pos.x + dirX * 80f, gc.cavernicOrigin.y + 0.3f * gc.cavernicScale, gc.cavernicOrigin.z);
            }
            else if (site.node.crystal)
            {
                // a crystal cave (F2, or F5 on one): the crystals are not in the field, so the field-only stand could
                // land inside one (final review I1). At the chamber's centre or along a walk lane, clear of every
                // crystal from the landing down to the floor, looking along the chamber's long axis.
                ok = CaveCrystalStand.Find(_field, _siteNet, site.node, CrystalsOf(site.node), out pos, out look);
            }
            else
            {
                ok = FindStandPoint(_field, site.node, out pos) && MakeStandable(_field, ref pos);
                look = new Vector3(site.node.pos.x, pos.y, site.node.pos.z);
                // a fault rift: from the ledge along the crack, across at the leaning wall and up toward the top
                if (site.great && site.greatCavern.style == 1)
                {
                    var gc = site.greatCavern;
                    look = new Vector3(gc.centre.x + (pos.x < gc.centre.x ? 1f : -1f) * 0.4f * gc.radii.x, gc.floorAlt + 0.2f * gc.Height, gc.centre.z);
                    Vector3 eye = pos + Vector3.up * 0.7f;
                    float run = new Vector2(look.x - eye.x, look.z - eye.z).magnitude;
                    pitch = Mathf.Clamp(Mathf.Atan2(eye.y - look.y, Mathf.Max(run, 1f)) * Mathf.Rad2Deg, -45f, 25f);
                }
                // a terrace cavern: from its top landing, look down the ramp to the end lake and its island
                if (site.great && site.greatCavern.style == 3)
                {
                    var hc = site.greatCavern.hallCentre;
                    look = new Vector3(hc.x, site.greatCavern.lakeLevel, hc.z);
                    Vector3 eye = pos + Vector3.up * 0.7f;
                    float run = new Vector2(look.x - eye.x, look.z - eye.z).magnitude;
                    pitch = Mathf.Clamp(Mathf.Atan2(eye.y - look.y, Mathf.Max(run, 1f)) * Mathf.Rad2Deg, -45f, 25f);
                }
            }
            if (!ok)
            {
                Debug.LogWarning($"[CaveLab] {kind} {idx + 1}/{list.Count} at {(mouth ? site.mouth.face : kind == CaveSiteKind.Waterfall ? site.fall.bottom : site.node.pos)}: no spot with air at the feet and the head, skipped.");
                continue;
            }
            _current = kind;
            _index[(int)kind] = idx;
            CoverWithWaterField(pos);
            PlacePlayer(pos, look);
            SetPitch(pitch);
            _label = Describe(kind, idx, list.Count, site, pos, mouth);
            return;
        }
        _label = $"{kind}: none of the {list.Count} sites has a standable spot";
    }

    // Where to watch a cave fall: on ground ABOVE the plunge pool's water (feedback round 4: past the rim the
    // passage can run on below the water, and the view looked up at the pool's underside). First on the pool's rim,
    // round the pool from the fall's own direction (top -> foot, carried on past the foot); then in the upper
    // passage, back from the fall's top. look: the fall's lower middle (fall and pool in view). False when no spot
    // above the water has air at the feet and the head.
    public static bool FindFallStand(DensityField f, CaveFall fall, out Vector3 pos, out Vector3 look)
    {
        look = Vector3.Lerp(fall.top, fall.bottom, 0.6f);
        pos = default;
        float water = fall.poolRadius > 0f ? fall.pool.y - 0.1f : fall.bottom.y - 0.5f;
        Vector3 run = fall.bottom - fall.top; run.y = 0f;
        float a0 = run.sqrMagnitude > 1e-4f ? Mathf.Atan2(run.z, run.x) : 0f;
        Vector3 centre = fall.poolRadius > 0f ? fall.pool : fall.bottom;
        float rim = Mathf.Max(fall.poolRadius, 2f) + 1f;
        // the rim at the foot's level first (a deep plunge pool's water lies well under the foot: the floor round
        // it is where to stand), then down to near the water
        float[] levels = { Mathf.Max(fall.bottom.y, water + 1.5f), water + 1.5f };
        foreach (float y0 in levels)
            for (int k = 0; k < 8; k++)
            {
                float a = a0 + (k % 2 == 0 ? 1f : -1f) * ((k + 1) / 2) * 0.7853982f;
                var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                for (float o = rim; o <= rim + 10f; o += 1f)
                {
                    Vector3 c = centre + dir * o;
                    if (!GroundNear(f, c.x, c.z, y0, 4f, out float g) || g < water + 0.3f) continue;
                    var p = new Vector3(c.x, g + StandClearance, c.z);
                    if (IsStandable(f, p)) { pos = p; return true; }
                }
            }
        // the upper passage: back from the top, looking down the fall
        Vector3 back = run.sqrMagnitude > 1e-4f ? -run.normalized : Vector3.left;
        Vector3 side = new Vector3(-back.z, 0f, back.x);
        for (float o = 2f; o <= 16f; o += 1f)
            for (int k = 0; k < 3; k++)
            {
                Vector3 c = fall.top + back * o + side * (k == 0 ? 0f : k == 1 ? 2f : -2f);
                if (!GroundNear(f, c.x, c.z, fall.top.y + 0.5f, 4f, out float g) || g < water + 0.3f) continue;
                var p = new Vector3(c.x, g + StandClearance, c.z);
                if (IsStandable(f, p)) { pos = p; look = Vector3.Lerp(fall.top, fall.bottom, 0.8f); return true; }
            }
        return false;
    }

    // Where to seed a great cavern's lake pour: its water's centre, or for a terrace cavern (round 4) halfway from
    // the ramp's foot to the island standing in the middle of its very deep lake (the centre is in the island).
    public static float OffCentre(in GreatCavern g)
    {
        var sd = LakeSeed(g);
        return new Vector2(sd.x - g.lakeCentre.x, sd.z - g.lakeCentre.z).magnitude;
    }

    public static Vector3 LakeSeed(in GreatCavern g)
    {
        var c = new Vector3(g.lakeCentre.x, g.lakeLevel, g.lakeCentre.z);
        if (g.style != 3) return c;
        float dir = Mathf.Sign(g.hallCentre.x - g.terraceTop.x);
        return c - Vector3.right * dir * 0.75f * g.lakeRadii.x;   // (round 6: clear of the bigger island)
    }

    // Where to stand outside a cliff mouth, facing in: on the carved ground in front of the face, from just past the
    // mouth's radius out to MaxOutside, first spot with air at the feet and the head. The ground at each column is
    // tracked from the mouth floor (up out of rock, or down onto it), never scanned from the sky, so a column under
    // an overhang is not mistaken for the overhang's top. look: the middle of the opening. False when no spot is in
    // air (the caller skips the site).
    public const float MaxOutside = 40f;
    public static bool FindMouthStand(DensityField f, CaveMouth m, out Vector3 pos, out Vector3 look)
    {
        look = m.face;
        pos = default;
        Vector3 outward = new Vector3(m.outward.x, 0f, m.outward.z);
        if (outward.sqrMagnitude < 1e-6f) return false;
        outward.Normalize();
        for (float o = m.radius + 3f; o <= MaxOutside; o += 2f)
        {
            Vector3 c = m.face + outward * o;
            if (!GroundNear(f, c.x, c.z, m.floorAlt, 20f, out float g)) continue;
            var p = new Vector3(c.x, g + StandClearance, c.z);
            if (IsStandable(f, p)) { pos = p; return true; }
        }
        return false;
    }

    // The carved ground on the vertical through (x, z) nearest altitude y0: up out of rock or down onto it, at most
    // `span` m, bisected.
    static bool GroundNear(DensityField f, float x, float z, float y0, float span, out float y)
    {
        y = y0;
        bool solid = f.Sample(new Vector3(x, y0, z)) > 0f;
        float a = y0, b = y0;
        for (float d = 0.5f; d <= span; d += 0.5f)
        {
            b = solid ? y0 + d : y0 - d;
            if ((f.Sample(new Vector3(x, b, z)) > 0f) != solid) break;
            a = b;
            if (d + 0.5f > span) return false;
        }
        float lo = solid ? a : b, hi = solid ? b : a;   // lo solid, hi air
        for (int i = 0; i < 10; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (f.Sample(new Vector3(x, mid, z)) > 0f) lo = mid; else hi = mid;
        }
        y = 0.5f * (lo + hi);
        return true;
    }

    // A player centred at p (CharacterController height 2) has air at the feet, the middle and the head.
    public static bool IsStandable(DensityField f, Vector3 p) => CaveCrystalStand.IsStandable(f, p);

    // The crystals of crystal node n, for its stand: its built site's (CaveCrystals: the dug ones gone), else placed
    // now on the main thread (CaveCrystalPlacer.Place on the placement field, tens of ms: the set the site will
    // build, or a superset if some are dug out).
    List<CaveCrystal> CrystalsOf(in CaveNode n)
    {
        var list = new List<CaveCrystal>();
        if (_crystals != null && _crystals.TryGetSiteCrystals(n.cell, list)) return list;
        CaveCrystalPlacer.Place(CaveCrystals.PlacementField(_field, out _), _siteNet, n, list);
        return list;
    }

    // Makes sure a stand point is in air: as is, else up to 20 m higher, else up to 6 m sideways (and up). False if
    // nothing near is in air: the caller skips the site rather than drop the player into rock.
    public static bool MakeStandable(DensityField f, ref Vector3 pos)
    {
        if (IsStandable(f, pos)) return true;
        for (float up = 1f; up <= 20f; up += 1f)
            if (IsStandable(f, pos + Vector3.up * up)) { pos += Vector3.up * up; return true; }
        for (float r = 2f; r <= 6f; r += 2f)
            for (int k = 0; k < 8; k++)
            {
                float ang = k * 0.785398f;
                Vector3 side = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * r;
                for (float up = 0f; up <= 10f; up += 1f)
                {
                    Vector3 q = pos + side + Vector3.up * up;
                    if (IsStandable(f, q)) { pos = q; return true; }
                }
            }
        return false;
    }

    // The world the manager streams, as the caves' ground (its uncarved density): the same instance the world's own
    // carve passes, so the lab gets the same cached network and its cliff mouths. Null if it is not a biome world.
    static ICaveGround WorldGround()
    {
        var m = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
        return m != null && m.worldConfig != null ? m.worldConfig.EffectiveDensity as BiomeDensityField : null;
    }

    static void SetPitch(float degrees)
    {
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl != null) ctrl.SetPitch(degrees);
    }

    string Describe(CaveSiteKind kind, int idx, int count, CaveSite site, Vector3 pos, bool mouth)
    {
        string depth = mouth ? "on the surface" : SurfaceAt(_field, pos.x, pos.z, out float sy) ? $"{Mathf.Max(0f, sy - pos.y):F0} m below the surface" : "surface not found";
        string size = site.node.cavern
            ? $"{2f * site.node.radii.x:F0} x {2f * site.node.radii.z:F0} m, {2f * site.node.radii.y:F0} m high"
            : "tunnel junction";
        if (kind == CaveSiteKind.Crystal)
            size = $"Crystal cave, {site.distance:F0} m from the lab centre, {CrystalCountToken} quartz crystals";
        else if (site.cavernicHall)
            size = $"Cavernic hall (under the fault rift, Leon Denise's cave): {2f * site.greatCavern.cavernicHalf.x:F0} x {2f * site.greatCavern.cavernicHalf.z:F0} m, {site.greatCavern.cavernicHalf.y:F0} m over its water, {site.greatCavern.floorAlt - site.greatCavern.cavernicOrigin.y:F0} m under the ledge";
        else if (site.great && site.greatCavern.style == 3)
            size = $"Terrace cavern: {site.greatCavern.Width:F0} m long, {site.greatCavern.ceilingAlt - site.greatCavern.floorAlt:F0} m down a walkable slope with gour pools to the island lake ({site.greatCavern.LakeArea:F0} m2); {site.distance:F0} m from the lab centre";
        else if (site.great)
            size = $"{(site.greatCavern.style == 1 ? $"Fault rift (chasm {site.greatCavern.chasmDepth:F0} m under the ledge)" : site.greatCavern.style == 0 ? "Great cavern (low hall)" : "Great cavern")}: {site.greatCavern.Width:F0} x {site.greatCavern.Depth:F0} m, {site.greatCavern.Height:F0} m high" + (site.greatCavern.LakeArea > 0f ? $", lake {site.greatCavern.LakeArea:F0} m2" : "");
        else if (mouth && site.mouth.grotto)
            size = $"Grotto: {site.mouth.width:F0} m wide, {site.mouth.height:F0} m high, cavern {2f * Mathf.Max(site.mouth.cavernRadii.x, site.mouth.cavernRadii.z):F0} m";
        else if (mouth)
            size = $"mouth {2f * site.mouth.radius:F0} m wide at the foot of a {site.mouth.cliffHeight:F0} m cliff, {site.mouth.segments} bends down to the node {site.mouth.floorAlt - site.node.floorAlt:F0} m below";
        if (kind == CaveSiteKind.Waterfall)
            size = $"Waterfall: {site.fall.top.y - site.fall.bottom.y:F0} m drop, {site.fall.width:F1} m wide" + (site.fall.poolRadius > 0f ? $", plunge pool r {site.fall.poolRadius:F1} m" : ", into a lake");
        string extra = mouth ? ", facing the mouth" : kind == CaveSiteKind.Skylight ? ", look up" : kind == CaveSiteKind.Lake ? ", lake on the floor" : "";
        _crystalCell = kind == CaveSiteKind.Crystal ? site.node.cell : (Vector3Int?)null;
        return $"{kind} {idx + 1}/{count} - {depth}, {size}{extra}\n" +
               $"[{cavernKey} cavern, {entranceKey} entrance, {skylightKey} skylight, {lakeKey} lake, {waterfallKey} waterfall, {crystalKey} crystal cave, " +
               $"Shift = previous, {surfaceKey} surface]";
    }

    void FlyToSurface()
    {
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl == null) return;
        Vector3 p = ctrl.transform.position;
        if (!SurfaceAt(_field, p.x, p.z, out float y)) { Debug.Log("[CaveLab] No surface above this point."); return; }
        PlacePlayer(new Vector3(p.x, y + StandClearance, p.z), default, false);
        _label = $"Surface above - {y:F0} m altitude   [{cavernKey} back to the caverns]";
    }

    // Teleports the player to pos, facing `lookAt` horizontally (keeps its heading when faceTarget is false).
    void PlacePlayer(Vector3 pos, Vector3 lookAt, bool faceTarget = true)
    {
        var ctrl = FindFirstObjectByType<SimplePlayerController>();
        if (ctrl == null) return;
        var t = ctrl.transform;
        Vector3 look = lookAt - pos; look.y = 0f;
        Quaternion rot = faceTarget && look.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(look.normalized, Vector3.up) : Quaternion.Euler(0f, t.eulerAngles.y, 0f);

        var cc = t.GetComponent<CharacterController>();
        if (cc != null) cc.enabled = false;   // a CharacterController ignores direct transform writes while enabled
        t.SetPositionAndRotation(pos, rot);
        var aligner = t.GetComponent<GravityAligner>();
        if (aligner != null) aligner.ResetOrientation();
        // round 6 (seen in Play at the rift): the colliders under a stand far from the last one can take over 30 s
        // to stream in; the player used to drop through where they would be (into the rift's ledge) and then be
        // snapped to the surface. Now it is pinned at the stand, controller off, until a collider is under it.
        _pinned = ctrl; _pinPos = pos; _pinRot = rot; _pinSince = Time.time;
    }

    SimplePlayerController _pinned;
    Vector3 _pinPos;
    Quaternion _pinRot;
    float _pinSince;
    const float kPinTimeout = 240f;

    // Pins the placed player until ground streams in under its feet (or the timeout: then it is let go anyway).
    void HoldPinned()
    {
        if (_pinned == null) return;
        var t = _pinned.transform;
        var cc = t.GetComponent<CharacterController>();
        float feet = cc != null ? 0.5f * cc.height - cc.center.y : 1f;
        bool ground = false;
        foreach (var h in Physics.RaycastAll(_pinPos + Vector3.up * 0.5f, Vector3.down, feet + 3f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider.transform != t && !h.collider.transform.IsChildOf(t)) { ground = true; break; }
        if (!ground && Time.time - _pinSince < kPinTimeout)
        {
            if (cc != null) cc.enabled = false;
            t.SetPositionAndRotation(_pinPos, t.rotation);
            return;
        }
        if (cc != null) cc.enabled = true;
        _pinned = null;
    }

    void AddHeadlamp(SimplePlayerController ctrl)
    {
        Transform parent = ctrl.cameraTransform != null ? ctrl.cameraTransform : ctrl.transform;
        if (parent.Find("CaveLab Headlamp") != null) return;
        var go = new GameObject("CaveLab Headlamp");
        go.transform.SetParent(parent, false);
        var l = go.AddComponent<Light>();
        l.type = LightType.Point;
        l.range = headlampRange;
        l.intensity = headlampIntensity;
        l.color = new Color(1f, 0.92f, 0.78f);
        l.shadows = LightShadows.None;
        _lamp = go;
    }

    // Y/U: brightness ramps geometrically while held; range follows so a brighter lamp also reaches further
    // (point-light falloff ~ 1/d^2, so range ~ sqrt(intensity)). Turning it up switches a hidden lamp on.
    void AdjustLantern(int dir)
    {
        var l = _lamp.GetComponent<Light>();
        if (l == null) return;
        if (!_lamp.activeSelf) { if (dir < 0) return; _lamp.SetActive(true); }
        float k = Mathf.Pow(Mathf.Max(1.01f, lanternRampPerSecond), dir * Time.unscaledDeltaTime);
        l.intensity = Mathf.Clamp(l.intensity * k, lanternMinIntensity, lanternMaxIntensity);
        l.range = headlampRange * Mathf.Sqrt(l.intensity / Mathf.Max(0.01f, headlampIntensity));
        _lanternHudUntil = Time.unscaledTime + 1.5f;
    }

    float _lanternHudUntil;

    readonly List<int> _lakeIds = new List<int>();

    // Task 7C, water rounds: water in the listed great caverns' lakes and lake caverns, flooded in 3D on the carved
    // density (WaterCaveLakes: the outline follows the rock, the level is the design level floorAlt - 0.4 unless
    // the basin spills lower). Pours run on worker threads, nearest the camera first and only within the queue's
    // start range (lazily as you approach); results are registered under a 2 ms budget per frame. A lake whose
    // pour fails gets the old ellipse and an error in the log (it should not happen). Ceiling drips come from WaterFieldCaveDrips (field water only).
    void RegisterLakes(CaveNetwork net)
    {
        _net = net;
        if (gemsLake) { StartGemsLake(); return; }
        if (useWaterField) { StartWaterField(new Vector3(searchCentre.x, caves.shellAlt, searchCentre.y)); return; }
        if (caveLake == null) return;
        StartCoroutine(PourLakes(net));
        // the cave streams and waterfalls' water (their channels are carved by the network)
        var go = new GameObject("Cave streams");
        go.transform.SetParent(transform, false);
        go.AddComponent<WaterRivers>();
        _caveStreams = go.AddComponent<WaterCaveStreams>();
        _caveStreams.preset = caveLake;
        _caveStreams.Begin(net, FieldNow(), new Vector3(searchCentre.x, 0f, searchCentre.y), searchRadius);
        // feedback C9: a terrace cavern listed beyond the lab's radius gets its own streams (its flows and falls)
        foreach (var site in _sites[(int)CaveSiteKind.Cavern])
        {
            if (!site.great || site.greatCavern.style != 3 || site.distance <= searchRadius) continue;
            var tgo = new GameObject("Cave streams (terrace)");
            tgo.transform.SetParent(transform, false);
            tgo.AddComponent<WaterRivers>();
            var ts = tgo.AddComponent<WaterCaveStreams>();
            ts.preset = caveLake;
            var g = site.greatCavern;
            ts.Begin(net, FieldNow(), new Vector3(g.centre.x, 0f, g.centre.z), Mathf.Max(g.radii.x, g.radii.z) + 60f);
        }
    }

    WaterCaveStreams _caveStreams;
    int _streamIndex = -1;

    // F11: beside the next cave stream, looking at it.
    void GoToStream()
    {
        if (useWaterField) { GoToSpring(); return; }
        if (_gems != null) { GoToGemsStream(); return; }
        if (_caveStreams == null || !_caveStreams.Ready || _caveStreams.Rivers.RiverMidpoints.Count == 0) { _label = "No cave streams (yet)."; return; }
        var pts = _caveStreams.Rivers.RiverMidpoints;
        var field = FieldNow();
        for (int tries = 0; tries < pts.Count; tries++)
        {
            _streamIndex = (_streamIndex + 1) % pts.Count;
            Vector3 p = pts[_streamIndex];
            if (new Vector2(p.x - searchCentre.x, p.z - searchCentre.y).magnitude > searchRadius) continue;   // listed passages reach out past the lab
            // stand beside the water in the passage's air (not 1.5 m to the side, which can be in the wall)
            Vector3 stand = p + Vector3.up * StandClearance;
            if (field != null && !MakeStandable(field, ref stand)) continue;
            PlacePlayer(stand, p);
            _label = $"Stream {_streamIndex + 1}/{pts.Count} at {p}";
            return;
        }
        _label = "No cave stream with a place to stand.";
    }

    // The lab's lake pours: great-cavern lakes (1 m lattice, 0.5 m layers) and lake caverns (0.5 m), with the old
    // ellipses as fallbacks. Shared with the tests.
    // A Cavernic lake seed's box half side less the 10 m margin (LakeJobs: boxSize = 2 (reach + 10)): the hall's inner
    // half-extent from the seed plus the edge it closes in over, since the water reaches up to ~22 m into that edge
    // (CavernicMath.HallAir). Without the edge FillBasin met the box inside the hall and capped the whole lake metres
    // under its level (.superpowers/sdd/water-look-fixes/lake-fill-report.md).
    internal static float CavernicLakeReach(Vector3 seed, in GreatCavern g) =>
        Mathf.Max(Mathf.Abs(seed.x - g.cavernicOrigin.x) + g.cavernicHalf.x, Mathf.Abs(seed.z - g.cavernicOrigin.z) + g.cavernicHalf.z) + g.cavernicEdge;

    public static List<(WaterCaveLakes.Request q, WaterBodyDesc fallback)> LakeJobs(CaveNetwork net, List<CaveSite>[] sites, WaterPreset preset,
                                                                                  Vector2 centre = default, float radius = 1500f)
    {
        var jobs = new List<(WaterCaveLakes.Request q, WaterBodyDesc fallback)>();
        var greats = new List<GreatCavern>();
        foreach (var site in sites[(int)CaveSiteKind.Cavern]) if (site.great && !site.cavernicHall) greats.Add(site.greatCavern);
        // terrace caverns (caves C9): every rimstone pool at its level (as the plunge pools: a fine lattice), and the
        // end hall's lake with the other great caverns (once, if the sites did not list it)
        var terraces = new List<CaveTerrace>();
        net.TerracesNear(centre, radius, terraces);
        foreach (var t in terraces)
        {
            bool listed = false;
            foreach (var g0 in greats) if ((g0.centre - t.endLake.centre).sqrMagnitude < 1f) { listed = true; break; }
            if (!listed) greats.Add(t.endLake);
            if (t.pools == null) continue;
            foreach (var p in t.pools)
            {
                jobs.Add((new WaterCaveLakes.Request
                {
                    seed = new Vector3(p.centre.x, p.level, p.centre.z), targetLevel = p.level, depthBelow = 6f,
                    boxSize = 2f * (Mathf.Max(p.radii.x, p.radii.y) + 3f), cell = 0.25f, layer = 0.25f, shoreReach = 1.5f, preset = preset, darkness = 1f,
                }, new WaterBodyDesc
                {
                    centre = new Vector3(p.centre.x, p.level, p.centre.z), up = Vector3.up, radii = p.radii, level = p.level, preset = preset, darkness = 1f,
                }));
            }
        }
        foreach (var g in greats)
        {
            if (g.lakeRadii.x <= 0f) continue;
            float rMax = Mathf.Max(g.lakeRadii.x, g.lakeRadii.y);
            jobs.Add((new WaterCaveLakes.Request
            {
                seed = LakeSeed(g), targetLevel = g.lakeLevel, depthBelow = Mathf.Max(14f, g.chasmDepth + 4f),   // the water's centre (moved toward a fall's mouth, caves C8); a terrace's: beside its island
                // (the box is centred on the seed: a seed off the water's centre - a terrace's, beside its island - needs
                // that offset more, or the lake's far side runs out of the box and reads as a leak: round 5, C10)
                boxSize = 2f * (rMax + OffCentre(g) + 15f), cell = 1f, layer = 0.5f, preset = preset, darkness = 1f, rocksPer100m2 = 0.5f,
            }, new WaterBodyDesc
            {
                centre = new Vector3(g.lakeCentre.x, g.lakeLevel, g.lakeCentre.z), up = Vector3.up, radii = g.lakeRadii,
                level = g.lakeLevel, preset = preset, darkness = 1f,
            }));
        }
        // Cavernic halls under the rifts: one lake per patch of water, all at the hall's level
        foreach (var g in greats)
        {
            if (!g.cavernic) continue;
            var seeds = new List<Vector3>();
            net.CavernicLakeSeeds(g, seeds);
            float level = g.cavernicOrigin.y;
            foreach (var s in seeds)
            {
                float reach = CavernicLakeReach(s, g);
                jobs.Add((new WaterCaveLakes.Request
                {
                    seed = s, targetLevel = level, depthBelow = 0.4f * g.cavernicScale + 2f,
                    boxSize = 2f * (reach + 10f), cell = 2f, layer = 0.5f, preset = preset, darkness = 1f,
                }, new WaterBodyDesc
                {
                    centre = new Vector3(g.cavernicOrigin.x, level, g.cavernicOrigin.z), up = Vector3.up,
                    radii = new Vector2(g.cavernicHalf.x, g.cavernicHalf.z), level = level, preset = preset, darkness = 1f,
                }));
            }
        }
        // feedback C9: a terrace cavern listed beyond the lab's radius (F5 reaches it): its pools too (the ones
        // within the radius came with the terraces above)
        foreach (var site in sites[(int)CaveSiteKind.Cavern])
        {
            if (!site.great || site.greatCavern.style != 3) continue;
            if (terraces.Exists(t0 => t0.region == site.greatCavern.region)) continue;
            var farTerraces = new List<CaveTerrace>();
            net.TerracesNear(new Vector2(site.greatCavern.centre.x, site.greatCavern.centre.z), 5f, farTerraces);
            foreach (var t in farTerraces)
                foreach (var p in t.pools)
                    jobs.Add((new WaterCaveLakes.Request
                    {
                        seed = new Vector3(p.centre.x, p.level, p.centre.z), targetLevel = p.level, depthBelow = 6f,
                        boxSize = 2f * (Mathf.Max(p.radii.x, p.radii.y) + 3f), cell = 0.25f, layer = 0.25f, shoreReach = 1.5f,
                        preset = preset, darkness = 1f,
                    }, new WaterBodyDesc
                    {
                        centre = new Vector3(p.centre.x, p.level, p.centre.z), up = Vector3.up, radii = p.radii,
                        level = p.level, preset = preset, darkness = 1f,
                    }));
        }
        foreach (var site in sites[(int)CaveSiteKind.Lake])
        {
            var n = site.node;
            float depth = net.LakeDepth(n), ly = 1.6f * depth, dy = -0.4f - 0.375f * ly;
            float r = 0.6f * 1.08f * Mathf.Min(n.radii.x, n.radii.z) * Mathf.Sqrt(Mathf.Max(0f, 1f - dy * dy / (ly * ly)));
            float level = n.floorAlt - 0.4f;
            jobs.Add((new WaterCaveLakes.Request
            {
                seed = new Vector3(n.pos.x, level, n.pos.z), targetLevel = level, depthBelow = ly + 3f,
                boxSize = 2f * (Mathf.Max(n.radii.x, n.radii.z) + 6f), cell = 0.5f, layer = 0.5f, preset = preset, darkness = 1f, rocksPer100m2 = 1.5f,
            }, new WaterBodyDesc
            {
                centre = new Vector3(n.pos.x, level, n.pos.z), up = Vector3.up, radii = new Vector2(r, r),
                level = level, preset = preset, darkness = 1f,
            }));
        }
        return jobs;
    }

    WaterCaveLakeQueue _lakeQueue;

    IEnumerator PourLakes(CaveNetwork net)
    {
        var field = FieldNow();
        var ws = WaterSystem.GetOrCreate();
        if (WaterRipples.Instance == null && FindFirstObjectByType<WaterRipples>() == null) gameObject.AddComponent<WaterRipples>();
        var jobs = LakeJobs(net, _sites, caveLake, searchCentre, searchRadius);
        if (field == null)
        {
            Debug.LogError("[CaveLab] No physics field: the cave lakes are drawn as ellipses.");
            foreach (var (_, fb) in jobs) _lakeIds.Add(ws.Register(fb));
            yield break;
        }
        _lakeQueue = new WaterCaveLakeQueue(field) { onePourPerLake = true };   // a Cavernic hall: ~25 seeds, one lake
        foreach (var (q, fb) in jobs) _lakeQueue.Add(q, fb);
        int poured = 0, failed = 0, excluded = 0;
        long ms = 0;
        while (!_lakeQueue.AllApplied)
        {
            var cam = Camera.main;
            Vector3 viewer = cam != null ? cam.transform.position : transform.position;
            _lakeQueue.Tick(viewer, job =>
            {
                var res = job.result;
                WaterBodyDesc desc = job.fallback;
                ms += res != null ? res.ms : 0;
                if (res != null && res.excluded) { excluded++; Debug.Log($"[CaveLab] No lake at {job.request.seed}: {res.why}."); return; }
                if (res != null && res.ok) { desc = res.desc; poured++; }
                else { failed++; Debug.LogError($"[CaveLab] Cave lake at {job.request.seed}: {res?.why ?? "no result"}; drawn as an ellipse."); }
                _lakeIds.Add(ws.Register(desc));
                if (res != null && res.rocks != null && _caveStreams != null && _caveStreams.Rivers != null)
                    _caveStreams.Rivers.AddRocks(res.rocks, (uint)_lakeIds.Count);
            });
            yield return null;
        }
        Debug.Log($"[CaveLab] Cave lakes: {poured} of {jobs.Count} flooded on the carved rock ({ms} ms of worker time), {excluded} with no basin to fill, {failed} ellipses.");
    }

    // ---- the water field (useWaterField) -----------------------------------------------------------------------

    CaveNetwork _net;
    WaterFieldDebugRenderer _water;
    readonly List<Vector3> _springAt = new List<Vector3>();
    int _springIndex = -1;

    public WaterField Water => _water != null ? _water.Field : null;
    public IReadOnlyList<Vector3> WaterSprings => _springAt;

    GemsCaveLake _gems; TerrainModificationSystem _gemsMods;
    void GemsDug(Bounds b, bool physical) { if (physical && _gems != null) _gems.Dug(b); }
    void StartGemsLake()
    {
        var f = FieldNow(); if (f == null) { Debug.LogError("[CaveLab] No physics field: no Gems lake."); return; }
        var lakes = new List<GemsCaveMap.Lake>(); foreach (var (q, _) in LakeJobs(_net, _sites, caveLake, searchCentre, searchRadius)) lakes.Add(new GemsCaveMap.Lake { seed = q.seed, level = q.targetLevel, deep = q.depthBelow, size = q.boxSize });
        var net = _net; var middle = new Vector3(searchCentre.x, 0f, searchCentre.y); float radius = searchRadius;
        var go = new GameObject("Gems cave lake"); go.transform.SetParent(transform, false); _gems = go.AddComponent<GemsCaveLake>(); _gems.Begin(p => f.Sample(p), lakes, (runs, pools) => GemsStreams(net, f, middle, radius, runs, pools));
        _gemsMods = MCChunkManager.Instance != null ? MCChunkManager.Instance.Modifications : null; if (_gemsMods != null) _gemsMods.RegionModified += GemsDug;
        var swims = FindFirstObjectByType<SimplePlayerController>(); if (swims != null) swims.waterOver = _gems.Over;
    }

    // The streams of the network as the Gems water wants them. On another thread.
    static void GemsStreams(CaveNetwork net, DensityField field, Vector3 middle, float radius, List<GemsCourse.Run> runs, List<GemsCourse.Pool> pools)
    {
        var streams = new List<CaveStream>(); var falls = new List<CaveFall>(); net.StreamPaths(middle, radius, streams, falls); for (int k = 0; k < streams.Count; k++) streams[k] = net.FineCourse(streams[k]); WaterCaveStreams.TrimInRock(field, streams);
        foreach (var s in streams) if (s.points != null && s.points.Length > 1 && s.surface != null && s.width != null) GemsCourse.Downhill(new GemsCourse.Run { at = s.points, surface = s.surface, width = s.width }, runs);
        foreach (var f in falls) if (f.width > 0f && f.poolRadius > 0f) pools.Add(new GemsCourse.Pool { at = new Vector3(f.pool.x, Mathf.Max(f.pool.y - 0.1f, WaterCaveStreams.OutletLevel(streams, f)), f.pool.z), radius = f.poolRadius });
    }
    void GoToGemsStream()
    {
        var runs = _gems.Streams; var field = FieldNow(); if (runs.Count == 0) { _label = "No cave streams (yet)."; return; }
        for (int tries = 0; tries < runs.Count; tries++)
        {
            _streamIndex = (_streamIndex + 1) % runs.Count; var r = runs[_streamIndex]; int k = r.at.Length / 2; Vector3 p = new Vector3(r.at[k].x, r.surface[k], r.at[k].z), stand = p + Vector3.up * StandClearance;
            if (field != null && !MakeStandable(field, ref stand)) continue; PlacePlayer(stand, p); _label = $"Stream {_streamIndex + 1}/{runs.Count} at {p}"; return;
        }
        _label = "No cave stream with a place to stand.";
    }

    void StartWaterField(Vector3 centre)
    {
        _water = WaterFieldDebugRenderer.Launch(transform, centre, waterFieldWindow, waterFieldSim, waterFieldColumns, waterFieldShader,
            debugTiles, waterSurfaceShader, waterCornersShader, fallSheets);
        _water.labControls = true;
        _water.warmUpSeconds = waterFieldWarmUp;
        AddCaveSprings();
        QueueCaveLakes();
    }

    // The lab's lake designs (the dragon cave lake and every listed cavern lake) start full: each request's seed and design
    // level go to the renderer, which floods them with WaterField.FillBasin once the window is built.
    void QueueCaveLakes()
    {
        if (_net == null || _water == null) return;
        foreach (var (q, _) in LakeJobs(_net, _sites, caveLake, searchCentre, searchRadius))
            _water.QueueLake(q.seed, q.targetLevel - 0.05f, q.boxSize * 0.5f);
    }

    // A site outside the window's inner part (64 m from its edge): the window moves there (springs re-added).
    void CoverWithWaterField(Vector3 p)
    {
        if (_water == null || _water.Field.Grid == null) return;
        var f = _water.Field;
        float half = 0.5f * f.Grid.N * f.Grid.Cell - 64f;
        Vector3 c = f.Centre;
        if (Mathf.Abs(p.x - c.x) <= half && Mathf.Abs(p.z - c.z) <= half) return;
        Debug.Log($"[CaveLab] Water field moves to {p} (was centred on {c}).");
        f.Begin(p);
        AddCaveSprings();
        QueueCaveLakes();
    }

    // Springs at the cave streams' heads (a stream's source end that no other stream ends at) and at the fall tops
    // (so a fall runs at once, whatever its stream's head does) inside the window.
    void AddCaveSprings()
    {
        _springAt.Clear();
        var f = _water.Field;
        if (_net == null || f.Grid == null) return;
        var streams = new List<CaveStream>();
        var falls = new List<CaveFall>();
        float half = 0.5f * f.Grid.N * f.Grid.Cell;
        _net.StreamPaths(f.Centre, 1.42f * half, streams, falls);
        var ends = new List<Vector3>();
        foreach (var st in streams) if (st.points != null && st.points.Length > 1) ends.Add(st.points[st.points.Length - 1]);
        var heads = new List<Vector3>();
        foreach (var st in streams)
        {
            if (st.points == null || st.points.Length < 2) continue;
            Vector3 h = st.points[0];
            bool fed = false;
            foreach (var e in ends) if ((e - h).sqrMagnitude < 4f) { fed = true; break; }
            if (!fed) heads.Add(h);
        }
        foreach (var fa in falls) if (fa.width > 0f) heads.Add(fa.top);   // terrace flows carry a default (empty) fall: no spring at the origin
        int added = 0, failed = 0;
        foreach (var h in heads)
        {
            if (Mathf.Abs(h.x - f.Centre.x) > half || Mathf.Abs(h.z - f.Centre.z) > half) continue;
            bool dup = false;
            foreach (var q in _springAt) if ((q - h).sqrMagnitude < 4f) { dup = true; break; }
            if (dup) continue;
            int id = f.AddSpring(h + Vector3.up * 0.3f, caveSpringRate);
            if (id < 0) id = f.AddSpring(h + Vector3.up * 1.2f, caveSpringRate);
            if (id >= 0) { _springAt.Add(h); added++; } else failed++;
        }
        Debug.Log($"[CaveLab] Water field: {added} springs of {caveSpringRate} m3/s at stream heads and fall tops ({failed} not placed); " +
                  $"{streams.Count} stream passages, {falls.Count} falls near {f.Centre}.");
    }

    // F11 (water field): beside the next spring, looking at it.
    void GoToSpring()
    {
        if (_springAt.Count == 0) { _label = "No water field springs."; return; }
        var field = FieldNow();
        for (int tries = 0; tries < _springAt.Count; tries++)
        {
            _springIndex = (_springIndex + 1) % _springAt.Count;
            Vector3 p = _springAt[_springIndex];
            Vector3 stand = p + Vector3.up * StandClearance;
            if (field != null && !MakeStandable(field, ref stand)) continue;
            PlacePlayer(stand, p);
            _label = $"Spring {_springIndex + 1}/{_springAt.Count} at {p}";
            return;
        }
        _label = "No water field spring with a place to stand.";
    }

    void OnDisable()
    {
        if (_gemsMods != null) _gemsMods.RegionModified -= GemsDug;
        _gemsMods = null;
        if (_gems != null) Destroy(_gems.gameObject);
        _gems = null;
        if (_water != null) Destroy(_water.gameObject);
        _water = null;
        _lakeQueue?.Cancel();
        if (WaterSystem.Instance != null) foreach (int id in _lakeIds) WaterSystem.Instance.Unregister(id);
        _lakeIds.Clear();
        if (_cg != null) { _cg.killDepth = _savedKill; _cg.maxHoldSeconds = _savedHold; }
        if (_lamp != null) Destroy(_lamp);
    }

    static DensityField FieldNow()
    {
        var m = MCChunkManager.Instance != null ? MCChunkManager.Instance : FindFirstObjectByType<MCChunkManager>();
        return m != null ? m.PhysicsField : null;
    }

    void OnGUI()
    {
        if (_label == null) return;
        string label = _label;
        if (_crystalCell.HasValue && label.Contains(CrystalCountToken))
            label = label.Replace(CrystalCountToken, _crystals != null && _crystals.TryGetSiteCount(_crystalCell.Value, out int cn) ? cn.ToString() : "building...");
        _style ??= new GUIStyle(GUI.skin.label) { fontSize = 14 };
        Color old = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.Label(new Rect(11, 9, 1400, 44), label, _style);
        GUI.color = old;
        GUI.Label(new Rect(10, 8, 1400, 44), label, _style);
        if (Time.unscaledTime < _lanternHudUntil && _lamp != null)
        {
            var l = _lamp.GetComponent<Light>();
            if (l != null) GUI.Label(new Rect(10, 52, 600, 22),
                $"Lantern: brightness {l.intensity:F1}, reach {l.range:F0} m   [Y brighter, U dimmer, F4 on/off]", _style);
        }
    }
}
