//! Images (SPEC 21): the assets a world keeps, the checks an upload must pass, and the reading of an image's size.
//! The hub keeps every asset in memory, so an `AssetGet` is answered without the store; the store keeps them on disk.

use std::collections::BTreeMap;
use std::sync::Arc;

use tv_store::StoredAsset;
use tv_world::{Role, TERRAIN_CONTENT_TYPE, WorldConfig, asset_name_ok, is_terrain};

use crate::convert::Refusal;
use tv_proto::v1::ErrorCode;

/// The largest side of an image, in pixels (SPEC 21.1).
pub const MAX_SIDE: u32 = 1024;

/// A request about an asset, from a session to the hub.
#[derive(Debug, Clone, PartialEq)]
pub enum AssetRequest {
    Put { name: String, data: Vec<u8> },
    Get { name: String },
}

/// One asset in memory.
#[derive(Clone, Debug)]
pub struct Asset {
    pub owner: String,
    pub content_type: &'static str,
    pub data: Arc<Vec<u8>>,
}

/// The assets of one world, by name.
#[derive(Default, Debug)]
pub struct Assets {
    items: BTreeMap<String, Asset>,
}

impl Assets {
    /// The assets read from the store at start-up.
    pub fn new(stored: Vec<StoredAsset>) -> Self {
        let items = stored
            .into_iter()
            .filter_map(|a| {
                let content_type = match a.content_type.as_str() {
                    "image/png" => "image/png",
                    "image/jpeg" => "image/jpeg",
                    "model/gltf-binary" => "model/gltf-binary",
                    TERRAIN_CONTENT_TYPE => TERRAIN_CONTENT_TYPE,
                    _ => return None,
                };
                Some((a.name, Asset { owner: a.owner, content_type, data: Arc::new(a.data) }))
            })
            .collect();
        Assets { items }
    }

    pub fn get(&self, name: &str) -> Option<&Asset> {
        self.items.get(name)
    }

    pub fn len(&self) -> usize {
        self.items.len()
    }

    pub fn is_empty(&self) -> bool {
        self.items.is_empty()
    }

    /// Whether `role` may store `data` as `name` for `user` now, and the image's content type if so (SPEC 21.1).
    pub fn check_put(
        &self,
        config: &WorldConfig,
        role: Role,
        user: &str,
        name: &str,
        data: &[u8],
    ) -> Result<&'static str, Refusal> {
        if role < Role::Builder {
            return Err(Refusal::new(ErrorCode::PermissionDenied, "visitors cannot upload images"));
        }
        if !asset_name_ok(name) {
            return Err(Refusal::new(
                ErrorCode::InvalidArgument,
                "an asset name is 1 to 32 characters of a-z, 0-9, _ and -",
            ));
        }
        // Terrain is made by the host (SPEC 23.1): not uploaded, and not replaced by an upload.
        if is_terrain(data) {
            return Err(Refusal::new(
                ErrorCode::InvalidArgument,
                "terrain is made by the host with `tinyverse-server terrain`, not uploaded",
            ));
        }
        if self.items.get(name).is_some_and(|a| a.content_type == TERRAIN_CONTENT_TYPE) {
            return Err(Refusal::new(
                ErrorCode::PermissionDenied,
                format!("the asset {name} is terrain, made by the host"),
            ));
        }
        let limits = &config.limits;
        let content_type = if is_glb(data) {
            // A mesh (SPEC 22.1): a binary glTF 2.0 file whose length field matches its size.
            if data.len() > limits.max_mesh_bytes {
                return Err(Refusal::new(
                    ErrorCode::LimitExceeded,
                    format!("a mesh is at most {} KiB", limits.max_mesh_bytes / 1024),
                ));
            }
            crate::glb::validate(data).map_err(|e| Refusal::new(ErrorCode::InvalidArgument, e))?;
            "model/gltf-binary"
        } else {
            if data.len() > limits.max_asset_bytes {
                return Err(Refusal::new(
                    ErrorCode::LimitExceeded,
                    format!("an image is at most {} KiB", limits.max_asset_bytes / 1024),
                ));
            }
            let (content_type, width, height) =
                image_size(data).map_err(|e| Refusal::new(ErrorCode::InvalidArgument, e))?;
            if width == 0 || height == 0 || width > MAX_SIDE || height > MAX_SIDE {
                return Err(Refusal::new(
                    ErrorCode::InvalidArgument,
                    format!(
                        "an image is at most {MAX_SIDE} by {MAX_SIDE} pixels, got {width} by {height}"
                    ),
                ));
            }
            content_type
        };
        match self.items.get(name) {
            Some(existing) if existing.owner != user && role != Role::Owner => Err(Refusal::new(
                ErrorCode::PermissionDenied,
                format!("the asset {name} belongs to another user"),
            )),
            Some(_) => Ok(content_type),
            None if self.items.len() >= limits.max_assets => Err(Refusal::new(
                ErrorCode::LimitExceeded,
                format!("the world keeps at most {} assets", limits.max_assets),
            )),
            None => Ok(content_type),
        }
    }

    /// Records an asset that passed [`Assets::check_put`].
    pub fn insert(&mut self, name: &str, owner: &str, content_type: &'static str, data: Vec<u8>) {
        self.items.insert(
            name.to_owned(),
            Asset { owner: owner.to_owned(), content_type, data: Arc::new(data) },
        );
    }
}

