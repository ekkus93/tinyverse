//! Terrain on the host (SPEC 23): the world's height map, loaded when the
//! world starts, and the `tinyverse-server terrain` commands that make one
//! from a greyscale PNG or a seed, or go back to the flat ground.

use std::io::Cursor;
use std::path::Path;
use std::sync::Arc;

use anyhow::{Context, bail};
use tv_world::{TERRAIN_CONTENT_TYPE, TERRAIN_MAX_SAMPLES, Terrain, WorldConfig};

use crate::assets::Assets;
use crate::config::{WorldDir, WorldFile, edit_top_level_string};

/// The asset name the commands use unless given another.
pub const DEFAULT_NAME: &str = "terrain";
/// The owner recorded for a terrain asset: no user, the host made it.
const HOST: &str = "";

/// Puts the terrain `world.toml` names into `config`, and makes the world's copy canonical before any session
/// starts (SPEC repairs 6): the stored map is clamped into the world's height bounds and encoded once, the
/// runtime terrain is decoded from those exact bytes, and the asset is replaced in memory by them, so every
/// `AssetGet` serves what the server walks on. The stored asset and `world.toml` are not changed, so widening
/// the bounds later brings back the original heights. A name that is not a terrain asset in the world is an
/// error: the world would otherwise start with a different ground than its host asked for.
pub fn load(file: &WorldFile, assets: &mut Assets, config: &mut WorldConfig) -> anyhow::Result<()> {
    if file.terrain.is_empty() {
        return Ok(());
    }
    let name = &file.terrain;
    let (owner, data) = {
        let asset = assets.get(name).with_context(|| {
            format!(
                "world.toml names the terrain {name:?}, but the world has no asset of that name"
            )
        })?;
        if asset.content_type != TERRAIN_CONTENT_TYPE {
            bail!("world.toml names the terrain {name:?}, but that asset is not terrain");
        }
        (asset.owner.clone(), asset.data.clone())
    };
    let stored = Terrain::decode(name, &data, config.ground_size)
        .map_err(anyhow::Error::msg)
        .with_context(|| format!("the terrain {name:?} cannot be read"))?;
    let (runtime, bytes) = canonical(stored, config.bounds_min.y, config.bounds_max.y)
        .map_err(anyhow::Error::msg)
        .with_context(|| format!("the terrain {name:?} cannot be made canonical"))?;
    assets.insert(name, &owner, TERRAIN_CONTENT_TYPE, bytes);
    config.terrain = Some(Arc::new(runtime));
    Ok(())
}

/// A terrain as the server runs and serves it: every sample clamped into `low..=high` before anything is
/// interpolated, encoded once, and decoded again from those bytes. Returns the decoded terrain and the bytes.
/// Decoding what was encoded means the runtime samples the same numbers the clients decode from the bytes.
pub fn canonical(mut terrain: Terrain, low: f32, high: f32) -> Result<(Terrain, Vec<u8>), String> {
    terrain.clamp(low, high);
    let bytes = terrain.encode();
    let decoded = Terrain::decode(&terrain.asset, &bytes, terrain.size())?;
    Ok((decoded, bytes))
}

/// Samples per side for a ground square of `size` metres: about one a metre, within the format's limits.
fn samples_for(size: f32) -> usize {
    ((size.round() as usize) + 1).clamp(2, TERRAIN_MAX_SAMPLES)
}

