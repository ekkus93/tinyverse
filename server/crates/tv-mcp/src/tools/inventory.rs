//! The inventory tools: list, take, place, rename, delete, give, set flags,
//! wear, take off, fit, and the scripts of items (SPEC 19.3 to 19.6).

use serde_json::{Value, json};
use tv_proto::v1::{
    AttachPoint, InventoryDelete, InventoryFit, InventoryGive, InventoryItem, InventoryPlace,
    InventoryRename, InventoryRequest, InventoryRunWhileWornSet, InventoryScriptGet,
    InventoryScriptSet, InventorySetFlags, InventoryTake, InventoryTakeOff, InventoryWear, Vec3,
    client_message::Body as C, server_message::Body as S,
};

use super::{Outcome, id_schema, outside, refused, required_id, short_user, vec3_schema};
use crate::args::Args;
use crate::format::{self, vec3};
use crate::model::Session;
use crate::world::Bridge;

/// The argument names a tool accepts, or `None` if it is not an inventory tool.
pub fn allowed(name: &str) -> Option<&'static [&'static str]> {
    Some(match name {
        "inventory_list" => &[],
        "inventory_take" => &["id"],
        "inventory_place" => &["item_id", "position"],
        "inventory_rename" => &["item_id", "name"],
        "inventory_delete" => &["item_id"],
        "inventory_give" => &["item_id", "avatar_id"],
        "inventory_set_flags" => &["item_id", "copy", "transfer", "modify"],
        "inventory_wear" => &["item_id", "point"],
        "inventory_take_off" => &["item_id"],
        "inventory_fit" => &["item_id", "position", "rotation", "scale"],
        "inventory_script_get" => &["item_id", "member"],
        "inventory_script_set" => &["item_id", "member", "source"],
        "inventory_run_while_worn_set" => &["item_id", "run_while_worn"],
        _ => return None,
    })
}

/// The attachment points by tool name, in body order.
const POINTS: [(&str, AttachPoint); 5] = [
    ("head", AttachPoint::Head),
    ("left_hand", AttachPoint::LeftHand),
    ("right_hand", AttachPoint::RightHand),
    ("back", AttachPoint::Back),
    ("chest", AttachPoint::Chest),
];

fn point_name(p: i32) -> Option<&'static str> {
    POINTS.iter().find(|(_, v)| *v as i32 == p).map(|(n, _)| *n)
}

