"""Check that each EF configuration ran the same cases with the same outcomes."""

from collections import Counter
from pathlib import Path
import sys
import xml.etree.ElementTree as ET


def outcomes(path):
    results = Counter()
    for _, node in ET.iterparse(path):
        if node.tag.endswith("}UnitTestResult"):
            results[node.attrib["testName"], node.attrib["outcome"]] += 1
        node.clear()
    if not results:
        raise SystemExit(f"No specification results in {path}")
    return results


def compare(reference, paths):
    expected = outcomes(reference)
    for path in paths:
        actual = outcomes(path)
        if expected != actual:
            raise SystemExit(
                f"Specification results differ between {reference} and {path}\n"
                f"Missing from {path}: {(expected - actual).most_common(10)}\n"
                f"Missing from {reference}: {(actual - expected).most_common(10)}"
            )
    print(f"Matched {expected.total()} specification results across {len(paths) + 1} configurations.")


if __name__ == "__main__":
    files = [Path(arg) for arg in sys.argv[1:]]
    if len(files) != 4:
        raise SystemExit("Expected four specification TRX files")
    compare(files[0], files[1:])
