"""Bake a scenario's background photo for the game, from a web map tile service.

The game draws a scenario map over a photo the way the real_flood_sim visualizer does. Rather
than fetch hundreds of map tiles in every session, this script downloads them once, cuts the
photo to the package's grid and saves it as JPEG chunks next to the package:

    Scenarios/<name>.scenario.json      the package (read: grid size and bounds)
    Scenarios/<name>.basemap/           written here
        basemap.json                    what the game reads first
        chunk_<cy>_<cx>.jpg             the photo, chunkCells x chunkCells cells each

The game finds the folder from config.json scenarioUrl (".scenario.json" -> ".basemap/"). Without
it the map is drawn with the visualizer's colours and no photo.

The grid is linear in longitude and latitude (the package's "local equirectangular" grid), and the
tiles are Web Mercator, so each output pixel is placed by its own longitude and latitude, as the
visualizer does. The zoom level is the coarsest whose pixels are no larger than the output's.

Example (Cedar Rapids, Linn County's 2008 photos at normal river level; the address and credit are the
"photos2008" entry of visualizer.basemaps in real_flood_sim/scenarios/cedar-rapids-2008/scenario.json):

    python tools/bake_scenario_basemap.py Assets/StreamingAssets/Scenarios/cedar-rapids-2008.scenario.json \\
        --tiles "https://tiles.arcgis.com/tiles/i14SLLmXo7Hn9vNc/arcgis/rest/services/Imagery2008/MapServer/tile/{z}/{y}/{x}" \\
        --name "2008 aerial photos, normal river level" \\
        --attribution "Aerial photos: Linn County, Iowa GIS, 2008 imagery. Not for sale or resale."

Needs numpy and Pillow (the repo's .venv has both). Downloaded tiles are cached outside the
project (--cache), so a rerun with other settings doesn't download them again. The output goes
under StreamingAssets, which every build copies: check the photo's terms before a build leaves
this machine.
"""
import argparse
import concurrent.futures
import datetime
import hashlib
import io
import json
import math
import os
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path

import numpy as np
from PIL import Image

FORMAT = 1
USER_AGENT = "scenario-basemap-bake/1.0"
EARTH_M_PER_PX_Z0 = 156543.03392804097    # Web Mercator metres per pixel at zoom 0 on the equator (256 px tiles)


def tile_x(lon, n):
    return (lon + 180.0) / 360.0 * n


def tile_y(lat, n):
    a = math.radians(lat)
    return (1.0 - math.log(math.tan(a) + 1.0 / math.cos(a)) / math.pi) / 2.0 * n


def auto_zoom(metres_per_px, centre_lat, max_zoom):
    """The coarsest zoom whose pixels are no larger than the output's."""
    for z in range(0, max_zoom + 1):
        if EARTH_M_PER_PX_Z0 * math.cos(math.radians(centre_lat)) / 2 ** z <= metres_per_px:
            return z
    return max_zoom


def fetch(url, cache_file, retries=3):
    """The tile's bytes, or None when the service has no tile there (404)."""
    if cache_file.exists():
        data = cache_file.read_bytes()
        return data or None
    for attempt in range(retries):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
            with urllib.request.urlopen(req, timeout=30) as r:
                data = r.read()
            break
        except urllib.error.HTTPError as e:
            if e.code == 404:
                data = b""
                break
            if attempt == retries - 1:
                raise
        except (urllib.error.URLError, TimeoutError):
            if attempt == retries - 1:
                raise
        time.sleep(1.5 * (attempt + 1))
    cache_file.parent.mkdir(parents=True, exist_ok=True)
    cache_file.write_bytes(data)
    return data or None


