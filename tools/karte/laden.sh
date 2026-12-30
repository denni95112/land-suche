#!/bin/bash
# Lädt OpenStreetMap für Deutschland (rund 4,5 GB) und lässt nur Wasser, Wald und Brücken übrig: laden.sh <Ordner>
# Einmal im Jahr genügt. Braucht osmium-tool und rund 6 GB Platz.
set -euo pipefail
mkdir -p "$1" && cd "$1"
curl -sSL -C - --retry 5 -o de.osm.pbf https://download.geofabrik.de/europe/germany-latest.osm.pbf
osmium tags-filter --overwrite -o de-klein.osm.pbf de.osm.pbf nwr/natural=water,wood,coastline nwr/landuse=forest,reservoir,basin \
    w/waterway=river,canal,riverbank r/waterway=riverbank w/bridge w/man_made=bridge,pier
# Fähren und Tunnel, durch die man zu Fuß kommt
[ -s uebergaenge.json ] || curl -s --max-time 400 -A "karte-bauen/1.0" https://overpass-api.de/api/interpreter -o uebergaenge.json --data-urlencode 'data=[out:json][timeout:300];area["ISO3166-1"="DE"][admin_level=2]->.d;(way["route"="ferry"](area.d);way["highway"~"^(footway|pedestrian|cycleway|path|steps|service|living_street|residential|unclassified|tertiary|secondary|primary)$"]["tunnel"="yes"]["foot"!="no"](if:length()>150)(area.d););out geom tags;'
# Umriss von Deutschland, auf etwa einen Kilometer genau (grenze.json: [[[Breite, Länge], ...], ...])
[ -s grenze.raw ] || curl -s -A "karte-bauen/1.0" -o grenze.raw 'https://nominatim.openstreetmap.org/search?q=Deutschland&format=json&limit=1&featuretype=country&polygon_geojson=1&polygon_threshold=0.01'
