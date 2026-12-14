//! Ping, a bad request, the admin commands and leaving.

use super::*;

impl Ctx<'_> {
    pub(super) async fn ping(&mut self) -> Check {
        let t = self.t();
        let mut rtts = Vec::new();
        for who in ["A", "B"] {
            let c = if who == "A" { self.a()? } else { self.b()? };
            let sent = now_ms();
            let m = req(c, who, "Ping", CBody::Ping(Ping { client_time_ms: sent }), t).await?;
            let Some(SBody::Pong(p)) = m.body else {
                return Err(fail(format!(
                    "{who}'s reply is {}, expected Pong",
                    body_name(&m.body)
                )));
            };
            if p.client_time_ms != sent {
                return Err(fail(format!(
                    "{who}'s Pong echoes {} instead of {sent}",
                    p.client_time_ms
                )));
            }
            rtts.push(format!("{who} {} ms", now_ms() - sent));
        }
        Ok(rtts.join(", "))
    }

    pub(super) async fn bad_request(&mut self) -> Check {
        let t = self.t();
        let b = self.b()?;
        b.send_frame(Frame::Text("{\"seq\": 4242, \"chat\": {\"text\": ".into()))
            .map_err(|e| fail(e.to_string()))?;
        let m = expect(
            b,
            "B",
            "Error BAD_REQUEST for a malformed JSON frame",
            t,
            |m| matches!(&m.body, Some(SBody::Error(e)) if e.code == ErrorCode::BadRequest as i32),
        )
        .await?;
        let Some(SBody::Error(e)) = m.body else { unreachable!() };
        let sent = now_ms();
        req(b, "B", "a Ping after the bad frame", CBody::Ping(Ping { client_time_ms: sent }), t)
            .await
            .map_err(|o| match o {
                Outcome::Fail(m) => fail(format!("the session did not survive: {m}")),
                o => o,
            })?;
        Ok(format!(
            "BAD_REQUEST (reply_to {}): {}; session still answers Ping",
            m.reply_to, e.message
        ))
    }

    pub(super) async fn admin(&mut self) -> Check {
        let Some(token) = self.o.owner_token.clone() else {
            return Err(skip("no --owner-token-file"));
        };
        let (_, b_id, _) = self.ids();
        let b_user = self.b()?.user_id().to_string();
        let b_role = self.b()?.welcome().role;
        let mut oo = options(self.o, "owner", &self.tag, Encoding::Binary, ClientKind::Agent);
        oo.token = token;
        oo.name = String::new();
        let mut owner = Client::connect(oo)
            .await
            .map_err(|e| fail(format!("the owner could not join: {e}")))?;
        let r = self.admin_with(&mut owner, b_id, &b_user, b_role).await;
        owner.close().await;
        r
    }

    pub(super) async fn admin_with(
        &mut self,
        owner: &mut Client,
        b_id: u64,
        b_user: &str,
        b_role: i32,
    ) -> Check {
        let t = self.t();
        if owner.welcome().role != Role::Owner as i32 {
            return Err(fail(format!(
                "the owner token joined with role {}",
                role_name(owner.welcome().role)
            )));
        }
        let set_role = |role: i32| {
            CBody::Admin(Admin {
                action: Some(admin::Action::SetRole(admin::SetRole {
                    user_id: b_user.to_string(),
                    role,
                })),
            })
        };
        admin_ack(owner, "Admin.SetRole", set_role(Role::Visitor as i32), t).await?;
        let role_is = |role: i32| {
            move |m: &ServerMessage| {
                matches!(&m.body, Some(SBody::AvatarUpdated(u))
                    if u.avatar.as_ref().is_some_and(|x| x.id == b_id && x.role == role))
            }
        };
        expect(
            self.b()?,
            "B",
            "AvatarUpdated with B's role visitor",
            t,
            role_is(Role::Visitor as i32),
        )
        .await?;
        expect(
            self.a()?,
            "A",
            "AvatarUpdated with B's role visitor",
            t,
            role_is(Role::Visitor as i32),
        )
        .await?;
        admin_ack(owner, "Admin.SetRole (restore)", set_role(b_role), t).await?;
        expect(self.b()?, "B", "AvatarUpdated restoring B's role", t, role_is(b_role)).await?;

        let mut k =
            Client::connect(options(self.o, "k", &self.tag, Encoding::Json, ClientKind::Agent))
                .await
                .map_err(|e| fail(format!("K (to be kicked) could not join: {e}")))?;
        let (k_id, k_user) = (k.avatar_id(), k.user_id().to_string());
        let kick = CBody::Admin(Admin {
            action: Some(admin::Action::Kick(admin::Kick {
                user_id: k_user,
                reason: "smoke test".into(),
            })),
        });
        admin_ack(owner, "Admin.Kick", kick, t).await?;
        let m =
            expect(&mut k, "K", "Kicked", t, |m| matches!(m.body, Some(SBody::Kicked(_)))).await?;
        let Some(SBody::Kicked(kicked)) = m.body else { unreachable!() };
        let closed = tokio::time::timeout(t, async {
            loop {
                if let Err(e) = k.recv().await {
                    break e;
                }
            }
        })
        .await;
        if closed.is_err() {
            return Err(fail(format!("K's socket stayed open {} after Kicked", secs(t))));
        }
        expect(
            self.a()?,
            "A",
            &format!("AvatarLeft for K (avatar {k_id})"),
            t,
            |m| matches!(&m.body, Some(SBody::AvatarLeft(l)) if l.avatar_id == k_id),
        )
        .await?;
        Ok(format!(
            "set B to visitor and back to {}; kicked K ('{}'), it was disconnected and left",
            role_name(b_role),
            kicked.reason
        ))
    }

    pub(super) async fn invite(&mut self) -> Check {
        let Some(link) = self.o.invite_link.clone() else {
            return Err(skip("no --invite-url"));
        };
        let code = link.invite.clone().unwrap_or_default();
        let t = self.t();
        let join = |name: &str, token: String| {
            let mut c = options(self.o, name, &self.tag, Encoding::Binary, ClientKind::Agent);
            c.url = link.url.clone();
            c.token = token;
            if c.token != code {
                c.name = String::new();
            }
            c
        };
        let first = Client::connect(join("inv", code.clone()))
            .await
            .map_err(|e| fail(format!("redeeming the invite: {e}")))?;
        let (user, session) = (first.user_id().to_string(), first.welcome().session_token.clone());
        first.close().await;
        if session.is_empty() {
            return Err(fail("the invite joined, but Welcome has no session_token"));
        }
        let again = Client::connect(join("inv", session))
            .await
            .map_err(|e| fail(format!("rejoining with the invite's session token: {e}")))?;
        let same = again.user_id() == user;
        again.close().await;
        if !same {
            return Err(fail("the session token joined as a different user"));
        }
        match tokio::time::timeout(t, Client::connect(join("inv2", code.clone()))).await {
            Err(_) => {
                Err(fail(format!("no answer after {} to the invite used a second time", secs(t))))
            }
            Ok(Ok(c)) => {
                c.close().await;
                Err(fail("the same invite joined a second time"))
            }
            Ok(Err(ClientError::Refused { code, message }))
                if code == ErrorCode::InvalidToken as i32 =>
            {
                Ok(format!(
                    "joined as user {user} with the invite, rejoined with its session token; \
                     a second use was refused with INVALID_TOKEN ({message})"
                ))
            }
            Ok(Err(e)) => {
                Err(fail(format!("a second use of the invite: expected INVALID_TOKEN, got {e}")))
            }
        }
    }

    pub(super) async fn leave(&mut self) -> Check {
        let t = self.t();
        let (_, b_id, c_id) = self.ids();
        let left = |id: u64| move |m: &ServerMessage| matches!(&m.body, Some(SBody::AvatarLeft(l)) if l.avatar_id == id);
        let mut done = Vec::new();
        if let Some(c) = self.c.take() {
            c.close().await;
            let what = format!("AvatarLeft for C (avatar {c_id})");
            expect(self.a()?, "A", &what, t, left(c_id)).await?;
            expect(self.b()?, "B", &what, t, left(c_id)).await?;
            done.push("C");
        }
        if let Some(b) = self.b.take() {
            b.close().await;
            expect(self.a()?, "A", &format!("AvatarLeft for B (avatar {b_id})"), t, left(b_id))
                .await?;
            done.push("B");
        }
        Ok(format!("{} left cleanly and the others saw AvatarLeft", done.join(" and ")))
    }
}
