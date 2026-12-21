#!/usr/bin/env python3
"""Fusiona los informes Cobertura de `dotnet test` y falla si la cobertura de líneas baja
del mínimo (ADR-0046).

Cada proyecto de pruebas produce su propio informe y todos miden las mismas clases, así que
promediarlos no sirve: una línea cuenta como cubierta si la ejecutó al menos uno.

Falla también si falta el informe de algún proyecto de pruebas: sin él, el total podría pasar
con los datos de los demás.

Uso: check-coverage.py <carpeta-de-resultados> <mínimo-global> [<módulo>=<mínimo> ...]
"""

import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

IGNORED = ("/Migrations/", "/obj/")


def merged_lines(results_dir):
    # Un nivel exacto: más adentro, el registro trx guarda copias de los mismos informes.
    reports = list(Path(results_dir).glob("*/coverage.cobertura.xml"))
    tests = Path(__file__).resolve().parent.parent / "tests"
    expected = sum("coverlet.collector" in p.read_text() for p in tests.glob("*/*.csproj"))
    if len(reports) != expected:
        sys.exit(
            f"::error::Hay {len(reports)} informes de cobertura en {results_dir} y se esperaban "
            f"{expected}, uno por proyecto de pruebas. Vacíe la carpeta y repita las pruebas."
        )

    hits = defaultdict(int)
    for report in reports:
        root = ET.parse(report).getroot()
        sources = [(s.text or "").rstrip("/") for s in root.iter("source")]
        for cls in root.iter("class"):
            name = cls.get("filename").replace("\\", "/")
            full = name if name.startswith("/") else f"{sources[0] if sources else ''}/{name}"
            start = full.find("/src/")
            if start < 0 or any(part in full for part in IGNORED):
                continue
            for line in cls.iter("line"):
                key = (full[start + 1 :], int(line.get("number")))
                hits[key] = max(hits[key], int(line.get("hits")))
    return len(reports), hits


def module_of(path):
    parts = path.split("/")
    return parts[2] if parts[1] in ("Modules", "Shared") else parts[1]


def main():
    if len(sys.argv) < 3:
        sys.exit(__doc__)

    minimums = {"TOTAL": float(sys.argv[2])}
    for item in sys.argv[3:]:
        name, value = item.split("=")
        minimums[name] = float(value)

    count, hits = merged_lines(sys.argv[1])
    totals = defaultdict(lambda: [0, 0])
    for (path, _), hit in hits.items():
        for key in ("TOTAL", module_of(path)):
            totals[key][0] += hit > 0
            totals[key][1] += 1

    unknown = set(minimums) - set(totals)
    if unknown:
        sys.exit(f"::error::Sin datos de cobertura para: {', '.join(sorted(unknown))}.")

    failed = False
    print(f"Informes fusionados: {count}")
    for name, (covered, total) in sorted(totals.items()):
        percent = 100 * covered / total
        minimum = minimums.get(name)
        below = minimum is not None and percent < minimum
        failed |= below
        print(f"{percent:6.2f}%  {name}" + (f"  (mínimo {minimum:g}%)" if minimum is not None else ""))
        if below:
            print(f"::error::{name}: cobertura {percent:.2f}% por debajo del mínimo {minimum:g}%.")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