pub fn definitions() -> Vec<Value> {
    vec![
        json!({
            "name": "inventory_list",
            "title": "List your inventory",
            "description": "List the items in your inventory: id, name, how many objects it \
                holds, who made it, whether you are the creator, its copy, transfer and \
                modify flags (the flags bind everyone but the creator), and where it is worn \
                (or not worn), with its fit (position, rotation, scale) when worn, and whether it has a \
                script and runs it while worn. Your inventory is private to you and belongs to this \
                world only. Items come from inventory_take; use the item id with \
                inventory_place, inventory_rename or inventory_delete.",
            "inputSchema": {"type": "object", "properties": {}, "additionalProperties": false},
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "inventory_take",
            "title": "Take an object into your inventory",
            "description": "Take an object, together with every object linked to it, out of the \
                world and into your inventory as one item. You may take it only if you \
                created it (not merely edited it) or you are a world owner: a builder may edit \
                someone's unlocked object but may not take it. Objects with a script cannot \
                be taken yet. The objects disappear from the world for everyone; place the \
                item again with inventory_place. The inventory holds a limited number of \
                items and an item a limited number of objects (the error says how many). \
                Returns the new item id.",
            "inputSchema": {
                "type": "object",
                "properties": {"id": id_schema(
                    "Id of an object (from look or list_objects). Its whole linked group is taken."
                )},
                "required": ["id"],
                "additionalProperties": false
            },
            "annotations": {"destructiveHint": true}
        }),
        json!({
            "name": "inventory_place",
            "title": "Place an inventory item in the world",
            "description": format!(
                "Put a copy of an inventory item into the world, its origin at the given \
                 position. Needs the builder role, like create_object. The new objects belong \
                 to you; an item of several objects comes back as one linked group. The item \
                 stays in your inventory, so you can place it again. The position must be \
                 inside the world bounds. {}", super::COORDS
            ),
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "position": vec3_schema("Where to put the item's origin, in metres.")
                },
                "required": ["item_id", "position"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_rename",
            "title": "Rename an inventory item",
            "description": "Rename one of the items in your own inventory. Only the owner of an \
                item can rename it; nothing in the world changes.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "name": {"type": "string", "description": "The new name."}
                },
                "required": ["item_id", "name"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_delete",
            "title": "Delete an inventory item",
            "description": "Delete one of the items in your own inventory for good. Only the \
                owner of an item can delete it; nothing in the world changes (objects \
                already placed stay). Cannot be undone.",
            "inputSchema": {
                "type": "object",
                "properties": {"item_id": id_schema("Id of the item (from inventory_list).")},
                "required": ["item_id"],
                "additionalProperties": false
            },
            "annotations": {"destructiveHint": true}
        }),
        json!({
            "name": "inventory_give",
            "title": "Give an inventory item to an avatar",
            "description": "Give one of your items to an avatar present in the world (any \
                role). Unless you are its creator the item needs the transfer flag. With the \
                copy flag on (or if you are the creator) you keep the item and the recipient \
                gets a new copy; with copy off the item moves to the recipient and leaves \
                your inventory. You cannot give to yourself; the recipient's inventory must \
                have room.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "avatar_id": id_schema("Avatar id of the recipient (from who or look).")
                },
                "required": ["item_id", "avatar_id"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_set_flags",
            "title": "Set the flags of an inventory item",
            "description": "Set the copy, transfer and modify flags of an item in your \
                inventory. Only the item's creator may; the flags bind every later owner but \
                never the creator. copy: placing or giving the item keeps it (off: it moves \
                out). transfer: the owner may give it away. modify: the owner may rename it \
                and edit the objects placed from it. All three are required; the new values \
                replace the old ones.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "copy": {"type": "boolean", "description": "Placing or giving keeps the item."},
                    "transfer": {"type": "boolean", "description": "The owner may give it to another avatar."},
                    "modify": {"type": "boolean", "description": "The owner may rename it and edit placed copies."}
                },
                "required": ["item_id", "copy", "transfer", "modify"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_wear",
            "title": "Wear an inventory item",
            "description": "Wear one of your inventory items on an attachment point of your \
                avatar: head, left_hand, right_hand, back or chest. Any role may, visitors \
                too. One item per point, and you wear at most 5 items at once (the world's \
                limit); the item must not be worn already. The item sits at the point's default \
                place with the fit stored with it (see inventory_fit), is seen by everyone, and \
                moves with you. A worn item cannot be given away, nor placed when placing would move it out of \
                your inventory (no copy flag): take it off first. \
                Deleting a worn item takes it off. When you leave the world nothing stays worn, \
                but the items stay in your inventory.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "point": {
                        "type": "string",
                        "enum": POINTS.map(|(n, _)| n),
                        "description": "Where to wear it."
                    }
                },
                "required": ["item_id", "point"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_take_off",
            "title": "Take off a worn item",
            "description": "Take off an item you wear. It stays in your inventory and can be \
                worn again or placed or given. Only the owner may.",
            "inputSchema": {
                "type": "object",
                "properties": {"item_id": id_schema("Id of the worn item (from inventory_list).")},
                "required": ["item_id"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_fit",
            "title": "Fit a worn item",
            "description": "Adjust how a worn item sits on its attachment point, relative to the \
                point's default place. The fit is kept with the item, also after you take it \
                off. Only the owner of a worn item may. position: offset in metres, each axis \
                within -1 to 1. rotation: Euler angles in degrees (x, y, z; the same order as \
                create_object's rotation_euler_deg), not a quaternion. scale: size factor per \
                axis, within the world's minimum and maximum scale (1, 1, 1 is the item's own \
                size). All three are required; the new fit replaces the old one.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the worn item (from inventory_list)."),
                    "position": vec3_schema("Offset from the point's default place, in metres."),
                    "rotation": vec3_schema("Euler angles in degrees: x (pitch), y (yaw), z (roll)."),
                    "scale": vec3_schema("Size factor on each axis; 1, 1, 1 keeps the size.")
                },
                "required": ["item_id", "position", "rotation", "scale"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_script_get",
            "title": "Read the script of an inventory item",
            "description": "Return the Lua source of the script stored in one of your inventory \
                items (or say it has none). Only the owner may; unless you are the item's \
                creator the item's modify flag must be on. The script runs only while the item \
                is worn and run_while_worn is on (see inventory_run_while_worn_set).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "member": member_schema()
                },
                "required": ["item_id"],
                "additionalProperties": false
            },
            "annotations": {"readOnlyHint": true}
        }),
        json!({
            "name": "inventory_script_set",
            "title": "Set the script of an inventory item",
            "description": "Give one of your inventory items a Lua script, replace it, or remove \
                it with an empty source (the values the script stored are then removed too). \
                Only the owner may; unless you are the item's creator the modify flag must be \
                on. Not while worn: a worn item's script cannot be changed, take it off first \
                (inventory_take_off). The source is not compiled until the item is worn, so \
                errors show up then (recent_chat). Its length is limited by the world (the \
                error says how many bytes); scripting may be off in a world. The script API is \
                the one of script_help.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "member": member_schema(),
                    "source": {"type": "string", "description": "The whole Lua source; empty removes the script."}
                },
                "required": ["item_id", "source"],
                "additionalProperties": false
            }
        }),
        json!({
            "name": "inventory_run_while_worn_set",
            "title": "Switch whether an item's script runs while worn",
            "description": "Switch whether the script of one of your inventory items runs while \
                the item is worn. Only the owner may; unless you are the item's creator the \
                modify flag must be on. On a worn item the script starts (true) or stops \
                (false) at once. Starting may fail when the world has too many scripts \
                running (the error says so).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "item_id": id_schema("Id of the item (from inventory_list)."),
                    "run_while_worn": {"type": "boolean", "description": "Run the script while the item is worn."}
                },
                "required": ["item_id", "run_while_worn"],
                "additionalProperties": false
            }
        }),
    ]
}

