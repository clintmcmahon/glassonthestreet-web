#!/usr/bin/env python3
"""Builds src/GlassOnTheStreet.Web/Data/stpaul-wards.json.

St. Paul's seven council wards, as drawn in the 2022 redistricting.

  Boundaries:  City of Saint Paul Council_Ward feature service, in WGS84, generalized to
               about 3 meters like tools/build_wards.py. Council_Wards_2022 holds the same
               shapes, vertex for vertex; Council_Ward is the copy the city still edits.
  Labels:      the point inside each ward farthest from its edge, as in tools/build_wards.py

The layer also carries council member names, but they lag the city's pages (in Dec 2026
it still listed Ward 4's previous member), so names stay in the hand-checked
Data/stpaul-council.json and this file holds shapes only.

Ward lines change only after redistricting (next after the 2030 Census). Rerun and commit then:
  python3 tools/build_stpaul_wards.py
"""
import datetime, json, math, os, sys, time, urllib.parse, urllib.request

LAYER = "https://services1.arcgis.com/9meaaHE3uiba0zr8/arcgis/rest/services/Council_Ward/FeatureServer/0/query"
OUT = os.path.join(os.path.dirname(__file__), "..", "src", "GlassOnTheStreet.Web", "Data", "stpaul-wards.json")
UA = {"User-Agent": "Mozilla/5.0 GlassOnTheStreet-build"}


def fetch(params):
    url = LAYER + "?" + urllib.parse.urlencode(params)
    for attempt in range(1, 6):
        try:
            data = json.loads(urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=120).read())
            if "error" not in data:
                return data
            print(f"  service error: {data['error']}", file=sys.stderr)
        except Exception as e:
            print(f"  attempt {attempt}: {e}", file=sys.stderr)
        time.sleep(2 * attempt)
    sys.exit(f"Could not read {url}")


# The label helpers below are tools/build_wards.py's, copied: that script runs on import.

def polygons(geometry):
    return geometry["coordinates"] if geometry["type"] == "MultiPolygon" else [geometry["coordinates"]]


def inside(x, y, ring):
    c = False
    j = len(ring) - 1
    for i in range(len(ring)):
        xi, yi = ring[i]
        xj, yj = ring[j]
        if (yi > y) != (yj > y) and x < (xj - xi) * (y - yi) / (yj - yi) + xi:
            c = not c
        j = i
    return c


def in_polygon(x, y, poly):
    return inside(x, y, poly[0]) and not any(inside(x, y, hole) for hole in poly[1:])


def dist_to_edge(x, y, poly):
    best = float("inf")
    for ring in poly:
        for (x1, y1), (x2, y2) in zip(ring, ring[1:]):
            dx, dy = x2 - x1, y2 - y1
            t = 0 if dx == dy == 0 else max(0, min(1, ((x - x1) * dx + (y - y1) * dy) / (dx * dx + dy * dy)))
            best = min(best, math.hypot(x - (x1 + t * dx), y - (y1 + t * dy)))
    return best


def label_point(geometry):
    """The point inside the ward farthest from its edge (a grid search), so the label never lands outside a bent ward."""
    best, best_d = None, -1
    for poly in polygons(geometry):
        xs = [p[0] for p in poly[0]]
        ys = [p[1] for p in poly[0]]
        steps = 60
        for i in range(steps + 1):
            for j in range(steps + 1):
                x = min(xs) + (max(xs) - min(xs)) * i / steps
                y = min(ys) + (max(ys) - min(ys)) * j / steps
                if in_polygon(x, y, poly):
                    d = dist_to_edge(x, y, poly)
                    if d > best_d:
                        best, best_d = (round(x, 5), round(y, 5)), d
    return list(best)


def main():
    data = fetch({
        "where": "1=1", "outFields": "district", "outSR": 4326, "f": "geojson",
        "maxAllowableOffset": 0.00003, "geometryPrecision": 5,
    })
    wards = []
    for f in sorted(data["features"], key=lambda f: int(f["properties"]["district"])):
        wards.append({"ward": int(f["properties"]["district"]), "label": label_point(f["geometry"]), "geometry": f["geometry"]})

    if [w["ward"] for w in wards] != list(range(1, 8)):
        sys.exit(f"Expected wards 1-7, got {[w['ward'] for w in wards]}")

    doc = {
        "source": "City of Saint Paul, Council_Ward feature service (2022 redistricting)",
        "retrievedOn": datetime.date.today().isoformat(),
        "wards": wards,
    }
    with open(OUT, "w") as fh:
        json.dump(doc, fh, separators=(",", ":"))
        fh.write("\n")
    print(f"{len(wards)} wards written to {os.path.normpath(OUT)} ({os.path.getsize(OUT):,} bytes)")
    for w in wards:
        print(f"  Ward {w['ward']}: label {w['label']}")


if __name__ == "__main__":
    main()