/// A height map from greyscale PNG bytes (8 or 16 bits; colour is averaged), seen from above with +x to the
/// right and +z up the picture: black is `base`, white is `base + height` metres. Resampled to a square of
/// `samples_for(size)` per side, or fewer for a smaller picture.
pub fn from_png(
    name: &str,
    bytes: &[u8],
    size: f32,
    base: f32,
    height: f32,
) -> anyhow::Result<Terrain> {
    if !(height.is_finite() && base.is_finite()) {
        bail!("--height and --base must be numbers");
    }
    let mut decoder = png::Decoder::new(Cursor::new(bytes));
    decoder.set_transformations(png::Transformations::EXPAND);
    let mut reader = decoder.read_info().context("not a PNG file")?;
    let mut buf = vec![0; reader.output_buffer_size().context("the PNG is too large")?];
    let info = reader.next_frame(&mut buf).context("the PNG cannot be read")?;
    let (w, h) = (info.width as usize, info.height as usize);
    let channels = info.color_type.samples();
    let colour = match info.color_type {
        png::ColorType::Rgb | png::ColorType::Rgba => 3,
        _ => 1,
    };
    let wide = info.bit_depth == png::BitDepth::Sixteen;
    let max = if wide { 65535.0 } else { 255.0 };
    // The grey level of pixel (x, y), 0..1, row 0 at the top.
    let grey = |x: usize, y: usize| -> f32 {
        let at = (y * w + x) * channels;
        let value = |c: usize| {
            if wide {
                f32::from(u16::from_be_bytes([buf[2 * (at + c)], buf[2 * (at + c) + 1]]))
            } else {
                f32::from(buf[at + c])
            }
        };
        (0..colour).map(value).sum::<f32>() / (colour as f32 * max)
    };
    if w < 2 || h < 2 {
        bail!("the picture is {w} by {h} pixels; a height map needs at least 2 by 2");
    }
    let n = samples_for(size).min(w.max(h));
    let mut heights = Vec::with_capacity(n * n);
    for j in 0..n {
        for i in 0..n {
            // Bilinear in the picture; z grows up the picture, so row 0 is the far edge.
            let fx = i as f32 / (n - 1) as f32 * (w - 1) as f32;
            let fy = (1.0 - j as f32 / (n - 1) as f32) * (h - 1) as f32;
            let (x0, y0) = (fx.floor() as usize, fy.floor() as usize);
            let (x1, y1) = ((x0 + 1).min(w - 1), (y0 + 1).min(h - 1));
            let (tx, ty) = (fx - x0 as f32, fy - y0 as f32);
            let top = grey(x0, y0) + (grey(x1, y0) - grey(x0, y0)) * tx;
            let bottom = grey(x0, y1) + (grey(x1, y1) - grey(x0, y1)) * tx;
            heights.push(base + height * (top + (bottom - top) * ty));
        }
    }
    Terrain::new(name, n, size, heights).map_err(anyhow::Error::msg)
}

/// Rolling hills for a world whose ground square is `size` metres, flat within `flat` metres of the origin.
pub fn hills(name: &str, seed: u32, size: f32, height: f32, flat: f32) -> anyhow::Result<Terrain> {
    if !(height.is_finite() && flat.is_finite()) {
        bail!("--height and --flat must be numbers");
    }
    Terrain::hills(name, seed, samples_for(size), size, 0.0, height, flat)
        .map_err(anyhow::Error::msg)
}

/// Stores `terrain` in the world in `dir` (clamped into its bounds) and names it in `world.toml`. Returns a
/// line saying what was done.
pub fn install(dir: &Path, terrain: Terrain) -> anyhow::Result<String> {
    let world = WorldDir::new(dir);
    let config = WorldFile::load(&world)?.world_config();
    let mut store = tv_store::Store::open(&world.db())
        .with_context(|| format!("cannot open {}", world.db().display()))?;
    let terrain = save(&mut store, terrain, &config)?;
    set_name(&world, Some(&terrain.asset))?;
    let (low, high) = terrain.range();
    Ok(format!(
        "terrain {:?}: {n} by {n} heights over {size} m, {low:.1} to {high:.1} m; it takes effect when the world \
         next starts",
        terrain.asset,
        n = terrain.samples(),
        size = terrain.size(),
    ))
}

/// Stores `terrain` in a world's database, clamped into the world's bounds as the server will clamp it, so
/// clients draw the ground the server walks on. Returns it as stored.
pub fn save(
    store: &mut tv_store::Store,
    mut terrain: Terrain,
    config: &WorldConfig,
) -> anyhow::Result<Terrain> {
    terrain.clamp(config.bounds_min.y, config.bounds_max.y);
    store
        .save_asset(&terrain.asset, HOST, TERRAIN_CONTENT_TYPE, &terrain.encode())
        .context("cannot store the terrain")?;
    Ok(terrain)
}

