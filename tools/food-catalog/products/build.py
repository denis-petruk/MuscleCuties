#!/usr/bin/env python3
"""Turns the Open Food Facts CSV export and collected brand records into catalog import files.

    build.py --off en.openfoodfacts.org.products.csv.gz [--brands DIR] [--labels off_products.labels.tsv.gz]
             [--skip brand_products.restaurants.tsv.gz] --out DIR

Writes off_products.tsv.gz and brand_products.tsv.gz, each with a .json holding rows and sha256.
The same inputs always give the same bytes.
"""
import argparse
import collections
import csv
import gzip
import hashlib
import html
import io
import json
import re
import unicodedata
from pathlib import Path

from category_rules import category

HERE = Path(__file__).parent
COLUMNS = ('code gtin name name_ru brand category kcal protein carbs fat fiber sugar salt '
           'iron vitamin_b12 vitamin_c vitamin_d vitamin_a vitamin_b6 folate calcium magnesium zinc potassium '
           'serving serving_unit popularity similar_code estimated_nutrients').split()
COUNTRIES = ('en:united-states', 'en:canada', 'en:russia', 'en:kazakhstan')
PREFIXES = ('46', '487')  # Russian and Kazakh barcodes
CYRILLIC = re.compile('[а-яё]', re.I)

ZERO_ENERGY_OK = {'water', 'coconut_water', 'soda', 'coffee', 'espresso', 'iced_coffee', 'tea', 'iced_tea', 'drink', 'sports_drink',
                  'sweetener', 'spices', 'vinegar', 'energy_drink', 'kombucha'}
# A powder keeps its category whatever flavour is named after it.
POWDER = re.compile(r'\b(?:whey|isolate|creatine)\b|сывороточный протеин')

# Catalog column -> export column, factor from the export's grams to mg or µg, highest believable value per 100 g.
MICRONUTRIENTS = {
    'iron': ('iron', 1e3, 100), 'vitamin_b12': ('vitamin-b12', 1e6, 1000), 'vitamin_c': ('vitamin-c', 1e3, 5000),
    'vitamin_d': ('vitamin-d', 1e6, 250), 'vitamin_a': ('vitamin-a', 1e6, 30000), 'vitamin_b6': ('vitamin-b6', 1e3, 200),
    'folate': ('folates', 1e6, 5000), 'calcium': ('calcium', 1e3, 4000), 'magnesium': ('magnesium', 1e3, 1500),
    'zinc': ('zinc', 1e3, 200), 'potassium': ('potassium', 1e3, 20000),
}