pub enum Call {
    List,
    Take(u64),
    Place(u64, Vec3),
    Rename(u64, String),
    Delete(u64),
    Give(u64, u64),
    SetFlags(u64, bool, bool, bool),
    Wear(u64, AttachPoint),
    TakeOff(u64),
    Fit(InventoryFit),
    ScriptGet(u64, u32),
    ScriptSet(u64, u32, String),
    RunWhileWorn(u64, bool),
}

fn item_id(a: &Args) -> Result<u64, String> {
    a.id("item_id")?.ok_or_else(|| a.missing("item_id"))
}

/// The optional `member`: the index in the item's objects whose script to read or set (0 by default).
fn member_arg(a: &Args) -> Result<u32, String> {
    Ok(a.index("member")?.unwrap_or(0))
}

fn member_schema() -> Value {
    json!({
        "type": "integer",
        "minimum": 0,
        "description": "Which scripted member of the item: 0 is the first member; inventory_list \
            names the members that have a script. Default 0."
    })
}

/// Checks the arguments of an inventory tool; `None` if it is not one.
pub fn parse(name: &str, a: &Args) -> Option<Result<Call, String>> {
    Some(match name {
        "inventory_list" => Ok(Call::List),
        "inventory_take" => required_id(a).map(Call::Take),
        "inventory_place" => item_id(a).and_then(|id| {
            let p = a.vec3("position")?.ok_or_else(|| a.missing("position"))?;
            Ok(Call::Place(id, p))
        }),
        "inventory_rename" => item_id(a).and_then(|id| {
            let n = a.string("name")?.ok_or_else(|| a.missing("name"))?;
            if n.trim().is_empty() {
                return Err(a.err("`name` is empty; give the new name of the item"));
            }
            Ok(Call::Rename(id, n.trim().to_string()))
        }),
        "inventory_delete" => item_id(a).map(Call::Delete),
        "inventory_give" => item_id(a).and_then(|id| {
            let avatar = a.id("avatar_id")?.ok_or_else(|| a.missing("avatar_id"))?;
            Ok(Call::Give(id, avatar))
        }),
        "inventory_set_flags" => item_id(a).and_then(|id| {
            let flag = |k: &str| a.bool(k)?.ok_or_else(|| a.missing(k));
            Ok(Call::SetFlags(id, flag("copy")?, flag("transfer")?, flag("modify")?))
        }),
        "inventory_wear" => item_id(a).and_then(|id| {
            let names: Vec<&str> = POINTS.iter().map(|(n, _)| *n).collect();
            let p = a.choice("point", &names)?.ok_or_else(|| a.missing("point"))?;
            let point = POINTS.iter().find(|(n, _)| *n == p).map(|(_, v)| *v).unwrap();
            Ok(Call::Wear(id, point))
        }),
        "inventory_take_off" => item_id(a).map(Call::TakeOff),
        "inventory_fit" => item_id(a).and_then(|id| {
            let get = |k: &str| a.vec3(k)?.ok_or_else(|| a.missing(k));
            let (position, rotation, scale) = (get("position")?, get("rotation")?, get("scale")?);
            Ok(Call::Fit(fit_message(id, position, rotation, scale)))
        }),
        "inventory_script_get" => item_id(a).and_then(|id| Ok(Call::ScriptGet(id, member_arg(a)?))),
        "inventory_script_set" => item_id(a).and_then(|id| {
            let member = member_arg(a)?;
            let src = a.string("source")?.ok_or_else(|| a.missing("source"))?;
            Ok(Call::ScriptSet(id, member, src))
        }),
        "inventory_run_while_worn_set" => item_id(a).and_then(|id| {
            let on = a.bool("run_while_worn")?.ok_or_else(|| a.missing("run_while_worn"))?;
            Ok(Call::RunWhileWorn(id, on))
        }),
        _ => return None,
    })
}

