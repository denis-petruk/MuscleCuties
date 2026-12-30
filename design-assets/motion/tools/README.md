# Movement video renderer

Turns the SVG rig in `..` into silent 720x720, 60 fps H.264 loops and posters.
Needs node 22+, ffmpeg, ffprobe and Google Chrome (`CHROME=path` to override). No npm packages.
`check.py` and `board.py` need Python with Pillow (`design-assets/tools/.venv`).

Run from this folder, with `PY` set to that Python:

    node render.mjs --out OUT                     # every movement, day and dusk
    node render.mjs --out OUT --only back_squat,push_up --jobs 4
    node render.mjs --list                        # slugs, seconds and cues as JSON
    $PY check.py OUT [--only back_squat,push_up]  # exits 1 on any problem
    $PY board.py OUT [--look dusk] [--only ...]   # review boards in OUT/boards

Files per movement: `exercise_<slug>_<day|dusk>_loop.mp4` and `_poster.png` (frame 0).
Framing is one fixed square per movement: the whole cycle plus an 8% margin.
`render.mjs` exits 1 and lists failures; a failed movement leaves no files.
Codec: H.264 CRF 22. `--codec hevc` and `--crf N` are there for comparisons.
Chrome profiles are temporary folders (set `RENDER_TMP` to move them).
