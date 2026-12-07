#!/usr/bin/env python3
"""Builds src/GlassOnTheStreet.Web/Data/stpaul-blocks.json.

St. Paul's crime feed (Crime_Incident_Report_-_Dataset) has no coordinates,
only a block label such as "4XX RANDOLPH AVE" or "130X UNIVERSITY AV W". This
file is what lets the importer place those rows, the same way MPD places its
own: at the midpoint of the block.

Source: the City of Saint Paul's AddressPoints_Active feature service, one
point per address with its house number, street and council ward. Points are
grouped by hundred-block and street exactly as the city spells them; matching
those spellings to the feed's (abbreviations, missing spaces, "7 ST" for
"7TH ST") is done in C# by StPaulBlockIndex, so there is one copy of that
logic and it is tested.

Each block records:
  h       hundred (house number // 100)
  s       street, as the city spells it: name, type, direction
  n       address points on the block
  c       midpoint [lng, lat], the mean of its points
  e       the points with the lowest and highest house number [[lng, lat], ...],
          used to place intersections ("SNELLING AVE AND UNIVERSITY")
  w       council ward most of its points are in, or null

Addresses change slowly. Rerun this and commit the result after ward
redistricting or once a year:  python3 tools/build_stpaul_blocks.py
"""
import collections, datetime, json, os, sys, time, urllib.parse, urllib.request

SERVICE = "https://services1.arcgis.com/9meaaHE3uiba0zr8/arcgis/rest/services/AddressPoints_Active/FeatureServer/0/query"
OUT = os.path.join(os.path.dirname(__file__), "..", "src", "GlassOnTheStreet.Web", "Data", "stpaul-blocks.json")
UA = {"User-Agent": "Mozilla/5.0 GlassOnTheStreet-build"}
PAGE = 1000


def fetch(params):
    url = SERVICE + "?" + urllib.parse.urlencode(params)
    for attempt in range(1, 6):
        try:
            data = json.loads(urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=120).read())
            if "error" not in data:
                return data
            print(f"  service error: {data['error']}", file=sys.stderr)
        except Exception as e:  # the public service drops connections now and then
            print(f"  attempt {attempt}: {e}", file=sys.stderr)
        time.sleep(2 * attempt)
    sys.exit(f"Could not read {url}")


def points():
    out, offset = [], 0
    while True:
        data = fetch({
            "where": "1=1", "outFields": "PROPHOUSENUMERIC,PROPSTREET,PROPSTREETTYPE,PROPSTREETDIRECTION,COUNCILWARD",
            "outSR": 4326, "returnGeometry": "true", "orderByFields": "OBJECTID",
            "resultOffset": offset, "resultRecordCount": PAGE, "f": "json",
        })
        features = data["features"]
        out += features
        offset += len(features)
        if len(features) < PAGE and not data.get("exceededTransferLimit"):
            return out


def clean(value):
    return " ".join((value or "").split()).upper()


def main():
    raw = points()
    groups = collections.defaultdict(list)
    for f in raw:
        a, g = f["attributes"], f.get("geometry")
        number, name = a.get("PROPHOUSENUMERIC"), clean(a.get("PROPSTREET"))
        if g is None or number is None or not name:
            continue
        street = " ".join(x for x in (name, clean(a.get("PROPSTREETTYPE")), clean(a.get("PROPSTREETDIRECTION"))) if x)
        ward = clean(a.get("COUNCILWARD"))
        groups[(int(number) // 100, street)].append((int(number), g["x"], g["y"], int(ward) if ward.isdigit() else None))

    blocks = []
    for (hundred, street), pts in sorted(groups.items(), key=lambda kv: (kv[0][1], kv[0][0])):
        pts.sort(key=lambda p: (p[0], p[1], p[2]))
        wards = collections.Counter(p[3] for p in pts if p[3] is not None)
        blocks.append({
            "h": hundred,
            "s": street,
            "n": len(pts),
            "c": [round(sum(p[1] for p in pts) / len(pts), 6), round(sum(p[2] for p in pts) / len(pts), 6)],
            "e": [[round(pts[0][1], 6), round(pts[0][2], 6)], [round(pts[-1][1], 6), round(pts[-1][2], 6)]],
            "w": wards.most_common(1)[0][0] if wards else None,
        })

    doc = {
        "source": "City of Saint Paul, AddressPoints_Active feature service",
        "retrievedOn": datetime.date.today().isoformat(),
        "points": sum(b["n"] for b in blocks),
        "blocks": blocks,
    }
    with open(OUT, "w") as fh:
        json.dump(doc, fh, separators=(",", ":"))
        fh.write("\n")
    print(f"{len(raw)} address points -> {len(blocks)} blocks, written to {os.path.normpath(OUT)}")


if __name__ == "__main__":
    main()