/// Whether the bytes are a binary glTF (GLB) file: its magic word is `glTF`.
pub fn is_glb(data: &[u8]) -> bool {
    data.len() >= 12 && &data[0..4] == b"glTF"
}

/// The content type and pixel size of a PNG or JPEG image, read from its header.
pub fn image_size(data: &[u8]) -> Result<(&'static str, u32, u32), String> {
    const PNG_SIGNATURE: &[u8] = b"\x89PNG\r\n\x1a\n";
    if data.starts_with(PNG_SIGNATURE) {
        if data.len() < 24 || &data[12..16] != b"IHDR" {
            return Err("the PNG has no header".to_owned());
        }
        let width = u32::from_be_bytes([data[16], data[17], data[18], data[19]]);
        let height = u32::from_be_bytes([data[20], data[21], data[22], data[23]]);
        return Ok(("image/png", width, height));
    }
    if data.starts_with(&[0xFF, 0xD8]) {
        return jpeg_size(data).map(|(w, h)| ("image/jpeg", w, h));
    }
    Err("the image is not a PNG or a JPEG".to_owned())
}

/// The pixel size from the first start-of-frame segment of a JPEG (SPEC review fixes 2.1). The client reads the same
/// way (`GlbLoader.ImageDimensions`); the two must give the same answer. A segment length below 2 or past the end of
/// the data, a start-of-frame shorter than 8, and a size of 0 refuse the file; a short frame is never skipped.
fn jpeg_size(data: &[u8]) -> Result<(u32, u32), String> {
    let mut i = 2;
    loop {
        if i + 2 > data.len() || data[i] != 0xFF {
            return Err("the JPEG has no frame header".to_owned());
        }
        let marker = data[i + 1];
        if marker == 0xFF {
            i += 1; // fill byte
            continue;
        }
        // Markers without a length: start of image, restart markers, and standalone TEM.
        if marker == 0xD8 || marker == 0x01 || (0xD0..=0xD7).contains(&marker) {
            i += 2;
            continue;
        }
        if i + 4 > data.len() {
            return Err("the JPEG is cut short".to_owned());
        }
        let length = u16::from_be_bytes([data[i + 2], data[i + 3]]) as usize;
        if length < 2 || i + 2 + length > data.len() {
            return Err(format!(
                "the JPEG segment at byte {i} has length {length}, which is invalid or runs past the end"
            ));
        }
        // Start of frame: baseline, extended and progressive.
        if (0xC0..=0xC2).contains(&marker) {
            if length < 8 {
                return Err(format!(
                    "the JPEG frame header at byte {i} is {length} bytes, under 8"
                ));
            }
            let height = u16::from_be_bytes([data[i + 5], data[i + 6]]) as u32;
            let width = u16::from_be_bytes([data[i + 7], data[i + 8]]) as u32;
            if width == 0 || height == 0 {
                return Err("the JPEG has a size of 0".to_owned());
            }
            return Ok((width, height));
        }
        i += 2 + length;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A PNG header with the given size (the rest is not needed to read the size).
    fn png(width: u32, height: u32) -> Vec<u8> {
        let mut v = b"\x89PNG\r\n\x1a\n".to_vec();
        v.extend_from_slice(&13u32.to_be_bytes());
        v.extend_from_slice(b"IHDR");
        v.extend_from_slice(&width.to_be_bytes());
        v.extend_from_slice(&height.to_be_bytes());
        v
    }

    /// A JPEG with an APP0 segment and a baseline frame of the given size.
    fn jpeg(width: u16, height: u16) -> Vec<u8> {
        let mut v = vec![0xFF, 0xD8];
        v.extend_from_slice(&[0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00]); // APP0, length 4 (no payload)
        v.extend_from_slice(&[0xFF, 0xC0, 0x00, 0x0B, 0x08]);
        v.extend_from_slice(&height.to_be_bytes());
        v.extend_from_slice(&width.to_be_bytes());
        v.extend_from_slice(&[0x01, 0x01, 0x11, 0x00]);
        v
    }

    #[test]
    fn reads_the_size_of_a_png_and_a_jpeg() {
        assert_eq!(image_size(&png(64, 32)), Ok(("image/png", 64, 32)));
        assert_eq!(image_size(&jpeg(300, 200)), Ok(("image/jpeg", 300, 200)));
    }

    #[test]
    fn a_jpeg_frame_header_is_read_strictly() {
        let frame = [0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x0F, 0xA0, 0x0F, 0xA0, 0x01, 0x01, 0x11, 0x00];
        // SPEC review fixes 2.1: a short SOF0 is refused, not skipped (it used to read 255 by 1).
        let mut short = vec![0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x06, 0x08, 0x00, 0x01, 0x00];
        short.extend_from_slice(&frame);
        assert!(image_size(&short).is_err(), "a frame header of 6 bytes");
        let mut one = vec![0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x01, 0x00];
        one.extend_from_slice(&frame);
        assert!(image_size(&one).is_err(), "a segment length below 2");
        let mut past = vec![0xFF, 0xD8, 0xFF, 0xE0, 0xFF, 0xFF, 0x00];
        past.extend_from_slice(&frame);
        assert!(image_size(&past).is_err(), "a segment running past the end");
        assert!(image_size(&jpeg(0, 16)).is_err() && image_size(&jpeg(16, 0)).is_err(), "size 0");
        assert_eq!(image_size(&jpeg(4000, 4000)), Ok(("image/jpeg", 4000, 4000)));
    }

    #[test]
    fn refuses_what_is_not_an_image() {
        assert!(image_size(b"GIF89a....").is_err());
        assert!(image_size(&[]).is_err());
        assert!(image_size(&png(8, 8)[..20]).is_err(), "a truncated PNG header");
    }

    #[test]
    fn a_builder_stores_an_image_within_the_limits() {
        let config = WorldConfig::default();
        let assets = Assets::default();
        let data = png(256, 256);
        assert_eq!(assets.check_put(&config, Role::Builder, "u", "brick", &data), Ok("image/png"));
        assert!(assets.check_put(&config, Role::Visitor, "u", "brick", &data).is_err());
        assert!(assets.check_put(&config, Role::Builder, "u", "Bad Name", &data).is_err());
        assert!(assets.check_put(&config, Role::Builder, "u", "brick", &png(2048, 16)).is_err());
        assert!(assets.check_put(&config, Role::Builder, "u", "brick", &[0; 16]).is_err());
    }

    #[test]
    fn only_the_uploader_or_the_owner_replaces_an_asset() {
        let config = WorldConfig::default();
        let mut assets = Assets::default();
        assets.insert("brick", "alice", "image/png", png(8, 8));
        let data = png(8, 8);
        assert!(assets.check_put(&config, Role::Builder, "bob", "brick", &data).is_err());
        assert!(assets.check_put(&config, Role::Builder, "alice", "brick", &data).is_ok());
        assert!(assets.check_put(&config, Role::Owner, "bob", "brick", &data).is_ok());
    }

    /// A GLB file: the glTF 2.0 header, its length field set to `length`, padded to `total` bytes.
    fn glb(total: usize, length: usize) -> Vec<u8> {
        let mut v = include_bytes!("../tests/fixtures/repairs/triangle.glb").to_vec();
        let json = u32::from_le_bytes(v[12..16].try_into().unwrap()) as usize;
        let padding = total.saturating_sub(v.len());
        v.splice(20 + json..20 + json, std::iter::repeat_n(b' ', padding));
        v[12..16].copy_from_slice(&((json + padding) as u32).to_le_bytes());
        v[8..12].copy_from_slice(&(length as u32).to_le_bytes());
        v
    }

    fn refusal(config: &WorldConfig, data: &[u8]) -> Refusal {
        Assets::default().check_put(config, Role::Builder, "u", "statue", data).unwrap_err()
    }

    #[test]
    fn a_mesh_is_a_glb_file_whose_length_field_matches_its_size() {
        let config = WorldConfig::default();
        let assets = Assets::default();
        let ok = assets.check_put(&config, Role::Builder, "u", "statue", &glb(512, 512));
        assert_eq!(ok, Ok("model/gltf-binary"));

        for (data, what) in [
            (glb(512, 1000), "a length field larger than the file"),
            (glb(512, 32), "a length field smaller than the file"),
            (glb(512, 0), "a length field of zero"),
        ] {
            let r = refusal(&config, &data);
            assert_eq!(r.code, ErrorCode::InvalidArgument, "{what}");
            assert!(r.message.contains("GLB"), "{what}: {}", r.message);
        }
    }

    #[test]
    fn a_file_too_short_for_the_glb_header_is_not_taken_for_a_mesh() {
        // The magic word alone, or a header cut short: not a GLB, and not an image either.
        let config = WorldConfig::default();
        for data in [b"glTF".to_vec(), glb(512, 512)[..11].to_vec()] {
            assert!(!is_glb(&data), "{} bytes", data.len());
            let r = refusal(&config, &data);
            assert_eq!(r.code, ErrorCode::InvalidArgument, "{} bytes", data.len());
        }
    }

    #[test]
    fn a_mesh_has_its_own_size_limit() {
        let mut config = WorldConfig::default();
        config.limits.max_mesh_bytes = 1024;
        config.limits.max_asset_bytes = 64;
        let assets = Assets::default();
        // Larger than an image may be, within the mesh limit: accepted as a mesh.
        assert!(assets.check_put(&config, Role::Builder, "u", "statue", &glb(1024, 1024)).is_ok());
        let r = refusal(&config, &glb(1028, 1028));
        assert_eq!(r.code, ErrorCode::LimitExceeded);
        assert!(r.message.contains("mesh"), "{}", r.message);
    }

    #[test]
    fn the_world_keeps_a_limited_number_of_assets() {
        let mut config = WorldConfig::default();
        config.limits.max_assets = 1;
        let mut assets = Assets::default();
        assets.insert("brick", "alice", "image/png", png(8, 8));
        assert!(assets.check_put(&config, Role::Builder, "alice", "wood", &png(8, 8)).is_err());
        assert!(assets.check_put(&config, Role::Builder, "alice", "brick", &png(8, 8)).is_ok());
    }
}
