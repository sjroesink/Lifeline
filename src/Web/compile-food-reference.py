"""Build the bundled nutrient reference from the USDA SR Legacy April 2018 CSV archive."""

import argparse
import csv
import hashlib
import io
import json
from pathlib import Path
from zipfile import ZipFile


ARCHIVE_SHA256 = "b80817294b8850530aaedf2e515c02593b1824f763a0ff356e5c2081643e6fd0"
PREFIX = "FoodData_Central_sr_legacy_food_csv_2018-04/"
NUTRIENTS = {"1008": "kcal", "1003": "protein", "1005": "carbs", "1004": "fat"}
OUTPUT = Path(__file__).parent / "src" / "sr-legacy-2018-04.json"


def records(archive, table):
    with archive.open(PREFIX + table + ".csv") as stream:
        yield from csv.DictReader(io.TextIOWrapper(stream, encoding="utf-8-sig"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    args = parser.parse_args()
    if hashlib.sha256(args.archive.read_bytes()).hexdigest() != ARCHIVE_SHA256:
        parser.error("Unexpected source archive checksum.")
    with ZipFile(args.archive) as archive:
        foods = {
            row["fdc_id"]: {"id": int(row["fdc_id"]), "name": row["description"]}
            for row in records(archive, "food")
        }
        for row in records(archive, "food_nutrient"):
            key = NUTRIENTS.get(row["nutrient_id"])
            if key and row["amount"] != "":
                food = foods[row["fdc_id"]]
                amount = float(row["amount"])
                if key in food or not 0 <= amount <= (1000 if key == "kcal" else 100):
                    raise ValueError(f"Unexpected {key} value for FDC {food['id']}.")
                food[key] = int(amount) if amount.is_integer() else amount
        for row in records(archive, "food_portion"):
            quantity = float(row["amount"])
            if quantity == 0:
                continue  # These source rows do not give a usable reference quantity.
            weight = float(row["gram_weight"])
            if not (quantity > 0 and weight > 0 and row["modifier"].strip() and row["measure_unit_id"] == "9999"):
                raise ValueError(f"Unexpected household measure in portion {row['id']}.")
            foods[row["fdc_id"]].setdefault("portions", []).append({
                "id": int(row["id"]), "description": row["modifier"],
                "amount": int(quantity) if quantity.is_integer() else quantity,
                "grams": int(weight) if weight.is_integer() else weight,
            })
    items = sorted(foods.values(), key=lambda food: (food["name"].casefold(), food["id"]))
    lines = [json.dumps(food, ensure_ascii=False, separators=(",", ":")) for food in items]
    OUTPUT.write_text("[\n" + ",\n".join(lines) + "\n]\n", encoding="utf-8", newline="\n")
    print(f"Compiled {len(items)} foods.")


if __name__ == "__main__":
    main()