# USDA food (one of the built-in ones) whose vitamins stand in as an estimate. Other categories get none.
SIMILAR = dict(pair.split('=') for pair in '''
cottage_cheese=cottage_cheese_low_fat yogurt=greek_yogurt_plain_2 kefir=kefir_low_fat_plain
milk=milk_whole_3_25_milkfat_with_added_vitamin_d coconut_milk=nuts_coconut_milk_raw_liquid_expressed_from_grated_flesh
sour_cream=sour_cream_reduced_fat mozzarella=mozzarella_cheese_part_skim feta=cheese_feta parmesan=parmesan_cheese
cheese=cheese_cheddar_sharp butter=butter_without_salt eggs=eggs_whole_raw shrimp=shrimp_raw
shellfish=mussels_blue_cooked_moist_heat smoked_fish=smoked_salmon canned_tuna=tuna_canned_in_water
canned_fish=sardines_atlantic_canned_in_oil_drained salmon=salmon_cooked white_fish=cod_atlantic_raw
fish=trout_rainbow_cooked_dry_heat ham=turkey_ham_sliced tofu=firm_tofu_calcium_set tempeh=tempeh
minced_meat=ground_beef_90_lean chicken=chicken_breast_raw turkey=turkey_breast_meat_only_raw
lamb=lamb_leg_lean_only_cooked_roasted pork=pork_tenderloin_raw beef=beef_top_sirloin_lean_only_raw
peanut_butter=peanut_butter_natural nut_butter=nuts_almond_butter_plain tahini=sesame_seed_paste_tahini honey=honey
maple_syrup=maple_syrup oats=oats_rolled_dry tortilla=flour_tortilla_whole_wheat bun=rolls_hamburger_or_hotdog_plain
bread=bread_wheat_plain noodles=noodles_egg_dry_enriched pasta=pasta_dry_enriched buckwheat=buckwheat_groats_cooked
rice=brown_rice_cooked quinoa=quinoa_uncooked couscous=couscous_dry flour=wheat_flour_white_all_purpose_enriched_bleached
hummus=hummus pesto=pesto_sauce tomato_paste=tomato_paste tomato_sauce=marinara_sauce salsa=salsa_no_sugar_added
mustard=yellow_mustard soy_sauce=soy_sauce_made_from_soy_and_wheat_shoyu hot_sauce=hot_sauce_generic
vinegar=apple_cider_vinegar olive_oil=olive_oil chocolate=dark_chocolate_70 olives=olives_ripe_canned
canned_tomatoes=crushed_tomatoes_canned tomato=tomato_raw onion=onion_raw potato=potatoes_boiled_flesh_and_skin_without_salt
sweet_potato=sweet_potato_baked carrot=carrot_raw cucumber=cucumber_with_peel_raw pepper=red_bell_pepper_raw
cabbage=cabbage_raw broccoli=broccoli_raw cauliflower=cauliflower_raw zucchini=squash_summer_zucchini_includes_skin_raw
eggplant=eggplant_cooked_boiled_drained beet=beets_cooked_boiled_drained asparagus=asparagus_cooked_boiled_drained
leafy_greens=lettuce_romaine strawberry=strawberries_raw berries=blueberries_raw kiwi=kiwifruit_green_raw banana=banana_raw
orange=oranges_raw_navel apple=apples_raw_without_skin pear=pears_raw mango=mangos_raw
pineapple=pineapple_raw_all_varieties grapes=grapes_red_or_green_raw dates=dates_medjool
dried_fruit=apricots_dried_sulfured_uncooked walnuts=nuts_walnuts_english pistachios=nuts_pistachio_nuts_raw
nuts=nuts_almonds chia=chia_seeds sesame=seeds_sesame_seeds_whole_dried seeds=pumpkin_seeds
green_beans=beans_snap_green_cooked_boiled_drained chickpeas=chickpeas_cooked lentils=lentils_cooked
peas=peas_green_cooked_boiled beans=kidney_beans_red_mature_seeds_cooked_boiled avocado=avocado_raw
corn=corn_sweet_yellow_cooked_boiled garlic=garlic_raw coffee=coffee_brewed
cashew=nuts_cashew_nuts_raw black_beans=black_beans_cooked white_beans=cannellini_beans_cooked pinto_beans=pinto_beans_cooked
edamame=edamame_frozen_prepared sunflower_seeds=seeds_sunflower_seed_kernels_dried flax_seeds=seeds_flaxseed
hemp_seeds=seeds_hemp_seed_hulled butternut_squash=squash_winter_butternut_cooked_baked bok_choy=pak_choi_bok_choy_raw
kale=kale_raw spinach=spinach_raw green_pepper=peppers_sweet_green_raw raspberry=raspberries_raw ginger=ginger_root_raw
'''.split())
FOODS = HERE.parents[2] / 'src/MuscleCuties.Core/Domain/Nutrition/Planning/Data/foods.json'

# No estimate for sports nutrition, fortified food, sweeteners or complex ready meals.
NO_ESTIMATE = re.compile(r'protein|fortif|enriched|vitamin|supplement|meal-replacement|baby|energy-drink|sweetener|'
                         r'протеин|обогащ|витамин|whey|isolate|collagen|casein|creatine|gainer|гейнер|'
                         r'flavou?r|со вкусом')
READY_MEALS = {'meals', 'microwave-meals', 'frozen-ready-made-meals'}

# Categories used by the collected brand records.
BRAND_CATEGORIES = {
    'milk': 'milk', 'yogurt': 'yogurt', 'fermented_milk': 'kefir', 'cottage_cheese': 'cottage_cheese', 'cheese': 'cheese',
    'butter_cream': 'butter', 'ice_cream': 'ice_cream', 'meat': 'beef', 'sausage': 'sausage', 'fish': 'fish',
    'bread_bakery': 'bread', 'cereal_grain': 'grains', 'pasta': 'pasta', 'flour': 'flour', 'chocolate': 'chocolate',
    'candy': 'candy', 'biscuits_cakes': 'cookies', 'snacks': 'snack', 'drinks': 'drink', 'juice': 'juice', 'sauces': 'sauce',
    'oils': 'olive_oil', 'canned': 'grocery', 'frozen_ready': 'ready_meal', 'sports_nutrition': 'protein_powder',
    'sweeteners': 'sweetener', 'other': 'grocery',
}
BRAND_ALIASES = {
    'kirklandsignature': 'kirkland', 'traderjoes': 'traderjoes', 'wholefoodsmarket': 'wholefoods',
    '365wholefoodsmarket': 'wholefoods', '365': 'wholefoods', 'sproutsfarmersmarket': 'sprouts', 'простоквашино': 'простоквашино',
    'prostokvashino': 'простоквашино', 'вкусвилл': 'вкусвилл', 'vkusvill': 'вкусвилл',
}
TRANSLIT = dict(zip('абвгдеёжзийклмнопрстуфхцчшщъыьэюяәғқңөұүһі',
                    'a b v g d e e zh z i y k l m n o p r s t u f kh ts ch sh shch _ y _ e yu ya a g k n o u u h i'.split()))


