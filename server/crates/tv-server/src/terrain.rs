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

/// Puts the terrain `world.toml` names into `config`. A name that is not a
/// terrain asset in the world is an error: the world would otherwise start
/// with a different ground than its host asked for.
pub fn load(file: &WorldFile, assets: &Assets, config: &mut WorldConfig) -> anyhow::Result<()> {
    if file.terrain.is_empty() {
        return Ok(());
    }
    let name = &file.terrain;
    let asset = assets.get(name).with_context(|| {
        format!("world.toml names the terrain {name:?}, but the world has no asset of that name")
    })?;
    if asset.content_type != TERRAIN_CONTENT_TYPE {
        bail!("world.toml names the terrain {name:?}, but that asset is not terrain");
    }
    let mut terrain = Terrain::decode(name, &asset.data, config.ground_size)
        .map_err(anyhow::Error::msg)
        .with_context(|| format!("the terrain {name:?} cannot be read"))?;
    terrain.clamp(config.bounds_min.y, config.bounds_max.y);
    config.terrain = Some(Arc::new(terrain));
    Ok(())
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