def bilinear(mosaic, ys, xs):
    """Samples an (h, w, 3) uint8 image at rows ys and columns xs (separable, pixel centres at .0)."""
    h, w = mosaic.shape[:2]
    y0 = np.clip(np.floor(ys).astype(int), 0, h - 1)
    x0 = np.clip(np.floor(xs).astype(int), 0, w - 1)
    y1 = np.clip(y0 + 1, 0, h - 1)
    x1 = np.clip(x0 + 1, 0, w - 1)
    fy = np.clip(ys - np.floor(ys), 0, 1)[:, None, None].astype(np.float32)
    fx = np.clip(xs - np.floor(xs), 0, 1)[None, :, None].astype(np.float32)
    top = mosaic[y0][:, x0].astype(np.float32) * (1 - fx) + mosaic[y0][:, x1].astype(np.float32) * fx
    bottom = mosaic[y1][:, x0].astype(np.float32) * (1 - fx) + mosaic[y1][:, x1].astype(np.float32) * fx
    return np.clip(top * (1 - fy) + bottom * fy + 0.5, 0, 255).astype(np.uint8)


def package_stem(path):
    name = path.name
    return name[: -len(".scenario.json")] if name.endswith(".scenario.json") else path.stem


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("package", type=Path, help="the scenario package (<name>.scenario.json)")
    ap.add_argument("--tiles", required=True, help="tile URL template with {z}, {x} and {y}")
    ap.add_argument("--attribution", required=True, help="credit line the game shows with the photo")
    ap.add_argument("--name", default="", help="name of the background, for the logs")
    ap.add_argument("--px-per-cell", type=int, default=64, help="photo pixels per grid cell (a multiple of 4; default 64)")
    ap.add_argument("--chunk-cells", type=int, default=16, help="cells per chunk side (default 16)")
    ap.add_argument("--zoom", type=int, default=None, help="tile zoom level (default: chosen from --px-per-cell)")
    ap.add_argument("--max-zoom", type=int, default=19, help="the service's deepest zoom (default 19)")
    ap.add_argument("--quality", type=int, default=85, help="JPEG quality (default 85)")
    ap.add_argument("--workers", type=int, default=4, help="parallel downloads (default 4)")
    ap.add_argument("--out", type=Path, default=None, help="output folder (default: <name>.basemap next to the package)")
    ap.add_argument("--cache", type=Path, default=Path(tempfile.gettempdir()) / "scenario_basemap_cache",
                    help="where downloaded tiles are kept (default: the system temp folder)")
    ap.add_argument("--preview", type=Path, default=None,
                    help="also write the whole photo, 8 px per cell, to this file (keep it out of StreamingAssets)")
    a = ap.parse_args()

    if a.px_per_cell < 4 or a.px_per_cell % 4:
        sys.exit("--px-per-cell must be a positive multiple of 4 (compressed textures use 4 x 4 blocks)")
    for key in ("{z}", "{x}", "{y}"):
        if key not in a.tiles:
            sys.exit(f"--tiles needs {key}")

    pkg = json.loads(a.package.read_text(encoding="utf-8"))
    g = pkg["grid"]
    W, H = int(g["width"]), int(g["height"])
    north, south, west, east = float(g["north"]), float(g["south"]), float(g["west"]), float(g["east"])
    ppc, cc = a.px_per_cell, a.chunk_cells
    out = a.out or a.package.with_name(package_stem(a.package) + ".basemap")

    m_per_px = float(g["cellMeters"]) / ppc
    z = a.zoom if a.zoom is not None else auto_zoom(m_per_px, float(g["centerLat"]), a.max_zoom)
    n = 2 ** z
    xa, xb = int(math.floor(tile_x(west, n))), int(math.floor(tile_x(east, n)))
    ya, yb = int(math.floor(tile_y(north, n))), int(math.floor(tile_y(south, n)))
    coords = [(x, y) for y in range(ya, yb + 1) for x in range(xa, xb + 1)]
    print(f"{pkg.get('scenarioId', '?')}: {W} x {H} cells, {ppc} px per cell ({m_per_px:.2f} m/px); "
          f"zoom {z}, {len(coords)} tiles ({xb - xa + 1} x {yb - ya + 1})")

    cache = a.cache / hashlib.sha1(a.tiles.encode("utf-8")).hexdigest()[:12]
    clock = time.time()
    with concurrent.futures.ThreadPoolExecutor(max_workers=max(1, a.workers)) as pool:
        futures = {c: pool.submit(fetch, a.tiles.replace("{z}", str(z)).replace("{x}", str(c[0])).replace("{y}", str(c[1])),
                                  cache / str(z) / str(c[0]) / f"{c[1]}.tile") for c in coords}
        blobs = {c: f.result() for c, f in futures.items()}
    missing = sum(1 for b in blobs.values() if b is None)
    print(f"tiles: {len(coords) - missing} found, {missing} missing, {time.time() - clock:.1f} s")
    if missing == len(coords):
        sys.exit("The service returned no tiles for this area.")

    ts = None
    for b in blobs.values():
        if b is not None:
            ts = Image.open(io.BytesIO(b)).size[0]
            break
    mosaic = np.full(((yb - ya + 1) * ts, (xb - xa + 1) * ts, 3), 128, np.uint8)
    for (x, y), b in blobs.items():
        if b is None:
            continue
        im = Image.open(io.BytesIO(b)).convert("RGB")
        if im.size != (ts, ts):
            im = im.resize((ts, ts), Image.BILINEAR)
        mosaic[(y - ya) * ts:(y - ya + 1) * ts, (x - xa) * ts:(x - xa + 1) * ts] = np.asarray(im)

    # A source much finer than the output is box-filtered first, so the sampling doesn't alias.
    src_m_per_px = EARTH_M_PER_PX_Z0 * math.cos(math.radians(float(g["centerLat"]))) / n * (256.0 / ts)
    shrink = max(1, int(m_per_px / src_m_per_px))
    if shrink > 1:
        mosaic = np.asarray(Image.fromarray(mosaic).reduce(shrink))
    print(f"source {src_m_per_px:.2f} m/px" + (f", reduced {shrink}x" if shrink > 1 else ""))

    def src_x(px):          # output pixel columns -> mosaic columns
        lon = west + (px + 0.5) / (W * ppc) * (east - west)
        return np.array([(tile_x(v, n) - xa) * ts / shrink - 0.5 for v in lon])

    def src_y(py):          # output pixel rows (from the north) -> mosaic rows
        lat = north - (py + 0.5) / (H * ppc) * (north - south)
        return np.array([(tile_y(v, n) - ya) * ts / shrink - 0.5 for v in lat])

    out.mkdir(parents=True, exist_ok=True)
    for old in list(out.glob("chunk_*.jpg")) + [out / "basemap.json"]:
        if old.exists():
            old.unlink()

    chunks, total_bytes = [], 0
    preview = Image.new("RGB", (W * 8, H * 8)) if a.preview else None
    for cy, row0 in enumerate(range(0, H, cc)):
        for cx, col0 in enumerate(range(0, W, cc)):
            rows, cols = min(cc, H - row0), min(cc, W - col0)
            img = bilinear(mosaic, src_y(np.arange(row0 * ppc, (row0 + rows) * ppc)),
                           src_x(np.arange(col0 * ppc, (col0 + cols) * ppc)))
            name = f"chunk_{cy}_{cx}.jpg"
            pil = Image.fromarray(img)
            pil.save(out / name, quality=a.quality, optimize=True)
            total_bytes += (out / name).stat().st_size
            chunks.append({"file": name, "row": row0, "col": col0, "rows": rows, "cols": cols})
            if preview is not None:
                preview.paste(pil.resize((cols * 8, rows * 8), Image.BOX), (col0 * 8, row0 * 8))

    manifest = {
        "format": FORMAT,
        "scenarioId": pkg.get("scenarioId", ""),
        "grid": {"width": W, "height": H, "north": north, "south": south, "west": west, "east": east},
        "pxPerCell": ppc,
        "chunkCells": cc,
        "rowOrder": "north_to_south",
        "chunks": chunks,
        "source": {"name": a.name, "tiles": a.tiles, "zoom": z, "tileSize": ts,
                   "tilesFound": len(coords) - missing, "tilesMissing": missing},
        "attribution": a.attribution,
        "bakedAt": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "tool": "tools/bake_scenario_basemap.py",
    }
    (out / "basemap.json").write_text(json.dumps(manifest, indent=1), encoding="utf-8")
    if preview is not None:
        a.preview.parent.mkdir(parents=True, exist_ok=True)
        preview.save(a.preview, quality=88)
    print(f"wrote {len(chunks)} chunks, {W * ppc} x {H * ppc} px, {total_bytes / 1e6:.1f} MB, to {out}")


if __name__ == "__main__":
    main()
