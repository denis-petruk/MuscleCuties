#!/usr/bin/env python3
"""The product file builder on a few made-up rows."""
import csv
import gzip
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[2] / 'tools/food-catalog/products/build.py'
HEADER = ('code product_name brands categories_tags countries_tags serving_size serving_quantity unique_scans_n '
          'energy-kcal_100g energy_100g proteins_100g fat_100g carbohydrates_100g calcium_100g iron_100g').split()


def off_row(code, name, brand='', tags='', country='en:united-states', kcal='60', protein='10', fat='0', carbs='4',
            calcium='', iron=''):
    return [code, name, brand, tags, country, '1 cup (227 g)', '227', '3', kcal, '', protein, fat, carbs, calcium, iron]


class ProductFileTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def build(self, rows, brands=(), labels=()):
        with gzip.open(self.root / 'off.csv.gz', 'wt', encoding='utf-8') as file:
            file.writelines('\t'.join(row) + '\n' for row in (HEADER, *rows))
        folder = self.root / 'brands'
        folder.mkdir(exist_ok=True)
        (folder / 'maker.jsonl').write_text(''.join(json.dumps(r, ensure_ascii=False) + '\n' for r in brands), encoding='utf-8')
        columns = ('gtin', 'name', 'brand', 'kcal', 'protein', 'fat', 'carbs')
        with gzip.open(self.root / 'labels.tsv.gz', 'wt', encoding='utf-8') as file:
            file.writelines('\t'.join(str(r.get(c, '')) for c in columns) + '\n'
                            for r in ({c: c for c in columns}, *labels))
        subprocess.run([sys.executable, str(SCRIPT), '--off', str(self.root / 'off.csv.gz'), '--brands', str(folder),
                        '--labels', str(self.root / 'labels.tsv.gz'), '--out', str(self.root / 'out')], check=True, capture_output=True)
        tables = {}
        for table in ('off_products', 'brand_products'):
            with gzip.open(self.root / 'out' / f'{table}.tsv.gz', 'rt', encoding='utf-8') as file:
                tables[table] = {r['name']: r for r in csv.DictReader(file, delimiter='\t', quoting=csv.QUOTE_NONE)}
        return tables['off_products'], tables['brand_products']

    def test_rows_are_filtered_named_and_categorised(self):
        off, _ = self.build([
            off_row('818290010469', 'Greek Yogurt Plain', 'CHOBANI', 'en:dairies,en:yogurts', calcium='0.112', iron='5'),
            off_row('0818290010476', 'Vanilla yogurt', 'Chobani', 'en:yogurts'),
            off_row('0818290010483', 'Peach yogurt', 'Chobani'),
            off_row('4600000000017', 'Молочный шоколад', country='en:russia', kcal='550', protein='6', fat='35', carbs='52'),
            off_row('0000000000024', 'Protein bar', tags='en:protein-bars', kcal='350', protein='30', fat='10', carbs='35'),
            off_row('0000000000031', 'Wrong energy', kcal='500'),
            off_row('0000000000048', 'Sold in France', country='en:france'),
        ])
        self.assertEqual(5, len(off))
        yogurt = off['Greek Yogurt Plain']
        self.assertEqual(('off:0818290010469', '0818290010469', 'Chobani', 'yogurt', 'fdc:170903', '227', 'g'),
                         tuple(yogurt[k] for k in ('code', 'gtin', 'brand', 'category', 'similar_code', 'serving', 'serving_unit')))
        # Label values come in grams and are stored in mg; an impossible one is dropped.
        self.assertEqual(('112', '', ''), (yogurt['calcium'], yogurt['iron'], yogurt['zinc']))
        self.assertEqual('yogurt', off['Peach yogurt']['category'])
        self.assertEqual(('chocolate', 'Молочный шоколад'), (off['Молочный шоколад']['category'], off['Молочный шоколад']['name_ru']))
        self.assertEqual(('protein_bar', ''), (off['Protein bar']['category'], off['Protein bar']['similar_code']))

    def test_maker_record_replaces_the_same_barcode_and_label_record_stays_in_the_off_table(self):
        record = {'brand': 'FoodMaster', 'name': 'Кефир 2,5%', 'barcode': '4870000000017', 'category': 'fermented_milk',
                  'kcal': 52, 'protein': 2.9, 'fat': 2.5, 'carbs': 4.5}
        label = dict(brand='', name='Вафли', gtin='4870000000024', kcal=533, protein=4.9, fat=30.2, carbs=60.4)
        off, makers = self.build(
            [off_row('4870000000017', 'Кефир', country='en:kazakhstan', kcal='52', protein='2.9', fat='2.5', carbs='4.5')],
            [record], [label])
        self.assertEqual(['Вафли'], list(off))
        kefir = makers['Кефир 2,5%']
        self.assertRegex(kefir['code'], r'^mfr:foodmaster:kefir-2-5-[0-9a-f]{8}$')
        self.assertEqual(('kefir', '3'), (kefir['category'], kefir['popularity']))
        first = (self.root / 'out' / 'off_products.tsv.gz').read_bytes()
        self.build([], [record], [label])
        self.build([off_row('4870000000017', 'Кефир', country='en:kazakhstan', kcal='52', protein='2.9', fat='2.5', carbs='4.5')],
                   [record], [label])
        self.assertEqual(first, (self.root / 'out' / 'off_products.tsv.gz').read_bytes())

    def test_restaurant_records_keep_the_newest_year_and_need_a_weight(self):
        item = {'brand': 'Wawa', 'name': 'Latte', 'per': '100ml', 'category': 'latte', 'source_date': '2017',
                'kcal': 60, 'protein': 3, 'fat': 3, 'carbs': 5}
        newer = dict(item, source_date='2018', kcal=62)
        unweighed = dict(item, name='Mocha', per='serving')
        _, makers = self.build([], [item, newer, unweighed])
        self.assertEqual([('Latte', '62')], [(name, row['kcal']) for name, row in makers.items()])


if __name__ == '__main__':
    unittest.main()
