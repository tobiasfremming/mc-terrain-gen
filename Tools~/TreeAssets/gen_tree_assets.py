#!/usr/bin/env python3
"""Tree species + grammar assets (GPU trees plan 2026-12-23, Tasks 8/9) from the .lsys grammars beside this script and the
per-asset knob table below.

  python gen_tree_assets.py                       write every asset that does not exist yet (existing ones are left alone:
                                                  the user tunes these in the Inspector; never wipe edits)
  python gen_tree_assets.py --force OakTree       also rewrite the named assets (species or grammar names; repeatable,
                                                  or comma-separated)
  python gen_tree_assets.py --out DIR             write into DIR instead of Config/Shrub (scratch copies; the grammar
                                                  reference keeps the real grammar's guid)
  python gen_tree_assets.py --seeds 1,2,3 ...     override a species' variant seeds (scratch runs with --out)

Assets are exact Unity YAML (fields in the declaration order of Scripts/Shrub/ShrubSpecies.cs, only the knobs the table
sets: Unity fills the rest with the class defaults), ending with a newline. Fixed guids: md5 of
'MarchingCubes/Assets/TerrainGen/' + the asset's path (as Tools~/ShrubTextures/gen_bramble_textures.py guid_for), so a
regenerated asset keeps every scene / asset reference. m_Script guids are HazelShrub.asset's / HazelShrubGrammar.asset's.
The grammar's source is checked against its .lsys after writing (the same test as PlantGates/shrub/rt.py).
"""
import argparse, hashlib, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))
TG = os.path.normpath(os.path.join(HERE, '..', '..'))                    # Assets/TerrainGen
CONFIG = os.path.join(TG, 'Config', 'Shrub')
SPECIES_SCRIPT = '5d870be16b91315f4879489f9c8472ff'    # ShrubSpecies.cs (HazelShrub.asset m_Script)
GRAMMAR_SCRIPT = '2e27993a11194c29b3db0e6c5a2c76a0'    # LSystemGrammarAsset.cs (HazelShrubGrammar.asset m_Script)


def guid_for(rel):
    return hashlib.md5(('MarchingCubes/Assets/TerrainGen/' + rel).encode()).hexdigest()


def mask_mean(rel):
    # Task 7i fix round 1 (M1): the bark mask's mean height (B), = the shader's mip-12 mean, for the bounds pad
    from PIL import Image
    import numpy as np
    a = np.asarray(Image.open(os.path.join(TG, rel)).convert('RGB'), dtype=np.float64)[..., 2] / 255.0
    return round(float(a.mean()), 4)


def tex(rel):
    """A texture reference by the guid in its .meta (Textures/Shrub/...)."""
    meta = os.path.join(TG, rel + '.meta')
    m = re.search(r'^guid: ([0-9a-f]{32})', open(meta, encoding='utf-8').read(), re.M)
    if not m: sys.exit('no guid in ' + meta)
    return ('tex', m.group(1))


class V(tuple):            # a vector / colour literal: V(x, y[, z, w]) or V(r, g, b, a, colour=True)
    def __new__(cls, *v, colour=False):
        t = super().__new__(cls, v); t.colour = colour; return t


def C(r, g, b, a=1):
    return V(r, g, b, a, colour=True)


