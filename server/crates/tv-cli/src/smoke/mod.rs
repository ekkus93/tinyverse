//! `tv-cli smoke`: an end-to-end check of a running server.
//!
//! Three connections are used: A (binary, human), B (proto3 JSON, agent) and
//! C (binary, agent, joins during `presence` and is moved far away for the
//! local chat check). With `--owner-token-file` an owner connection O and a
//! throwaway K are added for the admin checks.
//!
//! The scripting checks (`script-*` and `touch`) put a small script on an
//! object of A's, between A and B: B touches it, and both see its floating
//! text change and hear it speak. They are skipped, with a note, when the
//! world has scripting switched off (`WorldInfo.scripts_enabled`). The object
//! is deleted at the end even when a check failed half way.
//!
//! The `sit` check makes a seat of A's between A and B: B sits on it and
//! both see it seated, A is refused the taken seat, and B stands up by
//! stepping off it. The seat is deleted at the end too.
//!
//! This file holds the options, the report, the shared helpers and `run`; the checks
//! are in `avatars`, `objects` (with `sit`), `scripts` and `session`.

use std::{io::Write, time::Duration};

use tv_proto::{
    Encoding, Frame, PROTOCOL_VERSION,
    v1::{
        Admin, AvatarState, AvatarTransform, Chat, ChatChannel, ChatHistoryRequest, ClientKind,
        Color, ErrorCode, Limits, Material, MoveMode, MoveTo, ObjectCreate, ObjectDelete,
        ObjectInfo, ObjectSpec, ObjectTouch, ObjectUpdate, Observe, Ping, Quat, Role, ScriptGet,
        ScriptInfo, ScriptSet, ScriptState, ServerMessage, Shape, Sit, admin,
        client_message::Body as CBody, server_message::Body as SBody,
    },
};

use crate::{
    cli::{EXIT_CONNECT, EXIT_FAILED, EXIT_OK, Failure, Global, SmokeArgs, emit, read_token_file},
    client::{Client, ClientError, ClientOptions, body_name, error_code_name, now_ms},
    format::{script_status, vec},
    motion::{V3, bearing, norm180, speed_limit, yaw_of},
    parse::role_name,
};

/// Every check, in the order it runs.
pub const CHECKS: &[&str] = &[
    "join",
    "presence",
    "chat-world",
    "history",
    "avatar-state",
    "correction",
    "moveto",
    "chat-local",
    "object-create",
    "object-update",
    "not-found",
    "observe",
    "object-delete",
    "script-set",
    "touch",
    "script-get",
    "script-error",
    "script-remove",
    "sit",
    "ping",
    "bad-request",
    "admin",
    "invite",
    "leave",
];

#[derive(Clone, Debug)]
pub struct SmokeOptions {
    pub url: String,
    pub password: String,
    /// Used for A only; B, C and K join as new users.
    pub token: String,
    pub owner_token: Option<String>,
    /// An invite link (see [`crate::link`]) for the `invite` check.
    pub invite_link: Option<crate::link::Link>,
    pub skip: Vec<String>,
    /// How long to wait for each expected message.
    pub timeout: Duration,
    /// How long to watch for something that must not arrive.
    pub quiet: Duration,
    /// Extra trusted certificates for `wss://`, used by every connection.
    pub ca_certs: Vec<rustls::pki_types::CertificateDer<'static>>,
}

impl SmokeOptions {
    pub fn new(url: impl Into<String>) -> Self {
        SmokeOptions {
            url: url.into(),
            password: String::new(),
            token: String::new(),
            owner_token: None,
            invite_link: None,
            skip: Vec::new(),
            timeout: Duration::from_secs(5),
            quiet: Duration::from_secs(1),
            ca_certs: Vec::new(),
        }
    }