def category_of(tags, name):
    found = category(tags, name)
    lower = name.lower()
    if found not in ('protein_bar', 'creatine') and POWDER.search(lower) and not re.search(r'\bbars?\b|батончик', lower):
        return 'protein_powder'
    return found


def clean(text, limit):
    text = html.unescape(text or '').replace('\\', '/')
    text = ''.join(' ' if unicodedata.category(c)[0] == 'C' else c for c in unicodedata.normalize('NFC', text))
    return ' '.join(text.split())[:limit].strip()


def number(value, maximum=100):
    try:
        result = float(value)
    except (TypeError, ValueError):
        return None
    return round(result, 1) if 0 <= result <= maximum else None


def normal_gtin(code):
    code = (code or '').strip()
    if not code.isascii() or not code.isdigit() or not 8 <= len(code) <= 14:
        return None
    if len(code) == 14:
        if code[0] != '0':
            return None
        code = code[1:]
    return code.zfill(13) if int(code) else None


def usable(row):
    """Four macros present, in range, with an energy that fits them."""
    kcal, protein, fat, carbs = (row.get(key) for key in ('kcal', 'protein', 'fat', 'carbs'))
    if None in (kcal, protein, fat, carbs) or protein + fat + carbs > 105:
        return False
    return abs(kcal - (4 * protein + 4 * carbs + 9 * fat)) <= max(30, 0.25 * kcal)


def brand_key(brand):
    plain = unicodedata.normalize('NFKD', brand.casefold())
    key = ''.join(c for c in plain if c.isalnum())
    return BRAND_ALIASES.get(key, key)


def slug(text):
    ascii_text = ''.join(TRANSLIT.get(c, c) for c in text.lower())
    ascii_text = unicodedata.normalize('NFKD', ascii_text).encode('ascii', 'ignore').decode()
    return re.sub('[^a-z0-9]+', '-', ascii_text).strip('-')


def serving(size, quantity):
    amount = number(quantity, 2000)
    if not amount or amount < 1:
        return None, ''
    return amount, 'ml' if re.search(r'ml\b|fl\.? ?oz|мл', (size or '').lower()) else 'g'


def may_estimate(name, tags=()):
    return not (READY_MEALS.intersection(tags) or NO_ESTIMATE.search(' '.join(sorted(tags) + [name.lower()])))


def label_micronutrients(raw):
    """Vitamins and minerals printed on the label; a missing or impossible value stays empty."""
    found = {}
    for column, (source, factor, maximum) in MICRONUTRIENTS.items():
        # The export names folate both ways.
        text = raw.get(f'{source}_100g') or (raw.get('vitamin-b9_100g') if column == 'folate' else None)
        try:
            value = round(float(text) * factor, 3)
        except (TypeError, ValueError):
            continue
        if 0 <= value <= maximum:
            found[column] = value
    return found