# ---- the knob table ------------------------------------------------------------------------------------------------
# One entry per species: its grammar (.lsys beside this script -> <grammar>.asset), the species fields and the build
# fields it sets. Values verbatim from the task briefs where they give one; the rest are the "For Tasks 8/9" presets of
# the Task 2-7 reports (.superpowers/sdd/2026-12-23-gpu-trees-oak-pine/task-*-report.md).
SPECIES = {
    'OakTree': dict(
        grammar='OakTreeGrammar', lsys='oak.lsys', grammar_iterations=20,
        species=dict(
            iterationsOverride=-1,
            variantSeeds=[13, 25, 12, 28],   # 13 shari + jin, 25 young undamaged, 12 broken limb, 28 old undamaged
            barkTileMetres=1.0,
            barkTint=C(0.86, 0.82, 0.78),
            youngBarkTint=C(0.62, 0.56, 0.46),
            barkAlbedo=tex('Textures/Shrub/Bark_Oak_Albedo.jpg'),
            barkNormal=tex('Textures/Shrub/Bark_Oak_Normal.jpg'),
            barkMask=tex('Textures/Shrub/Bark_Oak_Mask.png'),
            barkDesaturate=0.1,
            dryAlbedo=tex('Textures/Shrub/Wood_Dry_Albedo.jpg'),
            dryNormal=tex('Textures/Shrub/Wood_Dry_Normal.jpg'),
            dryMask=tex('Textures/Shrub/Wood_Dry_Mask.png'),
            dryTileMetres=0.5,
            dryTint=C(0.72, 0.70, 0.66),
            dryTintJitter=0.3,
            leafTop=C(0.17, 0.30, 0.08),
            leafUnder=C(0.34, 0.43, 0.22),
            leafAutumn=C(0.58, 0.46, 0.15),
            yellowingFraction=0.12,
            damageFraction=0.15,
            translucency=0.45,
            bladeWidthRatio=0.6,
            teethPerSide=0,                 # TreeLeaf*.mat carry the hazel's _Teeth 14; the species value overrides it
            leafShape=1,                    # ShrubLeafShape.Lobed
            lobesPerSide=4,                 # Task 7: 4 lobes at ~0.6 read oak (the brief's 5 / 0.45 read wavy)
            lobeDepth=0.6,
        ),
        build=dict(
            heightRange=V(12, 24),
            ringSidesByLevel=[32, 12, 7, 4, 3],    # 32: buttress lobes (LobeFade(2 x count, sides)) and ridges draw in full
            ringSpacingMin=0.05,
            ringSpacingRadii=0.6,
            maxRingsPerSegment=8,
            minRadius=0.002,
            lumpAmplitude=0.06,             # look round 1: 0.1 (with knots, cords and fork swells stacked at forks: taper inversion)
            lumpLength=0.9,
            ovality=0.08,
            collar=0.45,
            collarLength=2.0,
            rootFlare=0.5,
            rootSink=0.15,
            straightBelowRadius=0.01,
            smoothCentreline=True,
            volumeFlatten=0.5,
            volumeAhead=0.3,
            volumeLift=0.2,
            twigsPerVolume=V(6, 10),
            volumeTwigRadius=V(0.012, 0.004),
            maxLeaves=26000,                # Task 7c: >= leavesOverClumps (the hybrid's near leaves); was 13000
            leavesPerSquareMetre=60,
            minLeavesPerVolume=12,
            bladeLength=V(0.22, 0.32),      # Task 7l (the user: "very small leaves floating around"): 0.12-0.2 -> 0.22-0.32,
                                            # read as leaves at 10-40 m (fix round 1: a real 7-12 cm leaf left the crown bare)
            petioleLength=V(0.003, 0.008),
            leafSpread=V(40, 75),
            faceOutward=0.45,
            faceJitter=25,
            windBendByLevel=V(0.05, 0.035, 0.03, 0.25),
            windFrequencyByLevel=V(0.45, 0.6, 0.8, 1.0),
            windTurbulenceByLevel=V(0.5, 0.7, 1.0, 1.2),
            windLeafGain=1.0,
            # sections (Task 2)
            ridgeCount=V(4, 5),
            ridgeDepth=0.12,
            ridgeSharpness=0.6,
            ridgeMaxLevel=1,
            buttressCount=V(3, 4),
            buttressFlare=0.7,
            buttressHeightRadii=2.5,
            forkSwell=0.1,                  # look round 1: 0.5 bulged forks out along a limb past its own base (taper inversion)
            forkSwellLengthRadii=2.5,
            ringSidesLod1=[20, 8, 4, 3, 3],      # >= 20: ridges and buttresses survive LOD1
            ringSidesLod2=[12, 4, 3, 3, 3],      # a fluted far trunk, not round
            # gnarl (Task 3 / 3d)
            gnarlTwistTurnsPerMetre=0.2,
            gnarlTwistBark=0.8,
            gnarlTwistJitter=0.5,
            gnarlTwistVariation=0.7,         # irregular: never a regular rope / drill bit
            gnarlTwistWavelength=3.0,
            gnarlNoise=0.35,
            gnarlNoiseRadii=3.5,
            gnarlWarp=0.6,
            gnarlLowHeightFraction=0.35,
            gnarlTopFactor=0.55,
            gnarlLimbFactor=0.6,            # look round 1: 1 - the limbs' burls lifted them past their own base
            gnarlRadiusExponent=0.2,
            gnarlHollows=0.85,
            gnarlMinRadius=0.04,
            gnarlMaxLevel=2,
            knotsPerMetre=0.6,
            knotBranchBase=0.35,            # look round 1: 0.6
            knotScarsPerMetre=0.3,
            knotHeight=0.35,
            knotSunkenShare=0.5,
            sinew=0.4,                      # look round 1: 0.8 (cords under every fork thickened the limb there)
            # damage (Tasks 4, 5): occasional, per tree
            shariChance=0.2,                # occasional: ~1/3 of oaks damaged in all
            shariStrips=V(1, 1),
            shariWidth=V(0.08, 0.2),
            shariLength=V(1.0, 3.0),
            shariMaxLevel=1,
            shariMinRadius=0.08,
            shariDepth=0.05,
            callusLift=0.12,
            callusWidth=0.35,
            shariRagged=0.55,
            shariRaggedLength=0.18,
            brokenChance=0.12,
            brokenPerTree=V(1, 1),
            brokenMinRadius=0.05,
            brokenMaxLevel=2,
            brokenKeep=V(0.2, 0.6),
            breakJag=0.9,
            jinChance=0.08,
            jinPerTree=V(1, 1),
            jinMinRadius=0.03,
            jinKeep=V(0.5, 0.9),
            jinVein=3,
            # joint fillets (Task 3e): forks grown together, not tubes stuck into tubes
            jointFillet=True,
            jointBlend=0.8,
            # clump cards (Task 7b, research 2026-12-23-foliage-clumps §4.1): leaf-cluster cards on the pad hulls make
            # the crown full; ~5k loose leaves stay over them for the near edge
            clumpCards=True,
            clumpCardSize=V(0.7, 1.1),
            clumpCoverage=1.9,              # Task 7c (the user: "a bit more coverage"): 1.6 -> 1.9 on the merged crown
            clumpCardFill=0.38,             # gen_cluster_atlas.py: Cluster_Oak.png alpha >= 0.5 share of a card
            clumpUnderside=0.5,
            leavesOverClumps=10000,         # Task 7l: 24000 -> 10000 with the bigger blades (leaf vertices not up); Task 7c hybrid:
                                            # many real leaves near (thinned 15-50 m), the cards beyond
            maxClumpCards=3000,             # the big crowns get bigger cards (x1.5 a side), then a thinner cover
            # Task 7c (design §3 option B): one merged irregular crown - pads x 0.8 + a blob per twig end, x noise; the
            # cards and the loose leaves on its surface, lit by its blurred normal
            crownField=True,
            crownTwigBlob=V(0.55, 1.15),
            crownNoise=0.75,
            crownLeafBand=V(-0.25, 0.1),
            crownLeafReach=True,            # Task 7l (controller ruling): loose leaves pulled in to petiole + blade of their twig
            # Task 7h (SpeedTree's methods; the user: "the circular fans look bad"): leafy-twig cards along the real
            # pad twigs instead of the crown's round cards (the frond placement and geometry, the near rows cut to the
            # spray's outline; Twig_Oak.png), the crown's loose leaves kept; crown normals from each pad's crown lobe
            twigCards=True,
            twigOutward=0.7,                # look round: 0.35 -> 0.7: sprays radiate out of the pad every way (a ball, not a sheet)
            twigHideBark=True,
            twigLodPixelScale=1.8,          # the big sprays take the mid mesh beyond ~25 m (cost <= +25 % at 50 m)              # controller look round: no bare twig web past the sprays (they carry their twig)
            frondLength=V(0.8, 1.1),        # look rounds: 0.55-0.75 -> 0.7-0.95 -> 0.8-1.1 (each lobe a filled mass)
            frondCoverage=2.6,              # look rounds: 1.3 -> 1.7 -> 2.6 (the user: "a bit more coverage", merged volumes)
            frondFill=0.30,                 # gen_twig_atlas.py: Twig_Oak.png alpha >= 0.5 share of a cell
            frondDroop=0.08,                # sprays arch and hang a little at the tip
            frondYoungDroop=0.04,
            frondYoungShare=0.25,
            frondFold=0.1,
            frondFan=V(15, 40),             # alternate sprays fan wider than the tidy pine tiers
            frondRoll=80,                   # oak sprays are never one plane (look round: 35 -> 80, faces all round the spine)
            frondLevel=0.0,
            maxFrondCards=3200,             # controller cap (seed 28 and the other big crowns): cost <= +25 % at 50 m
            crownNormalBlend=0.75,
            crownPuffiness=0.35,
            crownNormalLocal=0.0,
            crownLobeRadius=2.5,
        ),
    ),
}
SPECIES['OakTree']['species'].update(
    clusterCard=tex('Textures/Shrub/Twig_Oak.png'),   # Task 7h: leafy-twig sprays (was Cluster_Oak.png, the round fans)
    clumpFacing=V(0.0, 0.45),               # Task 7h: twig cards keep their direction near; toward the eye far out (fill)
    clumpUnderAo=0.5,
    clumpCrownBlend=0.35,
    snowBends=0.55,                         # Task 7k: ShrubSnowDroop bends (= the weather session's PlantSnow.Oak)
    snowHolds=24.0,                         # Task 7k fix 1: kg/m2 the crown holds (caps the global _TreeSnow)
)

# Task 7i (SpeedTree's wood methods; the user 2026-12-24: "go with all of these"): joint bark blend, close-up bark
# displacement, pruned knots / healed scars / burls, geometry forces into the crown's lobes, adaptive rings. Collision
# (collisionAvoid) stays opt-in. OakTreeCalm copies these below.
SPECIES['OakTree']['build'].update(
    jointBarkBand=1.8,              # the trunk's bark flows ~2 fillet radii up each limb's collar (Task 3e: 0.5)
    prunedKnotChance=0.6,
    prunedKnotSize=V(0.6, 1.1),
    prunedKnotHeight=0.35,
    prunedKnotHealed=0.55,          # oak: most old branch sites healed over (rolled lips), the rest open dry knots
    prunedBurlShare=0.12,
    prunedBurlSize=2.5,
    prunedBurlHeight=0.22,
    prunedKnotMaxLevel=1,
    forceAttract=0.6,
    forceLobeScale=1.2,
    forceMaxTurnDeg=12,
    ringOptimizeAngle=8,
    ringOptimizeTolerance=0.03,
    ringOptimizeMaxGapRadii=2.0,
)
SPECIES['OakTree']['species'].update(
    barkHeightMean=mask_mean('Textures/Shrub/Bark_Oak_Mask.png'),
    barkDisplace=0.15,              # silhouette lumps ~+-1.5 cm (the ring-spacing mip keeps the big plates; look rounds 0.03 -> 0.06 -> 0.15)
    barkDisplaceFade=V(3, 8),
    barkParallax=0.05,              # controller look: "ridges and furrows really stick out" - 5 cm deep oak furrows (POM, shading only)
    barkParallaxFade=V(2, 5),
    barkParallaxSteps=12,
    barkParallaxShadow=0.85,
    barkDisplaceMinRadius=0.06,
    jointBarkHeight=1.0,            # the parent's plates decide the edge (Task 3e 0.6)
    jointBarkSoftness=0.15,
)

# OakTreeCalm (look round 1): "some oaks that don't look as deformed" - the same grammar and limb character (crooked,
# lumpy, kinked: not smooth cones), a straighter bole and milder kinks (defines), little twist, mild gnarl, rare damage.
_calm = dict(SPECIES['OakTree'], species=dict(SPECIES['OakTree']['species']), build=dict(SPECIES['OakTree']['build']))
_calm.update(grammar='OakTreeCalmGrammar', defines=dict(KT=3, LN0=0, LN1=4, KP=8, KY=12, BD0=12, BD1=24))
_calm["species"]["variantSeeds"] = [1, 2, 3, 4]    # = the committed asset (it had drifted from [6, 1]; Task 7c keeps the asset's)
_calm['build'].update(
    gnarlTwistTurnsPerMetre=0.03, gnarlTwistVariation=0.3, gnarlNoise=0.15, gnarlHollows=0.5, gnarlWarp=0.4,
    knotsPerMetre=0.3, knotScarsPerMetre=0.15, sinew=0.4, ridgeDepth=0.08, buttressFlare=0.45,
    shariChance=0.05, brokenChance=0.05, jinChance=0.03)
