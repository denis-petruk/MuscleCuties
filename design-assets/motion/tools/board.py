"""Review boards: 6 evenly spaced frames per movement, 7 movements per image.
Usage: board.py DIR [--out DIR] [--look day|dusk] [--only slug,slug]"""
import argparse
import textwrap
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

from check import TO_RGB, frames, moves

CELL, LABEL, SHOTS, ROWS = 240, 46, 6, 7


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--look", choices=["day", "dusk"], default="day")
    parser.add_argument("--only")
    args = parser.parse_args()
    out = args.out or args.folder / "boards"
    out.mkdir(parents=True, exist_ok=True)
    found = moves(args.only)
    title, text = ImageFont.load_default(18), ImageFont.load_default(14)
    missing = []
    for number, first in enumerate(range(0, len(found), ROWS), 1):
        page = found[first:first + ROWS]
        board = Image.new("RGB", (CELL * SHOTS, (CELL + LABEL) * len(page)), "white")
        draw = ImageDraw.Draw(board)
        for row, move in enumerate(page):
            top = row * (CELL + LABEL)
            draw.text((8, top + 3), move["slug"], fill="black", font=title)
            draw.text((8, top + 26), textwrap.shorten(move["cue"], 200), fill="#555555", font=text)
            video = args.folder / f"exercise_{move['slug']}_{args.look}_loop.mp4"
            if not video.is_file():
                missing.append(video.name)
                continue
            total = round(move["seconds"] * 60)
            picks = "+".join(f"eq(n\\,{total * i // SHOTS})" for i in range(SHOTS))
            chain = f"select={picks},scale={CELL}:{CELL}:in_color_matrix=bt709:out_range=pc,{TO_RGB.split(',', 1)[1]}"
            for column, shot in enumerate(frames(video, "RGB", CELL, chain)):
                board.paste(shot, (column * CELL, top + LABEL))
        path = out / f"board_{args.look}_{number:02}.png"
        board.save(path)
        print(path)
    if missing:
        raise SystemExit(f"Missing: {', '.join(missing)}")


if __name__ == "__main__":
    main()
