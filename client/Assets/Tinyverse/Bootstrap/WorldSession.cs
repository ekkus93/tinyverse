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
    }

    /// <summary>
    /// The in-world wiring of one connection: builds the world on every Welcome, keeps avatars and
    /// objects in step with the server, reports the own avatar, and links chat, people, status and
    /// toasts to the UI. Main thread only; call <see cref="Tick"/> once per frame.
    /// The HUD half lives in <c>WorldSession.Hud.cs</c>.
    /// </summary>
    public sealed partial class WorldSession : IDisposable
    {
        readonly TinyverseConnection conn;
        readonly UIRoot ui;
        readonly Camera camera;
        readonly SessionOptions options;
        readonly AvatarStateSender sender = new AvatarStateSender();
        readonly List<Action> unsubscribe = new List<Action>();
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
            TextureAssets.Loaded += onImageLoaded;
            MeshAssets.Loaded += onMeshLoaded;

            Subscribe();
            if (ui != null) WireUI();
            else WireBuild();
            WireScripts();
            WireSeats();
            WireInventory();
        }

        /// <summary>The <c>--demo-script</c> sequence, or null.</summary>
        public DemoScript DemoScript => demoScript;

        /// <summary>The <c>--demo-sit</c> sequence, or null.</summary>
        public DemoSit DemoSit => demoSit;

        /// <summary>The <c>--demo-pond</c> sequence, or null.</summary>
        public DemoPond DemoPond => demoPond;

        // ---------------------------------------------------------------- events

        void On<T>(Action<T> add, Action<T> remove, T handler)
        {
            add(handler);
            unsubscribe.Add(() => remove(handler));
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
            On<Action<P.ChatMessage, uint>>(h => conn.ChatMessage += h, h => conn.ChatMessage -= h, (m, _) => OnChat(m.Entry));
            On<Action<P.ChatHistory, uint>>(h => conn.ChatHistory += h, h => conn.ChatHistory -= h, (m, _) => OnChatHistory(m));
            On<Action<P.Error, uint>>(h => conn.Error += h, h => conn.Error -= h, OnError);
            On<Action<Net.ConnectionState>>(h => conn.StateChanged += h, h => conn.StateChanged -= h, OnStateChanged);
            On<Action<int, TimeSpan>>(h => conn.ReconnectScheduled += h, h => conn.ReconnectScheduled -= h, OnReconnectScheduled);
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

            ScriptsWelcomed(w);
            SeatsWelcomed();
            HudWelcomed(w, reconnect);
            InventoryWelcomed(w);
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
                LocalAvatar.InputSource = new ChordMaskedInput(inner, () => build != null && build.IsChordModifierHeld);
                LocalAvatar.Teleported += _ => sender.Reset();
                LocalAvatar.StandRequested += OnStandRequested;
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
                    Orbit.ViewApplied += OnViewApplied;
                }
                Orbit.Follow(LocalAvatar);
                // The demo walk steers in world space; its camera looks back at the spawn point (below).
                if (demo != null) LocalAvatar.ViewYaw = () => 0f;
                NameTag.ViewCamera = camera;
                if (ui != null) Orbit.IsPointerOverUI = () => ui.IsPointerOverUI;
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

        /// <summary>
        /// Fetches the world's terrain (SPEC 23), if it has one, and holds the local avatar where the server put it
        /// until the terrain is built, so it does not fall through ground that is not there yet. Without terrain, or if
        /// it cannot be had, the ground stays flat.
        /// </summary>
        void TerrainWelcomed(P.Welcome w)
        {
            string name = w.World?.Terrain ?? "";
            int welcome = WelcomeCount;
            TerrainPending = name.Length > 0;
            if (LocalAvatar != null) LocalAvatar.WaitingForGround = TerrainPending;
            if (!TerrainPending) return;
            float size = Environment.Current.GroundSize;
            void Done(TerrainMap map)
            {
                if (welcome != WelcomeCount) return; // a later Welcome started over
                if (map != null) Environment.SetTerrain(map);
                SetUpWater();
                TerrainPending = false;
                if (LocalAvatar != null) LocalAvatar.WaitingForGround = false;
            }
            Request(new P.ClientMessage { AssetGet = new P.AssetGet { Name = name } },
                reply =>
                {
                    byte[] data = reply.AssetData?.Data.ToByteArray();
                    if (TerrainMap.TryDecode(data, size, out var map, out string error))
                    {
                        Debug.Log($"[Session] terrain {name}: {map.Samples} by {map.Samples} over {map.Size} m");
                        Done(map);
                    }
                    else
                    {
                        Debug.LogWarning($"[Session] terrain {name} could not be read ({error}); the ground stays flat");
                        Done(null);
                    }
                },
                e =>
                {
                    Debug.LogWarning($"[Session] terrain {name} not fetched: {e}; the ground stays flat");
                    Done(null);
                });
        }

        /// <summary>The world's terrain is on its way: the local avatar waits for it.</summary>
        public bool TerrainPending { get; private set; }

        /// <summary>Puts an object into the registry, asking for its image if it names one not yet loaded (SPEC 21).</summary>
        void UpsertObject(PrimData d)
        {
            Objects.Upsert(d);
            RequestImage(d.Texture);
            RequestMesh(d.Mesh);
        }

        /// <summary>Asks the server for an asset's image, once; the object is drawn again when it arrives.</summary>
        void RequestMesh(string name)
        {
            if (!MeshAssets.NeedsRequest(name)) return;
            Request(new P.ClientMessage { AssetGet = new P.AssetGet { Name = name } },
                reply =>
                {
                    if (reply.AssetData == null || !MeshAssets.Put(name, reply.AssetData.Data.ToByteArray()))
                    {
                        Debug.LogWarning($"[Session] mesh {name} could not be read");
                        MeshAssets.Failed(name);
                    }
                },
                e =>
                {
                    Debug.LogWarning($"[Session] mesh {name} not fetched: {e}");
                    MeshAssets.Failed(name);
                });
        }

        void RequestImage(string name)
        {
            if (!TextureAssets.NeedsRequest(name)) return;
            Request(new P.ClientMessage { AssetGet = new P.AssetGet { Name = name } },
                reply =>
                {
                    if (reply.AssetData == null || !TextureAssets.Put(name, reply.AssetData.Data.ToByteArray()))
                    {
                        Debug.LogWarning($"[Session] image {name} could not be read");
                        TextureAssets.Failed(name);
                    }
                },
                e =>
                {
                    Debug.LogWarning($"[Session] image {name} not fetched: {e}");
                    TextureAssets.Failed(name);
                });
        }

        void OnSnapshot(P.Snapshot chunk, uint _)
        {
            foreach (var a in chunk.Avatars) OnAvatarJoined(a, announce: false);
            foreach (var o in chunk.Objects) UpsertObject(ProtoConvert.ToPrim(o));
        }

        void OnSnapshotComplete()
        {
            SnapshotComplete = true;
            RefreshPeople();
            Ready?.Invoke();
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
            WornJoined(a);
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
                    OwnStateFromServer(e.Transform);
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
            SeatFromInfo(a);
            if (old != null && old.Name != a.Name) AddSystem($"{old.Name} is now called {a.Name}.");
            RefreshPeople();
        }

        // ---------------------------------------------------------------- objects

        void OnObjectCreated(P.ObjectCreated m, uint replyTo)
        {
            if (m.Object == null) return;
            UpsertObject(ProtoConvert.ToPrim(m.Object));
            BuildObjectCreated(m, replyTo);
        }

        void OnObjectUpdated(P.ObjectUpdated m, uint replyTo)
        {
            if (m.Object == null) return;
            // Smooth edits made by others; our own land where we put them.
            var updated = ProtoConvert.ToPrim(m.Object);
            Objects.Upsert(updated, smooth: m.ByAvatarId != OwnAvatarId);
            RequestImage(updated.Texture);
            RequestMesh(updated.Mesh);
            BuildObjectChanged(m.Object.Id);
            SeatObjectChanged(m.Object.Id);
        }

        void OnObjectDeleted(P.ObjectDeleted m, uint replyTo)
        {
            Objects.Remove(m.Id);
            BuildObjectRemoved(m.Id);
            SeatObjectChanged(m.Id);
        }

        // ---------------------------------------------------------------- per frame

        /// <summary>Pumps the connection, gates input and advances smoothing. Once per frame, before the avatars move.</summary>
        public void Tick(float dt)
        {
            if (disposed) return;
            conn.Pump();
            if (disposed) return;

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
            BuildTick(dt);
            ScriptsTick();
            SeatsTick();
            demoScript?.Tick(dt);
            demoSit?.Tick(dt);
            demoPond?.Tick(dt);
            demoInventory?.Tick(dt);
            HudTick(dt);
            InventoryTick();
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
        /// <summary>An image arrived: the objects that show it are drawn again (SPEC 21).</summary>
        void onImageLoaded(string name) => Objects?.RefreshTexture(name);

        /// <summary>A mesh arrived: the objects that use it are drawn with it (SPEC 22).</summary>
        void onMeshLoaded(string name) => Objects?.RefreshMesh(name);

        public void Dispose()
        {
            TextureAssets.Loaded -= onImageLoaded;
            MeshAssets.Loaded -= onMeshLoaded;
            if (disposed) return;
            disposed = true;
            foreach (var u in unsubscribe)
            {
                try { u(); } catch (Exception e) { Debug.LogException(e); }
            }
            unsubscribe.Clear();
            conn.Dispose();
            SeatsDispose();
            ScriptsDispose();
            BuildDispose();
            HudDispose();
            InventoryDispose();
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
                Orbit.ViewApplied -= OnViewApplied;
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
