"""Checks a render folder once. Usage: check.py DIR [--only slug,slug]"""
import argparse
import json
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from PIL import Image, ImageChops, ImageStat

SIZE = 720
BACKGROUNDS = {"day": (255, 250, 246), "dusk": (54, 42, 60)}
TO_RGB = "scale=in_color_matrix=bt709:in_range=tv:out_range=pc,format=rgb24"


def moves(only=None):
    script = Path(__file__).with_name("render.mjs")
    found = json.loads(subprocess.check_output(["node", str(script), "--list"]))
    if only:
        wanted = only.split(",")
        unknown = set(wanted) - {m["slug"] for m in found}
        if unknown:
            sys.exit(f"Unknown slugs: {', '.join(sorted(unknown))}")
        found = [m for m in found if m["slug"] in wanted]
    return found


def frames(video, mode="L", size=SIZE, filters=None):
    """Yields decoded frames as Pillow images."""
    pixel = "gray" if mode == "L" else "rgb24"
    chain = ["-vf", filters] if filters else []
    length = size * size * len(mode)
    process = subprocess.Popen(["ffmpeg", "-v", "error", "-i", str(video), *chain, "-fps_mode", "passthrough",
                                "-f", "rawvideo", "-pix_fmt", pixel, "-"], stdout=subprocess.PIPE)
    while len(data := process.stdout.read(length)) == length:
        yield Image.frombytes(mode, (size, size), data)
    if process.wait() != 0:
        raise RuntimeError("decode failed")


def mean_difference(a, b):
    stat = ImageStat.Stat(ImageChops.difference(a, b))
    return sum(stat.mean) / len(stat.mean)


def check_video(folder, move, look):
    name = f"exercise_{move['slug']}_{look}"
    video, poster = folder / f"{name}_loop.mp4", folder / f"{name}_poster.png"
    missing = [f"missing {p.name}" for p in (video, poster) if not p.is_file()]
    if missing:
        return missing, 0, 0
    errors = []
    probe = json.loads(subprocess.check_output(["ffprobe", "-v", "error", "-count_frames", "-show_streams",
                                                "-show_format", "-of", "json", str(video)]))
    streams = probe["streams"]
    stream = next(s for s in streams if s["codec_type"] == "video")
    expected = round(move["seconds"] * 60)
    wanted = {"width": SIZE, "height": SIZE, "r_frame_rate": "60/1", "avg_frame_rate": "60/1", "pix_fmt": "yuv420p",
              "color_space": "bt709", "color_primaries": "bt709", "color_transfer": "bt709", "color_range": "tv"}
    errors += [f"{name}: {key} is {stream.get(key)}, wanted {value}"
               for key, value in wanted.items() if stream.get(key) != value]
    if len(streams) != 1:
        errors.append(f"{name}: has audio or extra streams")
    if int(stream["nb_read_frames"]) != expected:
        errors.append(f"{name}: {stream['nb_read_frames']} frames, wanted {expected}")
    if abs(float(probe["format"]["duration"]) - expected / 60) > 0.002:
        errors.append(f"{name}: duration {probe['format']['duration']}, wanted {expected / 60:.3f}")

    first = previous = None
    identical, largest = 0, 0.0
    for frame in frames(video):
        if first is None:
            first = frame
        else:
            step = mean_difference(previous, frame)
            identical += step == 0
            largest = max(largest, step)
        previous = frame
    seam = mean_difference(previous, first)
    if seam > largest * 1.1 + 0.05:
        errors.append(f"{name}: loop seam {seam:.3f} is larger than the largest step {largest:.3f}")

    start = next(iter(list(frames(video, "RGB", filters=TO_RGB + ",select=eq(n\\,0)"))))
    drawing = Image.open(poster).convert("RGBA")
    if drawing.getpixel((0, 0))[3]:
        errors.append(f"{name}: poster background is not transparent")
    still = Image.new("RGBA", drawing.size, "#FFFAF6" if name.endswith("_day") else "#362A3C")
    still.alpha_composite(drawing)
    still = still.convert("RGB")
    if still.size != start.size or mean_difference(still, start) > 2.5:
        errors.append(f"{name}: poster does not match frame 0")
    for what, image in (("poster", still), ("video", start)):
        limit = 0 if what == "poster" else 2
        if any(abs(a - b) > limit for a, b in zip(image.getpixel((4, 4)), BACKGROUNDS[look])):
            errors.append(f"{name}: {what} background is {image.getpixel((4, 4))}")
    return errors, identical, video.stat().st_size + poster.stat().st_size


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("--only")
    args = parser.parse_args()
    jobs = [(move, look) for move in moves(args.only) for look in BACKGROUNDS]
    with ThreadPoolExecutor(8) as pool:
        results = list(pool.map(lambda job: check_video(args.folder, *job), jobs))

    errors = [e for found, _, _ in results for e in found]
    for (move, look), (_, identical, _) in zip(jobs, results):
        if identical:
            print(f"note: {move['slug']} {look} has {identical} identical consecutive frames")
    total = sum(size for _, _, size in results)
    files = len(jobs) * 2
    print(f"{len(jobs) // 2} movements, {files} expected files, {total / 1e6:.1f} MB, "
          f"{total / max(files, 1) / 1000:.0f} KB a file on average")
    for error in errors:
        print(f"FAIL {error}")
    print(f"{len(errors)} problems" if errors else "OK")
    sys.exit(1 if errors else 0)


if __name__ == "__main__":
    main()
