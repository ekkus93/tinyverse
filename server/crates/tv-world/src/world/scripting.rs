//! Touching objects, who may read and write scripts, and what a script may
//! do to its own object. The world never sees a script's source: it checks
//! the rules and hands the request to the host.
//!
//! Not written yet (milestone M5, task M5.B). Until then every entry point
//! refuses, so a server built from this state stays safe to run.

use super::World;
use crate::error::WorldError;
use crate::event::Event;
use crate::types::{EntityId, ObjectPatch};

fn not_yet() -> WorldError {
    WorldError::InvalidArgument("scripting is not available in this version yet".to_owned())
}

impl World {
    pub(super) fn object_touch(
        &mut self,
        _actor: EntityId,
        _id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        Err(not_yet())
    }

    pub(super) fn script_get(
        &mut self,
        _actor: EntityId,
        _id: EntityId,
    ) -> Result<Vec<Event>, WorldError> {
        Err(not_yet())
    }

    pub(super) fn script_set(
        &mut self,
        _actor: EntityId,
        _id: EntityId,
        _source: String,
    ) -> Result<Vec<Event>, WorldError> {
        Err(not_yet())
    }

    pub(super) fn script_flags(
        &mut self,
        _object: EntityId,
        _scripted: bool,
        _touchable: bool,
    ) -> Result<Vec<Event>, WorldError> {
        Err(not_yet())
    }

    pub(super) fn object_update_by_script(
        &mut self,
        _object: EntityId,
        _patch: ObjectPatch,
    ) -> Result<Vec<Event>, WorldError> {
        Err(not_yet())
    }

    pub(super) fn object_say(
        &mut self,
        _object: EntityId,
        _text: &str,
        _now_ms: i64,
    ) -> Result<Vec<Event>, WorldError> {
        Err(not_yet())
    }
}
