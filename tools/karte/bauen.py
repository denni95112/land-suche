#!/usr/bin/env python3
"""Draws water, woods and bridges of Germany into cells of about 25 m: bauen.py <de-klein.osm.pbf> <target> <uebergaenge.json>.
Needs osmium, numpy, pillow, scipy, shapely and brotli. Terrain.cs reads the file, both must agree about the grid.

0 land, 1 wood, 2 narrow water (canal, river: slow to cross), 3 wide water (can not be crossed on foot). Bridges, short ferries and tunnels are land.
"""
import collections, json, math, struct, sys
from concurrent.futures import ProcessPoolExecutor
import brotli, numpy as np, osmium, shapely
from PIL import Image, ImageDraw
from scipy import ndimage

WEST, SOUTH, ROWS, COLUMNS = 5.5, 47.0, 4500, 2800  # cells per degree
TILE_ROWS, TILE_COLUMNS, EAST, NORTH = ROWS // 10, COLUMNS // 10, 100, 83
BLOCK = 5  # tiles, are drawn together
EDGE = 8  # cells around a block, so that nothing changes at its border
WIDE = 2  # cells from the bank: from here on it is wide water
LAND, WOOD, NARROW, WIDE_WATER = range(4)


def cells(coordinates):
    return np.column_stack(((coordinates[:, 0] - WEST) * COLUMNS, (coordinates[:, 1] - SOUTH) * ROWS))


