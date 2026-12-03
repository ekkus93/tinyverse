//! Presence, world and local chat, chat history, avatar state, server corrections and MoveTo.

use super::*;

impl Ctx<'_> {
    pub(super) async fn presence(&mut self) -> Check {
        let t = self.t();
        let (a_id, b_id, _) = self.ids();
        let b_name = format!("smoke-b-{}", self.tag);
        let m = expect(self.a()?, "A", &format!("AvatarJoined for B (avatar {b_id})"), t, |m| {
            matches!(&m.body, Some(SBody::AvatarJoined(j)) if j.avatar.as_ref().is_some_and(|x| x.id == b_id))
        })
        .await?;
        let Some(SBody::AvatarJoined(j)) = m.body else { unreachable!() };
        let info = j.avatar.unwrap_or_default();
        if info.name != b_name {
            return Err(fail(format!(
                "A's AvatarJoined for B has name '{}', expected '{b_name}'",
                info.name
            )));
        }
        if info.kind != ClientKind::Agent as i32 {
            return Err(fail(format!(
                "A's AvatarJoined for B has kind {}, expected agent",
                crate::parse::kind_name(info.kind)
            )));
        }
        if m.reply_to != 0 {
            return Err(fail(format!("A's AvatarJoined for B has reply_to {}", m.reply_to)));
        }

        let c =
            Client::connect(options(self.o, "c", &self.tag, Encoding::Binary, ClientKind::Agent))
                .await
                .map_err(|e| fail(format!("C could not join: {e}")))?;
        let c_id = c.avatar_id();
        self.c_pos = c
            .welcome()
            .avatar
            .as_ref()
            .and_then(|x| x.transform.as_ref())
            .map(pos_of)
            .unwrap_or_default();
        let lists_both =
            [a_id, b_id].iter().all(|id| c.snapshot().avatars.iter().any(|x| x.id == *id));
        self.c = Some(c);
        if !lists_both {
            return Err(fail("C's Snapshot does not list both A and B"));
        }
        let what = format!("AvatarJoined for C (avatar {c_id})");
        let joined = |m: &ServerMessage| matches!(&m.body, Some(SBody::AvatarJoined(j)) if j.avatar.as_ref().is_some_and(|x| x.id == c_id));
        expect(self.a()?, "A", &what, t, joined).await?;
        expect(self.b()?, "B", &what, t, joined).await?;
        Ok(format!("A saw B join (agent '{b_name}'); A and B saw C (avatar {c_id}) join"))
    }

    pub(super) async fn chat_world(&mut self) -> Check {
        let t = self.t();
        let (a_id, _, _) = self.ids();
        let text = format!("smoke world {}", self.tag);
        let seq = self
            .a()?
            .send(CBody::Chat(Chat { channel: ChatChannel::World as i32, text: text.clone() }))
            .map_err(|e| fail(e.to_string()))?;
        let what = format!("ChatMessage '{text}'");
        let is_it = |m: &ServerMessage| chat_text(m).is_some_and(|e| e.text == text);
        let mut a_reply = 0;
        for who in ["A", "B", "C"] {
            let client = match who {
                "A" => self.a.as_mut(),
                "B" => self.b.as_mut(),
                _ => self.c.as_mut(),
            };
            let Some(client) = client else { continue };
            let m = expect(client, who, &what, t, is_it).await?;
            let e = chat_text(&m).expect("matched").clone();
            if e.channel != ChatChannel::World as i32 {
                return Err(fail(format!("{who}'s copy has channel {}", e.channel)));
            }
            if e.sender_avatar_id != a_id {
                return Err(fail(format!(
                    "{who}'s copy has sender_avatar_id {}, expected A ({a_id})",
                    e.sender_avatar_id
                )));
            }
            if who == "A" {
                a_reply = m.reply_to;
                if m.reply_to != 0 && m.reply_to != seq {
                    return Err(fail(format!(
                        "A's own copy has reply_to {}, expected {seq} or 0",
                        m.reply_to
                    )));
                }
            } else if m.reply_to != 0 {
                return Err(fail(format!("{who}'s copy has reply_to {}, expected 0", m.reply_to)));
            }
        }
        self.world_text = Some(text);
        Ok(format!("A, B and C got it (A's echo reply_to = {a_reply})"))
    }

    pub(super) async fn history(&mut self) -> Check {
        let t = self.t();
        let text = self.world_text.clone().ok_or_else(|| skip("needs chat-world"))?;
        let m = req(
            self.a()?,
            "A",
            "ChatHistoryRequest",
            CBody::ChatHistoryRequest(ChatHistoryRequest { since_ms: 0, limit: 0 }),
            t,
        )
        .await?;
        let Some(SBody::ChatHistory(h)) = m.body else {
            return Err(fail(format!("expected ChatHistory, got {}", body_name(&m.body))));
        };
        if !h.entries.iter().any(|e| e.text == text) {
            return Err(fail(format!(
                "ChatHistory has {} entries but not '{text}'",
                h.entries.len()
            )));
        }
        if h.entries.windows(2).any(|w| w[0].timestamp_ms > w[1].timestamp_ms) {
            return Err(fail("ChatHistory is not oldest first"));
        }
        if let Some(e) = h.entries.iter().find(|e| e.channel != ChatChannel::World as i32) {
            return Err(fail(format!("ChatHistory contains a non-world entry: '{}'", e.text)));
        }
        Ok(format!("{} entries, includes '{text}'", h.entries.len()))
    }

    pub(super) async fn avatar_state(&mut self) -> Check {
        let t = self.t();
        let quiet = self.o.quiet;
        let (a_id, _, _) = self.ids();
        let start = self.a_pos;
        let dir = self.roomiest(start);
        let speed = 1.0;
        self.a()?.drain();
        let mut pos = start;
        for i in 1..=12 {
            pos = start + dir * (speed * 0.1 * i as f32);
            let tr = AvatarTransform {
                position: Some(pos.into()),
                yaw: yaw_of(dir),
                velocity: Some((dir * speed).into()),
                move_mode: MoveMode::Walk as i32,
                animation: "walk".into(),
                seated_on: 0,
            };
            self.a()?
                .send(CBody::AvatarState(AvatarState { transform: Some(tr) }))
                .map_err(|e| fail(e.to_string()))?;
            tokio::time::sleep(Duration::from_millis(100)).await;
        }
        let idle = AvatarTransform {
            position: Some(pos.into()),
            yaw: yaw_of(dir),
            velocity: Some(V3::ZERO.into()),
            move_mode: MoveMode::Walk as i32,
            animation: "idle".into(),
            seated_on: 0,
        };
        self.a()?
            .send(CBody::AvatarState(AvatarState { transform: Some(idle) }))
            .map_err(|e| fail(e.to_string()))?;
        self.a_pos = pos;
        let what = format!("AvatarStates with A (avatar {a_id}) at {}", vec(&Some(pos.into())));
        expect(self.b()?, "B", &what, t, |m| {
            has_state(m, a_id, |tr| close_v(pos_of(tr), pos, 0.3))
        })
        .await?;
        tokio::time::sleep(quiet).await;
        let mine = self.a()?.drain();
        if mine.iter().any(|m| has_state(m, a_id, |_| true)) {
            return Err(fail("A's own avatar appeared in the AvatarStates sent to A"));
        }
        if let Some(m) = mine.iter().find(|m| matches!(m.body, Some(SBody::AvatarCorrection(_)))) {
            let Some(SBody::AvatarCorrection(c)) = &m.body else { unreachable!() };
            return Err(fail(format!("A was corrected for a 1 m/s walk: {}", c.reason)));
        }
        Ok(format!("B saw A walk 1.2 m to {}; A never saw itself", vec(&Some(pos.into()))))
    }

    pub(super) async fn correction(&mut self) -> Check {
        let t = self.t();
        let legal = self.a_pos;
        let dir = self.roomiest(legal);
        let jump = (self.room(legal, dir) - 1.0).min(50.0);
        if jump < 5.0 {
            return Err(fail("the world bounds are too small to try a teleport"));
        }
        let illegal = legal + dir * jump;
        let state = |p: V3| {
            CBody::AvatarState(AvatarState {
                transform: Some(AvatarTransform {
                    position: Some(p.into()),
                    yaw: yaw_of(dir),
                    velocity: Some(V3::ZERO.into()),
                    move_mode: MoveMode::Walk as i32,
                    animation: "idle".into(),
                    seated_on: 0,
                }),
            })
        };
        let a = self.a()?;
        a.send(state(legal)).map_err(|e| fail(e.to_string()))?;
        tokio::time::sleep(Duration::from_millis(100)).await;
        a.send(state(illegal)).map_err(|e| fail(e.to_string()))?;
        let m = expect(
            a,
            "A",
            &format!("AvatarCorrection after a {jump:.0} m jump in 0.1 s"),
            t,
            |m| matches!(m.body, Some(SBody::AvatarCorrection(_))),
        )
        .await?;
        let Some(SBody::AvatarCorrection(c)) = m.body else { unreachable!() };
        let p: V3 = c.transform.as_ref().map(pos_of).unwrap_or_default();
        if close_v(p, illegal, 1.0) {
            return Err(fail("the correction accepts the illegal position"));
        }
        self.a_pos = p;
        Ok(format!("corrected to {} ({})", vec(&Some(p.into())), c.reason))
    }

    /// Moves C far from A and B with MoveTo and waits for it to arrive.
    pub(super) async fn move_c_away(&mut self) -> Result<String, Outcome> {
        let t = self.t();
        let (_, _, c_id) = self.ids();
        if self.c.is_none() {
            return Err(skip("needs C from presence"));
        }
        let from = self.c_pos;
        let dir = self.roomiest(from);
        let dist = (self.local_radius() + 10.0).min(self.room(from, dir) - 1.0);
        let target = from + dir * dist;
        let run = speed_limit(Some(&self.limits), MoveMode::Run);
        let wait = Duration::from_secs_f32(dist / run * 2.0) + t;
        let c = self.c.as_mut().expect("checked");
        let started = tokio::time::Instant::now();
        let seq = c
            .send(CBody::MoveTo(MoveTo { target: Some(target.into()), mode: MoveMode::Run as i32 }))
            .map_err(|e| fail(e.to_string()))?;
        let what =
            format!("its own AvatarStates entry within 0.5 m of {}", vec(&Some(target.into())));
        let m = expect(c, "C", &what, wait, |m| {
            (matches!(m.body, Some(SBody::Error(_))) && m.reply_to == seq)
                || has_state(m, c_id, |tr| pos_of(tr).hdist(target) < 0.5)
        })
        .await?;
        if let Some(SBody::Error(e)) = m.body {
            return Err(fail(format!("MoveTo refused: {} {}", error_code_name(e.code), e.message)));
        }
        let took = started.elapsed();
        expect(
            self.a()?,
            "A",
            &format!("C's AvatarStates near {}", vec(&Some(target.into()))),
            t,
            |m| has_state(m, c_id, |tr| pos_of(tr).hdist(target) < 0.5),
        )
        .await?;
        self.c_pos = target;
        self.c_far = true;
        Ok(format!(
            "C ran {dist:.0} m to {} in {}; A saw it",
            vec(&Some(target.into())),
            secs(took)
        ))
    }

    pub(super) async fn moveto(&mut self) -> Check {
        self.move_c_away().await
    }

    pub(super) async fn chat_local(&mut self) -> Check {
        let t = self.t();
        let quiet = self.o.quiet;
        if !self.c_far {
            self.move_c_away().await.map_err(|e| match e {
                Outcome::Fail(m) => fail(format!("could not move C out of range: {m}")),
                o => o,
            })?;
        }
        let text = format!("smoke local {}", self.tag);
        self.a()?
            .send(CBody::Chat(Chat { channel: ChatChannel::Local as i32, text: text.clone() }))
            .map_err(|e| fail(e.to_string()))?;
        let what = format!("local ChatMessage '{text}'");
        let is_it = |m: &ServerMessage| chat_text(m).is_some_and(|e| e.text == text);
        expect(self.a()?, "A", &what, t, is_it).await?;
        let m = expect(self.b()?, "B", &what, t, is_it).await?;
        let e = chat_text(&m).expect("matched");
        if e.channel != ChatChannel::Local as i32 {
            return Err(fail(format!("B's copy has channel {}, expected local", e.channel)));
        }
        if m.reply_to != 0 {
            return Err(fail(format!("B's copy has reply_to {}, expected 0", m.reply_to)));
        }
        let d = self.c_pos.hdist(self.a_pos);
        let r = self.local_radius();
        let c = self.c.as_mut().expect("moved away above");
        match c.wait_for(quiet, "local chat", is_it).await {
            Ok(_) => Err(fail(format!("C, {d:.0} m away (radius {r}), heard the local chat"))),
            Err(ClientError::Timeout(_)) => {
                Ok(format!("A and B heard it; C, {d:.0} m away, did not within {}", secs(quiet)))
            }
            Err(e) => Err(fail(format!("C: {e}"))),
        }
    }
}
