"""Energy and macros for RU/KZ products that lack them, read from Open Food Facts photo OCR.

    python3 labels.py en.openfoodfacts.org.products.csv.gz out_dir

Writes off_products.labels.tsv.gz (same ODbL licence as the other Open Food Facts rows) and
its .json manifest. A row is kept only when all four values are printed next to their names
and the energy agrees with the macros. OCR text is cached in out_dir/ocr.jsonl.
"""

import csv
import gzip
import hashlib
import html
import io
import json
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

BUCKET = "https://openfoodfacts-images.s3.eu-west-3.amazonaws.com/"
MACRO_COLUMNS = ("proteins_100g", "fat_100g", "carbohydrates_100g")
# The columns of off_products.tsv.gz. Category, similar_code and estimates are filled by the
# step that merges these rows into that file.
COLUMNS = ("code", "gtin", "name", "name_ru", "brand", "category", "kcal", "protein", "carbs", "fat",
           "fiber", "sugar", "salt", "iron", "vitamin_b12", "vitamin_c", "vitamin_d", "vitamin_a",
           "vitamin_b6", "folate", "calcium", "magnesium", "zinc", "potassium", "serving", "serving_unit",
           "popularity", "similar_code", "estimated_nutrients")
# Words that may name a macro on a Russian, Kazakh or English label.
NAMES = {
    "protein": r"белк(?:и|а|ов)?|белок|ақуыз(?:дар)?|нәруыз(?:дар)?|proteins?",
    "fat": r"жир(?:ы|а|ов)?|май(?:лар)?|(?:total )?fats?",
    "carbs": r"углевод(?:ы|ов)?|көмірсу(?:лар)?|(?:total )?carbohydrates?",
}
_ANY_NAME = "|".join(NAMES.values())
_GAP = r"[ \t:=.\-–—−]*"
# The value must follow its own name, at most one line below. Tables that OCR reads column
# by column do not match, which is intended: their values cannot be assigned safely.
MACRO = {
    key: re.compile(
        rf"(?<!\w)(?:{names})(?!\w)(?:\s+усвояем\w+)?"
        rf"(?:{_GAP}/{_GAP}(?:{_ANY_NAME}))*"
        rf"(?P<unit>{_GAP}[,(]\s*(?:г|g)\b\)?)?"
        rf"(?:{_GAP}/)?{_GAP}\n?{_GAP}"
        r"(?P<value>\d{1,3}(?:[.,]\d{1,2})?|[OОо](?=\s?г(?!\w)))"  # OCR reads "0 г" as "Ог"
        r"(?P<grams>\s?(?:гр|г|g|r)(?!\w))?"
        r"(?![\d%]|[.,]\d|\s?%)"
        # A second amount right after it means a table with several columns.
        r"(?!\s*/?\s*\d+(?:[.,]\d+)?\s?(?:гр|г|g)(?!\w))",
        re.IGNORECASE,
    )
    for key, names in NAMES.items()
}
_NUMBER = r"(?<![\d.,])(\d{1,4}(?:[.,]\d{1,2})?)"
KCAL = re.compile(rf"{_NUMBER}\s*(?:ккал|кка(?!\w)|kcal)", re.IGNORECASE)
KJ = re.compile(rf"{_NUMBER}\s*(?:кдж|kj)", re.IGNORECASE)
PER_100 = re.compile(r"(?<![\d.,])100\s*(?:грамм\w*|гр|г|g|мл|ml)(?!\w)", re.IGNORECASE)
ALCOHOL = re.compile(r"алкогол(?!ьн\w* напит\w* нет)|alcoholic|en:(?:beers|wines|spirits)", re.IGNORECASE)


def number(text):
    return float(text.replace(",", ".")) if text[0].isdigit() else 0.0


def parse_label(text):
    """Return (kcal, protein, fat, carbs) per 100 g or ml, or None when in doubt."""
    if not PER_100.search(text):
        return None
    macros = []
    bare = 0
    for pattern in MACRO.values():
        found = list(pattern.finditer(text))
        values = {number(m["value"]) for m in found if m["unit"] or m["grams"]}
        if not values:  # OCR often loses one "г"; the energy check still has to pass
            values = {number(m["value"]) for m in found}
            bare += 1
        if len(values) != 1:  # absent, or two different numbers for one macro
            return None
        macros.append(values.pop())
    if bare > 1:
        return None
    protein, fat, carbs = macros
    if protein + fat + carbs > 100.5:
        return None

    expected = 4 * protein + 9 * fat + 4 * carbs
    tolerance = max(8.0, 0.1 * expected)
    stated = [number(v) for v in KCAL.findall(text)]
    stated += [round(number(v) / 4.184, 1) for v in KJ.findall(text)] if not stated else []
    fitting = [v for v in stated if v <= 900 and abs(v - expected) <= tolerance]
    if not fitting:
        return None
    return (min(fitting, key=lambda v: abs(v - expected)), protein, fat, carbs)


def parse_product(texts):
    """Combine the photos of one product: all readable ones must agree."""
    found = {parsed[1:]: parsed for parsed in map(parse_label, texts) if parsed}
    return next(iter(found.values())) if len(found) == 1 else None


