//! Scripts: set, touch, get, a compile error and remove, on one object of A's.

use super::*;

impl Ctx<'_> {
    /// The scripting checks need a world with scripting on, and the script
    /// running from `script-set`.
    pub(super) fn scripted_object(&self) -> Result<ObjectInfo, Outcome> {
        if !self.scripts_enabled {
            return Err(skip(SCRIPTS_OFF));
        }
        match &self.scripted {
            Some(o) if self.script_ok => Ok(o.clone()),
            _ => Err(skip("needs script-set")),
        }
    }

    /// Creates the object for the scripting checks, between A and B, with
    /// floating text.
    pub(super) async fn create_scripted_object(&mut self) -> Result<ObjectInfo, Outcome> {
        let t = self.t();
        let role = self.a()?.welcome().role;
        if role < Role::Builder as i32 {
            return Err(fail(format!(
                "A has role {}; the scripting checks need builder",
                role_name(role)
            )));
        }
        let pos = (self.a_pos + self.b_pos) * 0.5 + V3::new(0.0, 0.5, 0.0);
        let spec = ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: format!("smoke-script-{}", self.tag),
            shape: Shape::Box as i32,
            position: Some(pos.into()),
            rotation: Some(Quat { x: 0.0, y: 0.0, z: 0.0, w: 1.0 }),
            scale: Some(V3::new(0.5, 0.5, 0.5).into()),
            color: Some(Color { r: 0.0, g: 0.8, b: 0.2, a: 1.0 }),
            material: Material::Matte as i32,
            solid: true,
            locked: false,
            text: SMOKE_TEXT.into(),
            seat: false,
            water: false,
            link_group: 0,
        };
        let body = CBody::ObjectCreate(ObjectCreate { spec: Some(spec) });
        let m = req(self.a()?, "A", "ObjectCreate", body, t).await?;
        let Some(SBody::ObjectCreated(c)) = m.body else {
            return Err(fail(format!(
                "A's reply is {}, expected ObjectCreated",
                body_name(&m.body)
            )));
        };
        let obj = c.object.unwrap_or_default();
        self.scripted = Some(obj.clone());
        let text = obj.spec.as_ref().map(|s| s.text.clone()).unwrap_or_default();
        if text != SMOKE_TEXT {
            return Err(fail(format!(
                "the floating text came back as {text:?}, expected {SMOKE_TEXT:?}"
            )));
        }
        if obj.scripted || obj.touchable {
            return Err(fail("a new object is already scripted or touchable"));
        }
        Ok(obj)
    }

    /// Sends a `ScriptSet` from A and returns the `ScriptInfo` reply.
    pub(super) async fn a_sets(
        &mut self,
        id: u64,
        source: &str,
        what: &str,
    ) -> Result<ScriptInfo, Outcome> {
        let t = self.t();
        let body = CBody::ScriptSet(ScriptSet { object_id: id, source: source.into() });
        let m = req(self.a()?, "A", what, body, t).await?;
        match m.body {
            Some(SBody::ScriptInfo(info)) => Ok(info),
            other => Err(fail(format!("A's reply is {}, expected ScriptInfo", body_name(&other)))),
        }
    }

    /// Waits for B to see object `id` updated so that `pred` holds.
    pub(super) async fn b_sees(
        &mut self,
        id: u64,
        what: &str,
        pred: impl Fn(&ObjectInfo) -> bool,
    ) -> Result<(ObjectInfo, u64), Outcome> {
        let t = self.t();
        let m = expect(self.b()?, "B", what, t, |m| {
            matches!(&m.body, Some(SBody::ObjectUpdated(u))
                if u.object.as_ref().is_some_and(|o| o.id == id && pred(o)))
        })
        .await?;
        let Some(SBody::ObjectUpdated(u)) = m.body else { unreachable!() };
        Ok((u.object.unwrap_or_default(), u.by_avatar_id))
    }

    pub(super) async fn script_set(&mut self) -> Check {
        let t = self.t();
        if !self.scripts_enabled {
            // Setting a script must be refused, with the scripting code.
            let obj = self.create_scripted_object().await?;
            let body = CBody::ScriptSet(ScriptSet { object_id: obj.id, source: "x = 1".into() });
            return match self.a()?.request(body, t).await {
                Err(ClientError::Server { code, .. }) if code == ErrorCode::Script as i32 => {
                    Err(skip(format!(
                        "{SCRIPTS_OFF}; ScriptSet is refused with SCRIPT as it should be"
                    )))
                }
                Err(ClientError::Server { code, message }) => Err(fail(format!(
                    "with scripting off, ScriptSet should be refused with SCRIPT, got {} {message}",
                    error_code_name(code)
                ))),
                Err(e) => Err(fail(format!("A: {e} (during ScriptSet)"))),
                Ok(m) => Err(fail(format!(
                    "ScriptSet was answered with {} although scripts_enabled is false",
                    body_name(&m.body)
                ))),
            };
        }
        let obj = self.create_scripted_object().await?;
        let id = obj.id;
        let info = self.a_sets(id, SMOKE_SCRIPT, "ScriptSet").await?;
        if info.state != ScriptState::Running as i32 {
            return Err(fail(format!("A's ScriptInfo says {}", script_status(&info))));
        }
        if info.object_id != id || info.source != SMOKE_SCRIPT {
            return Err(fail(format!(
                "A's ScriptInfo is for object {} with {} bytes of source, expected object {id} \
                 and the source sent",
                info.object_id,
                info.source.len()
            )));
        }
        let (_, by) = self
            .b_sees(id, "ObjectUpdated with scripted and touchable", |o| o.scripted && o.touchable)
            .await?;
        if by != 0 {
            return Err(fail(format!("the flags changed with by_avatar_id {by}, expected 0")));
        }
        self.script_ok = true;
        Ok(format!(
            "object {id} (floating text {SMOKE_TEXT:?}) runs its script; B saw it become \
             scripted and touchable"
        ))
    }

    pub(super) async fn touch(&mut self) -> Check {
        let t = self.t();
        let obj = self.scripted_object()?;
        let id = obj.id;
        let name = obj.spec.as_ref().map(|s| s.name.clone()).unwrap_or_default();
        let b_name = format!("smoke-b-{}", self.tag);
        let body = CBody::ObjectTouch(ObjectTouch { member: 0, object_id: id });
        let m = req(self.b()?, "B", "ObjectTouch", body, t).await?;
        if !matches!(m.body, Some(SBody::Ack(_))) {
            return Err(fail(format!("B's reply is {}, expected Ack", body_name(&m.body))));
        }
        let text = format!("touched by {b_name}");
        let (_, by) = self
            .b_sees(id, &format!("ObjectUpdated with the text {text:?}"), |o| {
                o.spec.as_ref().is_some_and(|s| s.text == text)
            })
            .await?;
        if by != 0 {
            return Err(fail(format!(
                "the script's change came with by_avatar_id {by}, expected 0"
            )));
        }
        let what = format!("ObjectUpdated of object {id} with the text {text:?}");
        expect(self.a()?, "A", &what, t, |m| {
            matches!(&m.body, Some(SBody::ObjectUpdated(u))
                if u.object.as_ref().is_some_and(|o| o.id == id
                    && o.spec.as_ref().is_some_and(|s| s.text == text)))
        })
        .await?;
        let said = format!("hello {b_name}");
        let what = format!("the object's chat line {said:?}");
        let from_object =
            |m: &ServerMessage| chat_text(m).is_some_and(|e| e.sender_object_id == id);
        for who in ["B", "A"] {
            let c = if who == "A" { self.a()? } else { self.b()? };
            let m = expect(c, who, &what, t, from_object).await?;
            let e = chat_text(&m).expect("matched");
            let mut issues = Vec::new();
            if e.text != said {
                issues.push(format!("text {:?}", e.text));
            }
            if e.sender_kind != ClientKind::Script as i32 {
                issues.push(format!("sender_kind {}", crate::parse::kind_name(e.sender_kind)));
            }
            if e.sender_avatar_id != 0 {
                issues.push(format!("sender_avatar_id {}", e.sender_avatar_id));
            }
            if e.sender_name != name {
                issues.push(format!("sender_name {:?}", e.sender_name));
            }
            if e.channel != ChatChannel::Local as i32 {
                issues.push(format!("channel {}", e.channel));
            }
            if !issues.is_empty() {
                return Err(fail(format!(
                    "{who}'s chat line from the object has {}",
                    issues.join(", ")
                )));
            }
        }
        Ok(format!(
            "B touched object {id}: A and B saw its text become {text:?} (by_avatar_id 0) and \
             heard it say {said:?} as a script"
        ))
    }

    pub(super) async fn script_get(&mut self) -> Check {
        let t = self.t();
        let obj = self.scripted_object()?;
        let body = CBody::ScriptGet(ScriptGet { object_id: obj.id });
        let m = req(self.a()?, "A", "ScriptGet", body, t).await?;
        let Some(SBody::ScriptInfo(info)) = m.body else {
            return Err(fail(format!("A's reply is {}, expected ScriptInfo", body_name(&m.body))));
        };
        if info.state != ScriptState::Running as i32 || !info.error.is_empty() {
            return Err(fail(format!("A's ScriptInfo says {}", script_status(&info))));
        }
        if info.source != SMOKE_SCRIPT {
            return Err(fail(format!(
                "the source read back is {:?}, not the one saved",
                info.source
            )));
        }
        Ok(format!("read back {} bytes, unchanged; running", info.source.len()))
    }

    pub(super) async fn script_error(&mut self) -> Check {
        let t = self.t();
        let obj = self.scripted_object()?;
        let id = obj.id;
        let info = self.a_sets(id, BROKEN_SCRIPT, "ScriptSet (a broken script)").await?;
        if info.state != ScriptState::Failed as i32 {
            return Err(fail(format!("a broken script is reported as {}", script_status(&info))));
        }
        if info.error_line != 2 || info.error.is_empty() {
            return Err(fail(format!("expected an error on line 2, got {}", script_status(&info))));
        }
        if info.source != BROKEN_SCRIPT {
            return Err(fail("the broken script was not stored as sent"));
        }
        self.b_sees(id, "ObjectUpdated with scripted and not touchable", |o| {
            o.scripted && !o.touchable
        })
        .await?;
        let body = CBody::ObjectTouch(ObjectTouch { member: 0, object_id: id });
        let refusal = match self.b()?.request(body, t).await {
            Err(ClientError::Server { code, message })
                if code == ErrorCode::InvalidArgument as i32 =>
            {
                message
            }
            Err(e) => {
                return Err(fail(format!("touching it again: expected INVALID_ARGUMENT, got {e}")));
            }
            Ok(m) => {
                return Err(fail(format!(
                    "touching a failed script was answered with {}",
                    body_name(&m.body)
                )));
            }
        };
        Ok(format!(
            "failed at line {}: {}; stored as sent; B saw it no longer touchable, and a touch \
             is refused ({refusal})",
            info.error_line, info.error
        ))
    }

    pub(super) async fn script_remove(&mut self) -> Check {
        let t = self.t();
        let obj = self.scripted_object()?;
        let id = obj.id;
        let info = self.a_sets(id, "", "ScriptSet (an empty source)").await?;
        if info.state != ScriptState::None as i32 || !info.source.is_empty() {
            return Err(fail(format!("after removing, {}", script_status(&info))));
        }
        self.b_sees(id, "ObjectUpdated with scripted false", |o| !o.scripted && !o.touchable)
            .await?;
        let body = CBody::ScriptGet(ScriptGet { object_id: id });
        let m = req(self.a()?, "A", "ScriptGet", body, t).await?;
        match &m.body {
            Some(SBody::ScriptInfo(i)) if i.state == ScriptState::None as i32 => {}
            Some(SBody::ScriptInfo(i)) => {
                return Err(fail(format!("read after removing: {}", script_status(i))));
            }
            other => return Err(fail(format!("A's reply is {}", body_name(other)))),
        }
        let body = CBody::ObjectDelete(ObjectDelete { id });
        req(self.a()?, "A", "ObjectDelete", body, t).await?;
        self.scripted = None;
        self.script_ok = false;
        Ok(format!("removed (state none), B saw object {id} unscripted; object {id} deleted"))
    }
}