    pub fn from_cli(g: &Global, a: &SmokeArgs) -> Result<Self, Failure> {
        let link = crate::link::parse(&g.url).map_err(Failure::Failed)?;
        let mut o = SmokeOptions::new(&link.url);
        o.invite_link = match &a.invite_url {
            Some(u) => Some(crate::link::parse(u).map_err(Failure::Failed)?),
            None => None,
        };
        if o.invite_link.as_ref().is_some_and(|l| l.invite.is_none()) {
            return Err(Failure::Failed(
                "--invite-url must carry an invite: wss://host:port/ws#sha256=<hex>&invite=<code>"
                    .into(),
            ));
        }
        // An invite in --url is for the check, not for A's own join.
        if o.invite_link.is_none() && link.invite.is_some() {
            o.invite_link = Some(link);
        }
        o.ca_certs = crate::cli::ca_certs(g)?;
        o.password = g.password.clone().unwrap_or_default();
        o.token = match (&g.token, &g.token_file) {
            (Some(_), Some(_)) => {
                return Err(Failure::Failed("give --token or --token-file, not both".into()));
            }
            (Some(t), None) => t.clone(),
            (None, Some(p)) => read_token_file(p)?,
            (None, None) => String::new(),
        };
        o.owner_token = a.owner_token_file.as_deref().map(read_token_file).transpose()?;
        for s in &a.skip {
            if !CHECKS.contains(&s.as_str()) {
                return Err(Failure::Failed(format!(
                    "unknown check '{s}'; checks are: {}",
                    CHECKS.join(", ")
                )));
            }
            if s == "join" {
                return Err(Failure::Failed("'join' cannot be skipped".into()));
            }
        }
        o.skip = a.skip.clone();
        if !(a.timeout.is_finite() && a.timeout > 0.0) {
            return Err(Failure::Failed("--timeout must be positive".into()));
        }
        o.timeout = Duration::from_secs_f64(a.timeout);
        Ok(o)
    }
}

#[derive(Clone, Debug, PartialEq)]
pub enum Outcome {
    Pass(String),
    Fail(String),
    Skip(String),
}

#[derive(Clone, Debug, Default)]
pub struct SmokeReport {
    pub results: Vec<(String, Outcome)>,
    /// False when A or B could not join.
    pub joined: bool,
}

impl SmokeReport {
    pub fn outcome(&self, name: &str) -> Option<&Outcome> {
        self.results.iter().find(|(n, _)| n == name).map(|(_, o)| o)
    }

    pub fn passed(&self, name: &str) -> bool {
        matches!(self.outcome(name), Some(Outcome::Pass(_)))
    }

    pub fn failures(&self) -> usize {
        self.results.iter().filter(|(_, o)| matches!(o, Outcome::Fail(_))).count()
    }

    pub fn exit_code(&self) -> i32 {
        if !self.joined {
            EXIT_CONNECT
        } else if self.failures() > 0 {
            EXIT_FAILED
        } else {
            EXIT_OK
        }
    }
}

type Check = Result<String, Outcome>;

fn fail(s: impl Into<String>) -> Outcome {
    Outcome::Fail(s.into())
}

fn skip(s: impl Into<String>) -> Outcome {
    Outcome::Skip(s.into())
}

fn secs(d: Duration) -> String {
    format!("{:.1}s", d.as_secs_f32())
}

/// Waits for a message on `c`, describing a timeout in terms of `who` and `what`.
async fn expect(
    c: &mut Client,
    who: &str,
    what: &str,
    t: Duration,
    pred: impl FnMut(&ServerMessage) -> bool,
) -> Result<ServerMessage, Outcome> {
    c.wait_for(t, what, pred).await.map_err(|e| match e {
        ClientError::Timeout(_) => {
            fail(format!("timed out after {} waiting for {who} to receive {what}", secs(t)))
        }
        e => fail(format!("{who}: {e} (while waiting for {what})")),
    })
}

/// Sends a request on `c` and waits for its reply.
async fn req(c: &mut Client, who: &str, what: &str, body: CBody, t: Duration) -> Check2 {
    c.request(body, t).await.map_err(|e| match e {
        ClientError::Timeout(_) => fail(format!(
            "timed out after {} waiting for {who}'s reply to {what} (a message with reply_to = its seq)",
            secs(t)
        )),
        ClientError::Server { code, message } => {
            fail(format!("{who}'s {what} was refused: {} {message}", error_code_name(code)))
        }
        e => fail(format!("{who}: {e} (during {what})")),
    })
}

type Check2 = Result<ServerMessage, Outcome>;

