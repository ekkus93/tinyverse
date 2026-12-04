//! The MCP tools: their schemas, argument checks, the protocol messages they
//! send and the text they return.

use std::time::Duration;

use serde_json::{Value, json};
use tokio::time::Instant;
use tv_proto::v1::{
    ChatChannel, Material, MoveMode, ObjectInfo, ObjectSpec, Quat, ServerMessage, Shape, Vec3,
    client_message::Body as C, server_message::Body as S,
};

use crate::args::Args;
use crate::format::{self, num, vec3};
use crate::model::{LogLine, Session};
use crate::world::{Bridge, Pending, Reply, error_text};

mod chat;
mod info;
mod inventory;
mod look;
mod moving;
mod objects;
mod scripts;
mod seats;

use chat::*;
use info::*;
use look::*;
use moving::*;
use objects::*;
use scripts::*;
use seats::*;

/// What a tool call returns to the assistant.
#[derive(Debug, Clone, PartialEq)]
pub struct ToolResult {
    pub text: String,
    pub is_error: bool,
}

impl ToolResult {
    fn error(text: impl Into<String>) -> Self {
        ToolResult { text: text.into(), is_error: true }
    }
}

type Outcome = Result<String, String>;

const COORDS: &str = "Coordinates are metres in a left-handed, Y-up frame (as in Unity): \
    y is height and the ground is at y = 0, or follows the hills in a world with terrain; seen \
    from above, +x is to the right of +z. \
    Headings and yaw are degrees clockwise seen from above: 0 faces +z, 90 faces +x.";

/// The server ends a `MoveTo` by snapping to the target with zero velocity.
/// Stopped within this distance (metres) of the target counts as arrived.
const ARRIVE_TOLERANCE: f32 = 0.5;
/// Closer than this counts as already there, moving or not (the server sends
/// no state at all for a move to the point the avatar stands on).
const AT_TARGET: f32 = 0.01;
const MAX_WAIT_S: f32 = 120.0;

const SHAPES: &[&str] = &["box", "sphere", "cylinder", "cone", "wedge", "plane"];
const MATERIALS: &[&str] = &["matte", "glossy", "metal", "glass", "emissive"];
const OBJECT_FIELDS: &[&str] = &[
    "shape",
    "position",
    "scale",
    "rotation_euler_deg",
    "color",
    "colour",
    "material",
    "name",
    "solid",
    "locked",
    "text",
    "seat",
    "water",
];

/// After sitting down, how long to collect what the seat's script says.
const SIT_SETTLE: Duration = Duration::from_millis(600);

/// After a touch, how long to wait for the script's first visible effect.
const TOUCH_WAIT: Duration = Duration::from_millis(1500);
/// After the first effect, how long to collect more.
const TOUCH_SETTLE: Duration = Duration::from_millis(400);

fn vec3_schema(desc: &str) -> Value {
    json!({
        "type": "object",
        "description": desc,
        "properties": {
            "x": {"type": "number"},
            "y": {"type": "number"},
            "z": {"type": "number"}
        },
        "required": ["x", "y", "z"],
        "additionalProperties": false
    })
}

fn id_schema(desc: &str) -> Value {
    json!({"type": ["integer", "string"], "description": desc})
}