SPECIES['OakTreeCalm'] = _calm
# Task 7j (the oak step, after PineHighCrown): cloud clumps on the merged crown - the twig cards fill its volume (a skin
# of sprays along the surface + inner sprays), each with the baked clump AO; OakTree only (OakTreeCalm keeps the 7h cards)
CLOUD = dict(cloudClumps=True, cloudShell=0.72, cloudTilt=28, cloudUnderside=0.6,
             cloudInnerDark=0.7, cloudUnderDark=0.7, cloudSunShadow=0.85, cloudRim=0.35)
SPECIES['OakTree']['build'].update(CLOUD, cloudUpBias=0.2)   # cloudInflate / cloudThickness: unused on the merged crown



# ---- the pines (Task 9): one template grammar (pine.lsys), one grammar + species asset per style ---------------------
# The template's #define block is rewritten per style from 'defines' (the only source of the constants; a name the
# template lacks is an error). Common look / build knobs below, then each style's overrides. Damage chances
# (shari / broken / jin) are the brief's per style: old styles heavily dead, the young formal upright clean.
PINE_SPECIES = dict(
    iterationsOverride=-1,
    barkTileMetres=1.2,
    barkTint=C(0.88, 0.76, 0.66),
    youngBarkTint=C(0.78, 0.52, 0.32),        # the orange upper bark of a Scots pine on limbs and shoots
    barkAlbedo=tex('Textures/Shrub/Bark_Pine_Albedo.jpg'),
    barkNormal=tex('Textures/Shrub/Bark_Pine_Normal.jpg'),
    barkMask=tex('Textures/Shrub/Bark_Pine_Mask.png'),
    barkDesaturate=0.05,
    dryAlbedo=tex('Textures/Shrub/Wood_Dry_Albedo.jpg'),
    dryNormal=tex('Textures/Shrub/Wood_Dry_Normal.jpg'),
    dryMask=tex('Textures/Shrub/Wood_Dry_Mask.png'),
    dryTileMetres=0.5,
    dryTint=C(0.80, 0.78, 0.74),
    dryTintJitter=1.0,                         # silver-grey .. orange-gold .. reddish per tree (the references)
    leafTop=C(0.11, 0.22, 0.12),               # dark blue-green needles
    leafUnder=C(0.24, 0.33, 0.22),
    leafAutumn=C(0.52, 0.42, 0.18),
    yellowingFraction=0.06,
    damageFraction=0.0,
    translucency=0.3,
    leafShape=2,                               # ShrubLeafShape.NeedleCard
    needleCard=tex('Textures/Shrub/Needle_Pine_Card.png'),
    cardAspect=0.45,
    clusterCard=tex('Textures/Shrub/Frond_Pine.png'),     # Task 7c: branch-frond cards (gen_frond_atlas.py)
    clumpFacing=V(0.0, 0.2),                   # fronds lie in their pad plane: only a little toward the eye far out
    clumpUnderAo=0.4,                          # strong underside darkening
    clumpCrownBlend=0.35,
    snowBends=0.95,                            # Task 7k: ShrubSnowDroop bends (= the weather session's PlantSnow pine)
    snowHolds=25.0,                            # Task 7k fix 1: kg/m2 the crown holds (caps the global _TreeSnow)
)

PINE_BUILD = dict(
    clumpCards=True,                           # clump cards (Task 7b, research §4.2): cards follow the flat pads
    clumpCardSize=V(0.9, 1.2),                 # our pine pads are ~3x the research's area estimate: bigger cards and
    clumpCoverage=1.5,                         # 1.5 from the cards alone (the rim needles add the rest) hold ~1-2k
    clumpCardFill=0.47,                        # gen_cluster_atlas.py: Cluster_Pine.png
    clumpUnderside=0.5,
    leavesOverClumps=1200,                     # Task 7c: the fronds carry the look; a few loose tufts for the near edge
    maxClumpCards=1500,
    # Task 7c (design §2, the user: "a bit less coverage and looks more neat", "not point upwards except if its very
    # young"): branch-frond cards along the pads' twigs, in tidy levelled tiers, level or drooping
    frondCards=True,
    frondLength=V(0.7, 0.9),
    frondCoverage=1.6,
    frondFill=0.274,                           # gen_frond_atlas.py: Frond_Pine.png alpha >= 0.5 share of a cell
    frondDroop=0.1,                            # fix round 1: grown trees hang gently (their spines never rise)
    frondYoungDroop=-0.08,
    frondYoungShare=0.25,
    frondFold=0.18,
    frondFan=V(10, 25),
    frondRoll=10,
    frondLevel=0.5,
    maxFrondCards=2400,                        # over it the fronds grow (x1.3 max): 100 m cost ~ the 7b cards + 50 %
    ringSidesByLevel=[32, 10, 6, 4, 3],        # 32: lifelines / plates; [1] >= 10 (Task 5)
    ringSpacingMin=0.2,                        # many limbs: thin wood gets few rings (cost, Task 10)
    ringSpacingRadii=0.6,
    maxRingsPerSegment=5,
    minRadius=0.002,
    lumpAmplitude=0.08,
    lumpLength=1.2,
    ovality=0.06,
    collar=0.4,
    collarLength=2.0,
    rootFlare=0.45,
    rootSink=0.15,
    straightBelowRadius=0.01,
    smoothCentreline=True,
    volumeMinHeight=0.8,                       # safety net: no pad sits on the ground (a low drooping limb keeps its wood)
    volumeFlatten=0.4,                         # flat pads
    volumeAhead=0.3,
    volumeLift=0.15,
    twigsPerVolume=V(5, 8),                    # fewer, bigger, denser pads (fix round 1): more twigs to carry the cards
    volumeTwigRadius=V(0.01, 0.003),
    maxLeaves=12000,
    leavesPerSquareMetre=75,                   # dense pads; maxLeaves still caps the formal
    minLeavesPerVolume=14,
    bladeLength=V(0.14, 0.22),                 # the card length (CardFitsCull at aspect 0.45: reach 0.2255 <= 0.24)
    petioleLength=V(0.003, 0.008),             # drawn but unused (cards start on the twig)
    leafSpread=V(25, 55),                      # card angle off the twig: tufts fan forward and up
    faceOutward=0.7,                           # pads not coplanar (Task 7)
    faceJitter=40,
    windBendByLevel=V(0.05, 0.035, 0.03, 0.25),
    windFrequencyByLevel=V(0.45, 0.6, 0.8, 1.0),
    windTurbulenceByLevel=V(0.5, 0.7, 1.0, 1.2),
    windLeafGain=1.0,
    # Task 7h: crown normals from the crown's centre; the foliage (not the trunk and limbs: the user liked their sway)
    # follows its twigs' own wind turn and flutters 35 % less
    crownNormalBlend=0.6,
    crownPuffiness=0.25,
    foliageWindCalm=0.35,
    # sections: pine bark plates = many shallow sharp ridges on the trunk
    ridgeCount=V(6, 8),
    ridgeDepth=0.05,
    ridgeSharpness=0.8,
    ridgeMaxLevel=0,
    buttressCount=V(3, 5),
    buttressFlare=0.25,
    buttressHeightRadii=2.0,
    forkSwell=0.1,                             # look round 1: a subtle whorl collar (0.4 + summed laterals read as a lump)
    forkSwellLengthRadii=2.5,
    ringSidesLod1=[20, 8, 4, 3, 3],            # >= 20 with ridges (Task 8 review)
    ringSidesLod2=[12, 4, 3, 3, 3],
    # gnarl (per style below: twist / noise)
    gnarlTwistBark=0.8,
    gnarlTwistJitter=0.5,
    gnarlTwistVariation=0.7,
    gnarlTwistWavelength=3.0,
    gnarlNoiseRadii=3.0,
    gnarlWarp=0.6,
    gnarlLowHeightFraction=0.4,
    gnarlTopFactor=0.5,
    gnarlLimbFactor=1,
    gnarlRadiusExponent=0.2,
    gnarlHollows=0.85,
    gnarlMinRadius=0.04,
    gnarlMaxLevel=2,
    knotsPerMetre=0.4,
    knotBranchBase=0.3,                        # whorl swellings (look round 1: 0.5 -> 0.3, subtle collars)
    knotScarsPerMetre=0.2,
    knotHeight=0.3,
    knotSunkenShare=0.5,
    sinew=0.5,
    # damage (chances per style)
    shariStrips=V(1, 1),
    shariWidth=V(0.1, 0.25),
    shariLength=V(2.0, 5.0),
    shariMaxLevel=1,
    shariMinRadius=0.06,
    shariDepth=0.05,
    callusLift=0.12,
    callusWidth=0.35,
    shariRagged=0.55,
    shariRaggedLength=0.18,
    brokenPerTree=V(1, 2),
    brokenMinRadius=0.04,
    brokenMaxLevel=2,
    brokenKeep=V(0.2, 0.6),
    breakJag=0.9,
    jinPerTree=V(1, 2),
    jinMinRadius=0.03,
    jinKeep=V(0.3, 0.7),
    jinVein=4,
    deadApexKeep=V(0.75, 0.9),
    # joint fillets (Task 3e): every style
    jointFillet=True,
    jointBlend=0.8,
)


