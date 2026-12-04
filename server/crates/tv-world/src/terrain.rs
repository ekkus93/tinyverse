//! Terrain (SPEC 23): a height map over the world's ground square, the asset
//! format it travels in, and rolling hills made from a seed.

use std::fmt;

/// The first bytes of a terrain asset.
pub const TERRAIN_MAGIC: &[u8; 4] = b"TVTR";
/// The version of the terrain asset format this code reads and writes.
pub const TERRAIN_VERSION: u16 = 1;
/// Fewest and most samples per side of a height map.
pub const TERRAIN_MIN_SAMPLES: usize = 2;
pub const TERRAIN_MAX_SAMPLES: usize = 513;
/// Bytes before the heights: magic, version, samples per side, lowest, highest.
const HEADER: usize = 4 + 2 + 2 + 4 + 4;

/// The content type the server stores terrain assets under.
pub const TERRAIN_CONTENT_TYPE: &str = "application/x-tinyverse-terrain";

/// A height map over the ground square, centred on the origin (SPEC 23.1).
#[derive(Clone, PartialEq)]
pub struct Terrain {
    /// The name of the asset it came from, which clients fetch.
    pub asset: String,
    /// Samples per side.
    n: usize,
    /// Side length of the square, in metres.
    size: f32,
    /// Heights in metres, row by row along x, rows in order of z.
    heights: Vec<f32>,
}

impl fmt::Debug for Terrain {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Terrain")
            .field("asset", &self.asset)
            .field("n", &self.n)
            .field("size", &self.size)
            .finish_non_exhaustive()
    }
}

/// Whether the bytes are a terrain asset: they start with `TVTR`.
pub fn is_terrain(data: &[u8]) -> bool {
    data.len() >= 4 && &data[0..4] == TERRAIN_MAGIC
}

impl Terrain {
    /// A height map of `n` by `n` heights (row by row along x, rows in order of z) over a square of side `size`.
    pub fn new(asset: &str, n: usize, size: f32, heights: Vec<f32>) -> Result<Terrain, String> {
        if !(TERRAIN_MIN_SAMPLES..=TERRAIN_MAX_SAMPLES).contains(&n) {
            return Err(format!(
                "a terrain has {TERRAIN_MIN_SAMPLES} to {TERRAIN_MAX_SAMPLES} samples per side, not {n}"
            ));
        }
        if heights.len() != n * n {
            return Err(format!(
                "a terrain of {n} by {n} needs {} heights, got {}",
                n * n,
                heights.len()
            ));
        }
        if !(size.is_finite() && size > 0.0) || heights.iter().any(|h| !h.is_finite()) {
            return Err("a terrain's size and heights must be finite numbers".to_owned());
        }
        Ok(Terrain { asset: asset.to_owned(), n, size, heights })
    }

    /// Reads a terrain asset (SPEC 23.1) laid over a ground square of side `size`.
    pub fn decode(asset: &str, data: &[u8], size: f32) -> Result<Terrain, String> {
        if !is_terrain(data) || data.len() < HEADER {
            return Err("not a terrain asset".to_owned());
        }
        let u16_at = |i: usize| u16::from_le_bytes([data[i], data[i + 1]]);
        let f32_at =
            |i: usize| f32::from_le_bytes([data[i], data[i + 1], data[i + 2], data[i + 3]]);
        let version = u16_at(4);
        if version != TERRAIN_VERSION {
            return Err(format!("terrain format version {version} is not known"));
        }
        let n = usize::from(u16_at(6));
        let (low, high) = (f32_at(8), f32_at(12));
        if !(low.is_finite() && high.is_finite()) || high < low {
            return Err("the terrain's lowest and highest heights are not in order".to_owned());
        }
        if data.len() != HEADER + n * n * 2 {
            return Err(format!(
                "a terrain of {n} by {n} is {} bytes, not {}",
                HEADER + n * n * 2,
                data.len()
            ));
        }
        let heights = (0..n * n)
            .map(|k| low + (high - low) * f32::from(u16_at(HEADER + 2 * k)) / 65535.0)
            .collect();
        Terrain::new(asset, n, size, heights)
    }

    /// The asset bytes of this height map (SPEC 23.1).
    pub fn encode(&self) -> Vec<u8> {
        let low = self.heights.iter().copied().fold(f32::INFINITY, f32::min);
        let high = self.heights.iter().copied().fold(f32::NEG_INFINITY, f32::max);
        let span = high - low;
        let mut out = Vec::with_capacity(HEADER + self.heights.len() * 2);
        out.extend_from_slice(TERRAIN_MAGIC);
        out.extend_from_slice(&TERRAIN_VERSION.to_le_bytes());
        out.extend_from_slice(&(self.n as u16).to_le_bytes());
        out.extend_from_slice(&low.to_le_bytes());
        out.extend_from_slice(&high.to_le_bytes());
        for &h in &self.heights {
            let v = if span > 0.0 { ((h - low) / span * 65535.0).round() } else { 0.0 };
            out.extend_from_slice(&(v.clamp(0.0, 65535.0) as u16).to_le_bytes());
        }
        out
    }

