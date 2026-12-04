"""Bake Unity's linear elevation surface from the GeoJSON handoff."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import struct

WORLD_SIZE = 200_000
RASTER_SIZE = 2000
MAP_DATA = Path(__file__).resolve().parents[1] / "Assets" / "MapData"


def load_samples(points, raster):
    positions = {}
    collection = json.loads(points)
    if collection["type"] != "FeatureCollection":
        raise ValueError("Expected an elevation FeatureCollection")
    for feature in collection["features"]:
        geometry = feature.get("geometry") or {}
        if geometry.get("type") != "Point":
            continue
        try:
            east, north = map(float, geometry["coordinates"][:2])
            height = float(feature["properties"]["height_m"])
            if 0 <= east <= WORLD_SIZE and 0 <= north <= WORLD_SIZE and math.isfinite(height):
                positions[east, north] = struct.unpack("<f", struct.pack("<f", height))[0]
        except (KeyError, ValueError, TypeError, OverflowError):
            continue
    if not positions:
        raise ValueError("No valid elevation control points")
    for east, north in ((0, 0), (WORLD_SIZE, 0), (0, WORLD_SIZE), (WORLD_SIZE, WORLD_SIZE)):
        if (east, north) in positions:
            continue
        height = 0.0
        if raster:
            if len(raster) != RASTER_SIZE ** 2 * 4:
                raise ValueError("Invalid fallback raster size")
            column = RASTER_SIZE - 1 if east else 0
            row = 0 if north else RASTER_SIZE - 1
            height, = struct.unpack_from("<f", raster, (row * RASTER_SIZE + column) * 4)
            if not math.isfinite(height):
                raise ValueError("Invalid fallback corner elevation")
        positions[east, north] = height
    return [(east, north, height) for (east, north), height in positions.items()]


def triangulate(samples):
    # Match ControlPointSurface's insertion order and circumcircle test.
    count = len(samples)
    points = samples + [(-WORLD_SIZE * 16, -WORLD_SIZE * 8, 0),
                        (WORLD_SIZE * 17, -WORLD_SIZE * 8, 0),
                        (WORLD_SIZE * .5, WORLD_SIZE * 17, 0)]
    triangles = [(count, count + 1, count + 2)]
    for index, (x, z, _) in enumerate(samples):
        perimeter = {}
        retained = []
        for a, b, c in reversed(triangles):
            ax, az = points[a][0] - x, points[a][1] - z
            bx, bz = points[b][0] - x, points[b][1] - z
            cx, cz = points[c][0] - x, points[c][1] - z
            determinant = ((ax * ax + az * az) * (bx * cz - bz * cx)
                           - (bx * bx + bz * bz) * (ax * cz - az * cx)
                           + (cx * cx + cz * cz) * (ax * bz - az * bx))
            if determinant <= 0:
                retained.append((a, b, c))
                continue
            for first, second in ((a, b), (b, c), (c, a)):
                edge = (min(first, second), max(first, second))
                perimeter[edge] = perimeter.get(edge, 0) + 1
        triangles = list(reversed(retained))
        for (a, b), occurrences in perimeter.items():
            if occurrences != 1:
                continue
            ax, az, _ = points[a]
            bx, bz, _ = points[b]
            turn = (bx - ax) * (z - az) - (bz - az) * (x - ax)
            if turn > 0:
                triangles.append((a, b, index))
            elif turn < 0:
                triangles.append((b, a, index))
    return [triangle for triangle in triangles if max(triangle) < count]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--map-data", type=Path, default=MAP_DATA)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    points = (args.map_data / "elevation_control_points.geojson").read_bytes().decode("utf-8-sig").encode("utf-8")
    raster_path = args.map_data / "elevation.bytes"
    raster = raster_path.read_bytes() if raster_path.exists() else b""
    samples = load_samples(points, raster)
    triangles = triangulate(samples)
    output = args.output or args.map_data / "elevation_surface.bytes"
    temporary = output.with_suffix(".tmp")
    with temporary.open("wb") as stream:
        stream.write(struct.pack("<4sii", b"LSE1", len(samples), len(triangles)))
        stream.write(hashlib.sha256(points).digest())
        stream.write(hashlib.sha256(raster).digest())
        for sample in samples:
            stream.write(struct.pack("<ddf", *sample))
        for triangle in triangles:
            stream.write(struct.pack("<iii", *triangle))
    temporary.replace(output)
    print(f"Baked {len(samples):,} samples and {len(triangles):,} triangles to {output}")


if __name__ == "__main__":
    main()