/// Sends an admin command as the owner and waits for its `Ack`. Other
/// messages with the same `reply_to` (the owner's own copy of the
/// `AvatarUpdated` a role change causes) are skipped; an `Error` fails.
async fn admin_ack(owner: &mut Client, what: &str, body: CBody, t: Duration) -> Check2 {
    let seq = owner.send(body).map_err(|e| fail(format!("the owner: {e}")))?;
    let m = expect(owner, "the owner", &format!("Ack for {what}"), t, |m| {
        m.reply_to == seq && matches!(m.body, Some(SBody::Ack(_)) | Some(SBody::Error(_)))
    })
    .await?;
    match m.body {
        Some(SBody::Error(e)) => Err(fail(format!(
            "the owner's {what} was refused: {} {}",
            error_code_name(e.code),
            e.message
        ))),
        _ => Ok(m),
    }
}

fn has_state(m: &ServerMessage, id: u64, mut f: impl FnMut(&AvatarTransform) -> bool) -> bool {
    match &m.body {
        Some(SBody::AvatarStates(s)) => {
            s.states.iter().any(|e| e.avatar_id == id && e.transform.as_ref().is_some_and(&mut f))
        }
        _ => false,
    }
}

fn pos_of(t: &AvatarTransform) -> V3 {
    t.position.into()
}

fn chat_text(m: &ServerMessage) -> Option<&tv_proto::v1::ChatEntry> {
    match &m.body {
        Some(SBody::ChatMessage(c)) => c.entry.as_ref(),
        _ => None,
    }
}

fn close_v(a: V3, b: V3, tol: f32) -> bool {
    a.dist(b) <= tol
}

struct Ctx<'o> {
    o: &'o SmokeOptions,
    tag: String,
    a: Option<Client>,
    b: Option<Client>,
    c: Option<Client>,
    limits: Limits,
    bounds: Option<(V3, V3)>,
    a_pos: V3,
    c_pos: V3,
    c_far: bool,
    world_text: Option<String>,
    object: Option<ObjectInfo>,
    /// `WorldInfo.scripts_enabled` from A's Welcome.
    scripts_enabled: bool,
    /// B's position: B never moves.
    b_pos: V3,
    /// The object the scripting checks use, while it exists.
    scripted: Option<ObjectInfo>,
    /// `script-set` passed: the object runs `SMOKE_SCRIPT`.
    script_ok: bool,
    /// The seat the `sit` check made, while it exists.
    seat: Option<ObjectInfo>,
}

/// Why the scripting checks are skipped.
const SCRIPTS_OFF: &str =
    "scripting is switched off in this world (WorldInfo.scripts_enabled is false)";

/// The floating text the scripting object is created with.
const SMOKE_TEXT: &str = "smoke sign";

/// The script the smoke run gives its object.
pub const SMOKE_SCRIPT: &str = "-- tv-cli smoke\n\
function on_touch(who)\n  \
self:set_text(\"touched by \" .. who.name)\n  \
say(\"hello \" .. who.name)\n\
end\n";

/// A script that does not compile: the error is on line 2.
pub const BROKEN_SCRIPT: &str = "function on_touch(who)\n  if then\nend\n";

fn options(
    o: &SmokeOptions,
    who: &str,
    tag: &str,
    enc: Encoding,
    kind: ClientKind,
) -> ClientOptions {
    let mut c = ClientOptions::new(&o.url);
    c.name = format!("smoke-{who}-{tag}");
    c.password = o.password.clone();
    c.encoding = enc;
    c.kind = kind;
    c.appearance = Some(crate::cli::random_appearance());
    c.join_timeout = o.timeout.max(Duration::from_secs(5));
    c.ca_certs = o.ca_certs.clone();
    c
}

fn record(report: &mut SmokeReport, out: &mut dyn Write, name: &str, r: Outcome) {
    let line = match &r {
        Outcome::Pass(d) => format!("PASS  {name:<14} {d}"),
        Outcome::Fail(d) => format!("FAIL  {name:<14} {d}"),
        Outcome::Skip(d) => format!("SKIP  {name:<14} {d}"),
    };
    emit(out, line);
    report.results.push((name.to_string(), r));
}

