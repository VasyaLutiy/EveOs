"""Offline build step only. Input: CCP JSONL SDE build 3857798."""
import json
import sys
import zipfile
from pathlib import Path

archive = zipfile.ZipFile(sys.argv[1])
def rows(table):
    return map(json.loads, archive.open(table + ".jsonl"))

regions = {r["_key"]: r for r in rows("mapRegions")}
links = {(r["solarSystemID"], r["destination"]["solarSystemID"]) for r in rows("mapStargates")}
with Path(__file__).with_name("3857798.tsv").open("w", encoding="utf8") as out:
    for s in rows("mapSolarSystems"):
        region = regions[s["regionID"]]
        c = s.get("wormholeClassID", region.get("wormholeClassID"))
        sec = s.get("securityStatus", 0)
        kind = "unknown"
        if c in range(1, 7) or c in (12, 13):
            kind = f"c{c}"
        elif c in (7, 8, 9) and s["_key"] < 31000000:
            kind = "hs" if sec >= .45 else "ls" if sec > 0 else "ns"
        print(s["_key"], s["name"]["en"], region["name"]["en"], kind, sec, sep="\t", file=out)
    for a, b in sorted(links):
        if (b, a) in links:
            print(a, b, sep="\t", file=out)