def off_rows(path):
    csv.field_size_limit(10 ** 9)
    with gzip.open(path, 'rt', encoding='utf-8', errors='replace', newline='\n') as file:
        header = file.readline().rstrip('\n').split('\t')
        for line in file:
            raw = dict(zip(header, line.rstrip('\n').split('\t')))
            gtin = normal_gtin(raw.get('code'))
            if not gtin:
                continue
            countries = raw.get('countries_tags', '').split(',')
            if not (any(c in countries for c in COUNTRIES) or raw['code'].startswith(PREFIXES) and len(raw['code']) == 13):
                continue
            name = clean(raw.get('product_name'), 200)
            if sum(c.isalpha() for c in name) < 2:
                continue
            kcal = number(raw.get('energy-kcal_100g'), 902)
            if kcal is None and not raw.get('energy-kcal_100g'):
                kj = number(raw.get('energy_100g'), 3775)
                kcal = None if kj is None else round(kj / 4.184, 1)
            row = {'gtin': gtin, 'name': name, 'kcal': kcal,
                   'protein': number(raw.get('proteins_100g')), 'fat': number(raw.get('fat_100g')),
                   'carbs': number(raw.get('carbohydrates_100g'))}
            if not usable(row):
                continue
            tags = {t.split(':', 1)[-1] for t in raw.get('categories_tags', '').split(',') if t}
            kind = category_of(tags, name)
            if not kcal and kind not in ZERO_ENERGY_OK:
                continue
            row.update(fiber=number(raw.get('fiber_100g')), sugar=number(raw.get('sugars_100g')),
                       salt=number(raw.get('salt_100g')), brand=clean(raw.get('brands', '').split(',')[0], 80),
                       category=kind, popularity=int(number(raw.get('unique_scans_n'), 10 ** 8) or 0),
                       estimate=may_estimate(name, tags), **label_micronutrients(raw))
            row['serving'], row['serving_unit'] = serving(raw.get('serving_size'), raw.get('serving_quantity'))
            yield row


def nutrients(raw):
    return {key: number(raw.get(key), 902 if key == 'kcal' else 100)
            for key in ('kcal', 'protein', 'fat', 'carbs', 'fiber', 'sugar', 'salt')}


def label_rows(path):
    """Open Food Facts rows whose numbers were read from the label photo, in the same columns as the output."""
    with gzip.open(path, 'rt', encoding='utf-8', newline='') as file:
        for raw in csv.DictReader(file, delimiter='\t', quoting=csv.QUOTE_NONE):
            gtin, name = normal_gtin(raw.get('gtin')), clean(raw.get('name'), 200)
            row = nutrients(raw)
            if gtin and name and usable(row):
                row.update(gtin=gtin, name=name, brand=clean(raw.get('brand'), 80), category=category_of((), name),
                           popularity=int(number(raw.get('popularity'), 10 ** 8) or 0), serving=None, serving_unit='',
                           estimate=may_estimate(name))
                yield row


def brand_lines(path):
    opened = gzip.open if path.suffix == '.gz' else open
    with opened(path, 'rt', encoding='utf-8') as file:
        return file.read().split('\n')


def same_food(brand, name):
    return brand_key(brand).removesuffix('usa'), brand_key(name)


def brand_rows(folder, skip=()):
    with open(HERE / 'categories.csv', encoding='utf-8') as file:
        slugs = {row['category'] for row in csv.DictReader(file)}
    paths = (p for p in Path(folder).rglob('*') if p.name.endswith(('.jsonl', '.jsonl.gz')))
    seen = set(skip)
    for path in sorted(paths):
        # Label values read from Open Food Facts come in through --labels instead: same licence, other table.
        if path.name.startswith('off-'):
            continue
        records = []
        for line in brand_lines(path):
            if not line.strip():
                continue
            try:
                raw = json.loads(line)
                records.append((clean(raw.get('name'), 200), clean(raw.get('brand'), 80), nutrients(raw), raw))
            except (ValueError, AttributeError):
                print(f'skipped a broken line in {path.name}')
        # Of the same food from several years the newest is kept.
        records.sort(key=lambda record: str(record[3].get('source_date') or ''), reverse=True)
        for name, brand, row, raw in records:
            # A serving without a weight cannot be turned into per 100 g.
            if not name or not brand or raw.get('per') == 'serving' or not usable(row):
                continue
            identity = same_food(brand, name)
            if raw.get('source_date') and identity in seen:
                continue
            seen.add(identity)
            kind = raw.get('category')
            found = category_of((), name)
            if kind == 'sweeteners':
                found = 'sweetener'
            elif kind == 'sports_nutrition' and found != 'protein_bar':
                found = 'protein_powder'
            elif kind in slugs and kind not in BRAND_CATEGORIES:
                found = kind
            elif found == 'grocery':
                found = BRAND_CATEGORIES.get(kind, 'grocery')
            row.update(gtin=normal_gtin(str(raw.get('barcode') or '')), name=name, brand=brand, category=found,
                       popularity=0, serving=number(raw.get('serving_g'), 2000),
                       serving_unit=('ml' if raw.get('per') == '100ml' else 'g') if raw.get('serving_g') else '',
                       estimate=kind not in ('sports_nutrition', 'sweeteners') and may_estimate(name))
            yield row