# Task 7i (pines: items 1, 2, 4, 5; the forces are an oak crown method): joint bark blend, bark displacement, pruned
# knots (the clean bole of the high-crown pine, gaps between whorls), adaptive rings
PINE_BUILD.update(
    jointBarkBand=1.5,
    prunedKnotChance=0.7,
    prunedKnotSize=V(0.6, 1.0),
    prunedKnotHeight=0.4,
    prunedKnotHealed=0.4,           # pines keep more open, resinous dead-branch knots
    prunedBurlShare=0.05,
    prunedBurlSize=2.0,
    prunedBurlHeight=0.18,
    prunedKnotMaxLevel=1,
    ringOptimizeAngle=8,
    ringOptimizeTolerance=0.03,
    ringOptimizeMaxGapRadii=2.0,
)
PINE_SPECIES.update(
    barkHeightMean=mask_mean('Textures/Shrub/Bark_Pine_Mask.png'),
    barkDisplace=0.12,              # plated pine bark (ring-spacing mip: the big plates only), ~+-1.2 cm
    barkDisplaceFade=V(3, 8),
    barkParallax=0.035,             # pine plates: shallower, flaky furrows
    barkParallaxFade=V(2, 5),
    barkParallaxSteps=12,
    barkParallaxShadow=0.75,
    barkDisplaceMinRadius=0.06,
    jointBarkHeight=1.0,
    jointBarkSoftness=0.15,
)


def pine(style, defines, seeds, species=None, build=None):
    sp = dict(PINE_SPECIES); sp['variantSeeds'] = seeds; sp.update(species or {})
    b = dict(PINE_BUILD); b.update(build or {})
    return 'Pine' + style, dict(grammar='Pine%sGrammar' % style, lsys='pine.lsys', grammar_iterations=20, defines=defines,
                                species=sp, build=b)


