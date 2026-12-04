# The gallery

A demo world for image mapping (SPEC 21) and meshes (SPEC 22): a white room with nine paintings, four scanned
museum pieces on plinths, and a Pietà in the middle.

## Build it

Create an empty world, start a server on it, then run the script once with the owner's token:

    tools/gallery/new-world.sh tmp/gallery/world
    server/target/debug/tinyverse-server run tmp/gallery/world --port 7901
    tools/gallery/build.sh ws://127.0.0.1:7901/ws tmp/gallery/world/owner.token

`new-world.sh` sets the world's spawn point to the front aisle, (0, 0, -8), facing the Pietà: the default,
the origin, is where the Pietà stands.

It uploads every file in `images/` and `meshes/` as an asset named after the file, creates the objects, and
mounts a museum plaque beside every work (`place-plaques.sh`). Running it twice builds everything twice.

## Visitors

`tools/gallery/visitors.py [--url ws://127.0.0.1:7901/ws] [--minutes 5]` sends four AI visitors into the
gallery. Each walks a set route along the open floor, stops at some of the works, and now and then says
something about them in local chat. They leave when the time is up, or on Ctrl-C. It drives `tv-cli connect`
sessions, so it needs a built `tv-cli` (set `TV` to use another one).

## Plaques

Each work has a plaque, 0.6 x 0.42 m: on the wall to the right of a painting, and on a stand beside a
sculpture. Clicking a plaque reads it into local chat: each has a small script (`plaque-script.py` writes
it) that speaks its heading, text and credit, under the name "Plaque: <title>". The text of every plaque is in
`plaques.tsv`, one line each. After editing it, run
`tools/gallery/plaques.sh` (it needs pango-view and ffmpeg) to render `images/plaque-<name>.png`, and commit
the images.

## Adding a scan

`scan-to-glb.sh <unzipped-scan-dir> <out.glb>` turns a downloaded scan (a Sketchfab glTF download, unzipped)
into a GLB within the 1 MiB mesh limit: the texture goes down to 1024 px, and the mesh is welded, closed,
decimated (from 30,000 triangles down, until the file fits), and gets its node transforms baked in
(`repair.py`). A scan with several materials gets one texture with their images side by side, and an
animation is dropped. It needs Blender 4.2 or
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
- **The four pieces on plinths** are scans by the Minneapolis Institute of Art (https://sketchfab.com/artsmia),
  each CC0 1.0, decimated to fit:

  | File | Work |
  | --- | --- |
  | `meshes/guanyin.glb` | 12th C CE Water-Moon Guanyin, https://sketchfab.com/3d-models/f3316610c8b740c595c22ca1d7df54ca |
  | `meshes/baboon.glb` | Baboon (Moon God Thoth), https://sketchfab.com/3d-models/ae5278be3e5845a0987ddec061a1c362 |
  | `meshes/ting.glb` | Ting food vessel, 12th C BCE, https://sketchfab.com/3d-models/ting-food-vessel-12th-c-bce-3186ab05ebe04717af18181e5757205d |
  | `meshes/owl.glb` | Owl 'Zun' wine vessel, 13th-12th century BCE, https://sketchfab.com/3d-models/ca77ae1351ca4b1c9a7d403e09e1c4af |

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