def touched(box):
    """Blocks in which something lies, box in cells."""
    size_x, size_y = BLOCK * TILE_COLUMNS, BLOCK * TILE_ROWS
    for y in range(max(0, int((box[1] - EDGE) // size_y)), min((NORTH - 1) // BLOCK, int((box[3] + EDGE) // size_y)) + 1):
        for x in range(max(0, int((box[0] - EDGE) // size_x)), min((EAST - 1) // BLOCK, int((box[2] + EDGE) // size_x)) + 1):
            yield y, x


FERRY = 3000  # metres, longer ones lead to an island and are in the timetable


def load(path, crossings):
    """By block: areas of wood and water with their holes, lines of water, bridges and coast."""
    blocks = collections.defaultdict(lambda: {"wood": [], "water": [], "stream": [], "bridge": [], "coast": []})
    wkb = osmium.geom.WKBFactory()
    counts = collections.Counter()
    coast = []

    def put(kind, geometry):
        points = shapely.transform(geometry, cells)
        counts[kind] += 1
        for block in touched(points.bounds):
            blocks[block][kind].append(points)

    for thing in osmium.FileProcessor(path).with_areas().with_locations(f"sparse_file_array,{path}.nodes"):
        tags = thing.tags
        try:
            if thing.is_area():
                if tags.get("natural") == "water" or tags.get("landuse") in ("reservoir", "basin") or tags.get("waterway") == "riverbank":
                    if tags.get("intermittent") == "yes" or tags.get("landuse") == "basin" and tags.get("natural") != "water":
                        continue  # mostly dry
                    kind = "water"
                elif tags.get("natural") == "wood" or tags.get("landuse") == "forest":
                    kind = "wood"
                else:
                    continue
                for polygon in shapely.from_wkb(bytes.fromhex(wkb.create_multipolygon(thing))).geoms:
                    if polygon.area * 111195 ** 2 * 0.63 > (900 if kind == "water" else 3000):
                        put(kind, polygon)
            elif thing.is_way():
                if "bridge" in tags and tags["bridge"] not in ("no", "abandoned", "proposed", "razed") and ("highway" in tags or "railway" in tags) or tags.get("man_made") in ("bridge", "pier"):
                    kind = "bridge"
                elif tags.get("waterway") in ("river", "canal"):
                    # Through a tunnel or under a road
                    if "tunnel" in tags and tags["tunnel"] != "no" or tags.get("intermittent") == "yes" or tags.get("disused") == "yes":
                        continue
                    kind = "stream"
                elif tags.get("natural") == "coastline":
                    kind = "coast"
                else:
                    continue
                line = shapely.from_wkb(bytes.fromhex(wkb.create_linestring(thing)))
                put(kind, line)
                if kind == "coast":
                    coast.append(line)
        except (RuntimeError, osmium.InvalidLocationError, shapely.errors.GEOSException):
            counts["broken"] += 1
    ferries = []
    for way in json.load(open(crossings))["elements"]:
        points = [(p["lon"], p["lat"]) for p in way["geometry"]]
        length = sum(math.hypot((a[0] - b[0]) * 70000, (a[1] - b[1]) * 111195) for a, b in zip(points, points[1:]))
        if len(points) < 2:
            continue
        if way["tags"].get("route") != "ferry":
            put("bridge", shapely.LineString(points))
            counts["tunnel"] += 1
        elif length <= FERRY and way["tags"].get("foot") != "no":
            ferries.append(points)
    for line in closing(coast):
        put("coast", line)
    print(dict(counts), file=sys.stderr, flush=True)
    return blocks, ferries


def closing(coast):
    """The map of Germany cuts the coast off in the Netherlands, in Denmark and in Poland. There an end is joined to the next begin,
    and what is left goes on straight out of the map. Otherwise the sea would run over the land."""
    loose = collections.Counter()
    for line in coast:
        loose[line.coords[0]] += 1
        loose[line.coords[-1]] -= 1
    begins, ends = [p for p, n in loose.items() if n > 0], [p for p, n in loose.items() if n < 0]
    for gap, end, begin in sorted((math.dist(end, begin), end, begin) for end in ends for begin in begins):
        if gap < 0.25 and end in ends and begin in begins:
            ends.remove(end)
            begins.remove(begin)
            yield shapely.LineString([end, begin])

    def outside(p):
        edges = {"west": p[0] < 7.5, "north": p[1] > 54.7, "east": p[0] > 14}
        assert sum(edges.values()) == 1, f"the coast is broken off at {p}"
        return (WEST, p[1]) if edges["west"] else (WEST + EAST / 10, p[1]) if edges["east"] else (p[0], SOUTH + NORTH / 10)

    for p in ends:
        yield shapely.LineString([p, outside(p)])
    for p in begins:
        yield shapely.LineString([outside(p), p])


def sea(lines, width, height):
    """The coastline has the land on its left. A region that it encloses is land or sea as a whole."""
    if not lines:
        return None
    wall = Image.new("L", (width, height))
    draw = ImageDraw.Draw(wall)
    for line in lines:
        draw.line([tuple(p) for p in line], fill=1, width=1)
    wall = np.array(wall) > 0
    votes = np.zeros((height, width), np.int32)
    for line in lines:
        for a, b in zip(line[:-1], line[1:]):
            step = b - a
            length = math.hypot(*step)
            if length == 0:
                continue
            side = np.array([step[1], -step[0]]) / length * 2.5  # to the right (y goes north)
            for part in np.arange(0.5, max(1, length)) / max(1, length):
                middle = a + step * part
                for sign in (1, -1):
                    x, y = (middle + sign * side).astype(int)
                    if 0 <= x < width and 0 <= y < height and not wall[y, x]:
                        votes[y, x] += sign
    if not votes.any():
        return None
    regions, count = ndimage.label(~wall)
    every = np.arange(count + 1)
    seas = ndimage.sum(votes > 0, regions, every)
    lands = ndimage.sum(votes < 0, regions, every)
    is_sea = (seas > lands)[regions]
    is_sea[wall] = False
    return is_sea


def draw(job):
    (row, column), things = job
    width, height = BLOCK * TILE_COLUMNS + 2 * EDGE, BLOCK * TILE_ROWS + 2 * EDGE
    origin = np.array([column * BLOCK * TILE_COLUMNS - EDGE, row * BLOCK * TILE_ROWS - EDGE])
    local = lambda ring: [tuple(p) for p in shapely.get_coordinates(ring) - origin]

    def areas(polygons):
        # The biggest first: an island in a lake can hold a pond
        image = np.zeros((height, width), bool)
        for polygon in polygons:
            box = polygon.bounds
            x0, y0 = max(0, int(box[0] - origin[0]) - 1), max(0, int(box[1] - origin[1]) - 1)
            x1, y1 = min(width, int(box[2] - origin[0]) + 2), min(height, int(box[3] - origin[1]) + 2)
            if x0 >= x1 or y0 >= y1:
                continue
            part = Image.new("1", (x1 - x0, y1 - y0))
            pen = ImageDraw.Draw(part)
            shift = lambda ring: [(x - x0, y - y0) for x, y in local(ring)]
            pen.polygon(shift(polygon.exterior), fill=1)
            for hole in polygon.interiors:
                if len(hole.coords) > 3:
                    pen.polygon(shift(hole), fill=0)
            image[y0:y1, x0:x1] |= np.array(part)
        return image

    result = np.zeros((height, width), np.uint8)
    result[areas(things["wood"])] = WOOD
    water = areas(things["water"])
    ocean = sea([shapely.get_coordinates(line) - origin for line in things["coast"]], width, height)
    if ocean is not None:
        water |= ocean
    streams = Image.new("1", (width, height))
    pen = ImageDraw.Draw(streams)
    for line in things["stream"]:
        pen.line(local(line), fill=1, width=2)  # two cells: no gap at the corners
    result[np.array(streams) | water] = NARROW
    # Wide is what has water on all sides, and everything of it up to the bank
    core = ndimage.binary_erosion(water, iterations=WIDE, border_value=1)
    result[ndimage.binary_dilation(core, iterations=WIDE) & water] = WIDE_WATER
    bridges = Image.new("1", (width, height))
    pen = ImageDraw.Draw(bridges)
    for line in things["bridge"]:
        pen.line(local(line), fill=1, width=2)
    bridges = np.array(bridges)
    # The ends of a bridge lie exactly on the bank, the drawn water can reach a cell farther
    bridges = ndimage.binary_dilation(bridges)
    result[bridges & (result >= NARROW)] = LAND
    result = result[EDGE:-EDGE, EDGE:-EDGE]
    tiles = []
    for y in range(BLOCK):
        for x in range(BLOCK):
            tile_row, tile_column = row * BLOCK + y, column * BLOCK + x
            if tile_row >= NORTH or tile_column >= EAST:
                continue
            tile = result[y * TILE_ROWS:(y + 1) * TILE_ROWS, x * TILE_COLUMNS:(x + 1) * TILE_COLUMNS].ravel()
            if tile.any():
                packed = tile[0::4] | tile[1::4] << 2 | tile[2::4] << 4 | tile[3::4] << 6
                tiles.append((tile_row * EAST + tile_column, brotli.compress(packed.tobytes(), quality=11, lgwin=18)))
    share = [int((result == kind).sum()) for kind in range(4)]
    # Sea on its edges, to go on in the blocks without a coast: north, south, east, west
    edges = None if ocean is None else [float(edge.mean()) > 0.5 for edge in (ocean[-1], ocean[0], ocean[:, -1], ocean[:, 0])]
    return (row, column), tiles, share, edges


def open_sea(edges):
    """Blocks without a coast are sea if they lie beside the sea. Everything else without a coast is land."""
    seas, checked = set(), dict(edges)
    todo = collections.deque(edges)
    while todo:
        row, column = todo.popleft()
        for i, (y, x) in enumerate(((1, 0), (-1, 0), (0, 1), (0, -1))):
            near = row + y, column + x
            if checked[row, column][i] and near not in checked and 0 <= near[0] * BLOCK < NORTH and 0 <= near[1] * BLOCK < EAST:
                seas.add(near)
                checked[near] = [True] * 4
                todo.append(near)
    return seas




def cross(tiles, ferries):
    """A short ferry from bank to bank is like a bridge. The long ones to the islands are also drawn in short pieces: those end in the water."""
    open_tiles, changed, count = {}, set(), 0

    def tile(x, y):
        i = y // TILE_ROWS * EAST + x // TILE_COLUMNS
        if i not in open_tiles:
            packed = np.frombuffer(brotli.decompress(tiles[i]), np.uint8) if i in tiles else np.zeros(TILE_ROWS * TILE_COLUMNS // 4, np.uint8)
            open_tiles[i] = np.stack([packed >> 2 * k & 3 for k in range(4)], 1).reshape(TILE_ROWS, TILE_COLUMNS)
        return i, open_tiles[i]

    def is_bank(x, y):
        around = [tile(x + dx, y + dy)[1][(y + dy) % TILE_ROWS, (x + dx) % TILE_COLUMNS] for dx in range(-5, 6) for dy in range(-5, 6)]
        return any(ground != WIDE_WATER for ground in around)

    for points in ferries:
        line = cells(np.array(points))
        ends = [tuple(int(v) for v in line[k]) for k in (0, -1)]
        if not all(is_bank(*end) for end in ends):
            continue
        count += 1
        for a, b in zip(line[:-1], line[1:]):
            for part in np.linspace(0, 1, int(max(abs(b - a)) * 2) + 2):
                x, y = (int(v) for v in a + (b - a) * part)
                for dx in (-1, 0, 1):
                    for dy in (-1, 0, 1):
                        i, ground = tile(x + dx, y + dy)
                        if ground[(y + dy) % TILE_ROWS, (x + dx) % TILE_COLUMNS] >= NARROW:
                            ground[(y + dy) % TILE_ROWS, (x + dx) % TILE_COLUMNS] = LAND
                            changed.add(i)
    for i in changed:
        flat = open_tiles[i].ravel()
        tiles[i] = brotli.compress((flat[0::4] | flat[1::4] << 2 | flat[2::4] << 4 | flat[3::4] << 6).tobytes(), quality=11, lgwin=18)
    return count


if __name__ == "__main__":
    blocks, ferries = load(sys.argv[1], sys.argv[3])
    tiles, shares, edges = {}, np.zeros(4, np.int64), {}
    with ProcessPoolExecutor(6) as pool:
        for block, done, share, edge in pool.map(draw, list(blocks.items()), chunksize=1):
            tiles.update(done)
            shares += share
            if edge:
                edges[block] = edge
    water = brotli.compress(b"\xff" * (TILE_ROWS * TILE_COLUMNS // 4), quality=11, lgwin=18)
    seas = open_sea(edges)
    for row, column in seas:
        for y in range(row * BLOCK, min(NORTH, (row + 1) * BLOCK)):
            for x in range(column * BLOCK, min(EAST, (column + 1) * BLOCK)):
                tiles[y * EAST + x] = water
    print("open sea:", [(round(SOUTH + row * BLOCK / 10, 1), round(WEST + column * BLOCK / 10, 1)) for row, column in sorted(seas)], file=sys.stderr)
    print(f"{cross(tiles, ferries)} of {len(ferries)} short ferries", file=sys.stderr)
    index, body, offset = bytearray(), bytearray(), 8 + EAST * NORTH * 8
    for i in range(EAST * NORTH):
        data = tiles.get(i, b"")
        index += struct.pack("<Ii", offset + len(body) if data else 0, len(data))
        body += data
    with open(sys.argv[2], "wb") as file:
        file.write(b"LAND0001" + index + body)
    print(f"{len(tiles)} tiles, {(offset + len(body)) / 1e6:.1f} MB, shares {shares / shares.sum()}", file=sys.stderr)