# Twist headroom: the harness's LOD1 turn per ring / half lobe period is 0.94 on windswept (0.16) and literati (0.24) -
# ALIAS above 1, so neither twist can be raised without more rings. Formal 0.02, informal / slanting 0.1 have room.
for _name, _entry in (
    # FormalUpright: dead straight tapering trunk, regular whorls (4-6, golden-angle phase), limbs shortening to the
    # apex and drooping a little with upturned tips, a full cone of pads, a pointed leader. Clean young wood.
    pine('FormalUpright',
         dict(R0=1, AGE0=0, AGE1=1, S0=0.8, S1=0.7, HT=19, TN0=16, TN1=19, TW=0.85, TT=0.915, TK=0, TUP=0, CB=0.38, WE=2,
              WMIN=3, WMAX=5, AZC=0, AZS=360, AZH=2, STUB=0.5, BW=0.55, BL=0.26, BLT=0.05, CONE=1.1, LA0=104, LA1=78,
              BK=5, BBD=10, SAG=9, UPT=22, LP=0.28, PR=1.3, APX=0, APD=0, BAL=0, AZB=180, LTP=0.86, LSEG=1.2,
              IL0=0.75, IL1=1.3, WSK=0.06, LONE=0.12, AZJ=0.45, WSP=0.2, SV0=0.75),
         [9, 14],
         build=dict(heightRange=V(14, 28), rootFlare=0.7, buttressFlare=0.4, gnarlTwistTurnsPerMetre=0.02, gnarlNoise=0.03, shariChance=0.1,
                    shariWidth=V(0.08, 0.15), shariLength=V(1.0, 3.0), brokenChance=0.15, brokenPerTree=V(1, 1),
                    jinChance=0.1, jinPerTree=V(1, 1), jinKeep=V(0.5, 0.9))),
    # InformalUpright: an S-curved trunk (two bends, the apex back over the base: trunk spline), tiers of 2-4 limbs every
    # other node, aimed at the outside of each curve (AZH), medium gnarl.
    pine('InformalUpright',
         dict(R0=0, AGE0=0, AGE1=1, S0=0.7, S1=0.7, HT=15, TN0=16, TN1=19, TW=0.55, TT=0.92, TK=1.5, TUP=0, CB=0.35, WE=2,
              WMIN=2, WMAX=5, AZC=-90, AZS=240, AZH=0.55, STUB=0.55, BW=0.45, BL=0.32, BLT=0.08, CONE=0.9, LA0=90, LA1=65,
              BK=14, BBD=30, SAG=5, UPT=12, LP=0.3, PR=1.3, APX=0, APD=0, BAL=0, AZB=180,
              IL0=0.55, IL1=1.5, WSK=0.15, LONE=0.25, AZJ=0.8, WSP=0.35, SV0=0.5),
         [13, 15],
         build=dict(heightRange=V(10, 22), trunkCurveX=[0, 0.065, 0.13, 0.1, 0, -0.055, -0.03, 0], trunkCurveJitter=0.3,
                    gnarlTwistTurnsPerMetre=0.1, gnarlNoise=0.15, shariChance=0.3, brokenChance=0.2, jinChance=0.2,
                    deadApexChance=0.1)),
    # Slanting: a straight-ish trunk leaning 15-30 deg (+X in object space: lean + a mild curve), the long low balance limb
    # on the opposite side, tiers every other node.
    pine('Slanting',
         dict(R0=0, AGE0=0, AGE1=1, S0=0.7, S1=0.7, HT=16, TN0=16, TN1=19, TW=0.55, TT=0.92, TK=1.5, TUP=0, CB=0.35, WE=2,
              WMIN=2, WMAX=5, AZC=90, AZS=300, AZH=2, STUB=0.55, BW=0.45, BL=0.3, BLT=0.08, CONE=0.9, LA0=90, LA1=65,
              BK=14, BBD=30, SAG=5, UPT=12, LP=0.3, PR=1.3, APX=0, APD=0, BAL=1, AZB=90,
              IL0=0.55, IL1=1.5, WSK=0.15, LONE=0.25, AZJ=0.8, WSP=0.35, SV0=0.5),
         [4, 12],                      # look round 1: 12 misses the LOD fillet bound, 10 the fillet cost bound
         build=dict(heightRange=V(10, 22), trunkLeanDeg=20, trunkCurveX=[0, 0.02, 0.05, 0.07, 0.08], trunkCurveJitter=0.15,
                    gnarlTwistTurnsPerMetre=0.1, gnarlNoise=0.15, shariChance=0.3, brokenChance=0.2, jinChance=0.25,
                    deadApexChance=0.15)),
    # Windswept: a stocky trunk leaning 25-40 deg downwind (+X), every limb on the lee half (AZS 200) and swept further by
    # windBias (ShrubSpline), a bent-over flat top, high gnarl, split strands, heavy deadwood.
    pine('Windswept',
         dict(R0=0, AGE0=0.3, AGE1=1, S0=0.7, S1=0.6, HT=15, TN0=16, TN1=19, TW=0.75, TT=0.92, TK=3, TUP=0, CB=0.45, WE=2,
              WMIN=2, WMAX=5, AZC=-90, AZS=200, AZH=2, STUB=0.6, BW=0.42, BL=0.32, BLT=0.12, CONE=0.6, LA0=90, LA1=70,
              BK=16, BBD=35, SAG=5, UPT=8, LP=0.3, PR=1.3, APX=30, APD=-90, BAL=0, AZB=180,
              IL0=0.55, IL1=1.5, WSK=0.15, LONE=0.25, AZJ=0.8, WSP=0.35, SV0=0.5),
         [15, 8],
         build=dict(heightRange=V(10, 22), trunkLeanDeg=16, trunkCurveX=[0, 0.01, 0.03, 0.07, 0.12, 0.18, 0.25], trunkCurveJitter=0.1,
                    windBias=0.9, windDirDeg=0,
                    gnarlTwistTurnsPerMetre=0.16, gnarlNoise=0.3, sinew=0.8, knotsPerMetre=0.6,
                    maxRingsPerSegment=7,   # look round 1: internodes up to 1.5x long; 5 left the LOD1 twist cap aliasing
                    splitDepth=0.45, splitStrands=3, splitStart=0.05, splitEnd=0.4, splitStrandVariation=0.7,
                    buttressFlare=0.35,
                    shariChance=0.6, shariStrips=V(1, 2), shariWidth=V(0.25, 0.5), shariLength=V(3.0, 8.0),
                    brokenChance=0.3, jinChance=0.4, jinPerTree=V(2, 3), jinKeep=V(0.25, 0.6), deadApexChance=0.35)),
    # Literati: a tall thin crooked trunk (long gentle curve, late kink), bare below ~70 %, 2-4 pads near the top, a
    # bent-over top often dead, lifelines spiralling up a mostly bare trunk.
    pine('Literati',
         dict(R0=1, AGE0=0.4, AGE1=1, S0=0.75, S1=0.6, HT=14, TN0=16, TN1=19, TW=0.4, TT=0.94, TK=5, TUP=3, CB=0.8, WE=2,
              WMIN=2, WMAX=3, AZC=0, AZS=360, AZH=2, STUB=0.4, BW=0.5, BL=0.24, BLT=0.12, CONE=0.5, LA0=78, LA1=65,
              BK=18, BBD=40, SAG=3, UPT=10, LP=0.2, PR=1.4, APX=45, APD=0, BAL=0, AZB=180,
              IL0=0.6, IL1=1.5, WSK=0.1, LONE=0.1, AZJ=0.7, WSP=0.3, SV0=0.7),
         [13, 7],
         build=dict(heightRange=V(10, 20), trunkCurveX=[0, 0.05, 0.11, 0.16, 0.19, 0.2, 0.15],
                    trunkCurveZ=[0, 0, 0, 0.01, 0.03, 0.05, 0.12], trunkCurveJitter=0.6,
                    gnarlTwistTurnsPerMetre=0.24, gnarlNoise=0.35, sinew=0.8, knotsPerMetre=0.6,
                    maxRingsPerSegment=7,   # look round 1: internodes up to 1.5x long; 5 left the LOD1 twist cap aliasing
                    shariChance=0.8, shariLifelines=3, lifelineWidth=V(0.15, 0.25), shariLength=V(3.0, 7.0),
                    brokenChance=0.25, jinChance=0.5, jinPerTree=V(1, 2), jinKeep=V(0.3, 0.7), deadApexChance=0.3,
                    deadApexKeep=V(0.92, 0.98))),
    # Ancient (look round 1, the user: "a way thicker variant of the pine that is very twisted and has dead parts"): a
    # massive stocky bole (diameter : height ~1:3-1:4, a strong root flare and buttresses), split into separated strands
    # that twist hard and irregularly (the olive-style twist; on that girth the helix is steep), mostly dead - shari with
    # living lifelines spiralling up the strands, jins, broken limbs, a dead top - and a living crown of dense pads on
    # long spreading limbs. Short and wide, lots of size variation (age 0.4..1).
    pine('Ancient',
         # fix round 1: the fork near the top (FKH 0.8) into a leader and a long dead limb (FKS internodes, FKW x the trunk);
         # a sparse crown like the juniper reference: few limbs (WMIN..WMAX, SV0 pruning, WSK skips), few side shoots
         # (LP), smaller pads (PR) - sky between the living limbs
         dict(R0=1, AGE0=0.4, AGE1=1, S0=0.6, S1=0.7, HT=8.5, TN0=12, TN1=15, TW=2.6, TT=0.87, TK=8, TUP=0.6, TKB=4, CB=0.5, WE=2,
              FRK=1, FKH=0.85, FKA=34, FKW=0.85, FKL=0.7, FKS=6,
              WMIN=2, WMAX=4, AZC=0, AZS=360, AZH=2, STUB=0, BW=0.32, BL=0.5, BLT=0.16, CONE=0.6, LA0=86, LA1=66,
              BK=16, BBD=35, SAG=4, UPT=11, LP=0.3, PR=1.15, APX=35, APD=0, BAL=0, AZB=180,
              IL0=0.55, IL1=1.5, WSK=0.2, LONE=0.1, AZJ=0.8, WSP=0.3, SV0=0.5),
         [2, 4],                       # 2: shari, broken x2, jin; 4: shari, jin x2, dead top (harness damage lines)
         build=dict(heightRange=V(8, 17), rootFlare=0.35, buttressFlare=0.3, buttressCount=V(4, 6), buttressHeightRadii=1.2,
                    gnarlTwistTurnsPerMetre=0.04, gnarlTwistVariation=0.8, gnarlTwistJitter=0.5, gnarlNoise=0.4, sinew=0.9,
                    # Task 7c (the user: "bend more randomly", the juniper reference's S-sweep): a sweep that varies per
                    # seed, an uneven coil and four random elbows; the trunk forks into a living leader and a dead snag
                    # fix round 1: a LOW, big S - out hard from near the base, back over it by the top (it reverses on
                    # every seed: no lean, the coil and the elbows smaller than the sweep)
                    trunkCurveX=[0, 0.08, 0.18, 0.12, -0.04, -0.02], trunkCurveZ=[0, 0.01, 0.03, 0.01, -0.02, -0.02],
                    trunkCurveJitter=0.3, trunkCoilTurns=0.6, trunkCoilRadius=0.05, trunkCoilVariation=0.6,
                    trunkWander=0.15, trunkLeanDeg=0, snagKeep=V(0.65, 0.85),
                    # a sparse crown: fewer, shorter fronds and few loose tufts
                    frondCoverage=1.2, maxFrondCards=900, leavesOverClumps=400,
                    knotsPerMetre=0.6, gnarlLowHeightFraction=0.5, gnarlTopFactor=0.7,
                    splitDepth=0.6, splitStrands=4, splitStart=0.04, splitEnd=0.4, splitStrandVariation=0.8,
                    shariChance=1.0, shariStrips=V(2, 3), shariWidth=V(0.3, 0.55), shariLength=V(4.0, 10.0),
                    shariLifelines=4, lifelineWidth=V(0.12, 0.2),
                    brokenChance=0.5, brokenPerTree=V(1, 2), jinChance=0.8, jinPerTree=V(1, 3), jinKeep=V(0.3, 0.7),
                    deadApexChance=0.0, deadApexKeep=V(0.8, 0.93))),   # Task 7c: the living leader carries the crown (the snag is the dead fork)
    # HighCrown (Task 7h, the user: "very few branches low, and have all its branches quite high, making a large crown"):
    # a tall Scots pine - a clean bole to ~60 % of its height (crown base CB 0.84) with a few short dead stubs, then a
    # large irregular high crown of long level-to-drooping limbs (CONE 0.35: a dome, not a cone; skipped whorls, lone
    # branches, uneven azimuths), a slightly flattened top; mature fronds level or drooping (frondYoungDroop 0).
    pine('HighCrown',
         # the user's reference (a mature Scots pine, 2026-12-24): a thick straight bole (base radius ~H/50; TW 1.05)
         # clean for ~half the height with 1-3 short dead stubs (STUB 0.12, no self-pruned stubs: SV0 1), then 4-6
         # BILLOWING CLUMPS: few limbs (a whorl every other node of 1-2, no lone branches between), each rising (LA0 58 ..
         # LA1 35) and ending in one big rounded mass - side shoots on nearly every segment (LP 0.95) into big pads (PR 2.6)
         # the fronds fill; dark gaps between the clumps. Crown base CB 0.64 so even the lowest limb's droop stays above
         # half the height; CONE 0.15 keeps the upper-middle widest. Crown normals per clump (crownLobeRadius 1.8).
         # Task 7m (traced from the photo, Tools~/TreeTrace, tuned against score.py): whorls of 1-3 limbs (WMAX 2 -> 3: more
         # shelves). Fix round 1: CB back to 0.64 - the photo's MAIN crown starts at 0.53 H (its 0.37 H tufts are one low spray)
         dict(R0=1, AGE0=0.3, AGE1=1, S0=0.8, S1=0.6, HT=22, TN0=20, TN1=23, TW=1.05, TT=0.94, TK=4, TUP=1.0, CB=0.64, WE=2,
              WMIN=1, WMAX=3, AZC=0, AZS=360, AZH=2, STUB=0.12, BW=0.45, BL=0.26, BLT=0.14, CONE=0.15, LA0=58, LA1=35,
              BK=14, BBD=30, SAG=3, UPT=12, LP=0.95, PR=2.6, APX=10, APD=0, BAL=0, AZB=180, LTP=0.88, LSEG=1.0,
              IL0=0.7, IL1=1.35, WSK=0.0, LONE=0.0, AZJ=0.9, WSP=0.3, SV0=1.0),
         [7, 8],                       # eight-seed check: the fewest, biggest clumps (44 / 38 pads), bole 52 / 50 %, W 0.48 / 0.44 H
         species=dict(iterationsOverride=60,    # the template's 52 passes cover 21 trunk internodes; 23 need 56
                      # a pine, not a broadleaf: darker, bluer needles than the other pines, little light through them
                      leafTop=C(0.05, 0.11, 0.08), leafUnder=C(0.10, 0.17, 0.13), translucency=0.15),
         build=dict(heightRange=V(16, 28), gnarlTwistTurnsPerMetre=0.05, gnarlNoise=0.12, shariChance=0.15,
                    brokenChance=0.25, jinChance=0.2, deadApexChance=0.05,
                    frondDroop=0.12, frondYoungDroop=0.0, frondYoungShare=0.15,
                    frondCoverage=2.6,              # the clumps read solid (pines 1.6)
                    maxFrondCards=4400,             # Task 7m: 4700 -> 4400 (the extra limbs' bark; 15 m stays under the oak)
                    leavesOverClumps=400,           # Task 7m: 1200 -> 400 (loose needles stood above the flat shelves)
                    # Task 7j: one shading centre per clump (1.8 -> 2.6 m) and cloud clumps: the fronds fill each clump's
                    # volume (the user: "there is none of that cloudy texture")
                    crownNormalBlend=0.8, crownPuffiness=0.3, crownLobeRadius=2.6, **CLOUD, cloudUpBias=0.35,
                    # Task 7m (the user: "too round and it doesn't read as pine"): layered, flat-bottomed, ragged masses -
                    # coordinate descent on the trace score (seeds 1-4, views 0/90; fix round 1 scorer): 0.972 -> 0.775
                    cloudInflate=0.95, cloudThickness=1.0, cloudFlatBase=0.7, cloudLayerGap=4, cloudRagged=0.5)),
):
    SPECIES[_name] = _entry