/// The fit message for a position, Euler angles in degrees and a scale. The
/// one place the tool's Euler degrees become the protocol's quaternion.
fn fit_message(item_id: u64, position: Vec3, euler_deg: Vec3, scale: Vec3) -> InventoryFit {
    InventoryFit {
        item_id,
        position: Some(position),
        rotation: Some(format::euler_to_quat(euler_deg.x, euler_deg.y, euler_deg.z)),
        scale: Some(scale),
    }
}

pub async fn run(bridge: &Bridge, call: Call) -> Outcome {
    match call {
        Call::List => list(bridge).await,
        Call::Take(id) => take(bridge, id).await,
        Call::Place(id, p) => place(bridge, id, p).await,
        Call::Rename(id, name) => rename(bridge, id, name).await,
        Call::Delete(id) => delete(bridge, id).await,
        Call::Give(id, avatar) => give(bridge, id, avatar).await,
        Call::SetFlags(id, c, t, m) => set_flags(bridge, id, c, t, m).await,
        Call::Wear(id, point) => wear(bridge, id, point).await,
        Call::TakeOff(id) => take_off(bridge, id).await,
        Call::Fit(f) => fit(bridge, f).await,
        Call::ScriptGet(id, member) => script_get(bridge, id, member).await,
        Call::ScriptSet(id, member, src) => script_set(bridge, id, member, src).await,
        Call::RunWhileWorn(id, on) => run_while_worn(bridge, id, on).await,
    }
}

/// Fetches the own items. The reply follows every earlier message to us on the
/// connection, so it also serves as a barrier: what the server did before has
/// reached the local model once this returns.
async fn fetch(bridge: &Bridge, what: &str) -> Result<Vec<InventoryItem>, String> {
    let msg = bridge.request(C::InventoryRequest(InventoryRequest {})).await?;
    if let Some(e) = refused(&msg, what) {
        return Err(e);
    }
    match msg.body {
        Some(S::InventoryList(l)) => Ok(l.items),
        _ => Err("The world did not answer with the inventory.".into()),
    }
}

fn objects(n: usize) -> String {
    format!("{n} object{}", if n == 1 { "" } else { "s" })
}

fn creator(s: &Session, id: &str) -> String {
    if id == s.user_id {
        "you".into()
    } else if let Some(a) = s.avatars.values().find(|a| a.user_id == id) {
        a.name.clone()
    } else {
        short_user(id)
    }
}

fn yes(b: bool) -> &'static str {
    if b { "yes" } else { "no" }
}

