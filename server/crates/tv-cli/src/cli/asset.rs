//! `asset`: upload and download images (SPEC 21).

use std::io::Write;

use clap::Subcommand;
use tv_proto::v1::{client_message::Body as CBody, server_message::Body as SBody};

use super::{Failure, Global, common::join_request, emit};

#[derive(Subcommand, Debug, Clone)]
pub enum AssetCommand {
    /// Upload a PNG or JPEG under a name (1 to 32 characters of a-z, 0-9, _ and -), replacing one of that name.
    Put {
        /// The name the objects use.
        // Its own id: "name" is the global --name, which would share the value.
        #[arg(id = "asset_name", value_name = "NAME")]
        name: String,
        /// The image file.
        file: std::path::PathBuf,
    },
    /// Write an asset's image to a file.
    Get {
        /// The asset's name.
        // Its own id: "name" is the global --name, which would share the value.
        #[arg(id = "asset_name", value_name = "NAME")]
        name: String,
        /// Where to write the image.
        file: std::path::PathBuf,
    },
}

pub(super) async fn asset(
    g: &Global,
    asset: &AssetCommand,
    out: &mut dyn Write,
) -> Result<(), Failure> {
    match asset {
        AssetCommand::Put { name, file } => {
            let data = std::fs::read(file)
                .map_err(|e| Failure::Failed(format!("cannot read {}: {e}", file.display())))?;
            let size = data.len();
            let body = CBody::AssetPut(tv_proto::v1::AssetPut { name: name.clone(), data });
            let reply = join_request(g, body).await?;
            match reply.body {
                Some(SBody::Ack(_)) => {
                    emit(out, format!("stored the asset {name} ({size} bytes)"));
                    Ok(())
                }
                other => Err(Failure::Failed(format!(
                    "expected Ack, got {}",
                    crate::client::body_name(&other)
                ))),
            }
        }
        AssetCommand::Get { name, file } => {
            let body = CBody::AssetGet(tv_proto::v1::AssetGet { name: name.clone() });
            let reply = join_request(g, body).await?;
            match reply.body {
                Some(SBody::AssetData(a)) => {
                    std::fs::write(file, &a.data).map_err(|e| {
                        Failure::Failed(format!("cannot write {}: {e}", file.display()))
                    })?;
                    emit(
                        out,
                        format!(
                            "wrote the asset {name} ({} bytes) to {}",
                            a.data.len(),
                            file.display()
                        ),
                    );
                    Ok(())
                }
                other => Err(Failure::Failed(format!(
                    "expected AssetData, got {}",
                    crate::client::body_name(&other)
                ))),
            }
        }
    }
}