fn object_properties() -> serde_json::Map<String, Value> {
    let mut p = serde_json::Map::new();
    p.insert(
        "shape".into(),
        json!({
            "type": "string",
            "enum": SHAPES,
            "description": "Primitive shape. Each fits a 1 m cube centred on `position` before \
                scaling. cylinder: axis along y. cone: apex at +y. wedge: a box cut along its \
                diagonal, full height at -z sloping to zero at +z. plane: a flat 1x1 m quad in \
                the xz plane facing +y (its y scale is ignored)."
        }),
    );
    p.insert(
        "position".into(),
        vec3_schema(
            "Centre of the object in metres. A 1 m box resting on the ground has y = 0.5 \
             (y = scale.y / 2 in general).",
        ),
    );
    p.insert(
        "scale".into(),
        json!({
            "description": "Size per axis in metres (width x, height y, depth z), each 0.01..64 \
                unless the world says otherwise. A single number means the same on every axis. \
                Default 1.",
            "anyOf": [
                {"type": "number"},
                vec3_schema("Size per axis in metres.")
            ]
        }),
    );
    p.insert(
        "rotation_euler_deg".into(),
        vec3_schema(
            "Rotation as Euler angles in degrees, applied as in Unity's Quaternion.Euler: \
             z (roll) first, then x (pitch), then y (yaw), about the world axes. \
             {\"x\":0,\"y\":90,\"z\":0} turns the object clockwise seen from above so that \
             its +z face points to +x. Default: no rotation. Absolute, not added to the \
             current rotation.",
        ),
    );
    p.insert(
        "color".into(),
        json!({
            "type": "string",
            "description": format!(
                "Colour as \"#rrggbb\" or \"#rrggbbaa\" (sRGB, like CSS), or a name: {}. \
                 Default white.",
                format::colour_names()
            )
        }),
    );
    p.insert(
        "material".into(),
        json!({"type": "string", "enum": MATERIALS, "description": "Surface preset. Default matte."}),
    );
    p.insert(
        "name".into(),
        json!({"type": "string", "description": "Optional label, at most 64 characters."}),
    );
    p.insert(
        "solid".into(),
        json!({"type": "boolean", "description": "Avatars collide with it. Default true."}),
    );
    p.insert(
        "locked".into(),
        json!({
            "type": "boolean",
            "description": "Only you (and world owners) may edit or delete it. Default false."
        }),
    );
    p.insert(
        "text".into(),
        json!({
            "type": "string",
            "description": "Floating text drawn above the object, like a sign; at most 100 \
                characters, line breaks allowed. Default none."
        }),
    );
    p.insert(
        "seat".into(),
        json!({
            "type": "boolean",
            "description": "Avatars can sit on it with sit_on, one at a time. A seated avatar \
                sits on the middle of the object's top, facing the way the object faces (its \
                yaw: rotation_euler_deg.y; 0 faces +z). For a chair made of several objects, \
                make only the seat board or cushion a seat, and turn it to face the way \
                people should look. Default false."
        }),
    );
    p.insert(
        "water".into(),
        json!({
            "type": "boolean",
            "description": "Water that avatars swim in: a pond, a pool, a fountain basin. It \
                never blocks an avatar, whatever `solid` says; a walking avatar whose feet are \
                in it floats up to its top and swims there. A solid object that is not water \
                inside it (a stepping stone, a pier) is land. Does not change how it looks: \
                use a blue glass colour for water. Default false."
        }),
    );
    p
}