fn describe(s: &Session, i: &InventoryItem) -> String {
    let mine = i.creator_id == s.user_id;
    format!(
        "item {} {:?}: {}, made by {}{}; flags: copy {}, transfer {}, modify {}",
        i.id,
        i.name,
        objects(i.objects.len()),
        creator(s, &i.creator_id),
        if mine { " (you are the creator: the flags do not bind you)" } else { "" },
        yes(i.copy),
        yes(i.transfer),
        yes(i.modify)
    ) + &worn(i)
        + &script_state(i)
}

/// "; has script, runs while worn" or "; no script".
fn script_state(i: &InventoryItem) -> String {
    if !i.has_script {
        return "; no script".into();
    }
    let run = if i.run_while_worn { "runs while worn" } else { "does not run while worn" };
    if i.scripted_members.len() > 1 {
        let members: Vec<String> = i.scripted_members.iter().map(u32::to_string).collect();
        return format!(
            "; scripts for members {} (member index in inventory_script_get/set), {run}",
            members.join(", ")
        );
    }
    format!("; has script, {run}")
}

/// "; worn at the head, fit ..." or "; not worn".
fn worn(i: &InventoryItem) -> String {
    let Some(point) = point_name(i.worn_at) else { return "; not worn".into() };
    let (x, y, z) = format::quat_to_euler(&i.fit_rotation.unwrap_or_default());
    // An unset scale reads as 1, 1, 1.
    let scale = i.fit_scale.unwrap_or(Vec3 { x: 1.0, y: 1.0, z: 1.0 });
    format!(
        "; worn at {point}, fit: position {}, rotation ({}, {}, {})°, scale {}",
        vec3(i.fit_position.as_ref()),
        format::num(x),
        format::num(y),
        format::num(z),
        vec3(Some(&scale))
    )
}

async fn list(bridge: &Bridge) -> Outcome {
    let items = fetch(bridge, "list the inventory").await?;
    super::with_session(bridge, |s| {
        let limit = s.limits.max_inventory_items;
        if items.is_empty() {
            return Ok(format!(
                "Your inventory is empty (it holds up to {limit} items). Take objects you made \
                 with inventory_take."
            ));
        }
        let mut out = format!("Your inventory holds {} of at most {limit} items:", items.len());
        for i in &items {
            out.push_str("\n- ");
            out.push_str(&describe(s, i));
        }
        Ok(out)
    })
}

/// Ids of the objects that move together with `id`, as the local model knows
/// them: the linked group, or just the object.
fn group_of(bridge: &Bridge, id: u64) -> Vec<u64> {
    let st = bridge.lock();
    let Some(s) = &st.session else { return vec![id] };
    let group = s.objects.get(&id).and_then(|o| o.spec.as_ref()).map_or(0, |x| x.link_group);
    if group == 0 {
        return vec![id];
    }
    let mut ids: Vec<u64> = s
        .objects
        .values()
        .filter(|o| o.spec.as_ref().is_some_and(|x| x.link_group == group))
        .map(|o| o.id)
        .collect();
    ids.sort_unstable();
    ids
}

fn id_list(ids: &[u64]) -> String {
    ids.iter().map(u64::to_string).collect::<Vec<_>>().join(", ")
}

async fn take(bridge: &Bridge, id: u64) -> Outcome {
    let members = group_of(bridge, id);
    let msg = bridge.request(C::InventoryTake(InventoryTake { object_id: id })).await?;
    if let Some(e) = refused(&msg, &format!("take object {id}")) {
        return Err(e);
    }
    // The first reply is the first ObjectDeleted; the item arrives after it.
    // Item ids only grow, so the newest of ours is the one just made.
    let newest = fetch(bridge, "read back the inventory")
        .await
        .ok()
        .and_then(|items| items.into_iter().max_by_key(|i| i.id));
    let removed = match members.len() {
        1 => format!("object {id}"),
        n => format!("{n} linked objects ({})", id_list(&members)),
    };
    match newest {
        Some(item) => Ok(format!(
            "Took {removed} into your inventory as item {} {:?} ({}). It is gone from the \
             world; inventory_place puts it back.",
            item.id,
            item.name,
            objects(item.objects.len())
        )),
        None => Ok(format!(
            "Took {removed} into your inventory. It is gone from the world; \
             use inventory_list to see the new item's id."
        )),
    }
}