def stand_ins():
    foods = {f['slug']: f for f in json.loads(FOODS.read_text(encoding='utf-8'))}
    return {category: (f"fdc:{foods[name]['fdcId']}", foods[name]['per100g']['calories'])
            for category, name in SIMILAR.items()}


def finish(row, similar):
    name = row['name']
    row['name_ru'] = name if CYRILLIC.search(name) else ''
    code, energy = similar.get(row['category'], ('', 0))
    # A stand-in with far different energy is a different food.
    if not row.pop('estimate') or abs(energy - row['kcal']) > max(60, 0.6 * energy):
        code = ''
    row.update(similar_code=code, estimated_nutrients=0)


def build(off, brands, labels, skip=()):
    by_gtin = {}
    for row in off_rows(off):
        kept = by_gtin.get(row['gtin'])
        if kept is None or (row['popularity'], row['name']) > (kept['popularity'], kept['name']):
            by_gtin[row['gtin']] = row

    makers = {}
    for row in brand_rows(brands, skip) if brands else ():
        base = f"mfr:{slug(row['brand'])[:20] or 'brand'}:{slug(row['name'])}"
        identity = f"{row['name'].casefold()}|{row['gtin']}"
        digest = hashlib.sha256(identity.encode()).hexdigest()[:8]
        # The hash keeps the key stable and unique when names are cut or repeat.
        row['code'] = f'{base[:55]}-{digest}'
        makers.setdefault(row['code'], row)

    # Maker data wins over Open Food Facts for the same barcode.
    seen = {}
    for code in sorted(makers):
        gtin = makers[code]['gtin']
        if gtin and gtin in seen:
            del makers[code]
        elif gtin:
            seen[gtin] = code
            replaced = by_gtin.pop(gtin, None)
            if replaced:
                makers[code]['popularity'] = replaced['popularity']
                for column in MICRONUTRIENTS:
                    if column in replaced:
                        makers[code].setdefault(column, replaced[column])

    taken = {row['gtin'] for row in makers.values()}
    for row in label_rows(labels) if labels else ():
        if row['gtin'] not in taken:
            by_gtin.setdefault(row['gtin'], row)

    off_products = {f"off:{gtin}": {**row, 'code': f"off:{gtin}"} for gtin, row in by_gtin.items()}

    spellings = collections.defaultdict(collections.Counter)
    for row in (*off_products.values(), *makers.values()):
        if row['brand']:
            spellings[brand_key(row['brand'])][row['brand']] += 1
    # Most used spelling; on a tie the one that is not all capitals.
    chosen = {key: max(names, key=lambda n: (names[n], not n.isupper(), n)) for key, names in spellings.items()}

    similar = stand_ins()
    for row in (*off_products.values(), *makers.values()):
        row['brand'] = chosen.get(brand_key(row['brand']), row['brand']) if row['brand'] else ''
        finish(row, similar)

    return off_products, makers


def write(folder, table, rows):
    buffer = io.BytesIO()
    with gzip.GzipFile(filename='', mode='wb', fileobj=buffer, mtime=0) as packed:
        packed.write(('\t'.join(COLUMNS) + '\n').encode())
        for code in sorted(rows):
            values = (rows[code].get(column) for column in COLUMNS)
            line = '\t'.join('' if v is None else str(int(v)) if isinstance(v, float) and v.is_integer() else str(v)
                             for v in values)
            packed.write((line + '\n').encode())
    data = buffer.getvalue()
    (folder / f'{table}.tsv.gz').write_bytes(data)
    summary = {'rows': len(rows), 'sha256': hashlib.sha256(data).hexdigest()}
    (folder / f'{table}.json').write_text(json.dumps(summary) + '\n')
    print(table, summary)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--off', required=True)
    parser.add_argument('--brands')
    parser.add_argument('--labels')
    parser.add_argument('--skip', help='maker rows already in another import file')
    parser.add_argument('--out', required=True, type=Path)
    args = parser.parse_args()
    labels = args.labels if args.labels and Path(args.labels).exists() else None
    skip = set()
    if args.skip:
        with gzip.open(args.skip, 'rt', encoding='utf-8', newline='') as file:
            skip = {same_food(r['brand'], r['name']) for r in csv.DictReader(file, delimiter='\t', quoting=csv.QUOTE_NONE)}
    off_products, makers = build(args.off, args.brands, labels, skip)
    args.out.mkdir(parents=True, exist_ok=True)
    write(args.out, 'off_products', off_products)
    write(args.out, 'brand_products', makers)


if __name__ == '__main__':
    main()
