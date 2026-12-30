#!/usr/bin/env python3
"""USDA Branded CSV archive (CC0) -> brand_products.usda.tsv.gz for `import-foods`.

python3 -I tools/food-catalog/usda_branded/read.py branded.zip out_dir
    [--skip off_products.tsv.gz] [--categories categories.tsv] [--rules category_rules.py]
"""
import argparse, csv, gzip, hashlib, importlib.util, io, json, re, sys, zipfile
from collections import Counter
from pathlib import Path

NAME = 'brand_products.usda.tsv.gz'
COLUMNS = ('code gtin name name_ru brand category kcal protein carbs fat fiber sugar salt iron vitamin_b12 vitamin_c '
           'vitamin_d vitamin_a vitamin_b6 folate calcium magnesium zinc potassium serving serving_unit popularity '
           'similar_code estimated_nutrients').split()
# Column -> USDA nutrient ids, first one present wins. Amounts are per 100 g or ml, already in the catalog's units.
# Vitamin A and D given only in IU: D converts exactly, A does not (it depends on the source), so A stays unknown.
NUTRIENTS = {
    'kcal': (1008, 2048, 2047), 'protein': (1003,), 'carbs': (1005,), 'fat': (1004,), 'fiber': (1079,),
    'sugar': (2000, 1063), 'sodium': (1093,), 'iron': (1089,), 'vitamin_b12': (1178,), 'vitamin_c': (1162,),
    'vitamin_d': (1114,), 'vitamin_d_iu': (1110,), 'vitamin_a': (1106,), 'vitamin_b6': (1175,),
    'folate': (1190, 1177), 'calcium': (1087,), 'magnesium': (1090,), 'zinc': (1095,), 'potassium': (1092,),
}
MACROS = ('protein', 'carbs', 'fat')
UNITS = {'g': 'g', 'grm': 'g', 'gm': 'g', 'ml': 'ml', 'mlt': 'ml'}


def rows(archive, name):
    member = next(m for m in archive.namelist() if m.rsplit('/', 1)[-1] == name)
    with archive.open(member) as stream:
        yield from csv.DictReader(io.TextIOWrapper(stream, encoding='utf-8', errors='replace', newline=''))


def clean(text):
    return ' '.join(re.sub(r'[\x00-\x1f\\"]', ' ', text or '').split())


def title(text):
    """USDA shouts most names; mixed-case ones are kept as written."""
    if text != text.upper():
        return text
    return re.sub(r"[^\W\d_]+(?:'[^\W\d_]+)?", lambda w: w.group().capitalize(), text)


def number(value):
    try:
        result = float(value)
    except (TypeError, ValueError):
        return None
    return result if 0 <= result < 1e6 else None


def gtin(value):
    digits = re.sub(r'\D', '', value or '')
    return int(digits) if 8 <= len(digits) <= 14 and int(digits) else None


def usable(food):
    if any(food.get(key) is None for key in ('kcal', *MACROS)):
        return False
    protein, carbs, fat = (food[key] for key in MACROS)
    if food['kcal'] > 900 or max(protein, carbs, fat) > 100 or protein + carbs + fat > 105:
        return False
    # Fiber counts for 0-4 kcal, so the label energy may sit anywhere between the two sums.
    high = 4 * protein + 4 * carbs + 9 * fat
    low = high - 4 * min(food.get('fiber') or 0, carbs)
    slack = max(25, 0.2 * high)
    return low - slack <= food['kcal'] <= high + slack


def skipped_gtins(path):
    if not path:
        return set()
    with gzip.open(path, 'rt', encoding='utf-8', newline='') as stream:
        return {int(row['gtin']) for row in csv.DictReader(stream, delimiter='\t', quoting=csv.QUOTE_NONE) if row['gtin']}


