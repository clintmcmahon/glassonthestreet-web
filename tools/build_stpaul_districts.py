#!/usr/bin/env python3
"""Builds src/GlassOnTheStreet.Web/Data/stpaul-districts.json.

St. Paul's 17 district councils, which the city's crime feed uses as its
neighborhoods. Together they cover the whole city, so the same file answers
"is this point in St. Paul?" and "which district is it in?" for a resident
report.

  Boundaries:  City of Saint Paul District_Councils feature service, in WGS84,
               generalized to about 3 meters like tools/build_wards.py
  Names:       the crime feed's own NEIGHBORHOOD_NAME for each district number
               ("9 - West Seventh" -> "West Seventh"), not the boundary layer's
               ("West Seventh - Fort Road"), so a resident report and the
               city's rows for the same district carry the same name

District lines rarely change. Rerun and commit if they do:
  python3 tools/build_stpaul_districts.py
"""
import collections, datetime, json, os, re, sys, time, urllib.parse, urllib.request

CITY = "https://services1.arcgis.com/9meaaHE3uiba0zr8/arcgis/rest/services/"
OUT = os.path.join(os.path.dirname(__file__), "..", "src", "GlassOnTheStreet.Web", "Data", "stpaul-districts.json")
UA = {"User-Agent": "Mozilla/5.0 GlassOnTheStreet-build"}


def fetch(path, params):
    url = CITY + path + "?" + urllib.parse.urlencode(params)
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


def feed_names():
    """The name the crime feed uses most for each district number, without its "N - " prefix."""
    data = fetch("Crime_Incident_Report_-_Dataset/FeatureServer/0/query", {
        "where": "DATE >= DATE '2024-01-01'",
        "groupByFieldsForStatistics": "NEIGHBORHOOD_NUMBER,NEIGHBORHOOD_NAME",
        "outStatistics": json.dumps([{"statisticType": "count", "onStatisticField": "ObjectId", "outStatisticFieldName": "n"}]),
        "f": "json",
    })
    counts = collections.defaultdict(collections.Counter)
    for f in data["features"]:
        a = f["attributes"]
        if a["NEIGHBORHOOD_NUMBER"] is None or not a["NEIGHBORHOOD_NAME"]:
            continue
        # The feed pairs a number with its neighbor's name on a handful of rows; the name's own prefix is the truth.
        m = re.match(r"^\s*(\d+)\s*-\s*(.+?)\s*$", a["NEIGHBORHOOD_NAME"])
        if m:
            counts[int(m.group(1))][m.group(2)] += a["n"]
    return {number: names.most_common(1)[0][0] for number, names in counts.items()}


def main():
    names = feed_names()
    data = fetch("District_Councils/FeatureServer/0/query", {
        "where": "1=1", "outFields": "districtnumber,planningdistrictname", "outSR": 4326, "f": "geojson",
        "maxAllowableOffset": 0.00003, "geometryPrecision": 5,
    })
    districts = []
    for f in sorted(data["features"], key=lambda f: int(f["properties"]["districtnumber"])):
        number = int(f["properties"]["districtnumber"])
        if number not in names:
            sys.exit(f"District {number} ({f['properties']['planningdistrictname']}) has no name in the crime feed")
        districts.append({"number": number, "name": names[number], "geometry": f["geometry"]})

    if len(districts) != 17:
        sys.exit(f"Expected 17 district councils, got {len(districts)}")

    doc = {
        "source": "City of Saint Paul, District_Councils feature service; names from the Crime Incident Report dataset",
        "retrievedOn": datetime.date.today().isoformat(),
        "districts": districts,
    }
    with open(OUT, "w") as fh:
        json.dump(doc, fh, separators=(",", ":"))
        fh.write("\n")
    print(f"{len(districts)} districts written to {os.path.normpath(OUT)}")
    for d in districts:
        print(f"  {d['number']:>2} {d['name']}")


if __name__ == "__main__":
    main()
