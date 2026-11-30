//! The inventory tools: list, take, place, rename and delete (SPEC 19.3).

use serde_json::{Value, json};
use tv_proto::v1::{
    InventoryDelete, InventoryItem, InventoryPlace, InventoryRename, InventoryRequest,
    InventoryTake, Vec3, client_message::Body as C, server_message::Body as S,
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
        _ => return None,
    })
}

pub fn definitions() -> Vec<Value> {
    vec![
        json!({
            "name": "inventory_list",
            "title": "List your inventory",
            "description": "List the items in your inventory: id, name, how many objects it \
                holds and who made it. Your inventory is private to you and belongs to this \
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
    ]
}

pub enum Call {
    List,
    Take(u64),
    Place(u64, Vec3),
    Rename(u64, String),
    Delete(u64),
}

fn item_id(a: &Args) -> Result<u64, String> {
    a.id("item_id")?.ok_or_else(|| a.missing("item_id"))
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
        _ => return None,
    })
}

pub async fn run(bridge: &Bridge, call: Call) -> Outcome {
    match call {
        Call::List => list(bridge).await,
        Call::Take(id) => take(bridge, id).await,
        Call::Place(id, p) => place(bridge, id, p).await,
        Call::Rename(id, name) => rename(bridge, id, name).await,
        Call::Delete(id) => delete(bridge, id).await,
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

fn describe(s: &Session, i: &InventoryItem) -> String {
    format!(
        "item {} {:?}: {}, made by {}",
        i.id,
        i.name,
        objects(i.objects.len()),
        creator(s, &i.creator_id)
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