def by_name_rules(path):
    """The catalog's shared `category(tags, name)`, for foods whose USDA category is not in the mapping."""
    if not path:
        return lambda tags, name: 'grocery'
    spec = importlib.util.spec_from_file_location('category_rules', path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module.category


def newest_by_gtin(archive, skip):
    """One US record per barcode, the latest one; a discontinued latest record drops the barcode."""
    latest = {}
    for row in rows(archive, 'branded_food.csv'):
        code = gtin(row['gtin_upc'])
        if code is None or code in skip or row['market_country'] not in ('United States', 'US'):
            continue
        order = (row['modified_date'] or row['available_date'], int(row['fdc_id']))
        if code not in latest or order > latest[code][0]:
            latest[code] = (order, row)
    return {int(row['fdc_id']): (code, row) for code, (_, row) in latest.items() if not row['discontinued_date']}


def build(source, out_dir, skip_path=None, categories_path=None, rules_path=None):
    guess = by_name_rules(rules_path)
    categories = {}
    if categories_path:
        with open(categories_path, encoding='utf-8') as stream:
            for line in stream:
                if line.strip() and not line.startswith('#'):
                    usda, slug, *similar = line.rstrip('\n').split('\t')
                    categories[usda] = (slug, similar[0] if similar else '')
    with zipfile.ZipFile(source) as archive:
        chosen = newest_by_gtin(archive, skipped_gtins(skip_path))
        names = {int(r['fdc_id']): r['description'] for r in rows(archive, 'food.csv') if int(r['fdc_id']) in chosen}
        wanted = {str(i) for ids in NUTRIENTS.values() for i in ids}
        amounts = {}
        for row in rows(archive, 'food_nutrient.csv'):
            if row['nutrient_id'] in wanted and int(row['fdc_id']) in chosen:
                value = number(row['amount'])
                if value is not None:
                    amounts.setdefault(int(row['fdc_id']), {})[int(row['nutrient_id'])] = value

    brands = {key: clean(row['brand_name']) or clean(row['brand_owner']) for key, (_, row) in chosen.items()}
    spellings = {}
    for brand, count in Counter(brands.values()).most_common():
        spellings.setdefault(brand.casefold(), title(brand))

    records, unmapped = [], Counter()
    for fdc_id, (code, row) in sorted(chosen.items()):
        found = amounts.get(fdc_id, {})
        food = {column: next((found[i] for i in ids if i in found), None) for column, ids in NUTRIENTS.items()}
        name = title(clean(names.get(fdc_id)))[:200]
        if not name or not usable(food):
            continue
        if food['vitamin_d'] is None and food['vitamin_d_iu'] is not None:
            food['vitamin_d'] = food['vitamin_d_iu'] / 40
        food['salt'] = None if food['sodium'] is None else food['sodium'] * 2.5 / 1000
        serving, unit = number(row['serving_size']), UNITS.get(row['serving_size_unit'].lower())
        if not serving or not unit or serving > 2000:
            serving = unit = None
        category = row['branded_food_category']
        if category not in categories:
            unmapped[category] += 1
        slug, similar = categories.get(category) or (guess([], name), '')
        food.update(code=f'fdc:{fdc_id}', gtin=code, name=name, name_ru=None,
                    brand=spellings.get(brands[fdc_id].casefold()) or None, category=slug, serving=serving,
                    serving_unit=unit, popularity=0, similar_code=similar or None, estimated_nutrients=0)
        records.append(food)

    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    target = out / NAME
    with open(target, 'wb') as raw, gzip.GzipFile(filename='', mode='wb', fileobj=raw, mtime=0) as packed:
        packed.write(('\t'.join(COLUMNS) + '\n').encode())
        for food in records:
            cells = (food[c] for c in COLUMNS)
            line = '\t'.join('' if v is None else f'{round(v, 3):g}' if isinstance(v, float) else str(v) for v in cells)
            packed.write((line + '\n').encode())
    manifest = {'rows': len(records), 'sha256': hashlib.sha256(target.read_bytes()).hexdigest()}
    (out / NAME.replace('.tsv.gz', '.json')).write_text(json.dumps(manifest) + '\n')
    return manifest, unmapped


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source')
    parser.add_argument('out_dir')
    parser.add_argument('--skip', help='off_products.tsv.gz whose barcodes are left out')
    parser.add_argument('--categories', help='usda category <tab> slug <tab> similar_code')
    parser.add_argument('--rules', help='category_rules.py with categories.csv beside it')
    args = parser.parse_args()
    csv.field_size_limit(10 ** 7)
    manifest, unmapped = build(args.source, args.out_dir, args.skip, args.categories, args.rules)
    print(json.dumps(manifest))
    print('unmapped categories:', sum(unmapped.values()), unmapped.most_common(10), file=sys.stderr)


if __name__ == '__main__':
    main()