def candidates(export):
    """RU/KZ rows of the export with a name, a photo and at least one macro missing."""
    csv.field_size_limit(sys.maxsize)
    with gzip.open(export, "rt", encoding="utf-8", errors="replace", newline="") as source:
        for row in csv.DictReader(source, delimiter="\t", quoting=csv.QUOTE_NONE):
            code = row.get("code") or ""
            countries = row.get("countries_tags") or ""
            if not (code.isascii() and code.isdigit() and 8 <= len(code) <= 14):
                continue
            if not ("en:russia" in countries or "en:kazakhstan" in countries
                    or len(code) == 13 and code.startswith(("46", "487"))):
                continue
            # Kilojoules alone are enough energy: such a row is already usable as it is.
            if all(row.get(c) for c in MACRO_COLUMNS) and (row.get("energy-kcal_100g") or row.get("energy_100g")):
                continue
            if not re.search(r"[^\W\d_]", row.get("product_name") or ""):  # empty or a bare number
                continue
            if not (row.get("image_url") or row.get("image_nutrition_url")):
                continue
            if ALCOHOL.search(row.get("categories_tags") or ""):
                continue
            yield row


def download(url):
    for attempt in range(4):
        try:
            with urllib.request.urlopen(url, timeout=30) as response:
                return response.read()
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return None
        except OSError:
            pass
        time.sleep(attempt + 1)
    raise RuntimeError(f"download failed: {url}")


def ocr_texts(code):
    padded = code.zfill(13)
    prefix = f"data/{padded[:3]}/{padded[3:6]}/{padded[6:9]}/{padded[9:]}/"
    listing = download(BUCKET + "?" + urllib.parse.urlencode({"list-type": 2, "prefix": prefix}))
    keys = re.findall(r"<Key>([^<]+/\d+\.json\.gz)</Key>", (listing or b"").decode())
    texts = []
    for key in sorted(keys)[:12]:
        blob = download(BUCKET + key)
        if blob is None:
            continue
        document = json.loads(gzip.decompress(blob))
        response = (document.get("responses") or [document])[0]
        annotations = response.get("textAnnotations") or [{}]
        text = (response.get("fullTextAnnotation") or {}).get("text") or annotations[0].get("description")
        if text:
            texts.append(text)
    return texts


def cached_texts(codes, cache):
    texts = {}
    if cache.exists():
        with cache.open(encoding="utf-8") as lines:
            for line in lines:
                record = json.loads(line)
                values = record["texts"]
                texts[record["code"]] = list(values.values()) if isinstance(values, dict) else values

    def fetch(code):
        try:
            return code, ocr_texts(code)
        except (RuntimeError, ValueError, OSError):
            return code, None  # retried on the next run

    missing = [c for c in codes if c not in texts]
    failed = 0
    with ThreadPoolExecutor(64) as pool, cache.open("a", encoding="utf-8") as out:
        for code, found in pool.map(fetch, missing):
            if found is None:
                failed += 1
                continue
            texts[code] = found
            out.write(json.dumps({"code": code, "texts": found}, ensure_ascii=False) + "\n")
    if failed:
        print(f"{failed} products could not be downloaded; run again to retry", file=sys.stderr)
    return texts


def clean(value):
    return " ".join(html.unescape(value or "").split())


def to_row(row, values):
    barcode = row["code"].zfill(13)
    kcal, protein, fat, carbs = (f"{v:g}" for v in values)
    name = clean(row["product_name"])
    filled = {
        "code": f"off:{barcode}", "gtin": barcode, "name": name,
        "name_ru": name if re.search("[а-яё]", name, re.IGNORECASE) else "",
        "brand": clean((row.get("brands") or "").split(",")[0]),
        "kcal": kcal, "protein": protein, "carbs": carbs, "fat": fat,
        "popularity": clean(row.get("unique_scans_n")) or "0", "estimated_nutrients": "0",
    }
    return tuple(filled.get(column, "") for column in COLUMNS)


def write(rows, out_dir):
    table = io.StringIO()
    table.write("\t".join(COLUMNS) + "\n")
    table.writelines("\t".join(row) + "\n" for row in rows)
    data = gzip.compress(table.getvalue().encode("utf-8"), mtime=0)
    (out_dir / "off_products.labels.tsv.gz").write_bytes(data)
    manifest = {"rows": len(rows), "sha256": hashlib.sha256(data).hexdigest()}
    (out_dir / "off_products.labels.json").write_text(json.dumps(manifest) + "\n", encoding="utf-8")
    return manifest


def main(export, out_dir):
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    products = {}
    for row in candidates(export):
        products.setdefault(row["code"].zfill(13), row)
    texts = cached_texts([row["code"] for row in products.values()], out_dir / "ocr.jsonl")
    rows = []
    for barcode in sorted(products):
        row = products[barcode]
        values = parse_product(texts.get(row["code"], []))
        if values:
            rows.append(to_row(row, values))
    print(f"{len(products)} candidates, {write(rows, out_dir)}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
