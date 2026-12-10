//! `create`, `update`, `delete` and `touch`: the commands on objects.

use std::io::Write;

use clap::Args;
use tv_proto::v1::{
    Color, ObjectCreate, ObjectDelete, ObjectSpec, ObjectTouch, ObjectUpdate, Quat, Vec3,
    client_message::Body as CBody, server_message::Body as SBody,
};

use super::{
    Failure, Global, REPLY_TIMEOUT,
    common::{emit, join},
};
use crate::{
    format::object_line,
    parse::{parse_color, parse_material, parse_rotation, parse_scale, parse_shape, parse_vec3},
    repl::default_spec,
};

#[derive(Args, Debug, Clone)]
pub struct CreateArgs {
    /// box, sphere, cylinder, cone, wedge or plane.
    #[arg(long, default_value = "box", value_parser = parse_shape_arg)]
    pub shape: i32,
    /// Centre, x,y,z.
    #[arg(long = "pos", value_parser = parse_vec3, allow_hyphen_values = true)]
    pub position: Vec3,
    /// Quaternion x,y,z,w or Euler degrees x,y,z.
    #[arg(long = "rot", value_parser = parse_rotation, allow_hyphen_values = true)]
    pub rotation: Option<Quat>,
    /// Size in metres: one number or x,y,z. Default 1.
    #[arg(long, value_parser = parse_scale, allow_hyphen_values = true)]
    pub scale: Option<Vec3>,
    /// #rrggbb[aa] or r,g,b[,a] in 0..1 (both sRGB). Default light grey.
    #[arg(long, value_parser = parse_color)]
    pub color: Option<Color>,
    /// matte, glossy, metal, glass or emissive.
    #[arg(long, default_value = "matte", value_parser = parse_material_arg)]
    pub material: i32,
    /// Optional label.
    #[arg(long = "object-name", value_name = "NAME", default_value = "")]
    pub object_name: String,
    /// An asset (an uploaded image) on the object's surface, tinted by the colour (SPEC 21).
    #[arg(long, value_name = "ASSET", default_value = "")]
    pub texture: String,
    /// A mesh asset (an uploaded GLB file) drawn instead of the shape (SPEC 22).
    #[arg(long, value_name = "ASSET", default_value = "")]
    pub mesh: String,
    /// Whether avatars collide with it.
    #[arg(long, default_value_t = true, action = clap::ArgAction::Set)]
    pub solid: bool,
    /// Whether only its owner (and world owners) may edit it.
    #[arg(long, default_value_t = false, action = clap::ArgAction::Set)]
    pub locked: bool,
    /// Floating text shown above the object (at most 100 characters by default).
    #[arg(long, value_name = "TEXT", default_value = "")]
    pub text: String,
    /// Avatars can sit on it (`--seat` alone means true). The avatar sits on
    /// the middle of its top, facing the way the object faces (its yaw).
    #[arg(long, default_value_t = false, num_args = 0..=1, default_missing_value = "true",
          action = clap::ArgAction::Set)]
    pub seat: bool,
    /// Make it water (`--water` alone means true): avatars pass into it and
    /// swim at its top, whatever `--solid` says.
    #[arg(long, default_value_t = false, num_args = 0..=1, default_missing_value = "true",
          action = clap::ArgAction::Set)]
    pub water: bool,
}

#[derive(Args, Debug, Clone)]
pub struct UpdateArgs {
    /// Object id.
    pub id: u64,
    #[arg(long, value_parser = parse_shape_arg)]
    pub shape: Option<i32>,
    #[arg(long = "pos", value_parser = parse_vec3, allow_hyphen_values = true)]
    pub position: Option<Vec3>,
    #[arg(long = "rot", value_parser = parse_rotation, allow_hyphen_values = true)]
    pub rotation: Option<Quat>,
    #[arg(long, value_parser = parse_scale, allow_hyphen_values = true)]
    pub scale: Option<Vec3>,
    #[arg(long, value_parser = parse_color)]
    pub color: Option<Color>,
    #[arg(long, value_parser = parse_material_arg)]
    pub material: Option<i32>,
    /// New label; an empty string clears it.
    #[arg(long = "object-name", value_name = "NAME")]
    pub object_name: Option<String>,
    #[arg(long, action = clap::ArgAction::Set)]
    pub solid: Option<bool>,
    #[arg(long, action = clap::ArgAction::Set)]
    pub locked: Option<bool>,
    /// New floating text; an empty string removes it.
    #[arg(long, value_name = "TEXT")]
    pub text: Option<String>,
    /// Make it a seat or not (`--seat` alone means true). Clearing it stands
    /// up whoever sits on it.
    #[arg(long, num_args = 0..=1, default_missing_value = "true", action = clap::ArgAction::Set)]
    pub seat: Option<bool>,
    /// Make it water or not (`--water` alone means true).
    #[arg(long, num_args = 0..=1, default_missing_value = "true", action = clap::ArgAction::Set)]
    pub water: Option<bool>,
}