# ---- the olive (Task 13): young orchard tree .. ancient monument tree, one species; the age drawn per seed in olive.lsys
# drives size and habit, the build's ageRadius (the stem's base radius) drives the olive deformers (ShrubOlive) and how
# much of the twist / gnarl / split a young tree keeps (ageYoungGnarl). Damage only reaches thick wood (min radii), so
# young trees stay clean. Reuses the PineAncient trunk machinery (twist, split strands, coil, dry wood, snag), the oak's
# merged crown + near leaves, a lanceolate leaf and its own cluster atlas (gen_cluster_atlas.py --only olive).
SPECIES['OliveTree'] = dict(
    grammar='OliveTreeGrammar', lsys='olive.lsys', grammar_iterations=20,
    species=dict(
        iterationsOverride=-1,
        variantSeeds=[1, 6, 8, 4],             # young: one slim stem (r 0.08) .. 2 cords (6, 8) .. ancient: 5 cords (4): the twelve-seed check
        barkTileMetres=0.8,
        barkTint=C(0.62, 0.61, 0.58),          # old wood: darker grey, the oak's fissured set desaturated
        youngBarkTint=C(0.86, 0.86, 0.82),     # young wood: smooth pale grey
        barkAlbedo=tex('Textures/Shrub/Bark_Oak_Albedo.jpg'),
        barkNormal=tex('Textures/Shrub/Bark_Oak_Normal.jpg'),
        barkMask=tex('Textures/Shrub/Bark_Oak_Mask.png'),
        barkDesaturate=0.75,
        dryAlbedo=tex('Textures/Shrub/Wood_Dry_Albedo.jpg'),
        dryNormal=tex('Textures/Shrub/Wood_Dry_Normal.jpg'),
        dryMask=tex('Textures/Shrub/Wood_Dry_Mask.png'),
        dryTileMetres=0.5,
        dryTint=C(0.52, 0.47, 0.39),           # weathered grey-tan heart wood, not white (cavities, cut faces, dead strands)
        dryTintJitter=0.3,
        leafTop=C(0.27, 0.31, 0.24),           # grey-green above, lighter and greyer than the oak
        leafUnder=C(0.66, 0.70, 0.64),         # silvery below (peltate scales)
        leafAutumn=C(0.40, 0.40, 0.24),
        yellowingFraction=0.04,
        damageFraction=0.05,
        translucency=0.2,
        bladeWidthRatio=0.36,                  # x the lanceolate envelope's 0.6: width / length ~0.2 (1-1.5 x 5-8 cm)
        teethPerSide=0,
        leafShape=3,                           # ShrubLeafShape.Lanceolate
        clusterCard=tex('Textures/Shrub/Cluster_Olive.png'),
        clumpFacing=V(0.2, 0.7),
        clumpUnderAo=0.5,
        clumpCrownBlend=0.35,
        snowBends=0.3,                         # Task 7k: ShrubSnowDroop bends (= the weather session's PlantSnow olive)
        snowHolds=18.0,                        # Task 7k fix 1: kg/m2 the crown holds (caps the global _TreeSnow)
        callusDarken=0.3,                      # round 4: the lip creases read dark
        holeDarken=0.65,                       # fix round 1: knot-hole sockets and cavity floors (DarkMark) 65 % darker, whatever the bark height
        # Task 7i bark (round 4): close-up displacement + parallax on the oak's fissured set (olive bark: finer, shallower
        # furrows than the oak's 0.15 / 0.05), the joint bark blend
        barkHeightMean=mask_mean('Textures/Shrub/Bark_Oak_Mask.png'),
        barkDisplace=0.1,
        barkDisplaceFade=V(3, 8),
        barkDisplaceMinRadius=0.05,
        barkParallax=0.04,
        barkParallaxFade=V(2, 5),
        barkParallaxSteps=12,
        barkParallaxShadow=0.85,
        jointBarkHeight=1.0,
        jointBarkSoftness=0.15,
    ),
    build=dict(
        heightRange=V(3, 10),
        ringSidesByLevel=[28, 12, 7, 4, 3],    # cords are thin: 28 sides each (cost under the oak at 6 cords)
        ringSpacingMin=0.05,
        ringSpacingRadii=0.4,
        maxRingsPerSegment=8,
        minRadius=0.002,
        lumpAmplitude=0.08,
        lumpLength=0.8,
        ovality=0.06,
        collar=0.45,
        collarLength=2.0,
        rootFlare=0.4,                         # each cord flares into its own buttress at the ground, then roots dive
        rootSink=0.15,
        straightBelowRadius=0.01,
        smoothCentreline=True,
        volumeFlatten=0.3,                     # rounded pads: a dense rounded crown
        volumeAhead=0.3,
        volumeLift=0.2,
        twigsPerVolume=V(6, 10),
        volumeTwigRadius=V(0.01, 0.003),
        maxLeaves=26000,
        leavesPerSquareMetre=90,
        minLeavesPerVolume=12,
        bladeLength=V(0.08, 0.12),             # stylized x1.5 of a real 5-8 cm leaf (the oak's rule)
        petioleLength=V(0.002, 0.005),
        leafSpread=V(30, 60),
        faceOutward=0.4,
        faceJitter=30,
        windBendByLevel=V(0.05, 0.035, 0.03, 0.25),
        windFrequencyByLevel=V(0.45, 0.6, 0.8, 1.0),
        windTurbulenceByLevel=V(0.5, 0.7, 1.0, 1.2),
        windLeafGain=1.0,
        # sections: root buttresses + fork swells (the olive deformers carry the rest)
        buttressCount=V(3, 5),
        buttressFlare=0.35,
        buttressHeightRadii=1.5,
        forkSwell=0.15,
        forkSwellLengthRadii=2.5,
        ringSidesLod1=[16, 8, 4, 3, 3],
        ringSidesLod2=[12, 4, 3, 3, 3],
        # split strands (Task 3b/3d + 13): the bole's fused strands, open clefts, rejoining under the crown base
        splitDepth=0.0, splitStrands=3, splitStart=0.04, splitEnd=0.4, splitStrandVariation=0.8, splitOpen=1.0,   # strands are real stems now (ShrubBraid)
        # gnarl (Task 3 / 3d): strong irregular twist, burly noise, knots, scars, cords
        gnarlTwistTurnsPerMetre=0.25,          # flutes twist with the cord
        gnarlTwistBark=0.8,
        gnarlTwistJitter=0.5,
        gnarlTwistVariation=0.7,
        gnarlTwistWavelength=2.5,
        gnarlNoise=0.3,
        gnarlNoiseRadii=2.5,
        gnarlWarp=0.7,
        gnarlLowHeightFraction=0.5,
        gnarlTopFactor=0.6,
        gnarlLimbFactor=0.7,
        gnarlRadiusExponent=0.2,
        gnarlHollows=1.0,
        gnarlMinRadius=0.03,
        gnarlMaxLevel=2,
        knotsPerMetre=1.4,
        knotBranchBase=0.35,
        knotScarsPerMetre=0.4,
        knotHeight=0.5,
        knotSunkenShare=0.5,
        sinew=1.0,
        # olive deformers (Task 13)
        ageRadius=V(0.06, 0.26),             # a strand's base radius: the braid's strands are thinner than one trunk
        ageYoungGnarl=0.15,
        bossCount=V(3, 5), bossFlare=0.22, bossHeightRadii=1.2, bossSize=V(0.3, 0.55),   # small bosses only
        fluteCount=V(2, 3), fluteDepth=0.42, fluteWidth=0.3, fluteHeight=1.0, fluteMaxLevel=1, fluteVariation=0.8,
        sectionLumps=0.18, sectionLumpWavelength=1.5,
        braid=True,                            # U markers are braid strands (fix round 1: gated, the pines use U as a symbol)
        braidLeanDeg=12, braidSBend=0.35, braidGap=0.9, braidRadiusWander=0.22,
        braidPart=1.1, braidPartHeight=V(0.4, 0.6), braidBundle=0.45,   # round 4: the bundles part (the sky hole), gather, peel as 2-3 scaffolds
        knotHoleDepth=0.9,                     # round 4: the 7i open knots are dark eye sockets
        pruneBossesPerMetre=1.0, pruneBossSize=V(0.3, 0.6), pruneBossHeight=0.6, pruneMaxLevel=1,   # burls where limbs were cut, dry core (0.6: the Range top = the gnarl clamp)
        cavityChance=1.0, cavitiesPerTree=V(1, 3), cavitySize=V(0.4, 1.2), cavityDepth=0.8,
        # trunk spline (Task 3c): an uneven coil and wander
        trunkCoilTurns=0, trunkCoilRadius=0, trunkCoilVariation=0, trunkWander=0,   # the braid bends the trunk
        # damage: only on thick wood
        shariChance=0.5, shariStrips=V(1, 2), shariWidth=V(0.06, 0.14), shariLength=V(0.4, 1.2), shariMaxLevel=1,   # small dry patches
        shariMinRadius=0.25, shariDepth=0.06, callusLift=0.15, callusWidth=0.35, shariRagged=0.55, shariRaggedLength=0.18,
        brokenChance=0.4, brokenPerTree=V(1, 2), brokenMinRadius=0.12, brokenMaxLevel=2, brokenKeep=V(0.2, 0.6), breakJag=0.9,
        jinChance=0.3, jinPerTree=V(1, 2), jinMinRadius=0.1, jinKeep=V(0.4, 0.8), jinVein=3,
        snagKeep=V(0.5, 0.8),
        jointFillet=True,
        jointBlend=0.8,
        # Task 7i wood (round 4): joint bark band, knots / scars / burls at the pruned sites (olive: burly, most open),
        # crown forces (each sub-limb into its lobe: the dome), adaptive rings
        jointBarkBand=1.8,
        prunedKnotChance=0.6,
        prunedKnotSize=V(0.7, 1.2),
        prunedKnotHeight=0.4,
        prunedKnotHealed=0.35,
        prunedBurlShare=0.25,
        prunedBurlSize=2.5,
        prunedBurlHeight=0.3,
        prunedKnotMaxLevel=1,
        forceAttract=0.45,
        forceLobeScale=1.3,
        forceMaxTurnDeg=12,
        forceMinLevel=1,
        ringOptimizeAngle=8,
        ringOptimizeTolerance=0.03,
        ringOptimizeMaxGapRadii=2.0,
        # foliage (Task 7b/7c): merged crown, cards + near leaves
        clumpCards=True,
        clumpCardSize=V(0.5, 0.8),
        clumpCoverage=1.9,
        clumpCardFill=0.3,                     # gen_cluster_atlas.py --only olive: Cluster_Olive.png mean fill 0.297
        clumpUnderside=0.5,
        leavesOverClumps=20000,
        maxClumpCards=2400,                    # the 6-cord ancients stay under the oak's cost
        crownField=True,
        crownTwigBlob=V(0.3, 0.6),             # small blobs: the pads stay separate rounded clumps with sky between
        crownNoise=0.85,
        crownLeafBand=V(-0.2, 0.1),
    ),
)
# Task 7l (the user 2026-12-24: "the olive trees use the old disk fan technique which looks bad"): the oak's 7h/7j path -
# olive sprays (Twig_Olive.png, gen_twig_atlas.py --species olive) fill the merged crown's volume as cloud tufts with the
# baked clump AO; the round Cluster_Olive.png cards (the "disk fans") are no longer built (twig cards replace the crown's
# cards). Olive: smaller, more open masses than the oak (shorter sprays, an open spray atlas, one shading centre per
# smaller lobe), lighter insides (a silvery tree, not a dark ball).
SPECIES['OliveTree']['species'].update(
    clusterCard=tex('Textures/Shrub/Twig_Olive.png'),
    clumpFacing=V(0.0, 0.45),               # twig cards keep their direction near; toward the eye far out (the oak's)
)
SPECIES['OliveTree']['build'].update(
    twigCards=True,
    twigOutward=0.7,
    twigHideBark=True,
    twigLodPixelScale=1.8,
    frondLength=V(0.6, 0.85),               # smaller masses than the oak's 0.8-1.1
    frondCoverage=2.0,                      # open: sky through the masses (oak 2.6)
    frondFill=0.16,                         # gen_twig_atlas.py --species olive: Twig_Olive.png mean fill 0.163
    frondDroop=0.1,                         # olive shoots hang a little at the tip
    frondYoungDroop=0.04,
    frondYoungShare=0.25,
    frondFold=0.1,
    frondFan=V(15, 40),
    frondRoll=80,
    frondLevel=0.0,
    maxFrondCards=2800,
    crownNormalBlend=0.75,
    crownPuffiness=0.35,
    crownNormalLocal=0.0,
    crownLobeRadius=1.8,                    # smaller lobes than the oak's 2.5: each mass lit on its own
)
SPECIES['OliveTree']['build'].update(
    CLOUD, cloudUpBias=0.2,
    # look round 1 (the merged crown fused every pad into one dense ball): the pads' own cloud field instead - lone pads
    # at 0.7 of their radii, flattish (0.6), so the clumps stay separate masses with sky between (PineHighCrown's path);
    # the loose leaves then sit on the pads (0.9-1.12 r), fewer (the sprays carry the look); lighter insides and undersides
    crownLeafReach=True,                    # Task 7l ruling; a no-op while crownField is off (the pads' leaves sit on their twigs)
    crownField=False, cloudInflate=0.7, cloudThickness=0.6, cloudInnerDark=0.55, cloudUnderDark=0.6,
    leavesOverClumps=8000, maxFrondCards=2400,
)


