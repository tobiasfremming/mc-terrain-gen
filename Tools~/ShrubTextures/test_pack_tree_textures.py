"""Tests for pack_tree_textures.py.   python -I Tools~/ShrubTextures/test_pack_tree_textures.py"""
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))   # -I drops the script's directory from sys.path
import numpy as np
from pack_tree_textures import height_to_normal, rotate_set, pack_mask, square, cavity_ao


def test_rotate_normal_matches_height():
    y, x = np.mgrid[0:32, 0:64]
    h = (x * 0.9 + y * 0.35) / 64.0                       # a tilted ramp: nx and ny differ, so a swap or sign shows
    out = rotate_set({'height': h, 'normal': height_to_normal(h)}, 90)
    want = height_to_normal(out['height'])
    assert out['normal'].shape == want.shape == (64, 32, 3)
    diff = np.abs(out['normal'].astype(int) - want.astype(int)).max()
    assert diff <= 2, diff
    # the image itself turns counter-clockwise: the top-right texel ends up top-left
    assert out['height'][0, 0] == h[0, -1]


def test_mask_layout():
    h = np.linspace(0, 1, 16).reshape(4, 4)
    m = pack_mask(np.full((4, 4), 0.6), np.ones((4, 4)), h)
    assert m.shape == (4, 4, 4) and m.dtype == np.uint8
    assert (m[..., 3] == 255).all()
    assert (m[..., 0] == round(0.6 * 255)).all()
    assert (m[..., 1] == 255).all()
    assert (m[..., 2] == np.round(h * 255)).all()


def test_square_offsets_the_second_copy_without_a_seam():
    y, x = np.mgrid[0:512, 0:256]
    a = np.sin(2 * np.pi * x / 256) + np.sin(2 * np.pi * y / 512)     # periodic, and unlike itself half a height away
    out = square({'height': a})['height']
    assert out.shape == (512, 512)
    assert np.allclose(out[:, 128], a[:, 128])                        # first copy as it was
    assert np.allclose(out[:, 256 + 128], np.roll(a, 256, 0)[:, 128])  # second copy half a height down
    step_u = np.abs(out - np.roll(out, 1, 1)).max()                   # includes the wrap column
    step_v = np.abs(out - np.roll(out, 1, 0)).max()
    assert step_u < 0.5 and step_v < 0.5, (step_u, step_v)            # a bare offset copy steps by 2
    # the mask maps are half the albedo's size: they follow the albedo's cut
    box = lambda m: (m[::2, ::2] + m[1::2, ::2] + m[::2, 1::2] + m[1::2, 1::2]) / 4    # texel centres as a resize has them
    both = square({'albedo': a, 'height': box(a)})
    assert both['albedo'].shape == (512, 512) and both['height'].shape == (256, 256)
    assert np.abs(both['height'] - box(both['albedo'])).max() < 0.2


def test_cavity_ao_darkens_grooves_only():
    h = np.full((128, 128), 0.8)
    h[:, 62:66] = 0.5
    ao = cavity_ao(h)
    assert ao.shape == h.shape and 0.4 <= ao[:, 63].max() < 0.75, ao[0, 63]
    assert (ao[:, :20] > 0.999).all()
    assert (cavity_ao(np.full((32, 32), 0.5)) == 1).all()


if __name__ == '__main__':
    for n, f in list(globals().items()):
        if n.startswith('test_'):
            f()
            print('PASS', n)
