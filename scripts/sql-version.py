"""Resolve one stable driver release for all jobs in a workflow run."""

import json
import re
from urllib.request import urlopen


def releases(package):
    url = f"https://api.nuget.org/v3-flatcontainer/{package}/index.json"
    with urlopen(url, timeout=30) as response:
        versions = json.load(response)["versions"]
    return {v for v in versions if re.fullmatch(r"[0-9]+(?:\.[0-9]+){2,3}", v)}


if __name__ == "__main__":
    # Packages in a coordinated release can become visible at different times.
    common = releases("zonetree.sql") & releases("zonetree.sql.client") & releases("zonetree.sql.server")
    if not common:
        raise SystemExit("NuGet has no common stable release of ZoneTree.Sql, Client and Server.")
    print(max(common, key=lambda version: tuple(map(int, version.split(".")))))