def apply_defines(text, defines):
    """The template with each '#define NAME value' line's value replaced (its comment kept)."""
    for k, v in (defines or {}).items():
        text, n = re.subn(r'^(#define\s+%s\s+)(\S+)' % re.escape(k), lambda m: m.group(1) + num(v), text, flags=re.M)
        if n != 1: sys.exit('template: %d #define %s lines (want 1)' % (n, k))
    return text

# ---- Unity YAML ----------------------------------------------------------------------------------------------------
def num(x):
    if isinstance(x, bool): return '1' if x else '0'
    if isinstance(x, int): return str(x)
    s = repr(float(x))
    return s[:-2] if s.endswith('.0') else s


def value(v, indent):
    """(inline text, block lines) for a field value."""
    if isinstance(v, tuple) and v and v[0] == 'tex':
        return '{fileID: 2800000, guid: %s, type: 3}' % v[1], None
    if isinstance(v, V):
        keys = 'rgba' if v.colour else 'xyzw'
        return '{' + ', '.join('%s: %s' % (k, num(c)) for k, c in zip(keys, v)) + '}', None
    if isinstance(v, list):
        if not v: return '[]', None
        return None, [' ' * indent + '- ' + num(x) for x in v]
    return num(v), None


def field_order(cls):
    """Public serialized field names of a class in Scripts/Shrub/ShrubSpecies.cs, in declaration order."""
    src = open(os.path.join(TG, 'Scripts', 'Shrub', 'ShrubSpecies.cs'), encoding='utf-8').read()
    m = re.search(r'\bclass ' + cls + r'\b[^{]*\{', src)
    depth, i = 1, m.end()
    while depth:
        depth += {'{': 1, '}': -1}.get(src[i], 0); i += 1
    body = src[m.end():i]
    body = re.sub(r'\{[^{}]*\}', '{}', re.sub(r'\{[^{}]*\}', '{}', body))     # drop method / initializer bodies
    return re.findall(r'^\s*(?:\[[^\]]*\]\s*)*public\s+(?!static|const|bool\s+\w+\s*=>)[\w\[\]<>.]+\s+(\w+)\s*(?:=|;)', body, re.M)


