// Gust particles (grass-ghost Task 5; Scripts/Wind/WindGustParticles.cs): the record and the hashes shared by
// Shaders/Compute/WindParticles.compute (spawn, update) and Shaders/WindParticle.shader (draw). Plain HLSL.
#ifndef MC_WIND_PARTICLE_COMMON_INCLUDED
#define MC_WIND_PARTICLE_COMMON_INCLUDED

#define WIND_PARTICLE_COUNT 4096
#define WIND_PARTICLE_LEAF 0u     // a leaf or a grass bit: small two-sided cutout quad that tumbles
#define WIND_PARTICLE_RIBBON 1u   // a long faint ribbon along the path it has flown (transparent)
#define WIND_RIBBON_COUNT 160u    // slots 0 .. 159 of the pool are ribbons, the rest leaves
#define WIND_TRAIL_POINTS 24u     // past positions per ribbon (float4: position, speed), a ring all ribbons step together

#define WIND_RIBBON_FADE 0.9      // s: a ribbon fades out over the end of its life; one that touches down has this left

// 32 bytes; mirrors WindGustParticles.Particle (C#).
struct WindParticle
{
    float3 pos;     // world
    float life;     // seconds left; <= 0 = dead (free for CSSpawn)
    float3 vel;     // m/s
    uint seedKind;  // bit 0 kind, bits 1..31 seed (fixed for the particle's life: size, colour, tumble, lifetime)
};

uint WindPcg(uint v)
{
    uint s = v * 747796405u + 2891336453u;
    uint w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
    return (w >> 22u) ^ w;
}

// 0..1, one independent stream per salt.
float WindRand01(uint seed, uint salt)
{
    return (float)(WindPcg(seed ^ WindPcg(salt + 0x68E31DA4u)) >> 8) * (1.0 / 16777216.0);
}

uint WindParticleKind(WindParticle p) { return p.seedKind & 1u; }
uint WindParticleSeed(WindParticle p) { return p.seedKind >> 1; }

// Total lifetime (s) from the seed: leaves 4..9 s, ribbons 2..4.5 s.
float WindParticleLifetime(uint seed, uint kind)
{
    float r = WindRand01(seed, 1u);
    return kind == WIND_PARTICLE_LEAF ? lerp(4.0, 9.0, r) : lerp(2.0, 4.5, r);
}

// The particle's share of the wind (brief: 0.8..1.1): light bits ride the wind, heavier ones lag it.
float WindParticleWindFactor(uint seed) { return lerp(0.8, 1.1, WindRand01(seed, 2u)); }

#endif