/// Runs every check not skipped and prints a PASS/FAIL/SKIP line for each.
pub async fn run(o: SmokeOptions, out: &mut dyn Write) -> SmokeReport {
    let mut report = SmokeReport::default();
    let tag = format!("{:04x}", rand::random::<u16>());

    // join: everything else needs A and B.
    let mut a_opts = options(&o, "a", &tag, Encoding::Binary, ClientKind::Human);
    a_opts.token = o.token.clone();
    let a = match Client::connect(a_opts).await {
        Ok(c) => c,
        Err(e) => {
            record(&mut report, out, "join", fail(format!("A (binary) could not join: {e}")));
            return report;
        }
    };
    let b = match Client::connect(options(&o, "b", &tag, Encoding::Json, ClientKind::Agent)).await {
        Ok(c) => c,
        Err(e) => {
            record(&mut report, out, "join", fail(format!("B (JSON) could not join: {e}")));
            a.close().await;
            return report;
        }
    };
    report.joined = true;
    let r = check_join(&a, &b);
    record(&mut report, out, "join", r.map_or_else(|e| e, Outcome::Pass));

    let w = a.welcome().clone();
    let limits = w.limits.unwrap_or_default();
    let bounds = w.world.as_ref().and_then(|wi| match (wi.bounds_min, wi.bounds_max) {
        (Some(lo), Some(hi)) => Some((V3::from(lo), V3::from(hi))),
        _ => None,
    });
    let a_pos = w
        .avatar
        .as_ref()
        .and_then(|x| x.transform.as_ref())
        .map(pos_of)
        .unwrap_or_else(|| w.world.as_ref().and_then(|wi| wi.spawn_point).into());
    let scripts_enabled = w.world.as_ref().is_some_and(|wi| wi.scripts_enabled);
    let bw = b.welcome();
    let b_pos = bw
        .avatar
        .as_ref()
        .and_then(|x| x.transform.as_ref())
        .map(pos_of)
        .unwrap_or_else(|| bw.world.as_ref().and_then(|wi| wi.spawn_point).into());
    let mut ctx = Ctx {
        o: &o,
        tag,
        a: Some(a),
        b: Some(b),
        c: None,
        limits,
        bounds,
        a_pos,
        c_pos: V3::ZERO,
        c_far: false,
        world_text: None,
        object: None,
        scripts_enabled,
        b_pos,
        scripted: None,
        script_ok: false,
        seat: None,
    };

    for &name in &CHECKS[1..] {
        if o.skip.iter().any(|s| s == name) {
            record(&mut report, out, name, skip("skipped with --skip"));
            continue;
        }
        let budget = Duration::from_secs(120) + o.timeout * 10;
        let r = match tokio::time::timeout(budget, ctx.run_check(name)).await {
            Ok(Ok(detail)) => Outcome::Pass(detail),
            Ok(Err(o)) => o,
            Err(_) => fail(format!("the whole check took longer than {}", secs(budget))),
        };
        record(&mut report, out, name, r);
    }
    ctx.clean_up(out).await;

    for c in [ctx.c.take(), ctx.b.take(), ctx.a.take()].into_iter().flatten() {
        c.close().await;
    }
    let passed = report.results.iter().filter(|(_, o)| matches!(o, Outcome::Pass(_))).count();
    let skipped = report.results.iter().filter(|(_, o)| matches!(o, Outcome::Skip(_))).count();
    emit(out, format!("smoke: {passed} passed, {} failed, {skipped} skipped", report.failures()));
    report
}

fn check_join(a: &Client, b: &Client) -> Check {
    let mut issues = Vec::new();
    for (who, c) in [("A", a), ("B", b)] {
        let w = c.welcome();
        if w.protocol_version != PROTOCOL_VERSION {
            issues.push(format!("{who}'s Welcome has protocol_version {}", w.protocol_version));
        }
        if w.avatar_id == 0 {
            issues.push(format!("{who}'s Welcome has avatar_id 0"));
        }
        if w.user_id.is_empty() {
            issues.push(format!("{who}'s Welcome has no user_id"));
        }
        if !c.snapshot().complete {
            issues.push(format!(
                "{who} got {} Snapshot chunk(s) but none with last = true before ChatHistory",
                c.snapshot().chunks
            ));
        }
        if c.snapshot().avatars.iter().any(|x| x.id == w.avatar_id) {
            issues.push(format!("{who}'s Snapshot includes its own avatar"));
        }
    }
    if a.avatar_id() == b.avatar_id() {
        issues.push("A and B got the same avatar id".into());
    }
    if !b.snapshot().avatars.iter().any(|x| x.id == a.avatar_id()) {
        issues.push(format!("B's Snapshot does not list A (avatar {})", a.avatar_id()));
    }
    if !issues.is_empty() {
        return Err(fail(issues.join("; ")));
    }
    Ok(format!(
        "A avatar {} (binary, {}), B avatar {} (JSON, {}); {} chunk(s), {} objects, {} chat lines",
        a.avatar_id(),
        role_name(a.welcome().role),
        b.avatar_id(),
        role_name(b.welcome().role),
        b.snapshot().chunks,
        b.snapshot().objects.len(),
        b.history().len()
    ))
}