async fn place(bridge: &Bridge, id: u64, p: Vec3) -> Outcome {
    super::with_session(bridge, |s| {
        if !s.can_build() {
            return Err(format!(
                "inventory_place: your role is {}, which may not build. Ask a world owner for \
                 the builder role.",
                format::role_name(s.role)
            ));
        }
        match outside(s, &p, true) {
            Some(e) => Err(format!("inventory_place: position {e}")),
            None => Ok(String::new()),
        }
    })?;
    let msg = bridge
        .request(C::InventoryPlace(InventoryPlace { item_id: id, position: Some(p) }))
        .await?;
    if let Some(e) = refused(&msg, &format!("place item {id}")) {
        return Err(e);
    }
    // The first reply is the first ObjectCreated; the others follow it.
    let first = match &msg.body {
        Some(S::ObjectCreated(c)) => c.object.clone(),
        _ => None,
    };
    let items = fetch(bridge, "read back the inventory").await.unwrap_or_default();
    let ids = first.as_ref().map_or_else(Vec::new, |o| group_of(bridge, o.id));
    let label = match items.iter().find(|i| i.id == id) {
        Some(i) => format!("item {id} {:?}", i.name),
        None => format!("item {id}"),
    };
    let made = match ids.len() {
        0 => "its objects (use list_objects owner=me to find them)".to_string(),
        1 => format!("object {}", ids[0]),
        _ => format!("a linked group of {} objects ({})", ids.len(), id_list(&ids)),
    };
    Ok(format!(
        "Placed {label} at {}: created {made}. The item stays in your inventory.",
        vec3(Some(&p))
    ))
}

async fn rename(bridge: &Bridge, id: u64, name: String) -> Outcome {
    let msg = bridge
        .request(C::InventoryRename(InventoryRename { item_id: id, name: name.clone() }))
        .await?;
    if let Some(e) = refused(&msg, &format!("rename item {id}")) {
        return Err(e);
    }
    Ok(format!("Renamed item {id} to {name:?}."))
}

async fn delete(bridge: &Bridge, id: u64) -> Outcome {
    let msg = bridge.request(C::InventoryDelete(InventoryDelete { item_id: id })).await?;
    if let Some(e) = refused(&msg, &format!("delete item {id}")) {
        return Err(e);
    }
    Ok(format!("Deleted item {id} from your inventory. Nothing changed in the world."))
}

async fn give(bridge: &Bridge, id: u64, avatar: u64) -> Outcome {
    let who = super::with_session(bridge, |s| {
        Ok(match s.avatars.get(&avatar) {
            Some(a) => format!("{} (avatar {avatar})", a.name),
            None => format!("avatar {avatar}"),
        })
    })?;
    let msg =
        bridge.request(C::InventoryGive(InventoryGive { item_id: id, avatar_id: avatar })).await?;
    if let Some(e) = refused(&msg, &format!("give item {id} to avatar {avatar}")) {
        return Err(e);
    }
    // The fetch follows an InventoryRemoved, so it shows whether the item moved.
    let kept = fetch(bridge, "read back the inventory")
        .await
        .ok()
        .map(|items| items.iter().any(|i| i.id == id));
    Ok(match kept {
        Some(true) => format!("Gave a copy of item {id} to {who}. You keep the item."),
        Some(false) => format!("Gave item {id} to {who}. It left your inventory."),
        None => format!("Gave item {id} to {who}."),
    })
}

async fn set_flags(bridge: &Bridge, id: u64, copy: bool, transfer: bool, modify: bool) -> Outcome {
    let msg = bridge
        .request(C::InventorySetFlags(InventorySetFlags { item_id: id, copy, transfer, modify }))
        .await?;
    if let Some(e) = refused(&msg, &format!("set the flags of item {id}")) {
        return Err(e);
    }
    Ok(format!(
        "Set the flags of item {id}: copy {}, transfer {}, modify {}.",
        yes(copy),
        yes(transfer),
        yes(modify)
    ))
}

