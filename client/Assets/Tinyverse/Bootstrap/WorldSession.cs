using System;
using System.Collections.Generic;
using Tinyverse.Avatars;
using Tinyverse.Net;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>What a <see cref="WorldSession"/> needs besides the connection.</summary>
    public sealed class SessionOptions
    {
        /// <summary>Replaces the keyboard for the local avatar (tests); null keeps the keyboard.</summary>
        public ILocalAvatarInput Input;
        /// <summary>Walk a small figure (<c>--demo-walk</c>).</summary>
        public bool DemoWalk;
        /// <summary>Swim off the shore, fly low and hover (<c>--demo-swim</c>; wins over <see cref="DemoWalk"/>).</summary>
        public bool DemoSwim;
        /// <summary>Replaces mouse and keyboard for the build tools (tests); null keeps them.</summary>
        public Tinyverse.Building.IBuildInput BuildInput;
        /// <summary>Show off build mode (<c>--demo-build</c>).</summary>
        public bool DemoBuild;
        /// <summary>The world is hosted by this client (only changes the wording of a few lines).</summary>
        public bool Hosted;
        /// <summary>Replaces the mouse for touching objects (tests, demos); null keeps the mouse.</summary>
        public ITouchInput TouchInput;
        /// <summary>Open the house's door and show its script (<c>--demo-script</c>).</summary>
        public bool DemoScript;
        /// <summary>Walk to the nearest seat, sit on it, stand up again (<c>--demo-sit</c>).</summary>
        public bool DemoSit;
        /// <summary>Swim in the nearest water object, stand on a stone in it, show its Water flag (<c>--demo-pond</c>).</summary>
        public bool DemoPond;
        /// <summary>Open the inventory panel once the list has arrived, and take a shot (<c>--demo-inventory</c>).</summary>
        public bool DemoInventory;
        /// <summary>Replaces the system file picker on Android (tests); null uses <see cref="AndroidFilePicker"/>.</summary>
        public IFilePicker FilePicker;
    }

    /// <summary>
    /// The in-world wiring of one connection: builds the world on every Welcome, keeps avatars and
    /// objects in step with the server, reports the own avatar, and links chat, people, status and
    /// toasts to the UI. Main thread only; call <see cref="Tick"/> once per frame.
    /// The areas around it (HUD, ...) are glue classes the session creates, ticks and disposes.
    /// </summary>
    public sealed partial class WorldSession : IDisposable, ISessionView
    {
        readonly TinyverseConnection conn;
        readonly UIRoot ui;
        readonly Camera camera;
        readonly SessionOptions options;
        readonly AvatarStateSender sender = new AvatarStateSender();
        readonly Subscriptions subs = new Subscriptions();
        readonly SessionRequests requests;
        readonly HudGlue hud;
        readonly AssetGlue assets;
        readonly UploadGlue upload;
        SeatGlue seats;
        readonly TouchscreenGlue touchscreen;
        readonly ScriptGlue scripts;
        readonly BuildGlue buildGlue;
        readonly InventoryGlue inventory;
        readonly Dictionary<ulong, RemoteAvatar> remotes = new Dictionary<ulong, RemoteAvatar>();
        readonly Dictionary<ulong, P.AvatarInfo> people = new Dictionary<ulong, P.AvatarInfo>();
        readonly DemoWalk demo;
        readonly DemoBuild demoBuild;
        readonly DemoScript demoScript;
        readonly DemoSit demoSit;
        readonly DemoPond demoPond;
        readonly DemoInventory demoInventory;
        Func<Vector3, bool> waterTest;
        Func<Vector3, float?> waterSurface;

        GameObject root;
        Transform avatarsRoot;
        KeyboardAvatarInput ownedKeyboard;
        readonly Queue<string> recentSent = new Queue<string>();
        bool disposed;
        bool ended;

        /// <summary>The session ended for good: (reason, wasKicked). Raised once, from <see cref="Tick"/>.</summary>
        public event Action<string, bool> Ended;

        /// <summary>Raised after the world has been rebuilt from a Welcome and its snapshot is complete.</summary>
        public event Action Ready;

        public TinyverseConnection Connection => conn;
        public UIRoot UI => ui;
        public P.Welcome Welcome { get; private set; }
        public P.Role Role { get; private set; } = P.Role.Visitor;
        public string UserId => Welcome?.UserId ?? "";
        public ulong OwnAvatarId => Welcome?.AvatarId ?? 0;
        public string WorldName => Welcome?.World?.Name ?? "";

        public WorldEnvironment Environment { get; }
        public ObjectRegistry Objects { get; }
        public LocalAvatar LocalAvatar { get; private set; }
        public OrbitCamera Orbit { get; private set; }
        public IReadOnlyDictionary<ulong, RemoteAvatar> RemoteAvatars => remotes;
        /// <summary>Everyone present, including the own avatar, by avatar id.</summary>
        public IReadOnlyDictionary<ulong, P.AvatarInfo> People => people;

        /// <summary>How many Welcomes have been handled (1 after joining, more after reconnects).</summary>
        public int WelcomeCount { get; private set; }
        public bool SnapshotComplete { get; private set; }
        public int CorrectionCount { get; private set; }
        public string LastCorrectionReason { get; private set; }
        public int StatesSent { get; private set; }

        public WorldSession(TinyverseConnection connection, UIRoot ui, Camera camera, SessionOptions options = null)
        {
            conn = connection ?? throw new ArgumentNullException(nameof(connection));
            this.ui = ui;
            this.camera = camera;
            this.options = options ?? new SessionOptions();
            if (this.options.DemoWalk || this.options.DemoSwim) demo = new DemoWalk(this.options.DemoSwim);
            if (this.options.DemoBuild)
            {
                demoBuild = new DemoBuild(this);
                this.options.BuildInput = demoBuild.Input;
            }
            if (this.options.DemoScript && !this.options.DemoBuild)
            {
                demoScript = new DemoScript(this);
                this.options.TouchInput = demoScript.Input;
            }
            else if (this.options.DemoSit && !this.options.DemoBuild && demo == null)
            {
                demoSit = new DemoSit(this);
                this.options.TouchInput = demoSit.Input;
            }
            else if (this.options.DemoPond && !this.options.DemoBuild && demo == null)
            {
                demoPond = new DemoPond(this);
            }
            if (this.options.DemoInventory) demoInventory = new DemoInventory(this);

            root = new GameObject("World");
            avatarsRoot = new GameObject("Avatars").transform;
            avatarsRoot.SetParent(root.transform, false);
            var objectsRoot = new GameObject("Objects").transform;
            objectsRoot.SetParent(root.transform, false);
            Environment = new WorldEnvironment(root.transform);
            Objects = new ObjectRegistry(objectsRoot);

            requests = new SessionRequests(conn, this, (t, k) => hud.Toast(t, k));
            hud = new HudGlue(conn, ui, this, subs, requests);
            assets = new AssetGlue(conn, this, requests, Objects);
            upload = new UploadGlue(conn, this, requests, subs, this.options.FilePicker);
            Subscribe();
            WireWorn();
            touchscreen = new TouchscreenGlue(ui, camera, root.transform, this, subs, () => Build);
            Objects.TextSettings.Camera = camera; // floating text faces and is sized for the view camera
            scripts = new ScriptGlue(conn, ui, camera, root.transform, this, Objects, Worn, subs, Toast, () => TouchAllowed, this.options.TouchInput, touchscreen);
            buildGlue = new BuildGlue(ui, camera, root.transform, conn, this, Objects, Environment, requests, subs, Toast, this.options.BuildInput, touchscreen, scripts, upload);
            seats = new SeatGlue(conn, ui, this, Objects, scripts.Touch, subs, Toast, scripts.ObjectLabel, sender.Reset, () => TouchAllowed);
            inventory = ui != null ? new InventoryGlue(conn, ui, this, requests, subs, Toast, Build) : null;
        }

        /// <summary>The <c>--demo-script</c> sequence, or null.</summary>
        public DemoScript DemoScript => demoScript;

        /// <summary>The <c>--demo-sit</c> sequence, or null.</summary>
        public DemoSit DemoSit => demoSit;

        /// <summary>The <c>--demo-pond</c> sequence, or null.</summary>
        public DemoPond DemoPond => demoPond;

        // ---------------------------------------------------------------- events

        /// <summary>What every avatar wears and the shapes drawn for it (SPEC 19.5).</summary>
        public WornAvatars Worn { get; } = new WornAvatars();

        void WireWorn()
        {
            Worn.Resolve = id => id == OwnAvatarId
                ? (LocalAvatar != null ? LocalAvatar.Attachments : null)
                : (remotes.TryGetValue(id, out var r) && r != null ? r.Attachments : null);
            subs.On<Action<P.AvatarWorn, uint>>(h => conn.AvatarWorn += h, h => conn.AvatarWorn -= h, (m, _) => Worn.Set(m.AvatarId, m.Items));
            // The owner's own list also follows what the inventory says, as the brief asks; both agree.
            subs.On<Action<P.InventoryUpdated, uint>>(h => conn.InventoryUpdated += h, h => conn.InventoryUpdated -= h, (m, _) =>
            {
                if (OwnAvatarId != 0 && m.Item != null) Worn.Update(OwnAvatarId, m.Item);
            });
            subs.On<Action<P.InventoryRemoved, uint>>(h => conn.InventoryRemoved += h, h => conn.InventoryRemoved -= h, (m, _) =>
            {
                if (OwnAvatarId != 0) Worn.RemoveItem(OwnAvatarId, m.ItemId);
            });
        }

        void On<T>(Action<T> add, Action<T> remove, T handler) => subs.On(add, remove, handler);

        void UIOn<T>(Action<T> add, Action<T> remove, T handler) => subs.On(add, remove, handler);

        // Interim forwarders to the HUD glue, until the areas that call them have moved too.
        void Toast(string text, ToastKind kind) => hud.Toast(text, kind);
        void RefreshPeople() => hud.RefreshPeople();
        void Request(P.ClientMessage message, Action<P.ServerMessage> onReply, Action<string> onError = null, Func<P.ErrorCode, string, string> describe = null) =>
            requests.Request(message, onReply, onError, describe);

        /// <summary>A system line in the chat panel.</summary>
        public void AddSystem(string text) => hud.AddSystem(text);

        /// <summary>Toasts and system lines shown so far, newest last (for tests and logs).</summary>
        public List<string> Notices => hud.Notices;

        /// <summary>How a failed asset request is reported; null for an exception that is not a request outcome.</summary>
        public static AssetFetchFailure? FailureOf(Exception e) => AssetGlue.FailureOf(e);

        /// <summary>Whether the system file picker is open (it pauses the app; see <see cref="AppLifecycle"/>).</summary>
        public bool FilePickerOpen => upload.PickerOpen;

        /// <summary>Uploads a picture or a mesh from this computer into the build panel's world (SPEC 21.1, 22.1).</summary>
        public void UploadImage(string path, string name, BuildPanel panel) => upload.UploadImage(path, name, panel);

        /// <summary>The same upload, as a task that completes when the upload has ended.</summary>
        public System.Threading.Tasks.Task UploadImageAsync(string path, string name, BuildPanel panel) => upload.UploadImageAsync(path, name, panel);

        /// <summary>The finger controller (joystick, look, pinch), once the local avatar and camera exist.</summary>
        public TouchscreenController Touchscreen => touchscreen.Controller;

        /// <summary>What the joystick and buttons set, which the avatar adds to the keyboard.</summary>
        public ExternalAvatarControls TouchscreenControls => touchscreen.Controls;

        /// <summary>Whether the on-screen touchscreen controls are shown, when set; null uses the default rule (the UI's input mode).</summary>
        public Func<bool> TouchscreenModeOverride { get => touchscreen.ModeOverride; set => touchscreen.ModeOverride = value; }

        /// <summary>Clicking touchable objects outside build mode; null without a camera.</summary>
        public TouchController Touch => scripts.Touch;

        /// <summary>The host has scripting switched on in this world (from the latest Welcome).</summary>
        public bool ScriptsEnabled => scripts.ScriptsEnabled;

        /// <summary>Touches sent to the server so far.</summary>
        public int TouchesSent => scripts.TouchesSent;

        /// <summary>Script requests (get, save, remove) still waiting for their answer.</summary>
        public int PendingScriptRequests => scripts.PendingScriptRequests;

        /// <summary>Failures of running scripts pushed by the server so far.</summary>
        public int ScriptFailuresPushed => scripts.ScriptFailuresPushed;

        /// <summary>The script source of an object as last fetched or saved by this client, or null.</summary>
        public string KnownScriptSource(ulong id) => scripts.KnownScriptSource(id);

        /// <summary>The name to show for an object: its name, or "object N".</summary>
        public string ObjectLabel(ulong id) => scripts.ObjectLabel(id);

        /// <summary>
        /// Whether clicking objects may touch them now: connected, the world loaded, the own avatar present,
        /// and not in build mode (where a click selects).
        /// </summary>
        public bool TouchAllowed =>
            !disposed && conn.State == Net.ConnectionState.Connected && SnapshotComplete && LocalAvatar != null && !BuildMode;

        /// <summary>The notice for a pushed ScriptInfo, or null when there is nothing to say.</summary>
        public static string ScriptNotice(string objectName, ScriptState state, string error, int line) => ScriptGlue.ScriptNotice(objectName, state, error, line);

        /// <summary>A short sentence for a refused touch.</summary>
        public static string TouchRefusal(P.ErrorCode code, string serverMessage, string objectName) => ScriptGlue.TouchRefusal(code, serverMessage, objectName);

        /// <summary>The build tools; null without a camera.</summary>
        public Tinyverse.Building.BuildController Build => buildGlue?.Controller;

        public bool BuildMode => buildGlue.BuildMode;

        /// <summary>Turns build mode on or off (the B key and the build button call this).</summary>
        public void SetBuildMode(bool on) => buildGlue.SetBuildMode(on);

        /// <summary>A person's name for a user id: you, someone present, or a short id.</summary>
        public string OwnerName(string userId) => buildGlue.OwnerName(userId);

        /// <summary>How long an unanswered guarded delete waits for the registry to settle before it is put back as "not known".</summary>
        public TimeSpan GuardedDeleteSettleTimeout { get => buildGlue.Guarded.SettleTimeout; set => buildGlue.Guarded.SettleTimeout = value; }

        /// <summary>What a refused history deletion tells the user (see <see cref="GuardedDeleteGlue.Refusal"/>).</summary>
        public static string GuardedDeleteRefusal(P.ClientMessage.BodyOneofCase kind, P.ErrorCode code, string message) => GuardedDeleteGlue.Refusal(kind, code, message);

        /// <summary>The inventory panel; null without a UI.</summary>
        public InventoryPanel Inventory => inventory?.Panel;

        /// <summary>InventoryRequests sent so far.</summary>
        public int InventoryRequestsSent => inventory?.RequestsSent ?? 0;

        /// <summary>A refused take: the server's explanation for an invalid group, not the generic text for the code.</summary>
        public static string TakeRefusal(P.ErrorCode code, string serverMessage) => InventoryGlue.TakeRefusal(code, serverMessage);

        /// <summary>The seat the own avatar sits on, 0 when standing.</summary>
        public ulong OwnSeat => seats.OwnSeat;

        /// <summary>Sits sent to the server so far.</summary>
        public int SitsSent => seats.SitsSent;

        /// <summary>Stands sent to the server so far.</summary>
        public int StandsSent => seats.StandsSent;

        /// <summary>A short sentence for a refused Sit.</summary>
        public static string SitRefusal(P.ErrorCode code, string serverMessage, string objectName) => SeatGlue.SitRefusal(code, serverMessage, objectName);

        public static Vector2 ViewCubeDragToScreen(Vector2 panelDelta, float panelScale) => HudGlue.ViewCubeDragToScreen(panelDelta, panelScale);

        public static Tinyverse.UI.MoveMode StatusMoveMode(bool seated, Avatars.MoveKind mode, bool running = false, bool swimming = false) =>
            HudGlue.StatusMoveMode(seated, mode, running, swimming);

        bool ISessionView.IsDisposed => disposed;

        void OnError(P.Error e, uint replyTo)
        {
            if (replyTo != 0 && requests.Handled.Remove(replyTo)) return;
            if (replyTo != 0 && seats.HandleError(e, replyTo)) return;
            if (replyTo != 0 && scripts.HandleError(e, replyTo)) return;
            Toast(ErrorText.Describe(e.Code, e.Message), ToastKind.Error);
        }

        void OnStateChanged(Net.ConnectionState s)
        {
            hud.ConnectionStateChanged(s);
            if (s == Net.ConnectionState.Reconnecting || s == Net.ConnectionState.Disconnected) assets.Reset(clearDecoded: false, newConnection: true);
        }

        void RoleChanged()
        {
            hud.RoleChanged();
            buildGlue.RoleChanged();
        }

        void Subscribe()
        {
            On<Action<P.Welcome>>(h => conn.Welcomed += h, h => conn.Welcomed -= h, OnWelcomed);
            On<Action<P.Snapshot, uint>>(h => conn.Snapshot += h, h => conn.Snapshot -= h, OnSnapshot);
            On<Action<SnapshotState>>(h => conn.SnapshotComplete += h, h => conn.SnapshotComplete -= h, _ => OnSnapshotComplete());
            On<Action<P.AvatarJoined, uint>>(h => conn.AvatarJoined += h, h => conn.AvatarJoined -= h, (m, _) => OnAvatarJoined(m.Avatar));
            On<Action<P.AvatarLeft, uint>>(h => conn.AvatarLeft += h, h => conn.AvatarLeft -= h, (m, _) => OnAvatarLeft(m.AvatarId));
            On<Action<P.AvatarStates, uint>>(h => conn.AvatarStates += h, h => conn.AvatarStates -= h, (m, _) => OnAvatarStates(m));
            On<Action<P.AvatarCorrection, uint>>(h => conn.AvatarCorrection += h, h => conn.AvatarCorrection -= h, (m, _) => OnCorrection(m));
            On<Action<P.AvatarUpdated, uint>>(h => conn.AvatarUpdated += h, h => conn.AvatarUpdated -= h, (m, _) => OnAvatarUpdated(m.Avatar));
            On<Action<P.ObjectCreated, uint>>(h => conn.ObjectCreated += h, h => conn.ObjectCreated -= h, (m, r) => OnObjectCreated(m, r));
            On<Action<P.ObjectUpdated, uint>>(h => conn.ObjectUpdated += h, h => conn.ObjectUpdated -= h, (m, r) => OnObjectUpdated(m, r));
            On<Action<P.ObjectDeleted, uint>>(h => conn.ObjectDeleted += h, h => conn.ObjectDeleted -= h, (m, r) => OnObjectDeleted(m, r));
            On<Action<P.Error, uint>>(h => conn.Error += h, h => conn.Error -= h, OnError);
            On<Action<Net.ConnectionState>>(h => conn.StateChanged += h, h => conn.StateChanged -= h, OnStateChanged);
            On<Action<string, bool>>(h => conn.Disconnected += h, h => conn.Disconnected -= h, OnDisconnected);
        }

        // ---------------------------------------------------------------- welcome and snapshot

        void OnWelcomed(P.Welcome w)
        {
            bool reconnect = WelcomeCount > 0;
            WelcomeCount++;
            Welcome = w;
            Role = w.Role;
            SnapshotComplete = false;

            // Rebuild from scratch: nothing from the previous connection survives.
            assets.Reset(clearDecoded: true, newConnection: false);
            Objects.Clear();
            Worn.Clear();
            foreach (var r in remotes.Values) if (r != null) UnityEngine.Object.Destroy(r.gameObject);
            remotes.Clear();
            people.Clear();

            var environment = ProtoConvert.ToEnvironment(w.World);
            Environment.Apply(environment);
            Environment.SetTerrain(null);
            SetUpWater();
            SetUpLocalAvatar(w);
            TerrainWelcomed(w);
            if (w.Avatar != null) people[w.Avatar.Id] = w.Avatar;

            scripts.Welcomed(w);
            seats.Welcomed();
            buildGlue.Welcomed(w);
            hud.Welcomed(w);
            Worn.Set(w.AvatarId, w.Avatar?.Worn);
            inventory?.Welcomed(w);
            Debug.Log($"[Session] welcomed to '{w.World?.Name}' as avatar {w.AvatarId} ({w.Role}){(reconnect ? " after reconnecting" : "")}");
        }

        void SetUpLocalAvatar(P.Welcome w)
        {
            var info = w.Avatar;
            var limits = ProtoConvert.ToMoveLimits(w.Limits, w.World);
            var pose = info?.Transform != null
                ? ProtoConvert.ToPose(info.Transform)
                : new AvatarPose(ProtoConvert.ToVector3(w.World?.SpawnPoint), 0f);
            var look = ProtoConvert.ToLook(info?.Appearance, w.UserId);
            string name = info?.Name ?? "";

            if (LocalAvatar == null)
            {
                LocalAvatar = LocalAvatar.Create(name, look, limits, pose);
                LocalAvatar.transform.SetParent(avatarsRoot, true);
                ILocalAvatarInput inner = demo != null ? demo.Input
                    : demoScript != null && options.Input == null ? demoScript.AvatarInput
                    : demoSit != null && options.Input == null ? demoSit.AvatarInput
                    : demoPond != null && options.Input == null ? demoPond.AvatarInput
                    : options.Input;
                if (inner == null) inner = ownedKeyboard = new KeyboardAvatarInput();
                // Build chords (Ctrl+D, Ctrl+Z) must not also strafe or descend.
                inner = touchscreen.WrapInput(inner);
                LocalAvatar.InputSource = new ChordMaskedInput(inner, () => Build != null && Build.IsChordModifierHeld);
                LocalAvatar.Teleported += _ => sender.Reset();
                LocalAvatar.StandRequested += seats.OnStandRequested;
            }
            else
            {
                LocalAvatar.SetLimits(limits);
                LocalAvatar.SetLook(look);
                LocalAvatar.SetName(name);
                LocalAvatar.Teleport(pose);
            }
            LocalAvatar.Id = w.AvatarId;
            sender.Reset();

            if (camera != null)
            {
                if (Orbit == null)
                {
                    Orbit = OrbitCamera.Create(camera);
                    Orbit.ViewApplied += hud.OnViewApplied;
                }
                Orbit.Follow(LocalAvatar);
                // The demo walk steers in world space; its camera looks back at the spawn point (below).
                if (demo != null) LocalAvatar.ViewYaw = () => 0f;
                NameTag.ViewCamera = camera;
                if (ui != null) Orbit.IsPointerOverUI = () => ui.IsPointerOverUI;
                touchscreen.SetUp();
            }
        }

        /// <summary>
        /// Where avatars swim (every avatar, from its position: bots report "walk"). On flat ground: in the sea of a
        /// "water" ground, and in water objects (SPEC 18) at their surface, where the ground is land unless it is the
        /// sea. Over terrain (SPEC 23.2): water objects with the terrain as land, and the sea's surface at y = 0 where
        /// the terrain lies deep enough under it.
        /// </summary>
        void SetUpWater()
        {
            var terrain = Environment.Terrain;
            bool sea = Environment.Current.Ground == OpenWater.WaterGround;
            if (terrain == null)
            {
                waterTest = OpenWater.For(Environment.Current.Ground, Objects);
                waterSurface = OpenWater.SurfaceFor(Objects, waterTest == null ? Environment.Ground : null);
            }
            else
            {
                waterTest = null;
                waterSurface = OpenWater.SurfaceOverTerrain(Objects, terrain, sea, Environment.IsGround);
            }
            AvatarWater.Test = waterTest;
            AvatarWater.Surface = waterSurface;
        }

        /// <summary>Fetch required terrain first and hold the avatar until its surface is ready.</summary>
        void TerrainWelcomed(P.Welcome w)
        {
            string name = w.World?.Terrain ?? "";
            int welcome = WelcomeCount;
            TerrainPending = name.Length > 0;
            if (LocalAvatar != null) LocalAvatar.WaitingForGround = TerrainPending;
            if (!TerrainPending) return;
            float size = Environment.Current.GroundSize;
            assets.Queue(name, true,
                payload =>
                {
                    if (welcome != WelcomeCount) return;
                    if (!TerrainMap.TryDecode(payload.Bytes, size, out var map, out string error))
                    {
                        TerrainFailed(name, error);
                        return;
                    }
                    Environment.SetTerrain(map);
                    SetUpWater();
                    TerrainPending = false;
                    if (LocalAvatar != null) LocalAvatar.WaitingForGround = false;
                    if (SnapshotComplete) Ready?.Invoke();
                },
                failure => TerrainFailed(name, failure.Message));
        }

        /// <summary>The world's terrain is on its way: the local avatar waits for it.</summary>
        public bool TerrainPending { get; private set; }

        void TerrainFailed(string name, string reason)
        {
            string message = $"Terrain {name} could not be loaded: {reason} Try joining again.";
            Debug.LogWarning("[Session] " + message);
            // Keep WaitingForGround set. The app ends the session and offers the connect screen.
            assets.Reset(clearDecoded: false, newConnection: true);
            OnDisconnected(message, false);
        }

        void OnSnapshot(P.Snapshot chunk, uint _)
        {
            foreach (var a in chunk.Avatars) OnAvatarJoined(a, announce: false);
            foreach (var o in chunk.Objects) assets.Upsert(ProtoConvert.ToPrim(o), smooth: false);
        }

        void OnSnapshotComplete()
        {
            SnapshotComplete = true;
            RefreshPeople();
            if (!TerrainPending) Ready?.Invoke();
        }

        // ---------------------------------------------------------------- avatars

        void OnAvatarJoined(P.AvatarInfo a, bool announce = true)
        {
            if (a == null) return;
            people[a.Id] = a;
            if (a.Id == OwnAvatarId) return;
            if (!remotes.TryGetValue(a.Id, out var remote) || remote == null)
            {
                remote = RemoteAvatar.Create(a.Id, a.Name ?? "", ProtoConvert.ToLook(a.Appearance, a.UserId),
                    ProtoConvert.IsAgent(a.Kind), avatarsRoot);
                remote.ServerTime = () => conn.EstimatedServerTimeMs / 1000.0;
                remotes[a.Id] = remote;
            }
            remote.SnapTo(ProtoConvert.ToPose(a.Transform));
            Worn.Set(a.Id, a.Worn);
            if (announce)
            {
                AddSystem($"{a.Name} joined{(ProtoConvert.IsAgent(a.Kind) ? " (AI agent)" : "")}.");
                RefreshPeople();
            }
        }

        void OnAvatarLeft(ulong id)
        {
            people.TryGetValue(id, out var info);
            people.Remove(id);
            Worn.Forget(id);
            if (remotes.TryGetValue(id, out var remote))
            {
                remotes.Remove(id);
                if (remote != null) UnityEngine.Object.Destroy(remote.gameObject);
            }
            if (info != null) AddSystem($"{info.Name} left.");
            RefreshPeople();
        }

        void OnAvatarStates(P.AvatarStates batch)
        {
            double t = batch.ServerTimeMs / 1000.0;
            foreach (var e in batch.States)
            {
                if (e.AvatarId == OwnAvatarId)
                {
                    // Server-driven only: seating us (and moving us with the seat), standing us up, a MoveTo.
                    seats.OwnStateFromServer(e.Transform);
                    continue;
                }
                if (remotes.TryGetValue(e.AvatarId, out var remote) && remote != null && e.Transform != null)
                {
                    var pose = ProtoConvert.ToPose(e.Transform);
                    remote.PushState(t, pose);
                    if (people.TryGetValue(e.AvatarId, out var info)) info.Transform = e.Transform;
                }
            }
        }

        void OnCorrection(P.AvatarCorrection c)
        {
            CorrectionCount++;
            LastCorrectionReason = c.Reason ?? "";
            if (LocalAvatar != null && c.Transform != null)
            {
                LocalAvatar.Teleport(ProtoConvert.ToPose(c.Transform));
                if (Orbit != null) Orbit.SnapToTarget();
            }
            Debug.Log($"[Session] position corrected by the server: {c.Reason}; now {Time.unscaledTimeAsDouble:0.000}, " +
                      $"server kept {ProtoConvert.ToPose(c.Transform)}; recent reports: {string.Join(" | ", recentSent)}");
            Toast($"The server moved you back ({(string.IsNullOrEmpty(c.Reason) ? "correction" : c.Reason)}).", ToastKind.Warning);
        }

        void OnAvatarUpdated(P.AvatarInfo a)
        {
            if (a == null) return;
            people.TryGetValue(a.Id, out var old);
            people[a.Id] = a;
            if (a.Id == OwnAvatarId)
            {
                if (LocalAvatar != null)
                {
                    LocalAvatar.SetName(a.Name ?? "");
                    LocalAvatar.SetLook(ProtoConvert.ToLook(a.Appearance, a.UserId));
                }
                if (a.Role != Role)
                {
                    Role = a.Role;
                    Toast($"Your role is now {ProtoConvert.ToUI(a.Role).ToString().ToLowerInvariant()}.", ToastKind.Info);
                    RoleChanged();
                }
            }
            else if (remotes.TryGetValue(a.Id, out var remote) && remote != null)
            {
                remote.SetName(a.Name ?? "");
                remote.SetLook(ProtoConvert.ToLook(a.Appearance, a.UserId));
                remote.SetAgent(ProtoConvert.IsAgent(a.Kind));
            }
            seats.FromInfo(a);
            if (old != null && old.Name != a.Name) AddSystem($"{old.Name} is now called {a.Name}.");
            RefreshPeople();
        }

        // ---------------------------------------------------------------- objects

        void OnObjectCreated(P.ObjectCreated m, uint replyTo)
        {
            if (m.Object == null) return;
            assets.Upsert(ProtoConvert.ToPrim(m.Object), smooth: false);
            buildGlue.ObjectCreated(m, replyTo);
        }

        void OnObjectUpdated(P.ObjectUpdated m, uint replyTo)
        {
            if (m.Object == null) return;
            // Smooth edits made by others; our own land where we put them.
            var updated = ProtoConvert.ToPrim(m.Object);
            assets.Upsert(updated, smooth: m.ByAvatarId != OwnAvatarId);
            buildGlue.ObjectChanged(m.Object.Id);
            seats.ObjectChanged(m.Object.Id);
        }

        void OnObjectDeleted(P.ObjectDeleted m, uint replyTo)
        {
            Objects.Remove(m.Id);
            seats.ObjectChanged(m.Id);
        }

        // ---------------------------------------------------------------- per frame

        /// <summary>Pumps the connection, gates input and advances smoothing. Once per frame, before the avatars move.</summary>
        public void Tick(float dt)
        {
            if (disposed) return;
            conn.Pump();
            if (disposed || ended) return;
            if (conn.State == Net.ConnectionState.Connected) assets.Tick();
            if (disposed || ended) return;

            if (LocalAvatar != null)
            {
                bool blocked = ui != null && (ui.IsTextInputFocused || ui.IsModalOpen);
                LocalAvatar.InputEnabled = !blocked;
                if (Orbit != null) Orbit.InputEnabled = !blocked;
                if (ui != null) ui.ViewCube.Interactive = !blocked;
                demo?.Tick(dt, LocalAvatar.IsFlying);
                if (demo != null && Orbit != null)
                {
                    // Keep the spawn area (where others build) in view behind the walking avatar.
                    var toCentre = ProtoConvert.ToVector3(Welcome?.World?.SpawnPoint) - LocalAvatar.transform.position;
                    if (new Vector2(toCentre.x, toCentre.z).sqrMagnitude > 4f)
                        Orbit.Yaw = Mathf.LerpAngle(Orbit.Yaw, AvatarMotion.YawOf(toCentre), 1f - Mathf.Exp(-2f * dt));
                }

            }
            Objects.Tick(dt);
            buildGlue.Tick();
            touchscreen.TickBuild();
            demoBuild?.Tick(dt);
            scripts.Tick();
            seats.Tick();
            demoScript?.Tick(dt);
            demoSit?.Tick(dt);
            demoPond?.Tick(dt);
            demoInventory?.Tick(dt);
            hud.Tick(dt);
            touchscreen.Tick();
            inventory?.Tick();
        }

        /// <summary>
        /// Reports the own avatar. Call after the avatars have moved this frame (LateUpdate): a report
        /// must carry the movement of the same frame in which it is sent, or the server, which times
        /// reports by their arrival, sees uneven frames as bursts of speed.
        /// </summary>
        public void LateTick()
        {
            if (disposed || LocalAvatar == null) return;
            if (conn.State == Net.ConnectionState.Connected && Welcome != null &&
                sender.ShouldSend(LocalAvatar.CurrentPose, Time.unscaledTimeAsDouble))
            {
                if (conn.SendAvatarState(ProtoConvert.ToProto(LocalAvatar.CurrentPose)) != 0)
                {
                    StatesSent++;
                    var p = LocalAvatar.CurrentPose.Position;
                    recentSent.Enqueue($"{Time.unscaledTimeAsDouble:0.000} ({p.x:0.00},{p.y:0.00},{p.z:0.00}) {LocalAvatar.CurrentPose.Mode}");
                    while (recentSent.Count > 6) recentSent.Dequeue();
                }
            }
        }

        void OnDisconnected(string reason, bool kicked)
        {
            if (ended) return;
            ended = true;
            Debug.Log($"[Session] ended: {reason} (kicked: {kicked})");
            Ended?.Invoke(reason, kicked);
        }

        /// <summary>Closes the connection and destroys everything this session created.</summary>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            subs.UnsubscribeAll();
            assets.Dispose();
            conn.Dispose();
            seats.Dispose();
            scripts.Dispose();
            buildGlue.Dispose();
            upload.Dispose();
            hud.Dispose();
            touchscreen.Dispose();
            Worn.Clear();
            inventory?.Dispose();
            Objects.Clear();
            // The images and meshes are this world's assets: another world may use the same names for others.
            // Replies still on their way are dropped (Request checks `disposed`), so nothing refills the caches.
            TextureAssets.Clear();
            MeshAssets.Clear();
            Environment.Clear();
            if (waterTest != null && AvatarWater.Test == waterTest) AvatarWater.Test = null;
            waterTest = null;
            if (waterSurface != null && AvatarWater.Surface == waterSurface) AvatarWater.Surface = null;
            waterSurface = null;
            if (Orbit != null)
            {
                Orbit.ViewApplied -= hud.OnViewApplied;
                Orbit.EndZoom();
                Orbit.Follow(null);
                UnityEngine.Object.Destroy(Orbit);
                Orbit = null;
            }
            if (root != null) UnityEngine.Object.Destroy(root);
            root = null;
            LocalAvatar = null;
            ownedKeyboard?.Dispose();
            ownedKeyboard = null;
            remotes.Clear();
            people.Clear();
        }
    }
}