impl Ctx<'_> {
    async fn run_check(&mut self, name: &str) -> Check {
        match name {
            "presence" => self.presence().await,
            "chat-world" => self.chat_world().await,
            "history" => self.history().await,
            "avatar-state" => self.avatar_state().await,
            "correction" => self.correction().await,
            "moveto" => self.moveto().await,
            "chat-local" => self.chat_local().await,
            "object-create" => self.object_create().await,
            "object-update" => self.object_update().await,
            "not-found" => self.not_found().await,
            "observe" => self.observe().await,
            "object-delete" => self.object_delete().await,
            "script-set" => self.script_set().await,
            "touch" => self.touch().await,
            "script-get" => self.script_get().await,
            "script-error" => self.script_error().await,
            "script-remove" => self.script_remove().await,
            "sit" => self.sit().await,
            "ping" => self.ping().await,
            "bad-request" => self.bad_request().await,
            "admin" => self.admin().await,
            "invite" => self.invite().await,
            "leave" => self.leave().await,
            other => Err(fail(format!("no such check {other}"))),
        }
    }

    fn t(&self) -> Duration {
        self.o.timeout
    }

    fn a(&mut self) -> Result<&mut Client, Outcome> {
        self.a.as_mut().ok_or_else(|| skip("A has left"))
    }

    fn b(&mut self) -> Result<&mut Client, Outcome> {
        self.b.as_mut().ok_or_else(|| skip("B has left"))
    }

    fn ids(&self) -> (u64, u64, u64) {
        let id = |c: &Option<Client>| c.as_ref().map(|c| c.avatar_id()).unwrap_or(0);
        (id(&self.a), id(&self.b), id(&self.c))
    }

    fn local_radius(&self) -> f32 {
        if self.limits.local_chat_radius > 0.0 { self.limits.local_chat_radius } else { 20.0 }
    }

    /// Free horizontal distance from `from` along `dir` before the bounds.
    fn room(&self, from: V3, dir: V3) -> f32 {
        let Some((lo, hi)) = self.bounds else { return 1000.0 };
        let along = |p: f32, d: f32, lo: f32, hi: f32| {
            if d > 0.0 {
                (hi - p) / d
            } else if d < 0.0 {
                (lo - p) / d
            } else {
                f32::INFINITY
            }
        };
        along(from.x, dir.x, lo.x, hi.x).min(along(from.z, dir.z, lo.z, hi.z))
    }

    /// The axis direction with the most room from `from`.
    fn roomiest(&self, from: V3) -> V3 {
        [
            V3::new(1.0, 0.0, 0.0),
            V3::new(-1.0, 0.0, 0.0),
            V3::new(0.0, 0.0, 1.0),
            V3::new(0.0, 0.0, -1.0),
        ]
        .into_iter()
        .max_by(|x, y| self.room(from, *x).total_cmp(&self.room(from, *y)))
        .expect("four directions")
    }

    /// Deletes what the checks created and did not delete themselves.
    async fn clean_up(&mut self, out: &mut dyn Write) {
        let t = self.t();
        let left: Vec<u64> = [self.scripted.take(), self.object.take(), self.seat.take()]
            .into_iter()
            .flatten()
            .map(|o| o.id)
            .collect();
        let Some(a) = self.a.as_mut() else { return };
        for id in left {
            match a.request(CBody::ObjectDelete(ObjectDelete { id }), t).await {
                Ok(_) => {}
                Err(ClientError::Server { code, .. }) if code == ErrorCode::NotFound as i32 => {}
                Err(e) => emit(out, format!("note: could not delete smoke object {id}: {e}")),
            }
        }
    }
}

mod avatars;
mod objects;
mod scripts;
mod session;