async fn wear(bridge: &Bridge, id: u64, point: AttachPoint) -> Outcome {
    let name = point_name(point as i32).unwrap_or("?");
    let msg = bridge
        .request(C::InventoryWear(InventoryWear { item_id: id, point: point as i32 }))
        .await?;
    if let Some(e) = refused(&msg, &format!("wear item {id} at {name}")) {
        return Err(e);
    }
    Ok(format!(
        "Now wearing item {id} at {name}. Everyone sees it; inventory_fit adjusts how it \
         sits, inventory_take_off removes it."
    ))
}

async fn take_off(bridge: &Bridge, id: u64) -> Outcome {
    let msg = bridge.request(C::InventoryTakeOff(InventoryTakeOff { item_id: id })).await?;
    if let Some(e) = refused(&msg, &format!("take off item {id}")) {
        return Err(e);
    }
    Ok(format!("Took off item {id}. It stays in your inventory."))
}

async fn fit(bridge: &Bridge, f: InventoryFit) -> Outcome {
    let id = f.item_id;
    let msg = bridge.request(C::InventoryFit(f)).await?;
    if let Some(e) = refused(&msg, &format!("fit item {id}")) {
        return Err(e);
    }
    Ok(format!("Fitted item {id}. The fit is kept with the item."))
}

async fn script_get(bridge: &Bridge, id: u64, member: u32) -> Outcome {
    let msg =
        bridge.request(C::InventoryScriptGet(InventoryScriptGet { member, item_id: id })).await?;
    if let Some(e) = refused(&msg, &format!("read the script of item {id}")) {
        return Err(e);
    }
    match msg.body {
        Some(S::InventoryScript(s)) if s.source.is_empty() => {
            Ok(format!("Item {id} has no script."))
        }
        Some(S::InventoryScript(s)) => Ok(format!(
            "Script of item {id} ({} bytes):\n```lua\n{}\n```",
            s.source.len(),
            s.source
        )),
        _ => Err("The world did not answer with the item's script.".into()),
    }
}

async fn script_set(bridge: &Bridge, id: u64, member: u32, source: String) -> Outcome {
    let msg = bridge
        .request(C::InventoryScriptSet(InventoryScriptSet { member, item_id: id, source }))
        .await?;
    if let Some(e) = refused(&msg, &format!("set the script of item {id}")) {
        return Err(e);
    }
    match msg.body {
        Some(S::InventoryScript(s)) if s.source.is_empty() => {
            Ok(format!("Removed the script of item {id} (and the values it stored)."))
        }
        Some(S::InventoryScript(s)) => Ok(format!(
            "Saved the script of item {id} ({} bytes). It is compiled when the item is worn \
             (inventory_wear); errors then show in recent_chat. It runs only while worn and \
             run_while_worn is on (inventory_run_while_worn_set).",
            s.source.len()
        )),
        _ => Err("The world did not answer with the item's script.".into()),
    }
}

async fn run_while_worn(bridge: &Bridge, id: u64, on: bool) -> Outcome {
    let msg = bridge
        .request(C::InventoryRunWhileWornSet(InventoryRunWhileWornSet {
            item_id: id,
            run_while_worn: on,
        }))
        .await?;
    if let Some(e) = refused(&msg, &format!("switch the script of item {id}")) {
        return Err(e);
    }
    Ok(if on {
        format!("The script of item {id} now runs while the item is worn.")
    } else {
        format!("The script of item {id} no longer runs while the item is worn.")
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn euler_degrees_become_the_quaternion_of_unitys_euler() {
        let p = Vec3::default();
        let one = Vec3 { x: 1.0, y: 1.0, z: 1.0 };
        let q = fit_message(1, p, Vec3 { x: 0.0, y: 90.0, z: 0.0 }, one).rotation.unwrap();
        let h = std::f32::consts::FRAC_1_SQRT_2;
        assert!(q.x.abs() < 1e-6 && q.z.abs() < 1e-6);
        assert!((q.y - h).abs() < 1e-6 && (q.w - h).abs() < 1e-6);
        let q = fit_message(1, p, Vec3::default(), one).rotation.unwrap();
        assert_eq!((q.x, q.y, q.z, q.w), (0.0, 0.0, 0.0, 1.0));
    }
}