fn parse_shape_arg(s: &str) -> Result<i32, String> {
    parse_shape(s).map(|v| v as i32)
}

fn parse_material_arg(s: &str) -> Result<i32, String> {
    parse_material(s).map(|v| v as i32)
}

/// The spec `create` sends for its flags.
pub fn create_spec(a: &CreateArgs) -> ObjectSpec {
    let mut spec = default_spec(tv_proto::v1::Shape::Box, a.position);
    spec.shape = a.shape;
    spec.name = a.object_name.clone();
    spec.texture = a.texture.clone();
    spec.mesh = a.mesh.clone();
    if let Some(r) = a.rotation {
        spec.rotation = Some(r);
    }
    if let Some(s) = a.scale {
        spec.scale = Some(s);
    }
    if let Some(c) = a.color {
        spec.color = Some(c);
    }
    spec.material = a.material;
    spec.solid = a.solid;
    spec.locked = a.locked;
    spec.text = a.text.clone();
    spec.seat = a.seat;
    spec.water = a.water;
    spec
}

/// The update `update` sends for its flags: only the given fields are set.
pub fn update_message(a: &UpdateArgs) -> ObjectUpdate {
    ObjectUpdate {
        id: a.id,
        name: a.object_name.clone(),
        shape: a.shape,
        position: a.position,
        rotation: a.rotation,
        scale: a.scale,
        color: a.color,
        material: a.material,
        solid: a.solid,
        locked: a.locked,
        text: a.text.clone(),
        seat: a.seat,
        water: a.water,
        texture: None,
        mesh: None,
    }
}

async fn object_request(g: &Global, body: CBody, out: &mut dyn Write) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let reply = client.request(body, REPLY_TIMEOUT).await;
    let result = match reply {
        Ok(m) => match &m.body {
            Some(SBody::ObjectCreated(c)) => {
                emit(out, object_line(&c.object.clone().unwrap_or_default()));
                Ok(())
            }
            Some(SBody::ObjectUpdated(u)) => {
                emit(out, object_line(&u.object.clone().unwrap_or_default()));
                Ok(())
            }
            Some(SBody::ObjectDeleted(d)) => {
                emit(out, format!("deleted object {}", d.id));
                Ok(())
            }
            Some(SBody::Ack(_)) => {
                emit(out, "ok");
                Ok(())
            }
            other => Err(Failure::Failed(format!(
                "unexpected reply {}",
                crate::client::body_name(other)
            ))),
        },
        Err(e) => Err(e.into()),
    };
    client.close().await;
    result
}

pub(super) async fn create(g: &Global, a: &CreateArgs, out: &mut dyn Write) -> Result<(), Failure> {
    let body = CBody::ObjectCreate(ObjectCreate { spec: Some(create_spec(a)) });
    object_request(g, body, out).await
}

pub(super) async fn update(g: &Global, a: &UpdateArgs, out: &mut dyn Write) -> Result<(), Failure> {
    object_request(g, CBody::ObjectUpdate(update_message(a)), out).await
}

pub(super) async fn delete(g: &Global, id: u64, out: &mut dyn Write) -> Result<(), Failure> {
    object_request(g, CBody::ObjectDelete(ObjectDelete { id }), out).await
}

pub(super) async fn touch(g: &Global, id: u64, out: &mut dyn Write) -> Result<(), Failure> {
    let mut client = join(g).await?;
    let reply =
        client.request(CBody::ObjectTouch(ObjectTouch { member: 0, object_id: id }), REPLY_TIMEOUT);
    let result = match reply.await {
        Ok(m) => match &m.body {
            Some(SBody::Ack(_)) => {
                emit(out, format!("touched object {id}"));
                Ok(())
            }
            other => Err(Failure::Failed(format!(
                "expected Ack, got {}",
                crate::client::body_name(other)
            ))),
        },
        Err(e) => Err(e.into()),
    };
    client.close().await;
    result
}
