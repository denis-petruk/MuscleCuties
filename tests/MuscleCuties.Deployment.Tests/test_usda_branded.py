#!/usr/bin/env python3
"""USDA Branded reader on a tiny synthetic archive."""
import csv
import gzip
import importlib.util
import io
from pathlib import Path
import tempfile
import unittest
import zipfile

SPEC = importlib.util.spec_from_file_location(
    'usda_branded', Path(__file__).resolve().parents[2] / 'tools/food-catalog/usda_branded/read.py')
reader = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(reader)


def table(header, *lines):
    text = io.StringIO()
    writer = csv.writer(text)
    writer.writerow(header)
    writer.writerows(lines)
    return text.getvalue()


class UsdaBrandedTests(unittest.TestCase):
    def test_latest_usable_record_per_new_barcode_is_written(self):
        header = ('fdc_id', 'brand_owner', 'brand_name', 'gtin_upc', 'serving_size', 'serving_size_unit',
                  'branded_food_category', 'modified_date', 'available_date', 'market_country', 'discontinued_date')
        foods = [(1, 'O', 'ACME', '00012345678905', '150', 'GRM', 'Yogurt', '2020', '', 'United States', ''),
                 (2, 'O', 'ACME', '012345678905', '150', 'GRM', 'Yogurt', '2024', '', 'United States', ''),
                 (3, 'O', 'ACME', '036000291452', '', '', 'Yogurt', '2024', '', 'United States', ''),
                 (4, 'O', 'ACME', '049000028911', '', '', 'Yogurt', '2024', '', 'United States', '')]
        # 3 is already in Open Food Facts; 4 claims far less energy than its macros hold.
        nutrients = [(i, n, v) for i, kcal in ((1, 60), (2, 61), (3, 61), (4, 5))
                     for n, v in ((1008, kcal), (1003, 10), (1005, 4), (1004, 0.5), (1093, 40), (1110, 80))]
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            with zipfile.ZipFile(root / 'a.zip', 'w') as archive:
                archive.writestr('x/branded_food.csv', table(header, *foods))
                archive.writestr('x/food.csv', table(('fdc_id', 'description'),
                                                     *((f[0], "GREEK YOGURT, CAN'T STOP") for f in foods)))
                archive.writestr('x/food_nutrient.csv', table(('fdc_id', 'nutrient_id', 'amount'), *nutrients))
            with gzip.open(root / 'off.tsv.gz', 'wt') as stream:
                stream.write('code\tgtin\noff:0036000291452\t36000291452\n')
            (root / 'categories.tsv').write_text('Yogurt\tyogurt\tfdc:170903\n')

            manifest, _ = reader.build(root / 'a.zip', root / 'out', root / 'off.tsv.gz', root / 'categories.tsv')
            written = (root / 'out' / reader.NAME).read_bytes()
            again, _ = reader.build(root / 'a.zip', root / 'out', root / 'off.tsv.gz', root / 'categories.tsv')

        self.assertEqual(manifest, again)
        header_line, *lines = gzip.decompress(written).decode().splitlines()
        self.assertEqual(1, len(lines))
        row = dict(zip(header_line.split('\t'), lines[0].split('\t')))
        self.assertEqual(
            ('fdc:2', '12345678905', "Greek Yogurt, Can't Stop", 'Acme', 'yogurt', '0.1', '2', '', 'g', 'fdc:170903'),
            tuple(row[k] for k in ('code', 'gtin', 'name', 'brand', 'category', 'salt', 'vitamin_d', 'iron',
                                   'serving_unit', 'similar_code')))


if __name__ == '__main__':
    unittest.main()
