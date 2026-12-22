# make_sets.py --out <folder> [--size 960x540] [--only golden_hour,storm] -- renders the reference sets with sky_ref.py, one after the other.
# Per set: image (as the preset is), sky (no clouds, terrain or aurora), clouds (+ clouds_dist, km), aurora (alone), A, B, C; D once (noise_D).
import argparse, os
from sky_ref import Sky, display, save, save_png
import numpy as np

SETS = {    # name: (preset, settings, seconds)
    'clear_noon': ('Common', dict(CLOUDS=0, DAY=171, HOUR=13, YAW=90, PITCH=20), 0),
    'golden_hour': ('Golden_hour_scattered_clouds', {}, 0),
    'red_twilight': ('Red_twilight_scattered_clouds', {}, 0),
    'full_moon': ('Full_moon_subtle_default_moonlight', {}, 0),
    'layered_day': ('Three_cloud_decks', {}, 0),
    'storm': ('Twilight_thunderstorm_animated', {}, 0),
    'storm_day': ('Cumulonimbus', {}, 0),
    'aurora': ('Troms_curtains', {}, 0),
    'aurora_storm': ('Geomagnetic_storm', {}, 0),
}
def main():
    p = argparse.ArgumentParser(); p.add_argument('--out', required=True); p.add_argument('--size', default='960x540'); p.add_argument('--only', default='')
    a = p.parse_args(); size = tuple(int(x) for x in a.size.split('x')); thumbs = []; noise = False
    for name in a.only.split(',') if a.only else SETS:
        preset, sets, time = SETS[name]; at = lambda what: os.path.join(a.out, name, what)
        full = Sky(preset, sets, size=size, time=time); on = lambda k: full_settings[k].strip('()') != '0'
        r = full.render('image'); save(r, at('image')); full_settings = r['meta']['settings']; thumbs.append((name, r['png']))
        for b in 'ABC': save(full.render(b), at(b))
        if on('CLOUDS'):
            save(Sky(preset, dict(sets, TERRAIN=0), size=size, time=time, ctx=full.ctx).render('clouds'), at('clouds'))
            if not noise: save(full.render('D'), os.path.join(a.out, 'noise_D')); noise = True
        bare = dict(sets, CLOUDS=0, TERRAIN=0, PRECIP_MODE=0, LIGHTNING_MODE=0, RAYS_MODE=0)
        s = Sky(preset, dict(bare, AURORA=0), size=size, time=time, ctx=full.ctx).render('image'); save(s, at('sky'))
        if on('AURORA'):                                   # added to the sky, so the difference is the aurora alone
            r = Sky(preset, bare, size=size, time=time, ctx=full.ctx).render('image'); r['data'] = r['data'] - s['data']
            r['png'] = display(r['data'], r['meta']['exposure']); r['meta']['what'] = 'aurora alone'; save(r, at('aurora'))
        m = full.meta(); print('%-13s sun %6.2f deg  exposure %7.3f  longest submission %.3f s' % (name, m['sun_elevation_deg'], m['exposure'], full.stats['longest_submission_s']), flush=True)
    w = 3; t = [x[1][::2, ::2] for x in thumbs]; t += [np.zeros_like(t[0])] * (-len(t) % w)
    save_png(os.path.join(a.out, 'overview.png'), np.concatenate([np.concatenate(t[i:i + w], 1) for i in range(0, len(t), w)]))
if __name__ == '__main__': main()