def fields(table, cls, indent):
    order = field_order(cls)
    unknown = [k for k in table if k not in order]
    if unknown: sys.exit('%s has no field(s) %s' % (cls, ', '.join(unknown)))
    out = []
    for k in sorted(table, key=order.index):
        inline, block = value(table[k], indent)
        if block is None: out.append(' ' * indent + '%s: %s' % (k, inline))
        else: out.append(' ' * indent + k + ':'); out += block
    return out


def header(script, name, ident):
    return ('%%YAML 1.1\n%%TAG !u! tag:unity3d.com,2011:\n--- !u!114 &11400000\nMonoBehaviour:\n'
            '  m_ObjectHideFlags: 0\n  m_CorrespondingSourceObject: {fileID: 0}\n  m_PrefabInstance: {fileID: 0}\n'
            '  m_PrefabAsset: {fileID: 0}\n  m_GameObject: {fileID: 0}\n  m_Enabled: 1\n  m_EditorHideFlags: 0\n'
            '  m_Script: {fileID: 11500000, guid: %s, type: 3}\n  m_Name: %s\n  m_EditorClassIdentifier: %s\n') % (script, name, ident)


def yaml_source(text):
    """A single-quoted folded scalar as Unity writes it: k newlines in the text = k + 1 line breaks in the file (blank
    lines empty), continuation lines indented 4; '' escapes a quote. Lines must not start with blanks (folding eats them)."""
    lines = text.strip('\n').replace("'", "''").split('\n')
    for ln in lines:
        if ln != ln.strip(): sys.exit('grammar line with leading / trailing blanks (YAML folding would eat them): %r' % ln)
    out, gap = lines[0], 0
    for ln in lines[1:]:
        if ln == '': gap += 1; continue
        out += '\n' * (gap + 2) + '    ' + ln
        gap = 0
    return "'" + out + "'"


def meta(guid):
    return ('fileFormatVersion: 2\nguid: %s\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 11400000\n'
            '  userData: \n  assetBundleName: \n  assetBundleVariant: \n') % guid


def write(path, text, force, wrote):
    name = os.path.splitext(os.path.basename(path))[0]
    if os.path.exists(path) and not force:
        print('kept   ', path, '(exists; --force %s rewrites it)' % name); return False
    open(path, 'w', encoding='utf-8', newline='\n').write(text)
    rel = os.path.relpath(path, TG).replace('\\', '/')
    if not os.path.exists(path + '.meta'):
        open(path + '.meta', 'w', encoding='utf-8', newline='\n').write(meta(guid_for(rel)))
    print('wrote  ', path); wrote.append(path); return True


def check_source(asset, lsys_text):
    import yaml
    body = '\n'.join(l for l in open(asset, encoding='utf-8').read().splitlines() if not l.startswith('%') and not l.startswith('---'))
    src = yaml.safe_load(body)['MonoBehaviour']['source']
    ok = src == lsys_text.strip('\n')
    print('source ', os.path.basename(asset), 'matches its .lsys' if ok else 'DIFFERS from its .lsys')
    return ok


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--force', action='append', default=[])
    ap.add_argument('--out', default=CONFIG)
    ap.add_argument('--seeds', default=None)
    a = ap.parse_args()
    force = {x for f in a.force for x in f.split(',') if x}
    unknown = force - set(SPECIES) - {sp['grammar'] for sp in SPECIES.values()}
    if unknown: sys.exit('--force: no asset named ' + ', '.join(sorted(unknown)))
    os.makedirs(a.out, exist_ok=True)
    wrote, ok = [], True
    for name, sp in SPECIES.items():
        gname = sp['grammar']
        text = open(os.path.join(HERE, sp['lsys']), encoding='utf-8').read().replace('\r\n', '\n')   # autocrlf checkouts
        text = apply_defines(text, sp.get('defines'))
        gpath = os.path.join(a.out, gname + '.asset')
        g = header(GRAMMAR_SCRIPT, gname, 'TerrainGen.LSystem::LSystems.LSystemGrammarAsset')
        g += '  source: %s\n  iterations: %d\n' % (yaml_source(text), sp['grammar_iterations'])
        if write(gpath, g, gname in force, wrote): ok &= check_source(gpath, text)
        # the grammar reference is always the real asset's guid (Config/Shrub/<grammar>.asset)
        gguid = guid_for('Config/Shrub/' + gname + '.asset')
        spec = dict(sp['species'])
        if a.seeds: spec['variantSeeds'] = [int(x) for x in a.seeds.split(',')]
        lines = fields({k: v for k, v in spec.items() if k in ('iterationsOverride', 'variantSeeds')}, 'ShrubSpecies', 2)
        body = header(SPECIES_SCRIPT, name, '')
        body += '  grammar: {fileID: 11400000, guid: %s, type: 2}\n' % gguid
        body += ''.join(l + '\n' for l in lines)
        body += '  build:\n' + ''.join(l + '\n' for l in fields(sp['build'], 'ShrubBuildSettings', 4))
        rest = {k: v for k, v in spec.items() if k not in ('iterationsOverride', 'variantSeeds')}
        body += ''.join(l + '\n' for l in fields(rest, 'ShrubSpecies', 2))
        write(os.path.join(a.out, name + '.asset'), body, name in force, wrote)
    sys.exit(0 if ok else 1)


if __name__ == '__main__':
    main()