/// The tool list, in a fixed order.
pub fn definitions() -> Vec<Value> {
    let empty = json!({"type": "object", "properties": {}, "additionalProperties": false});

    let create_props = object_properties();
    let mut edit_props = serde_json::Map::new();
    edit_props
        .insert("id".into(), id_schema("Id of the object to change (from look or list_objects)."));
    for (k, v) in object_properties() {
        edit_props.insert(k, v);
    }
    if let Some(Value::Object(name)) = edit_props.get_mut("name") {
        name.insert(
            "description".into(),
            json!("New label, at most 64 characters; an empty string removes the label."),
        );
    }
    if let Some(Value::Object(seat)) = edit_props.get_mut("seat") {
        seat.insert(
            "description".into(),
            json!(
                "Make it a seat (true) or not (false). Making it not a seat stands up whoever \
                 sits on it; moving or turning a seat carries its occupant along."
            ),
        );
    }
    if let Some(Value::Object(water)) = edit_props.get_mut("water") {
        water.insert(
            "description".into(),
            json!(
                "Make it water that avatars swim in (true) or not (false). Avatars always pass \
                 into water, whatever `solid` says."
            ),
        );
    }
    if let Some(Value::Object(text)) = edit_props.get_mut("text") {
        text.insert(
            "description".into(),
            json!(
                "New floating text above the object, at most 100 characters; an empty string \
                 removes it."
            ),
        );
    }

    let mut tools = vec![
        json!({
            "name": "look",
            "title": "Look around",
            "description": format!(
                "Describe what is around your avatar: a short summary, then every nearby avatar \
                 and object (nearest first) with id, position, distance and bearing (degrees \
                 relative to where you face: 0 ahead, positive to the right, negative to the \
                 left). Call this first when you arrive and whenever you need to know what is \
                 near you. {COORDS}"
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "radius": {
                        "type": "number",
                        "minimum": 0,
                        "description": "How far to look, in metres. Omit for the server default; \
                            the server caps it (see world_info)."
                    }
                },
                "additionalProperties": false
            },
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "move_to",
            "title": "Walk, run or fly to a point",
            "description": format!(
                "Move your avatar to a point. Walking and running find their own way: round \
                 solid objects, up steps (anything up to 0.4 m high is stepped onto) and ramps, \
                 and down off edges; they ignore y and end standing on whatever floor is at the \
                 target (the ground, y = 0, or the hillside in a world with terrain, or the top \
                 of something built), coming down on the way if you were in the air. They go up \
                 slopes of up to 45 degrees and round steeper ones. A target that cannot be \
                 reached (inside a closed room, on a roof with no way up, up a cliff) takes you \
                 as near as the way allows. Flying moves in 3D and also finds its way: up over \
                 what is in the way (hills too) and down, or round it; a flight to a point under \
                 the ground ends on it. With \
                 wait=true (the default) this returns when you arrive, stop, or the timeout \
                 passes, and reports where you ended up. With wait=false it returns at once \
                 while the avatar keeps moving. Typical speeds: walk 2 m/s, run 6 m/s, fly \
                 16 m/s. {COORDS}"
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "x": {"type": "number", "description": "Target x in metres."},
                    "y": {"type": "number", "description": "Target height in metres; only used when flying. Default: current height."},
                    "z": {"type": "number", "description": "Target z in metres."},
                    "mode": {"type": "string", "enum": ["walk", "run", "fly"], "description": "Default walk."},
                    "wait": {"type": "boolean", "description": "Wait until arrival. Default true."},
                    "timeout_s": {"type": "number", "exclusiveMinimum": 0, "maximum": MAX_WAIT_S,
                        "description": "With wait, give up waiting after this many seconds (the avatar keeps moving). Default: enough for the distance, at most 120."}
                },
                "required": ["x", "z"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "stop",
            "title": "Stop moving",
            "description": "Cancel a move_to in progress; the avatar stops where it is.",
            "inputSchema": empty.clone()
        }),
        json!({
            "name": "say",
            "title": "Say something",
            "description": "Say something in chat. `local` (default) is heard by avatars within \
                about 20 m of you; `world` is heard by everyone in the world. At most 500 \
                characters. Replies arrive as chat; use wait_for_chat or recent_chat to read them.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "text": {"type": "string", "minLength": 1, "description": "What to say."},
                    "channel": {"type": "string", "enum": ["local", "world"], "description": "Default local."}
                },
                "required": ["text"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "recent_chat",
            "title": "Read recent chat",
            "description": "Read chat heard since you joined, oldest first, with UTC times, \
                channel and speaker; your own lines are marked (you) and AI agents (agent). \
                Also lists notable events (people joining or leaving, objects others created, \
                changed or deleted) unless include_events is false. With since_last=true \
                (default) only lines not already returned by recent_chat or wait_for_chat.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "since_last": {"type": "boolean", "description": "Only lines not returned before. Default true."},
                    "limit": {"type": "integer", "minimum": 1, "maximum": 300, "description": "At most this many lines, the newest kept. Default 50."},
                    "include_events": {"type": "boolean", "description": "Include join/leave/object events. Default true."}
                },
                "additionalProperties": false
            },
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "wait_for_chat",
            "title": "Wait for someone to speak",
            "description": "Block until someone else says something you can hear, or the timeout \
                passes, then return the chat lines (and events) not yet returned to you. \
                Returns at once if there are already unread lines from others. Use this to \
                wait for a reply after `say`.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "timeout_s": {"type": "number", "exclusiveMinimum": 0, "maximum": MAX_WAIT_S, "description": "Default 30, at most 120."}
                },
                "additionalProperties": false
            },
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "who",
            "title": "Who is here",
            "description": "List everyone present in the world (you first) with name, kind \
                (human or agent), role, avatar id, position, and distance and bearing from you.",
            "inputSchema": empty.clone(),
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "create_object",
            "title": "Build an object",
            "description": format!(
                "Create a primitive object (box, sphere, cylinder, cone, wedge or plane) and \
                 return it with its id. Needs the builder role. To place something in front of \
                 you, use your position and heading from look or who. {COORDS}"
            ),
            "inputSchema": {
                "type": "object",
                "properties": create_props,
                "required": ["shape", "position"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "edit_object",
            "title": "Change an object",
            "description": format!(
                "Change some properties of an existing object; give its id and only the fields \
                 to change. You may edit your own objects and unlocked objects of others \
                 (owners may edit anything). {COORDS}"
            ),
            "inputSchema": {
                "type": "object",
                "properties": edit_props,
                "required": ["id"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "delete_object",
            "title": "Delete an object",
            "description": "Remove an object from the world by id (from look or list_objects). \
                You may delete your own objects and unlocked objects of others. Cannot be undone.",
            "inputSchema": {
                "type": "object",
                "properties": {"id": id_schema("Id of the object to delete.")},
                "required": ["id"],
                "additionalProperties": false
            },
            "annotations": {"destructiveHint": true}
        }),
        json!({
            "name": "touch_object",
            "title": "Touch an object",
            "description": "Touch an object, as a person does by clicking it. Only objects whose \
                script reacts to touch can be touched (look and list_objects say \"reacts to \
                touch\"), and only from within the touch radius (10 m unless world_info says \
                otherwise): move_to it first. Anyone may touch, visitors too. Returns what the \
                object's script visibly did within about a second: its new state and anything \
                it said.",
            "inputSchema": {
                "type": "object",
                "properties": {"id": id_schema("Id of the object to touch.")},
                "required": ["id"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "sit_on",
            "title": "Sit down on a seat",
            "description": "Sit your avatar on a seat: an object that look and list_objects \
                describe as \"a free seat\" (chairs, benches, sofas...). You must be within \
                the touch radius of it (10 m unless world_info says otherwise): move_to it \
                first. Anyone may sit, visitors too; one avatar per seat. The server places \
                you on the seat, facing the way it faces, and everyone sees you sitting. You \
                stay seated until you call stand_up or move_to (which stand you up first), \
                sit_on another seat, or the seat is moved away, deleted or stops being a \
                seat. Returns where you sit and anything the seat's script said.",
            "inputSchema": {
                "type": "object",
                "properties": {"id": id_schema("Id of the seat to sit on.")},
                "required": ["id"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "stand_up",
            "title": "Stand up",
            "description": "Get up from the seat you are sitting on; you stand where you sat. \
                move_to also stands you up, so you only need this to stand without going \
                anywhere. Does nothing if you are not sitting.",
            "inputSchema": empty.clone()
        }),
        json!({
            "name": "set_script",
            "title": "Give an object a Lua script",
            "description": "Give an object a Lua 5.4 script, replacing the one it had, so it \
                reacts to touch, chat, timers and messages and can move, change colour, show \
                floating text and speak. Call script_help first for the API. Send the whole \
                source every time. The result says plainly whether the script is RUNNING or \
                FAILED; on failure it gives the error and its line: fix the source and call \
                set_script again. You may script objects you may edit.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "id": id_schema("Id of the object."),
                    "source": {
                        "type": "string",
                        "minLength": 1,
                        "description": "The complete Lua source, at most 16384 bytes. To remove \
                            a script use remove_script."
                    }
                },
                "required": ["id", "source"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "get_script",
            "title": "Read an object's script",
            "description": "Read the Lua script of an object and whether it is running, failed \
                (with the error and line) or absent. Use it to check on a script after it was \
                touched or ran for a while, or to edit an existing script. Allowed on objects \
                you may edit.",
            "inputSchema": {
                "type": "object",
                "properties": {"id": id_schema("Id of the object.")},
                "required": ["id"],
                "additionalProperties": false
            },
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "remove_script",
            "title": "Remove an object's script",
            "description": "Remove the script of an object, and the values it kept with \
                store.set; the object stays as it is now.",
            "inputSchema": {
                "type": "object",
                "properties": {"id": id_schema("Id of the object.")},
                "required": ["id"],
                "additionalProperties": false
            },
            "annotations": {"destructiveHint": true}
        }),
        json!({
            "name": "script_help",
            "title": "Lua scripting reference",
            "description": "The reference for object scripts: the events a script receives \
                (on_touch, on_chat, on_timer, ...), what it can do (self:set, say, timers, \
                store, send, watch), the libraries, the limits and two worked examples. Read \
                it before writing a script with set_script.",
            "inputSchema": empty.clone(),
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "list_objects",
            "title": "List objects",
            "description": "List objects in the world from your local copy, nearest first, \
                with id, shape, name, position, size, rotation, colour, material, flags and \
                owner. Cheaper than look for finding your own builds.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "radius": {"type": "number", "exclusiveMinimum": 0, "description": "Only objects within this many metres of you. Default: anywhere."},
                    "owner": {"type": "string", "enum": ["me", "anyone"], "description": "`me` for objects you created. Default anyone."},
                    "limit": {"type": "integer", "minimum": 1, "maximum": 500, "description": "Default 50."}
                },
                "additionalProperties": false
            },
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "world_info",
            "title": "World information",
            "description": format!(
                "The world's name, description, bounds (everything must stay inside), spawn \
                 point and ground size, your role and what it allows, your position, and the \
                 server's limits (chat length, object sizes, speeds, look radius). {COORDS}"
            ),
            "inputSchema": empty,
            "annotations": {"readOnlyHint": true}
        }),
    ];
    tools.extend(inventory::definitions());
    tools
}

/// Runs a tool. Returns `None` if there is no tool of that name.
pub async fn call(bridge: &Bridge, name: &str, arguments: Option<&Value>) -> Option<ToolResult> {
    // Check arguments before anything touches the network.
    let allowed: &[&str] = match name {
        "look" => &["radius"],
        "move_to" => &["x", "y", "z", "mode", "wait", "timeout_s"],
        "stop" | "who" | "world_info" => &[],
        "say" => &["text", "channel"],
        "recent_chat" => &["since_last", "limit", "include_events"],
        "wait_for_chat" => &["timeout_s"],
        "create_object" => OBJECT_FIELDS,
        "edit_object" => &[
            "id",
            "shape",
            "position",
            "scale",
            "rotation_euler_deg",
            "color",
            "colour",
            "material",
            "name",
            "solid",
            "locked",
            "text",
            "seat",
            "water",
        ],
        "delete_object" | "touch_object" | "sit_on" | "get_script" | "remove_script" => &["id"],
        "stand_up" => &[],
        "set_script" => &["id", "source"],
        "script_help" => &[],
        "list_objects" => &["radius", "owner", "limit"],
        _ => inventory::allowed(name)?,
    };
    // The reference needs no world.
    if name == "script_help" {
        return Some(match Args::new(name, arguments, allowed) {
            Ok(_) => {
                ToolResult { text: crate::lua_help::LUA_API.trim().to_string(), is_error: false }
            }
            Err(e) => ToolResult::error(e),
        });
    }
    let args = match Args::new(name, arguments, allowed) {
        Ok(a) => a,
        Err(e) => return Some(ToolResult::error(e)),
    };
    let checked = match name {
        "look" => look_args(&args).map(Call::Look),
        "move_to" => move_args(&args).map(Call::MoveTo),
        "stop" => Ok(Call::Stop),
        "say" => say_args(&args).map(Call::Say),
        "recent_chat" => recent_args(&args).map(Call::Recent),
        "wait_for_chat" => args.seconds("timeout_s", MAX_WAIT_S).map(Call::Wait),
        "who" => Ok(Call::Who),
        "create_object" => spec_args(&args, true).map(Call::Create),
        "edit_object" => edit_args(&args).map(Call::Edit),
        "delete_object" => {
            args.id("id").and_then(|id| id.ok_or_else(|| args.missing("id"))).map(Call::Delete)
        }
        "touch_object" => required_id(&args).map(Call::Touch),
        "sit_on" => required_id(&args).map(Call::Sit),
        "stand_up" => Ok(Call::Stand),
        "get_script" => required_id(&args).map(Call::GetScript),
        "remove_script" => required_id(&args).map(Call::RemoveScript),
        "set_script" => script_args(&args).map(|(id, source)| Call::SetScript(id, source)),
        "list_objects" => list_args(&args).map(Call::List),
        "world_info" => Ok(Call::Info),
        _ => match inventory::parse(name, &args) {
            Some(c) => c.map(Call::Inventory),
            None => unreachable!("filtered above"),
        },
    };
    let call = match checked {
        Ok(c) => c,
        Err(e) => return Some(ToolResult::error(e)),
    };

    let note = match bridge.ensure_connected().await {
        Ok(n) => n,
        Err(e) => return Some(ToolResult::error(e)),
    };
    let outcome = match call {
        Call::Look(r) => look(bridge, r).await,
        Call::MoveTo(m) => move_to(bridge, m).await,
        Call::Stop => stop(bridge).await,
        Call::Say(s) => say(bridge, s).await,
        Call::Recent(r) => Ok(recent_chat(bridge, r)),
        Call::Wait(t) => Ok(wait_for_chat(bridge, t).await),
        Call::Who => with_session(bridge, who),
        Call::Create(s) => create(bridge, s).await,
        Call::Edit(e) => edit(bridge, e).await,
        Call::Delete(id) => delete(bridge, id).await,
        Call::Touch(id) => touch(bridge, id).await,
        Call::Sit(id) => sit_on(bridge, id).await,
        Call::Stand => stand_up(bridge).await,
        Call::GetScript(id) => get_script(bridge, id).await,
        Call::SetScript(id, source) => set_script(bridge, id, source).await,
        Call::RemoveScript(id) => remove_script(bridge, id).await,
        Call::List(l) => with_session(bridge, |s| list_objects(s, &l)),
        Call::Info => with_session(bridge, world_info),
        Call::Inventory(c) => inventory::run(bridge, c).await,
    };
    let (mut text, is_error) = match outcome {
        Ok(t) => (t, false),
        Err(t) => (t, true),
    };
    if let Some(n) = note {
        text = format!("{n}\n{text}");
    }
    Some(ToolResult { text, is_error })
}

enum Call {
    Look(Option<f32>),
    MoveTo(MoveArgs),
    Stop,
    Say(SayArgs),
    Recent(RecentArgs),
    Wait(Option<f32>),
    Who,
    Create(SpecArgs),
    Edit(EditArgs),
    Delete(u64),
    Touch(u64),
    Sit(u64),
    Stand,
    GetScript(u64),
    SetScript(u64, String),
    RemoveScript(u64),
    List(ListArgs),
    Info,
    Inventory(inventory::Call),
}

fn required_id(a: &Args) -> Result<u64, String> {
    a.id("id")?.ok_or_else(|| a.missing("id"))
}

fn script_args(a: &Args) -> Result<(u64, String), String> {
    let id = required_id(a)?;
    let source = a.string("source")?.ok_or_else(|| a.missing("source"))?;
    if source.trim().is_empty() {
        return Err(a.err(
            "`source` is empty; give the complete Lua source, or use remove_script to remove \
             the script",
        ));
    }
    Ok((id, source))
}

fn with_session(bridge: &Bridge, f: impl FnOnce(&Session) -> Outcome) -> Outcome {
    let st = bridge.lock();
    match &st.session {
        Some(s) => f(s),
        None => Err(not_connected()),
    }
}

fn not_connected() -> String {
    "The connection to the world dropped just now; try again in a moment.".into()
}

/// Turns a reply into an error if it is a server `Error`.
fn refused(msg: &ServerMessage, what: &str) -> Option<String> {
    error_text(msg).map(|e| format!("The world refused to {what}: {e}"))
}

/// Waits for the reply to a request whose success reply carries nothing we
/// need (`Ack`, or the echo of our own chat line); fails on `Error`.
async fn confirm(bridge: &Bridge, pending: &mut Pending, what: &str) -> Result<(), String> {
    let limit = bridge.config().reply_timeout;
    match pending.wait(limit).await {
        Reply::Message(msg) => match refused(&msg, what) {
            Some(e) => Err(e),
            None => Ok(()),
        },
        Reply::TimedOut => {
            Err(format!("The world did not answer within {} s.", limit.as_secs_f32()))
        }
        Reply::ConnectionLost => {
            Err("The connection to the world was lost before it answered.".into())
        }
    }
}
