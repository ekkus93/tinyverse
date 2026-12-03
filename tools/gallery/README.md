# The gallery

A demo world for image mapping (SPEC 21) and meshes (SPEC 22): a white room with nine paintings, three
sculptures that wear images, a bronze vessel, and a Pietà in the middle.

## Build it

Start a server on an empty world, then run the script once with the owner's token:

    server/target/debug/tinyverse-server run tmp/gallery/world --port 7901
    tools/gallery/build.sh ws://127.0.0.1:7901/ws tmp/gallery/world/owner.token

It uploads every file in `images/` and `meshes/` as an asset named after the file, and creates the objects.
Running it twice builds everything twice.

## Adding a scan

`scan-to-glb.sh <unzipped-scan-dir> <out.glb>` turns a downloaded scan (a Sketchfab glTF download, unzipped)
into a GLB within the 1 MiB mesh limit: the texture goes down to 1024 px, and the mesh is welded, closed,
decimated to 30,000 triangles, and gets its node transforms baked in (`repair.py`). It needs Blender 4.2 or
newer, ffmpeg, and python3 with numpy. Check the scan's `license.txt` first, and add its credit below.

## The Pietà

The figure is a 3D scan, cut down to fit the 1 MiB mesh limit. `meshes/pieta-marble.glb` is the result, so the
gallery builds without the scan. To rebuild it:

1. Download "Pieta" by the MSU Broad Art Museum from Sketchfab as glTF (a login is needed) and unzip it:
   https://sketchfab.com/3d-models/pieta-ef9c4850987c4227b2af6379d71b81f8
2. Run `tools/gallery/pieta/build-pieta.sh <unzipped-dir>`.

It runs `scan-to-glb.sh` with `MARBLE=1`, which also fills the unpainted patches of the scan's texture and
recolours it from terracotta to marble (`marble.py`).

This is Antonio Begarelli's terracotta Pietà (c. 1525), not Michelangelo's marble; no freely licensed scan of
Michelangelo's was found.

## Credits and licences

- **The Pietà model.** This work is based on "Pieta"
  (https://sketchfab.com/3d-models/pieta-ef9c4850987c4227b2af6379d71b81f8) by MSU Broad Art Museum
  (https://sketchfab.com/msubroadartmuseum) licensed under CC-BY-4.0
  (http://creativecommons.org/licenses/by/4.0/). Changes: decimated, holes closed, texture recoloured to marble.
- **The vessel** (`meshes/ting.glb`) is "Ting food vessel, 12th C BCE"
  (https://sketchfab.com/3d-models/ting-food-vessel-12th-c-bce-3186ab05ebe04717af18181e5757205d) by the
  Minneapolis Institute of Art (https://sketchfab.com/artsmia), CC0 1.0. Decimated from 64,000 triangles.
- **The Pietà's plinth, backdrop and pilasters** (`images/pieta-*.jpg`) are crops of the photograph "Pietà by
  Michelangelo, St. Peter's Basilica (32746521038)" by Sonse, CC BY 2.0
  (https://creativecommons.org/licenses/by/2.0/), from Wikimedia Commons.
- **The paintings** are public domain; each file's Wikimedia Commons page lists the licence "Public domain".
  Resized to at most 1024 pixels on a side.

  | File | Work | Commons file |
  | --- | --- | --- |
  | `starry.jpg` | The Starry Night, Vincent van Gogh (1889) | Van Gogh - Starry Night - Google Art Project.jpg |
  | `pearl.jpg` | Girl with a Pearl Earring, Johannes Vermeer (c. 1665) | 1665 Girl with a Pearl Earring.jpg |
  | `jatte.jpg` | A Sunday on La Grande Jatte, Georges Seurat (1884) | A Sunday on La Grande Jatte, Georges Seurat, 1884.jpg |
  | `wave.jpg` | The Great Wave off Kanagawa, Hokusai (c. 1831) | Great Wave off Kanagawa2.jpg |
  | `kiss.jpg` | The Kiss, Gustav Klimt (1907-08) | The Kiss - Gustav Klimt - Google Cultural Institute.jpg |
  | `scream.jpg` | The Scream, Edvard Munch (1893) | Edvard Munch, 1893, The Scream, ... National Gallery of Norway.jpg |
  | `sunflowers.jpg` | Sunflowers, Vincent van Gogh (1888) | Vincent van Gogh - Sunflowers - VGM F458.jpg |
  | `nightwatch.jpg` | The Night Watch, Rembrandt (1642) | The Nightwatch by Rembrandt - Rijksmuseum.jpg |
  | `sunrise.jpg` | Impression, Sunrise, Claude Monet (1872) | Monet - Impression, Sunrise.jpg |

- **The patterns** (`grid.png`, `circles.png`, `opart.png`) were generated for this project.
