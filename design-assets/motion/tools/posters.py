#!/usr/bin/env python3
"""Shrink posters to a 96 colour palette, keeping transparency. Usage: posters.py SRC_DIR OUT_DIR"""
import sys
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path
from PIL import Image


def shrink(job):
    src, out = job
    Image.open(src).convert("RGBA").quantize(96, method=Image.Quantize.FASTOCTREE, dither=Image.Dither.NONE).save(out, optimize=True)
    return src.stat().st_size, out.stat().st_size


if __name__ == "__main__":
    source, target = Path(sys.argv[1]), Path(sys.argv[2])
    target.mkdir(parents=True, exist_ok=True)
    with ProcessPoolExecutor(4) as pool:
        sizes = list(pool.map(shrink, [(p, target / p.name) for p in sorted(source.glob("*_poster.png"))]))
    print(len(sizes), "posters", sum(a for a, _ in sizes) // 1024, "KB ->", sum(b for _, b in sizes) // 1024, "KB")
