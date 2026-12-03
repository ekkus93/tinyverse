//! Objects: create, update, not-found, observe and delete; and the seat (`sit`).

use super::*;

impl Ctx<'_> {
    pub(super) async fn object_create(&mut self) -> Check {
        let t = self.t();
        let (a_id, _, _) = self.ids();
        let role = self.a()?.welcome().role;
        if role < Role::Builder as i32 {
            return Err(fail(format!(
                "A has role {}; the object checks need builder",
                role_name(role)
            )));
        }
        let user = self.a()?.user_id().to_string();
        let pos = self.a_pos + V3::new(2.0, 0.5, 2.0);
        let spec = ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: format!("smoke-{}", self.tag),
            shape: Shape::Box as i32,
            position: Some(pos.into()),
            rotation: Some(Quat { x: 0.0, y: 0.0, z: 0.0, w: 1.0 }),
            scale: Some(V3::new(1.0, 1.0, 1.0).into()),
            color: Some(Color { r: 1.0, g: 0.0, b: 0.0, a: 1.0 }),
            material: Material::Matte as i32,
            solid: true,
            locked: false,
            text: String::new(),
            seat: false,
            water: false,
            link_group: 0,
        };
        let m = req(
            self.a()?,
            "A",
            "ObjectCreate",
            CBody::ObjectCreate(ObjectCreate { spec: Some(spec.clone()) }),
            t,
        )
        .await?;
        let Some(SBody::ObjectCreated(c)) = m.body else {
            return Err(fail(format!(
                "A's reply is {}, expected ObjectCreated",
                body_name(&m.body)
            )));
        };
        let obj = c.object.clone().unwrap_or_default();
        let got = obj.spec.clone().unwrap_or_default();
        let mut issues = Vec::new();
        if obj.id == 0 {
            issues.push("object id is 0".to_string());
        }
        if obj.owner_id != user {
            issues.push(format!("owner_id '{}' is not A's user id '{user}'", obj.owner_id));
        }
        if c.by_avatar_id != a_id {
            issues.push(format!("by_avatar_id {} is not A ({a_id})", c.by_avatar_id));
        }
        if got.name != spec.name || got.shape != spec.shape {
            issues.push(format!("name/shape came back as '{}'/{}", got.name, got.shape));
        }
        if !close_v(got.position.into(), pos, 0.01) {
            issues.push(format!("position came back as {}", vec(&got.position)));
        }
        if !issues.is_empty() {
            return Err(fail(format!("A's ObjectCreated: {}", issues.join("; "))));
        }
        let id = obj.id;
        let what = format!("ObjectCreated for object {id}");
        let created = |m: &ServerMessage| matches!(&m.body, Some(SBody::ObjectCreated(c)) if c.object.as_ref().is_some_and(|o| o.id == id));
        let m = expect(self.b()?, "B", &what, t, created).await?;
        if m.reply_to != 0 {
            return Err(fail(format!("B's ObjectCreated has reply_to {}, expected 0", m.reply_to)));
        }
        if let Some(c) = self.c.as_mut() {
            let m = expect(c, "C", &what, t, created).await?;
            if m.reply_to != 0 {
                return Err(fail(format!(
                    "C's ObjectCreated has reply_to {}, expected 0",
                    m.reply_to
                )));
            }
        }
        self.object = Some(obj);
        Ok(format!("object {id}; reply_to on A's copy only"))
    }

    pub(super) async fn object_update(&mut self) -> Check {
        let t = self.t();
        let obj = self.object.clone().ok_or_else(|| skip("needs object-create"))?;
        let old = obj.spec.clone().unwrap_or_default();
        let pos = V3::from(old.position) + V3::new(0.0, 0.0, 1.0);
        let blue = Color { r: 0.0, g: 0.0, b: 1.0, a: 1.0 };
        let upd = ObjectUpdate {
            id: obj.id,
            position: Some(pos.into()),
            color: Some(blue),
            ..Default::default()
        };
        let m = req(self.a()?, "A", "ObjectUpdate", CBody::ObjectUpdate(upd), t).await?;
        let Some(SBody::ObjectUpdated(u)) = m.body else {
            return Err(fail(format!(
                "A's reply is {}, expected ObjectUpdated",
                body_name(&m.body)
            )));
        };
        let check = |who: &str, o: &Option<ObjectInfo>| -> Result<ObjectInfo, Outcome> {
            let o = o.clone().unwrap_or_default();
            let s = o.spec.clone().unwrap_or_default();
            let c = s.color.unwrap_or_default();
            if !close_v(s.position.into(), pos, 0.01) {
                return Err(fail(format!(
                    "{who}'s ObjectUpdated has position {}",
                    vec(&s.position)
                )));
            }
            if (c.r, c.g, c.b) != (0.0, 0.0, 1.0) {
                return Err(fail(format!("{who}'s ObjectUpdated has colour {c:?}, expected blue")));
            }
            if s.name != old.name
                || s.shape != old.shape
                || s.scale != old.scale
                || s.solid != old.solid
            {
                return Err(fail(format!(
                    "{who}'s ObjectUpdated is not the full state: name/shape/scale/solid changed"
                )));
            }
            Ok(o)
        };
        let new = check("A", &u.object)?;
        let id = obj.id;
        let m = expect(self.b()?, "B", &format!("ObjectUpdated for object {id}"), t, |m| {
            matches!(&m.body, Some(SBody::ObjectUpdated(u)) if u.object.as_ref().is_some_and(|o| o.id == id))
        })
        .await?;
        if m.reply_to != 0 {
            return Err(fail(format!("B's ObjectUpdated has reply_to {}, expected 0", m.reply_to)));
        }
        let Some(SBody::ObjectUpdated(ub)) = m.body else { unreachable!() };
        check("B", &ub.object)?;
        self.object = Some(new);
        Ok(format!(
            "moved to {} and recoloured; both copies carry the full state",
            vec(&Some(pos.into()))
        ))
    }

    pub(super) async fn not_found(&mut self) -> Check {
        let t = self.t();
        let bogus = (1u64 << 52) + rand::random::<u32>() as u64;
        let upd = ObjectUpdate { id: bogus, name: Some("nope".into()), ..Default::default() };
        match self.a()?.request(CBody::ObjectUpdate(upd), t).await {
            Err(ClientError::Server { code, message }) if code == ErrorCode::NotFound as i32 => {
                Ok(format!("NOT_FOUND: {message}"))
            }
            Err(ClientError::Server { code, message }) => {
                Err(fail(format!("expected NOT_FOUND, got {} {message}", error_code_name(code))))
            }
            Err(ClientError::Timeout(_)) => Err(fail(format!(
                "timed out after {} waiting for an Error with reply_to set",
                secs(t)
            ))),
            Err(e) => Err(fail(e.to_string())),
            Ok(m) => Err(fail(format!("expected Error NOT_FOUND, got {}", body_name(&m.body)))),
        }
    }

    pub(super) async fn observe(&mut self) -> Check {
        let t = self.t();
        let (a_id, b_id, c_id) = self.ids();
        let max = self.limits.max_observe_radius;
        let want = self.local_radius() + 5.0;
        let radius = if max > 0.0 { want.min(max) } else { want };
        let a_pos = self.a_pos;
        let c_pos = self.c_pos;
        let c_far = self.c_far;
        let object = self.object.clone();
        let m = req(self.b()?, "B", "Observe", CBody::Observe(Observe { radius }), t).await?;
        let Some(SBody::Observation(o)) = m.body else {
            return Err(fail(format!("B's reply is {}, expected Observation", body_name(&m.body))));
        };
        let me = o.self_.clone().unwrap_or_default();
        if me.id != b_id {
            return Err(fail(format!("Observation.self is avatar {}, expected B ({b_id})", me.id)));
        }
        let tr = me.transform.unwrap_or_default();
        let (from, yaw) = (pos_of(&tr), tr.yaw);
        let check_one = |what: &str, at: V3, distance: f32, brg: f32| -> Result<(), Outcome> {
            let (d3, dh) = (from.dist(at), from.hdist(at));
            if (distance - d3).abs() > 0.5 && (distance - dh).abs() > 0.5 {
                return Err(fail(format!(
                    "{what} listed at distance {distance:.2} but is {d3:.2} m away"
                )));
            }
            if dh > 0.5 {
                let exp = bearing(from, yaw, at);
                if norm180(brg - exp).abs() > 5.0 {
                    return Err(fail(format!(
                        "{what} listed at bearing {brg:.1}°, expected {exp:.1}° (B at {} yaw {yaw:.0})",
                        vec(&Some(from.into()))
                    )));
                }
            }
            Ok(())
        };
        if o.avatars.iter().any(|s| s.avatar.as_ref().is_some_and(|x| x.id == b_id)) {
            return Err(fail("the observer is listed among the avatars"));
        }
        let seen_a =
            o.avatars.iter().find(|s| s.avatar.as_ref().is_some_and(|x| x.id == a_id)).ok_or_else(
                || fail(format!("A (avatar {a_id}) is not listed within {} m", o.radius)),
            )?;
        let a_at: V3 = seen_a
            .avatar
            .as_ref()
            .and_then(|x| x.transform.as_ref())
            .map(pos_of)
            .unwrap_or_default();
        if !close_v(a_at, a_pos, 1.0) {
            return Err(fail(format!(
                "A is listed at {}, expected near {}",
                vec(&Some(a_at.into())),
                vec(&Some(a_pos.into()))
            )));
        }
        check_one("A", a_at, seen_a.distance, seen_a.bearing)?;
        let mut detail = format!("A at {:.1} m {:+.0}°", seen_a.distance, seen_a.bearing);
        if let Some(obj) = &object {
            let seen = o
                .objects
                .iter()
                .find(|s| s.object.as_ref().is_some_and(|x| x.id == obj.id))
                .ok_or_else(|| fail(format!("object {} is not listed", obj.id)))?;
            let at: V3 = obj.spec.as_ref().and_then(|s| s.position).into();
            check_one("the object", at, seen.distance, seen.bearing)?;
            detail += &format!(", object at {:.1} m {:+.0}°", seen.distance, seen.bearing);
        }
        if o.avatars.windows(2).any(|w| w[0].distance > w[1].distance + 1e-3)
            || o.objects.windows(2).any(|w| w[0].distance > w[1].distance + 1e-3)
        {
            return Err(fail("the lists are not nearest first"));
        }
        if c_far && c_id != 0 && from.dist(c_pos) > o.radius + 1.0 {
            if o.avatars.iter().any(|s| s.avatar.as_ref().is_some_and(|x| x.id == c_id)) {
                return Err(fail(format!(
                    "C, {:.0} m away, is listed within radius {}",
                    from.dist(c_pos),
                    o.radius
                )));
            }
            detail += "; C (out of range) not listed";
        }
        if o.summary.trim().is_empty() {
            return Err(fail("the summary is empty"));
        }
        Ok(format!("{detail}; summary: {}", o.summary.lines().next().unwrap_or_default()))
    }

    pub(super) async fn object_delete(&mut self) -> Check {
        let t = self.t();
        let (a_id, _, _) = self.ids();
        let obj = self.object.clone().ok_or_else(|| skip("needs object-create"))?;
        let id = obj.id;
        let m = req(self.a()?, "A", "ObjectDelete", CBody::ObjectDelete(ObjectDelete { id }), t)
            .await?;
        let Some(SBody::ObjectDeleted(d)) = m.body else {
            return Err(fail(format!(
                "A's reply is {}, expected ObjectDeleted",
                body_name(&m.body)
            )));
        };
        if d.id != id || d.by_avatar_id != a_id {
            return Err(fail(format!("A's ObjectDeleted says id {} by {}", d.id, d.by_avatar_id)));
        }
        let m = expect(
            self.b()?,
            "B",
            &format!("ObjectDeleted for object {id}"),
            t,
            |m| matches!(&m.body, Some(SBody::ObjectDeleted(d)) if d.id == id),
        )
        .await?;
        if m.reply_to != 0 {
            return Err(fail(format!("B's ObjectDeleted has reply_to {}, expected 0", m.reply_to)));
        }
        self.object = None;
        Ok(format!("object {id} deleted; reply_to on A's copy only"))
    }

    pub(super) async fn sit(&mut self) -> Check {
        let t = self.t();
        let (_, b_id, _) = self.ids();
        let role = self.a()?.welcome().role;
        if role < Role::Builder as i32 {
            return Err(fail(format!(
                "A has role {}; the sit check needs builder",
                role_name(role)
            )));
        }
        // A chair seat between A and B, its top 0.5 m above A's feet.
        let centre = (self.a_pos + self.b_pos) * 0.5 + V3::new(1.0, 0.45, 0.0);
        let point = centre + V3::new(0.0, 0.05, 0.0);
        let spec = ObjectSpec {
            mesh: String::new(),
            texture: String::new(),
            name: format!("smoke-seat-{}", self.tag),
            shape: Shape::Box as i32,
            position: Some(centre.into()),
            rotation: Some(Quat { x: 0.0, y: 0.0, z: 0.0, w: 1.0 }),
            scale: Some(V3::new(0.5, 0.1, 0.5).into()),
            color: Some(Color { r: 0.6, g: 0.4, b: 0.2, a: 1.0 }),
            material: Material::Matte as i32,
            solid: true,
            locked: false,
            text: String::new(),
            seat: true,
            water: false,
            link_group: 0,
        };
        let body = CBody::ObjectCreate(ObjectCreate { spec: Some(spec) });
        let m = req(self.a()?, "A", "ObjectCreate (a seat)", body, t).await?;
        let Some(SBody::ObjectCreated(c)) = m.body else {
            return Err(fail(format!(
                "A's reply is {}, expected ObjectCreated",
                body_name(&m.body)
            )));
        };
        let obj = c.object.unwrap_or_default();
        let id = obj.id;
        self.seat = Some(obj.clone());
        if !obj.spec.as_ref().is_some_and(|s| s.seat) {
            return Err(fail("the seat came back with seat = false"));
        }

        // B sits; the server places it and tells everyone, B included.
        let m = req(self.b()?, "B", "Sit", CBody::Sit(Sit { object_id: id }), t).await?;
        if !matches!(m.body, Some(SBody::Ack(_))) {
            return Err(fail(format!("B's reply to Sit is {}, expected Ack", body_name(&m.body))));
        }
        let seated = |m: &ServerMessage| {
            has_state(m, b_id, |s| s.seated_on == id && close_v(pos_of(s), point, 0.05))
        };
        let what = format!("an AvatarStates entry with B seated on object {id} at its top");
        let m = expect(self.b()?, "B", &format!("its own {what}"), t, seated).await?;
        let mut animation = String::new();
        has_state(&m, b_id, |s| {
            animation = s.animation.clone();
            true
        });
        expect(self.a()?, "A", &what, t, seated).await?;

        // Taken: A is refused.
        let body = CBody::Sit(Sit { object_id: id });
        let refusal = match self.a()?.request(body, t).await {
            Err(ClientError::Server { code, message })
                if code == ErrorCode::InvalidArgument as i32 =>
            {
                message
            }
            Err(e) => return Err(fail(format!("A sitting on the taken seat: {e}"))),
            Ok(m) => {
                return Err(fail(format!(
                    "A sitting on B's seat was answered with {}, expected INVALID_ARGUMENT",
                    body_name(&m.body)
                )));
            }
        };

        // B steps off: that stands it up, from the seat point.
        let off = point + V3::new(0.4, 0.0, 0.0);
        let step = AvatarTransform {
            position: Some(off.into()),
            yaw: 90.0,
            velocity: Some(V3::ZERO.into()),
            move_mode: MoveMode::Walk as i32,
            animation: "idle".into(),
            seated_on: 0,
        };
        self.b()?
            .send(CBody::AvatarState(AvatarState { transform: Some(step) }))
            .map_err(|e| fail(e.to_string()))?;
        let what = format!("an AvatarStates entry with B standing at {}", vec(&Some(off.into())));
        expect(self.a()?, "A", &what, t, |m| {
            has_state(m, b_id, |s| s.seated_on == 0 && close_v(pos_of(s), off, 0.05))
        })
        .await?;
        self.b_pos = off;

        let body = CBody::ObjectDelete(ObjectDelete { id });
        req(self.a()?, "A", "ObjectDelete (the seat)", body, t).await?;
        self.seat = None;
        Ok(format!(
            "B sat on object {id} (animation {animation:?}) and A and B saw it; A was refused              ({refusal}); B stood up by stepping off; the seat was deleted"
        ))
    }
}
