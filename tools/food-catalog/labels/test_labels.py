"""python3 -m unittest discover -s tools/food-catalog/labels"""

import unittest

from labels import parse_label, parse_product

KEFIR = ("Пищевая ценность на 100 г: жира\n2,5 г; белка — 3,0 г; углеводов — 4,0 г.\n"
         "Энергетическая ценность: 51 ккал/212 кДж.")


class ParseLabelTests(unittest.TestCase):
    def test_reads_russian_values_in_any_order(self):
        self.assertEqual(parse_label(KEFIR), (51, 3.0, 2.5, 4.0))

    def test_reads_kazakh_names_and_kilojoules_alone(self):
        label = "100 г: ақуыздар, г - 11,0; майлар, г - 19,2; көмірсулар, г - 1,6; 924,6 кДж"
        self.assertEqual(parse_label(label), (221.0, 11.0, 19.2, 1.6))

    def test_reads_a_zero_that_ocr_turned_into_a_letter(self):
        label = "на 100 мл: углеводы - 11 г, белки - Ог, жиры - 0 г; 45 ккал/190 кДж"
        self.assertEqual(parse_label(label), (45, 0.0, 0.0, 11.0))

    def test_rejects_values_that_do_not_fit_the_energy(self):
        self.assertIsNone(parse_label(KEFIR.replace("2,5 г", "25 г")))

    def test_rejects_a_table_read_column_by_column(self):
        self.assertIsNone(parse_label("100 г\nБелки\nЖиры\nУглеводы\n3 г\n2,5 г\n4 г\n51 ккал"))

    def test_rejects_a_table_with_several_columns(self):
        label = "per 100 g\nProtein\n2.1g\n3.1g\nFat\n5.3g\n7.4g\nCarbohydrates\n21.8g\n33.2g\n132 kcal"
        self.assertIsNone(parse_label(label))

    def test_rejects_values_without_a_per_100_basis(self):
        self.assertIsNone(parse_label(KEFIR.replace("на 100 г", "на порцию")))

    def test_drops_a_product_whose_photos_disagree(self):
        other = KEFIR.replace("2,5 г", "3,2 г").replace("51 ккал/212 кДж", "57 ккал")
        self.assertIsNone(parse_product([KEFIR, other]))
        self.assertEqual(parse_product([KEFIR, "no table here"]), (51, 3.0, 2.5, 4.0))


if __name__ == "__main__":
    unittest.main()