    /// Samples per side.
    pub fn samples(&self) -> usize {
        self.n
    }

    /// Side length of the square it covers, in metres.
    pub fn size(&self) -> f32 {
        self.size
    }

    /// Distance between neighbouring samples, in metres.
    pub fn spacing(&self) -> f32 {
        self.size / (self.n - 1) as f32
    }

    /// The height of sample `(i, j)`: `i` along x, `j` along z.
    pub fn sample(&self, i: usize, j: usize) -> f32 {
        self.heights[j * self.n + i]
    }

    /// The lowest and highest heights.
    pub fn range(&self) -> (f32, f32) {
        let low = self.heights.iter().copied().fold(f32::INFINITY, f32::min);
        let high = self.heights.iter().copied().fold(f32::NEG_INFINITY, f32::max);
        (low, high)
    }

    /// Every height clamped into `low..=high` (the world's bounds).
    pub fn clamp(&mut self, low: f32, high: f32) {
        for h in &mut self.heights {
            *h = h.clamp(low, high);
        }
    }

    /// The surface's height at `(x, z)` (SPEC 23.1): each cell is two triangles split along the diagonal from
    /// sample `(i, j)` to `(i + 1, j + 1)`, linear on each. Outside the square, the nearest edge's height.
    pub fn height_at(&self, x: f32, z: f32) -> f32 {
        let s = self.spacing();
        let last = (self.n - 1) as f32;
        let u = ((x + self.size * 0.5) / s).clamp(0.0, last);
        let v = ((z + self.size * 0.5) / s).clamp(0.0, last);
        let i = (u.floor() as usize).min(self.n - 2);
        let j = (v.floor() as usize).min(self.n - 2);
        let (fu, fv) = (u - i as f32, v - j as f32);
        let h00 = self.sample(i, j);
        let h11 = self.sample(i + 1, j + 1);
        if fu >= fv {
            // The triangle (i, j), (i + 1, j), (i + 1, j + 1).
            let h10 = self.sample(i + 1, j);
            h00 + (h10 - h00) * fu + (h11 - h10) * fv
        } else {
            // The triangle (i, j), (i, j + 1), (i + 1, j + 1).
            let h01 = self.sample(i, j + 1);
            h00 + (h01 - h00) * fv + (h11 - h01) * fu
        }
    }

    /// Rolling hills from a seed (`terrain generate`, templates): `n` samples per side over a square of side
    /// `size`, rising up to `height` metres above `base`. Within `flat` metres of the origin the ground stays at
    /// `base` (where a template puts its scene and spawn point), rising gently beyond.
    pub fn hills(
        asset: &str,
        seed: u32,
        n: usize,
        size: f32,
        base: f32,
        height: f32,
        flat: f32,
    ) -> Result<Terrain, String> {
        let s = size / (n.max(2) - 1) as f32;
        let mut heights = Vec::with_capacity(n * n);
        for j in 0..n {
            for i in 0..n {
                let x = -size * 0.5 + i as f32 * s;
                let z = -size * 0.5 + j as f32 * s;
                // Three octaves of value noise, the broadest about 60 m across.
                let mut sum = 0.0;
                let mut amp = 1.0;
                let mut total = 0.0;
                let mut scale = 1.0 / 60.0;
                for octave in 0..3u32 {
                    sum +=
                        amp * value_noise(seed.wrapping_add(octave * 7919), x * scale, z * scale);
                    total += amp;
                    amp *= 0.45;
                    scale *= 2.1;
                }
                let r = (x * x + z * z).sqrt();
                let lift = smoothstep(flat, flat + 30.0, r);
                heights.push(base + height * (sum / total) * lift);
            }
        }
        Terrain::new(asset, n, size, heights)
    }
}