/// Takes the terrain out of `world.toml`, so the world goes back to the flat ground. The asset stays in the
/// world (a later `install` of the same name replaces it).
pub fn clear(dir: &Path) -> anyhow::Result<String> {
    let world = WorldDir::new(dir);
    WorldFile::load(&world)?;
    set_name(&world, None)?;
    Ok("the ground is flat again when the world next starts".to_owned())
}

fn set_name(world: &WorldDir, name: Option<&str>) -> anyhow::Result<()> {
    let path = world.toml();
    let text = std::fs::read_to_string(&path)
        .with_context(|| format!("cannot read {}", path.display()))?;
    let edited = edit_top_level_string(&text, "terrain", name);
    toml::from_str::<WorldFile>(&edited).context("the edited world.toml does not read back")?;
    std::fs::write(&path, edited).with_context(|| format!("cannot write {}", path.display()))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A world file with a terrain of the given name, a ground square of `size` metres and height bounds `low..high`.
    fn world(size: f32, low: f32, high: f32) -> WorldFile {
        WorldFile::parse(&format!(
            "terrain = \"t\"\nground_size = {size}\n[bounds]\nmin = [-128.0, {low}, -128.0]\nmax = [128.0, {high}, 128.0]\n"
        ))
        .unwrap()
    }

    /// Loads `map` as the stored terrain "t" of a world with bounds `low..high`: the runtime terrain and the assets.
    fn load_map(map: Terrain, low: f32, high: f32) -> (WorldConfig, Assets) {
        let file = world(map.size(), low, high);
        let mut assets = Assets::default();
        assets.insert("t", "", TERRAIN_CONTENT_TYPE, map.encode());
        let mut config = file.world_config();
        load(&file, &mut assets, &mut config).unwrap();
        (config, assets)
    }

    fn served(assets: &Assets, size: f32) -> Terrain {
        Terrain::decode("t", &assets.get("t").unwrap().data, size).unwrap()
    }

    /// Pseudo-random positions across the square and a little beyond it.
    fn probes(size: f32) -> Vec<(f32, f32)> {
        let mut x = 0.123_f32;
        (0..400)
            .map(|k| {
                x = (x * 7.31 + 0.61).fract();
                let y = (x * 3.17 + k as f32 * 0.013).fract();
                ((x - 0.5) * size * 1.1, (y - 0.5) * size * 1.1)
            })
            .collect()
    }

    #[test]
    fn a_map_above_the_bounds_is_served_at_the_bounds() {
        // The repairs' reproduction: a 10 m map under a 3 m ceiling.
        let map = Terrain::new("t", 2, 256.0, vec![10.0; 4]).unwrap();
        let (config, assets) = load_map(map, -4.0, 3.0);
        let runtime = config.terrain.unwrap();
        assert_eq!(served(&assets, 256.0).range(), (3.0, 3.0));
        for (x, z) in probes(256.0) {
            assert_eq!(runtime.height_at(x, z), 3.0);
        }
    }

    #[test]
    fn samples_are_clamped_before_the_surface_is_interpolated() {
        // Samples 0 and 10 along x, clamped to 0 and 3: the middle of the cell is their mean, 1.5, not the
        // clamp of the mean (3).
        let map = Terrain::new("t", 2, 2.0, vec![0.0, 10.0, 0.0, 10.0]).unwrap();
        let (config, assets) = load_map(map, 0.0, 3.0);
        let runtime = config.terrain.unwrap();
        assert!((runtime.height_at(0.0, 0.0) - 1.5).abs() < 1e-3);
        assert!((served(&assets, 2.0).height_at(0.0, 0.0) - 1.5).abs() < 1e-3);
    }

    #[test]
    fn a_constant_map_stays_constant_in_and_out_of_bounds() {
        let flat = Terrain::new("t", 3, 8.0, vec![7.0; 9]).unwrap();
        let (config, assets) = load_map(flat.clone(), 0.0, 3.0);
        assert_eq!(config.terrain.unwrap().height_at(1.0, -2.0), 3.0);
        assert_eq!(served(&assets, 8.0).range(), (3.0, 3.0));
        let (config, assets) = load_map(flat, 0.0, 10.0);
        assert_eq!(config.terrain.unwrap().height_at(1.0, -2.0), 7.0);
        assert_eq!(served(&assets, 8.0).range(), (7.0, 7.0));
    }

    #[test]
    fn runtime_and_served_bytes_agree_exactly_at_every_probe() {
        let n = 33;
        let heights: Vec<f32> = (0..n * n)
            .map(|k| {
                let (i, j) = ((k % n) as f32, (k / n) as f32);
                (i * 0.37).sin() * 4.0 + (j * 0.21).cos() * 3.0 + 1.5
            })
            .collect();
        let map = Terrain::new("t", n, 32.0, heights).unwrap();
        let (config, assets) = load_map(map, -2.0, 3.0);
        let runtime = config.terrain.unwrap();
        let served = served(&assets, 32.0);
        for (x, z) in probes(32.0) {
            assert_eq!(runtime.height_at(x, z), served.height_at(x, z), "at {x}, {z}");
        }
    }

    #[test]
    fn quantisation_moves_each_sample_by_less_than_a_millimetre_of_the_span() {
        let n = 17;
        let heights: Vec<f32> = (0..n * n).map(|k| ((k * 37) % 101) as f32 * 0.1 - 2.0).collect();
        let map = Terrain::new("t", n, 16.0, heights.clone()).unwrap();
        let (_, assets) = load_map(map, -2.0, 9.0);
        let served = served(&assets, 16.0);
        let span = 9.0 - (-2.0);
        for j in 0..n {
            for i in 0..n {
                let want = heights[j * n + i].clamp(-2.0, 9.0);
                assert!(
                    (served.sample(i, j) - want).abs() <= span / 65535.0 + 1e-4,
                    "sample {i},{j}"
                );
            }
        }
    }

    #[test]
    fn a_canonical_map_is_a_fixed_point() {
        let n = 9;
        let heights: Vec<f32> = (0..n * n).map(|k| (k as f32 * 0.9).sin() * 5.0).collect();
        let (first, bytes) =
            canonical(Terrain::new("t", n, 8.0, heights).unwrap(), -1.0, 4.0).unwrap();
        let (second, again) = canonical(first.clone(), -1.0, 4.0).unwrap();
        assert_eq!(bytes, again, "encoding a canonical map again changes nothing");
        assert_eq!(first.range(), second.range());
    }

    #[test]
    fn a_terrain_that_is_not_terrain_is_refused_and_left_alone() {
        let file = world(8.0, 0.0, 3.0);
        let mut assets = Assets::default();
        assets.insert("t", "", "image/png", vec![1, 2, 3]);
        let mut config = file.world_config();
        assert!(load(&file, &mut assets, &mut config).is_err());
        assert_eq!(assets.get("t").unwrap().content_type, "image/png");
        assert!(config.terrain.is_none());
    }

    /// A sample below the world's lower bound reads exactly the lower bound, in the runtime terrain and in the
    /// bytes served (without the clamp the encoder would stretch its range down to the stored depth).
    #[test]
    fn a_sample_below_the_lower_bound_reads_the_lower_bound() {
        // One deep pit (-9 m) at sample (1, 1) of a 3 by 3 map on 0 m ground, with the world bounded below at -2 m.
        let mut heights = vec![0.0; 9];
        heights[4] = -9.0;
        let map = Terrain::new("t", 3, 4.0, heights).unwrap();
        let (config, assets) = load_map(map, -2.0, 5.0);
        let runtime = config.terrain.as_ref().unwrap();
        let from_bytes = served(&assets, 4.0);
        // Exactly: the lowest sample encodes as 0, which decodes to the stored lowest height without arithmetic
        // error, so no tolerance is needed.
        assert_eq!(runtime.height_at(0.0, 0.0), -2.0);
        assert_eq!(from_bytes.height_at(0.0, 0.0), -2.0);
        assert_eq!(runtime.sample(1, 1), -2.0);
        // Nothing anywhere reads below the bound.
        for (x, z) in [(0.5, 0.0), (-0.7, 0.3), (1.0, 1.0), (0.0, -1.9)] {
            assert!(runtime.height_at(x, z) >= -2.0, "at {x}, {z}");
        }
    }
}
