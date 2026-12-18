"""Algısal özetler: HelpNest/PhotoHash.cs ile aynı tanım (gri ton, kutu küçültme, dHash 9×8, pHash 32×32 DCT, ayna)."""
from __future__ import annotations

import numpy as np
from PIL import Image


def gray(im: Image.Image) -> np.ndarray:
    a = np.asarray(im.convert("RGB"), dtype=np.int64)
    return (299 * a[..., 0] + 587 * a[..., 1] + 114 * a[..., 2]) / 1000.0


def box_resize(src: np.ndarray, w: int, h: int) -> np.ndarray:
    H, W = src.shape
    out = np.empty((h, w))
    for j in range(h):
        y0 = j * H // h; y1 = max(y0 + 1, (j + 1) * H // h)
        for i in range(w):
            x0 = i * W // w; x1 = max(x0 + 1, (i + 1) * W // w)
            out[j, i] = src[y0:y1, x0:x1].mean()
    return out


def dhash(g: np.ndarray) -> int:
    s = box_resize(g, 9, 8)
    bits = (s[:, 1:] > s[:, :-1]).flatten()
    return int("".join("1" if b else "0" for b in bits), 2)


_N = 32
_COS = np.array([[np.cos((2 * y + 1) * u * np.pi / (2 * _N)) for y in range(_N)] for u in range(8)])


def phash(g: np.ndarray) -> int:
    s = box_resize(g, _N, _N)
    c = _COS @ s @ _COS.T  # c[u, v] = Σy Σx s[y,x] cos(..y..u) cos(..x..v)
    vals = sorted(c.flatten()[1:])
    median = vals[31]
    bits = (c.flatten() > median)
    return int("".join("1" if b else "0" for b in bits), 2)


def compute(im: Image.Image) -> tuple[int, int, int, int]:
    g = gray(im)
    m = g[:, ::-1]
    return dhash(g), phash(g), dhash(m), phash(m)


def hamming(a: int, b: int) -> int:
    return bin(a ^ b).count("1")