fn smoothstep(a: f32, b: f32, x: f32) -> f32 {
    let t = ((x - a) / (b - a)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

/// A hash of a lattice point to 0..1, the same on every machine.
fn lattice(seed: u32, x: i32, z: i32) -> f32 {
    let mut h = seed ^ (x as u32).wrapping_mul(0x27d4_eb2d) ^ (z as u32).wrapping_mul(0x1656_67b1);
    h ^= h >> 15;
    h = h.wrapping_mul(0x85eb_ca6b);
    h ^= h >> 13;
    h = h.wrapping_mul(0xc2b2_ae35);
    h ^= h >> 16;
    (h & 0x00ff_ffff) as f32 / 16_777_215.0
}

/// Smoothly interpolated noise in 0..1 with lattice points one unit apart.
fn value_noise(seed: u32, x: f32, z: f32) -> f32 {
    let (x0, z0) = (x.floor(), z.floor());
    let (fx, fz) = (x - x0, z - z0);
    let (ix, iz) = (x0 as i32, z0 as i32);
    let (sx, sz) = (fx * fx * (3.0 - 2.0 * fx), fz * fz * (3.0 - 2.0 * fz));
    let a = lattice(seed, ix, iz);
    let b = lattice(seed, ix + 1, iz);
    let c = lattice(seed, ix, iz + 1);
    let d = lattice(seed, ix + 1, iz + 1);
    let top = a + (b - a) * sx;
    let bottom = c + (d - c) * sx;
    top + (bottom - top) * sz
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A 3 by 3 map over a 4 m square (samples 2 m apart), heights 0..8 in reading order.
    fn small() -> Terrain {
        Terrain::new("t", 3, 4.0, (0..9).map(|k| k as f32).collect()).unwrap()
    }

    #[test]
    fn the_height_at_a_sample_is_the_sample() {
        let t = small();
        for j in 0..3 {
            for i in 0..3 {
                let (x, z) = (-2.0 + 2.0 * i as f32, -2.0 + 2.0 * j as f32);
                assert_eq!(t.height_at(x, z), (j * 3 + i) as f32, "sample ({i}, {j})");
            }
        }
    }

    #[test]
    fn each_cell_is_two_flat_triangles_split_along_the_rising_diagonal() {
        // A cell whose corners are 0, 0, 0 and 4 at (i + 1, j + 1): on the diagonal the height rises linearly,
        // off it each triangle is flat in its own plane.
        let t = Terrain::new("t", 2, 2.0, vec![0.0, 0.0, 0.0, 4.0]).unwrap();
        assert_eq!(t.height_at(0.0, 0.0), 2.0, "middle of the diagonal");
        // In the triangle (0,0) (1,0) (1,1), height = 4 * fv; in the other, height = 4 * fu.
        assert_eq!(t.height_at(0.5, -0.5), 1.0);
        assert_eq!(t.height_at(-0.5, 0.5), 1.0);
        assert!((t.height_at(0.9, -0.9) - 0.2).abs() < 1e-5);
    }

    #[test]
    fn outside_the_square_the_nearest_edge_holds() {
        let t = small();
        assert_eq!(t.height_at(-50.0, -50.0), 0.0);
        assert_eq!(t.height_at(50.0, 50.0), 8.0);
        assert_eq!(t.height_at(50.0, 0.0), 5.0);
    }

    #[test]
    fn the_asset_bytes_read_back_to_the_same_heights() {
        let t = small();
        let bytes = t.encode();
        assert!(is_terrain(&bytes));
        assert_eq!(bytes.len(), 16 + 9 * 2);
        let back = Terrain::decode("t", &bytes, 4.0).unwrap();
        assert_eq!(back.range(), (0.0, 8.0));
        for k in 0..9 {
            let (i, j) = (k % 3, k / 3);
            assert!((back.sample(i, j) - k as f32).abs() < 1e-3);
        }
    }

    #[test]
    fn a_level_terrain_round_trips() {
        let t = Terrain::new("t", 2, 10.0, vec![1.5; 4]).unwrap();
        let back = Terrain::decode("t", &t.encode(), 10.0).unwrap();
        assert_eq!(back.height_at(3.0, -2.0), 1.5);
    }

    #[test]
    fn bad_asset_bytes_are_refused() {
        let good = small().encode();
        assert!(Terrain::decode("t", b"PNG?", 4.0).is_err(), "not terrain");
        assert!(Terrain::decode("t", &good[..good.len() - 1], 4.0).is_err(), "short");
        let mut version = good.clone();
        version[4] = 9;
        assert!(Terrain::decode("t", &version, 4.0).is_err(), "unknown version");
        let mut order = good.clone();
        order[8..12].copy_from_slice(&10.0f32.to_le_bytes());
        assert!(Terrain::decode("t", &order, 4.0).is_err(), "lowest above highest");
        let mut one = good;
        one[6..8].copy_from_slice(&1u16.to_le_bytes());
        assert!(Terrain::decode("t", &one, 4.0).is_err(), "one sample per side");
    }

    #[test]
    fn sizes_out_of_range_are_refused() {
        assert!(Terrain::new("t", 1, 4.0, vec![0.0]).is_err());
        assert!(Terrain::new("t", 514, 4.0, vec![0.0; 514 * 514]).is_err());
        assert!(Terrain::new("t", 2, 4.0, vec![0.0; 3]).is_err());
        assert!(Terrain::new("t", 2, 0.0, vec![0.0; 4]).is_err());
        assert!(Terrain::new("t", 2, 4.0, vec![0.0, f32::NAN, 0.0, 0.0]).is_err());
    }

    #[test]
    fn hills_are_the_same_from_the_same_seed_and_flat_in_the_middle() {
        let a = Terrain::hills("h", 7, 65, 128.0, 0.0, 10.0, 12.0).unwrap();
        let b = Terrain::hills("h", 7, 65, 128.0, 0.0, 10.0, 12.0).unwrap();
        let c = Terrain::hills("h", 8, 65, 128.0, 0.0, 10.0, 12.0).unwrap();
        assert_eq!(a.encode(), b.encode());
        assert_ne!(a.encode(), c.encode());
        assert_eq!(a.height_at(0.0, 0.0), 0.0);
        assert_eq!(a.height_at(8.0, -8.0), 0.0, "within the flat middle");
        let (low, high) = a.range();
        assert!(
            low >= 0.0 && high <= 10.0 && high > 3.0,
            "hills between 0 and 10 m: {low}..{high}"
        );
    }
}
