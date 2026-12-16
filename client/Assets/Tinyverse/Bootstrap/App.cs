using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tinyverse.Host;
using Tinyverse.Net;
using Tinyverse.UI;
using UnityEngine;
using UnityEngine.Rendering;
using P = Tinyverse.Proto;
using UIHostState = Tinyverse.UI.HostState;
using UIHostSettings = Tinyverse.UI.HostSettings;

namespace Tinyverse.Bootstrap
{
    /// <summary>The application's top-level states.</summary>
    public enum AppState
    {
        /// <summary>Connect or Host screen, idle.</summary>
        FrontEnd,
        /// <summary>Joining a world.</summary>
        Connecting,
        InWorld,
        /// <summary>Starting the bundled server (before joining it).</summary>
        Hosting,
    }

    /// <summary>
    /// The application: front end, connecting, in world and hosting. Owns the camera, the UI, the
    /// stores, the hosting controller and the current <see cref="WorldSession"/>. Main thread only.
    /// </summary>
    public sealed class App : IDisposable, IAppLifecycleHost
    {
        readonly CommandLine args;
        readonly string profile;
        readonly SettingsStore settingsStore;
        readonly FileTokenStore tokens;
        readonly HostingController hosting = new HostingController();
        readonly NetworkGate network;
        bool shownWaitingForNetwork;

        CancellationTokenSource connectCts;
        Tinyverse.Avatars.OrbitCamera appliedOrbit;
        bool hostedSession;
        bool shutDown;
        string pendingJoinLink;
        (string address, string name, string password)? rejoin;
        Action<Net.ConnectionState> sessionStateHandler;
        (string address, string name, string password) lastJoin;

        public AppState State { get; private set; } = AppState.FrontEnd;
        public UIRoot UI { get; }
        public Camera Camera { get; }
        public WorldSession Session { get; private set; }
        public HostingController Hosting => hosting;
        /// <summary>The networks the Wi-Fi rule looks at. Replaceable, for tests.</summary>
        public INetworkSource Network { get => network.Source; set => network.Source = value ?? UnrestrictedNetwork.Instance; }
        /// <summary>Which hosts count as this device (default: loopback addresses). Replaceable, for tests.</summary>
        public Func<string, bool> LoopbackCheck { get => network.IsLoopback; set => network.IsLoopback = value ?? NetworkRules.IsLoopbackHost; }
        /// <summary>True while a connect or reconnect waits for an allowed network.</summary>
        public bool WaitingForNetwork => network.Waiting;
        public AppearanceController Appearance { get; }
        /// <summary>Pause and resume (the Bootstrap object forwards Unity's callbacks to it).</summary>
        public AppLifecycle Lifecycle { get; }
        public CommandLine Args => args;
        public string ProfileDirectory => profile;

        /// <summary>Raised whenever <see cref="State"/> changes.</summary>
        public event Action<AppState> StateChanged;

        public App(CommandLine commandLine, Transform parent = null)
        {
            args = commandLine ?? new CommandLine();
            profile = string.IsNullOrEmpty(args.ProfileDirectory) ? Application.persistentDataPath : System.IO.Path.GetFullPath(args.ProfileDirectory);
            System.IO.Directory.CreateDirectory(profile);
            settingsStore = new SettingsStore(profile);
            settingsStore.Load();
            tokens = new FileTokenStore(profile);
            // The setting is read at each connect and reconnect, so changing it while connected applies to the next
            // one (SPEC_ANDROID_WIFI 4); it does not drop the connection that is up.
            network = new NetworkGate(NetworkSources.Create(), () => settingsStore.Current.client.AllowMobileData);
            foreach (var e in args.Errors) Debug.LogWarning("[App] " + e);
            Debug.Log($"[App] profile {profile}");

            Camera = CreateCamera(parent);
            UI = UIRoot.Create(parent);
            new PhoneUiGlue(UI, args);
            WireFrontEnd();
            WireHosting();
            Appearance = new AppearanceController(UI, settingsStore, () => Session);
            ApplySettings(settingsStore.Current.client);
            Lifecycle = new AppLifecycle(this);
            StateChanged += Lifecycle.OnStateChanged;
            ShowConnectScreen(null);
            Lifecycle.OnStateChanged(State);
        }

        static Camera CreateCamera(Transform parent)
        {
            var go = new GameObject("Main Camera") { tag = "MainCamera" };
            if (parent != null) go.transform.SetParent(parent, false);
            var cam = go.AddComponent<Camera>();
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 1500f;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.transform.SetPositionAndRotation(new Vector3(0f, 1.7f, -6f), Quaternion.Euler(-8f, 0f, 0f));
            go.AddComponent<AudioListener>();
            return cam;
        }

        void SetState(AppState s)
        {
            if (State == s) return;
            State = s;
            Debug.Log($"[App] state {s}");
            StateChanged?.Invoke(s);
        }

        // ---------------------------------------------------------------- front end

        void WireFrontEnd()
        {
            UI.Connect.SetVersionText("Tinyverse " + Application.version);
            UI.Connect.ConnectRequested += r => Connect(r.Address, r.DisplayName, r.Password);
            UI.Connect.CancelRequested += CancelConnect;
            UI.Connect.HostRequested += ShowHostScreen;
            UI.Connect.SetHostAvailable(ClientPlatform.CanHost(ClientPlatform.Current));
            UI.Connect.RecentWorldRemoved += w => tokens.Remove(w.Address);
            UI.Menu.ResumeRequested += () => UI.CloseMenu();
            UI.Menu.DisconnectRequested += RequestDisconnect;
            UI.Menu.QuitRequested += Quit;
            UI.Settings.SetQualityLevels(QualitySettings.names);
            UI.Settings.ShowDesktopOnlySettings(!ClientPlatform.IsMobile(ClientPlatform.Current));
            UI.Settings.ShowNetworkSettings(ClientPlatform.Current == RuntimePlatform.Android);
            UI.Settings.SetSettings(settingsStore.Current.client);
            UI.Settings.SettingsChanged += s =>
            {
                ApplySettings(s);
                settingsStore.Current.client = s;
                settingsStore.Save();
            };
        }

        /// <summary>Offers an Android world link on Connect without changing an active connection.</summary>
        public void OpenJoinLink(string address)
        {
            if (shutDown || string.IsNullOrEmpty(address) || address.Length > ConnectScreen.MaxAddressLength ||
                !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "ws" && uri.Scheme != "wss") || uri.AbsolutePath != WorldAddress.DefaultPath ||
                !WorldAddress.TryNormalize(address, out _, out _)) return;

            // Keep the original link because normalization removes the invite from the returned URL.
            pendingJoinLink = address;
            if (State == AppState.FrontEnd) ShowConnectScreen(null);
            else UI.Toasts.Info("The world link will be ready on the Connect screen.");
        }

        /// <summary>Shows the Connect screen with recent worlds and either a pending link or the last address.</summary>
        public void ShowConnectScreen(string error)
        {
            var recent = tokens.GetRecentWorlds();
            UI.Connect.SetRecentWorlds(recent.Select(w => new RecentWorld(settingsStore.Current.WorldName(w.Url), w.Url, w.LastConnected.LocalDateTime)).ToList());
            var stored = settingsStore.Current;
            string address = !string.IsNullOrEmpty(stored.lastAddress) ? stored.lastAddress : recent.FirstOrDefault()?.Url ?? "";
            string name = !string.IsNullOrEmpty(stored.lastName) ? stored.lastName : recent.FirstOrDefault()?.DisplayName ?? "";
            if (pendingJoinLink != null)
            {
                UI.Connect.SetAddress(pendingJoinLink);
                UI.Connect.SetPassword("");
                UI.Connect.ClearError();
                pendingJoinLink = null;
            }
            else if (string.IsNullOrEmpty(UI.Connect.Address)) UI.Connect.SetAddress(address);
            if (string.IsNullOrEmpty(UI.Connect.DisplayName)) UI.Connect.SetDisplayName(name);
            UI.Connect.SetBusy(false);
            if (error != null) UI.Connect.ShowError(error);
            UI.ShowScreen(UIScreen.Connect);
            ResetCamera();
            SetState(AppState.FrontEnd);
        }

        public void ShowHostScreen()
        {
            if (!ClientPlatform.CanHost(ClientPlatform.Current)) return;
            if (!hosting.IsActive)
            {
                UI.Host.SetDefaults(HostingController.Defaults(profile, LastName()));
                UI.Host.SetExistingWorld(WorldDirectories.IsWorld(UI.Host.Settings.WorldFolder));
                UI.Host.SetState(UIHostState.Stopped, null);
            }
            UI.ShowScreen(UIScreen.Host);
            LoadTemplates();
        }

        System.Threading.Tasks.Task templatesLoading;

        /// <summary>The template list being fetched for the Host screen, or null (tests wait on it).</summary>
        public System.Threading.Tasks.Task TemplatesLoading => templatesLoading;

        /// <summary>Asks the bundled server for its templates once, for the Host screen's choice.</summary>
        void LoadTemplates()
        {
            if (templatesLoading != null) return;
            templatesLoading = LoadTemplatesAsync();
        }

        async System.Threading.Tasks.Task LoadTemplatesAsync()
        {
            try
            {
                var list = await hosting.ListTemplatesAsync();
                if (shutDown) return;
                UI.Host.SetTemplates(HostingController.ToChoices(list));
                Debug.Log("[App] world templates: " + string.Join(", ", list.Select(t => t.Name)));
            }
            catch (Exception e)
            {
                // Without the list a new world is simply the server's default; let a later visit try again.
                templatesLoading = null;
                Debug.LogWarning("[App] could not list world templates: " + e.Message);
                if (!shutDown) UI.Host.AppendLog("[host] Could not list world templates: " + e.Message);
            }
        }

        string LastName()
        {
            var n = settingsStore.Current.lastName;
            return !string.IsNullOrEmpty(n) ? n : tokens.GetRecentWorlds().FirstOrDefault()?.DisplayName ?? "";
        }

        void ResetCamera()
        {
            Camera.transform.SetPositionAndRotation(new Vector3(0f, 1.7f, -6f), Quaternion.Euler(-8f, 0f, 0f));
        }

        // ---------------------------------------------------------------- connecting

        /// <summary>
        /// Joins a world. <paramref name="token"/> overrides the stored session token (the owner token when hosting).
        /// A <c>wss://</c> address may pin the certificate (<c>#sha256=…</c>); otherwise a fingerprint remembered for
        /// its host and port is pinned. An unknown certificate asks the player whether to trust it; a changed one is
        /// refused, with the choice to forget the old fingerprint.
        /// </summary>
        public async void Connect(string address, string displayName, string password, string token = null, bool hosted = false)
        {
            if (State == AppState.Connecting || State == AppState.InWorld) return;
            if (!WorldAddress.TryNormalize(address, out var normalized, out var invite, out var error))
            {
                ConnectFailed(error, hosted);
                return;
            }
            // An invite is used once and kept nowhere: not in settings, recent worlds, logs or the remembered address.
            string shownAddress = invite != null ? normalized : address;
            // The world is known by its address without the pin: tokens, names and recent worlds.
            string url = CertificatePin.Strip(normalized);
            string givenPin = CertificatePin.PinOf(normalized);
            var stored = settingsStore.Current;
            stored.lastName = displayName ?? "";
            if (!hosted) stored.lastAddress = shownAddress ?? "";
            settingsStore.Save();
            string pin = givenPin ?? (url.StartsWith("wss://", StringComparison.Ordinal) ? stored.PinFor(url) : null);
            string connectUrl = pin != null ? CertificatePin.WithPin(url, pin) : url;

            if (token == null && IsHostedUrl(url)) token = hosting.Current.OwnerToken;
            hosted |= IsHostedUrl(url);
            string storedToken = token ?? tokens.Get(url)?.SessionToken ?? "";
            var plan = JoinCredentials.Plan(token, storedToken, invite);

            // The Wi-Fi rule (SPEC_ANDROID_WIFI 2): bind to Wi-Fi, clear the binding, or refuse before trying at all.
            string host = NetworkRules.HostOf(url);
            if (network.Apply(host) == NetworkAction.Refuse)
            {
                ConnectFailed(NetworkRules.NotOnWifiMessage, hosted);
                return;
            }

            SetState(AppState.Connecting);
            if (hosted) UI.Host.SetState(UIHostState.Running, "Joining your world…");
            else UI.Connect.SetBusy(true, $"Connecting to {url}…");
            connectCts?.Dispose();
            connectCts = new CancellationTokenSource();
            var ct = connectCts.Token;

            TinyverseConnection conn = null;
            bool sentInvite = false;
            lastTokenRefusal = null;
            try
            {
                for (int i = 0; i < plan.Count && conn == null; i++)
                {
                    string attempt = plan[i];
                    sentInvite = invite != null && attempt == invite;
                    conn = await ConnectOnce(connectUrl, host, displayName, password, attempt, ct);
                    if (conn != null || string.IsNullOrEmpty(attempt) || sentInvite) continue;
                    if (token == null)
                    {
                        // INVALID_TOKEN: forget the stored token; then the invite, or a join as a new user.
                        Debug.Log("[App] stored token refused");
                        tokens.ForgetToken(url);
                    }
                }
                if (conn == null) throw lastTokenRefusal ?? new TinyverseServerException(P.ErrorCode.InvalidToken, "");
            }
            catch (OperationCanceledException)
            {
                if (!shutDown) ConnectFailed(null, hosted);
                return;
            }
            catch (TinyverseCertificateException e)
            {
                if (!shutDown)
                    CertificateRefused(e, url, givenPin != null, hosted,
                        () => Connect(address, displayName, password, token, hosted));
                return;
            }
            catch (TinyverseServerException e)
            {
                ConnectFailed(ErrorText.DescribeConnect(e.Code, e.ServerMessage, !string.IsNullOrEmpty(password), sentInvite), hosted);
                return;
            }
            catch (TimeoutException e)
            {
                ConnectFailed($"No answer from {url}: {e.Message}", hosted);
                return;
            }
            catch (Exception e)
            {
                ConnectFailed($"Could not reach {url}: {Unwrap(e)}", hosted);
                return;
            }
            if (shutDown || ct.IsCancellationRequested)
            {
                conn.Dispose();
                if (!shutDown) ConnectFailed(null, hosted);
                return;
            }
            var w = conn.Welcome;
            tokens.Remember(url, w.SessionToken, displayName, DateTimeOffset.Now);
            settingsStore.Current.SetWorldName(url, w.World?.Name);
            // Joined with a pin (pasted, or accepted earlier): this certificate is the one for this address now.
            if (pin != null) settingsStore.Current.RememberPin(url, pin);
            settingsStore.Save();
            if (!hosted) lastJoin = (shownAddress, displayName, password);
            // The address box held the invite link; what stays is the world's own address.
            if (invite != null && !hosted) UI.Connect.SetAddress(shownAddress);
            StartSession(conn, hosted);
        }

        /// <summary>
        /// A <c>wss://</c> world's certificate was refused. Unknown: ask whether to trust it, and remember it if so.
        /// Changed from the remembered one: refuse, offering to forget the old one. Not the one pinned in the address
        /// the player gave: refuse.
        /// </summary>
        void CertificateRefused(TinyverseCertificateException e, string url, bool pinFromAddress, bool hosted, Action retry)
        {
            Debug.Log($"[App] certificate refused: {e.Message}");
            ConnectFailed(null, hosted);
            // Shown as in the address (lower-case hex after #sha256=), so it can be compared with the Host screen.
            string presented = ShowFingerprint(e.Fingerprint);
            if (e.Problem == CertificateProblem.Untrusted)
            {
                UI.Confirm.Ask("Trust this world?",
                    $"This world's certificate is not known.\n\n{e.HostPort}\nFingerprint (SHA-256):\n{presented}\n\n" +
                    "Trust it only if it matches the end of the address on the host's Host screen (after #sha256=), " +
                    "or what `tinyverse-server tls fingerprint` prints. Trust it?",
                    "Trust",
                    () =>
                    {
                        settingsStore.Current.RememberPin(url, e.Fingerprint);
                        settingsStore.Save();
                        retry();
                    },
                    () => ConnectFailed("Not joined: you did not trust the world's certificate.", hosted));
                return;
            }
            if (pinFromAddress)
            {
                ConnectFailed($"The world's certificate does not match the fingerprint in the address: it is {e.Fingerprint}. " +
                              "Ask the host for the current address.", hosted);
                return;
            }
            UI.Confirm.Ask("Certificate changed",
                $"The certificate of {e.HostPort} has changed since you last joined.\n\n" +
                $"Remembered:\n{ShowFingerprint(e.ExpectedPin)}\nNow:\n{presented}\n\n" +
                "This happens when the host makes a new certificate, but it can also mean that someone is intercepting the connection. " +
                "Forget the remembered certificate only if the host confirms the change.",
                "Forget old certificate",
                () =>
                {
                    settingsStore.Current.ForgetPin(url);
                    settingsStore.Save();
                    retry();
                },
                () => ConnectFailed($"Not joined: the certificate of {e.HostPort} has changed. Its fingerprint is now {e.Fingerprint}.", hosted));
        }

        /// <summary>A fingerprint as hex in two lines of 32 digits, as it appears in a pinned address.</summary>
        public static string ShowFingerprint(string hex)
        {
            if (!CertificatePin.TryParse(hex, out var h)) return hex ?? "";
            return h.Substring(0, 32) + "\n" + h.Substring(32);
        }

        /// <summary>The certificate fingerprint remembered for an address (lower-case hex), or null.</summary>
        public string RememberedPin(string address) =>
            WorldAddress.TryNormalize(address, out var url, out _) ? settingsStore.Current.PinFor(url) : null;

        static string Unwrap(Exception e)
        {
            // Our own connection errors are already worded for the player; below them is library detail.
            while (e.InnerException != null && !(e is TinyverseConnectionException)) e = e.InnerException;
            return e.Message;
        }

        TinyverseServerException lastTokenRefusal;

        /// <summary>One attempt. Returns null when the server refused the token (INVALID_TOKEN).</summary>
        async Task<TinyverseConnection> ConnectOnce(string url, string host, string name, string password, string token, CancellationToken ct)
        {
            // Every attempt, the first and each reconnect, asks the Wi-Fi rule, and waits for an allowed network without
            // using up a reconnect attempt. The connect timeout moves into the transport so that waiting is not timed.
            var settings = new ConnectionSettings();
            var connectTimeout = settings.ConnectTimeout;
            settings.ConnectTimeout = TimeSpan.FromDays(20); // "never": not Timeout.InfiniteTimeSpan (SystemClock.Delay reads it as none), and Task.Delay takes at most 24 days
            settings.TransportFactory = () => new NetworkGatedTransport(new ClientWebSocketTransport(), network, host, connectTimeout);
            var conn = new TinyverseConnection(settings);
            var options = new ConnectOptions
            {
                Url = url,
                DisplayName = name ?? "",
                Password = password ?? "",
                Token = token ?? "",
                Kind = P.ClientKind.Human,
                Appearance = ProtoConvert.ToAppearance(settingsStore.Current.appearance, SettingsStore.ParseBodyColor(settingsStore.Current.bodyColor)),
                ClientName = "tinyverse-unity/" + Application.version,
            };
            try
            {
                await conn.ConnectAsync(options, ct);
                return conn;
            }
            catch (TinyverseServerException e) when (e.Code == P.ErrorCode.InvalidToken && !string.IsNullOrEmpty(token))
            {
                lastTokenRefusal = e;
                conn.Dispose();
                return null;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }

        bool IsHostedUrl(string url)
        {
            var r = hosting.Current;
            if (r == null || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            bool local = u.IsLoopback || r.LanAddresses.Contains(u.Host);
            return local && u.Port == r.Port;
        }

        void ConnectFailed(string error, bool hosted)
        {
            if (hosted && hosting.IsActive)
            {
                UI.Host.SetState(UIHostState.Running, null);
                if (error != null) UI.Host.ShowError("Could not join your world: " + error);
                UI.ShowScreen(UIScreen.Host);
                SetState(AppState.FrontEnd);
                return;
            }
            UI.Connect.SetBusy(false);
            ShowConnectScreen(error);
        }

        void CancelConnect() => connectCts?.Cancel();

        // ---------------------------------------------------------------- in world

        void StartSession(TinyverseConnection conn, bool hosted)
        {
            hostedSession = hosted;
            rejoin = hosted ? null : lastJoin;
            Session = new WorldSession(conn, UI, Camera, new SessionOptions
            {
                DemoWalk = args.DemoWalk,
                DemoSwim = args.DemoSwim,
                DemoBuild = args.DemoBuild,
                DemoScript = args.DemoScript,
                DemoSit = args.DemoSit,
                DemoPond = args.DemoPond,
                DemoInventory = args.DemoInventory,
                Hosted = hosted,
            });
            Session.Ended += OnSessionEnded;
            Lifecycle.OnSessionStarted();
            var started = Session;
            sessionStateHandler = st => Lifecycle.OnConnectionState(started, st);
            conn.StateChanged += sessionStateHandler;
            // The Host screen said "Joining your world…" meanwhile; back to the running status.
            if (hosted && hosting.Current != null) UI.Host.SetState(UIHostState.Running, "Running at " + hosting.Current.LocalUrl);
            UI.Connect.SetBusy(false);
            UI.Connect.ClearError();
            UI.Chat.Clear();
            UI.ShowScreen(UIScreen.Hud);
            SetState(AppState.InWorld);
        }

        void OnSessionEnded(string reason, bool kicked)
        {
            if (kicked) rejoin = null;
            Lifecycle.OnSessionEnded(Session, kicked);
            EndSession();
            ShowConnectScreen(kicked ? $"You were removed from the world: {reason}" : $"Disconnected: {reason}");
        }

        void EndSession()
        {
            if (Session == null) return;
            Session.Ended -= OnSessionEnded;
            if (sessionStateHandler != null && Session.Connection != null) Session.Connection.StateChanged -= sessionStateHandler;
            sessionStateHandler = null;
            Session.Dispose();
            Session = null;
            appliedOrbit = null;
        }

        /// <summary>The menu's Leave: asks whether to keep hosting when this client hosts the world.</summary>
        public void RequestDisconnect()
        {
            if (!hostedSession || !hosting.IsActive)
            {
                Leave();
                return;
            }
            UI.Confirm.Ask("Stop hosting too?",
                "You are hosting this world. Stop the server (the world is saved), keep it running for others and leave, or stay in the world.",
                "Stop hosting",
                () => { Leave(); StopHosting(); },
                onCancel: null,
                cancelText: "Stay",
                alternateText: "Keep running",
                onAlternate: () => Leave());
        }

        /// <summary>Leaves the world for the Connect screen (the hosted server, if any, keeps running).</summary>
        public void Leave()
        {
            rejoin = null;
            EndSession();
            if (hosting.IsActive) UI.Connect.SetAddress(hosting.Current?.LocalJoinUrl ?? UI.Connect.Address);
            ShowConnectScreen(null);
        }

        // ---------------------------------------------------------------- hosting

        void WireHosting()
        {
            UI.Host.StartRequested += s => StartHosting(s);
            UI.Host.StopRequested += () => StopHosting();
            UI.Host.BackRequested += () => ShowConnectScreen(null);
            UI.Host.JoinRequested += () =>
            {
                if (!hosting.IsActive || hosting.Current == null) return;
                var name = UI.Host.Settings.DisplayName;
                Connect(hosting.Current.LocalJoinUrl, string.IsNullOrEmpty(name) ? "Host" : name,
                    UI.Host.Settings.Password, hosted: true);
            };
            UI.Host.AddressCopied += a => UI.Toasts.Info("Copied " + a);
            UI.Host.InviteLinkCopied += () => UI.Toasts.Info("Copied the invite link");
            UI.Host.PublicAddressChanged += a =>
            {
                settingsStore.Current.hostPublicAddress = a ?? "";
                settingsStore.Save();
            };
            UI.Host.InviteRequested += r => CreateInvite(r);
            UI.Host.InviteRevokeRequested += id => RevokeInvite(id);
            UI.Host.InviteListRequested += () => RefreshInvites();
            UI.Host.FolderChanged += folder => UI.Host.SetExistingWorld(WorldDirectories.IsWorld(folder));
            hosting.LogLine += line => UI.Host.AppendLog(line);
            hosting.StateChanged += (s, text) => UI.Host.SetState(s, text);
            hosting.Died += msg =>
            {
                UI.Host.ShowError(msg);
                UI.Toasts.Error("Your world's server stopped: " + msg);
            };
        }

        /// <summary>Starts the bundled server for the Host screen's settings, then joins it as the owner.</summary>
        public async void StartHosting(UIHostSettings s)
        {
            if (hosting.IsActive || State == AppState.Connecting || State == AppState.InWorld) return;
            settingsStore.Current.lastName = s.DisplayName ?? "";
            settingsStore.Save();
            UI.Host.ShowError(null);
            UI.Host.ClearLog();
            UI.Host.SetShareAddress(null);
            UI.ShowScreen(UIScreen.Host);
            SetState(AppState.Hosting);
            HostStartResult result;
            try
            {
                result = await hosting.StartAsync(HostingController.ToHostSettings(s));
            }
            catch (OperationCanceledException)
            {
                if (!shutDown) SetState(AppState.FrontEnd);
                return;
            }
            catch (Exception e)
            {
                if (shutDown) return;
                UI.Host.SetState(UIHostState.Failed, "Could not start hosting.");
                UI.Host.ShowError(e.Message);
                SetState(AppState.FrontEnd);
                return;
            }
            if (shutDown) return;
            UI.Host.SetShareAddress(hosting.ShareAddress);
            UI.Host.SetPublicAddress(settingsStore.Current.hostPublicAddress);
            UI.Host.SetInvitesAvailable(hosting.IsInternetMode);
            if (hosting.IsInternetMode) RefreshInvites();
            if (result.OwnerToken == null) UI.Toasts.Warning("owner.token is missing: you join without owner rights.");
            SetState(AppState.FrontEnd);
            // With TLS the local address carries the certificate's pin: the host never sees a trust prompt.
            Connect(result.LocalJoinUrl, string.IsNullOrEmpty(s.DisplayName) ? "Host" : s.DisplayName, s.Password, result.OwnerToken ?? "", hosted: true);
        }

        /// <summary>Makes an invite for the running world; the link goes to the Host screen only.</summary>
        public async void CreateInvite(UI.InviteRequest r)
        {
            if (!hosting.IsInternetMode) return;
            UI.Host.ShowInviteError(null);
            UI.Host.SetInviteBusy(true);
            try
            {
                var made = await hosting.CreateInviteAsync(r.Note, r.Role, r.Address);
                if (shutDown) return;
                UI.Host.SetInviteLink(made.Link);
            }
            catch (Exception e)
            {
                if (!shutDown) { UI.Host.SetInviteLink(null); UI.Host.ShowInviteError(e.Message); }
            }
            if (shutDown) return;
            UI.Host.SetInviteBusy(false);
            RefreshInvites();
        }

        public async void RevokeInvite(string id)
        {
            if (!hosting.IsInternetMode) return;
            UI.Host.ShowInviteError(null);
            try { await hosting.RevokeInviteAsync(id); }
            catch (Exception e) { if (!shutDown) UI.Host.ShowInviteError(e.Message); }
            if (!shutDown) RefreshInvites();
        }

        public async void RefreshInvites()
        {
            if (!hosting.IsInternetMode) return;
            try
            {
                var rows = await hosting.ListInvitesAsync();
                if (!shutDown && hosting.IsInternetMode) UI.Host.SetInvites(rows);
            }
            catch (Exception e)
            {
                if (!shutDown) UI.Host.ShowInviteError(e.Message);
            }
        }

        /// <summary>Hosts the world in a directory (the <c>--host</c> option).</summary>
        public void HostFromCommandLine(string directory, int? port)
        {
            if (!ClientPlatform.CanHost(ClientPlatform.Current)) return;
            var d = HostingController.Defaults(profile, LastName());
            d.WorldFolder = System.IO.Path.GetFullPath(directory);
            // A new world from a template takes the template's own name: an empty name leaves it to the server.
            d.WorldName = WorldDirectories.ReadName(d.WorldFolder)
                ?? (string.IsNullOrEmpty(args.Template) ? System.IO.Path.GetFileName(d.WorldFolder.TrimEnd('/')) : "");
            if (port.HasValue) d.Port = port.Value;
            if (!string.IsNullOrEmpty(args.Name)) d.DisplayName = args.Name;
            if (string.IsNullOrEmpty(d.DisplayName)) d.DisplayName = "Host";
            if (!string.IsNullOrEmpty(args.Template)) d.Template = args.Template;
            UI.Host.SetDefaults(d);
            StartHosting(d);
        }

        public async void StopHosting()
        {
            if (Session != null && hostedSession) Leave();
            var r = await hosting.StopAsync();
            if (r != null) UI.Toasts.Info(r.Message);
            UI.Host.SetShareAddress(null);
        }

        // ---------------------------------------------------------------- settings

        /// <summary>Applies settings live: camera, quality, window, volume and UI scale.</summary>
        public void ApplySettings(ClientSettings s)
        {
            s = SettingsStore.Sanitise(s);
            Camera.fieldOfView = s.FieldOfView;
            var orbit = Session?.Orbit;
            if (orbit != null)
            {
                orbit.OrbitSensitivity = 0.2f * s.MouseSensitivity;
                orbit.InvertY = s.InvertY;
            }
            appliedOrbit = orbit;
            int q = Mathf.Clamp(s.QualityIndex, 0, Math.Max(0, QualitySettings.names.Length - 1));
            if (QualitySettings.GetQualityLevel() != q) QualitySettings.SetQualityLevel(q, true);
            if (!Application.isBatchMode && !Application.isEditor && ClientPlatform.HasWindow(ClientPlatform.Current))
                ApplyWindowMode(s.Fullscreen);
            AudioListener.volume = s.MasterVolume;
            UI.UIScale = s.UIScale;
            UI.ViewCube.SetVisible(!s.HideViewCube);
            Tinyverse.World.AmbientOcclusion.SetEnabled(s.AmbientOcclusion);
            // Only where the pipeline (after the quality level above) has SSAO to switch; not on Android's Mobile level.
            UI.Settings.ShowAmbientOcclusionSetting(Tinyverse.World.AmbientOcclusion.Available);
        }

        /// <summary>
        /// Full screen at the display's size, or a window that fits the work area. Leaving full screen
        /// keeps the full-screen size, and a window that size puts its bottom off a desktop with a panel;
        /// a window left too big by an earlier run is shrunk too.
        /// </summary>
        static void ApplyWindowMode(bool fullscreen)
        {
            if (fullscreen)
            {
                if (!Screen.fullScreen) Screen.fullScreenMode = FullScreenMode.FullScreenWindow;
                return;
            }
            var area = WindowFit.CurrentArea();
            if (Screen.fullScreen || WindowFit.TooBig(Screen.width, Screen.height, area))
            {
                var fit = WindowFit.Fit(area);
                Screen.SetResolution(fit.x, fit.y, FullScreenMode.Windowed);
            }
        }

        // ---------------------------------------------------------------- pause and resume

        public void SaveSettings() => settingsStore.Save();

        public bool PickingFile => State == AppState.InWorld && Session != null && Session.FilePickerOpen;

        public Net.ConnectionState? ConnectionState => State == AppState.InWorld ? Session?.Connection?.State : null;

        object IAppLifecycleHost.CurrentSession => Session;

        public void ForceReconnect(string reason)
        {
            if (Session?.Connection != null && Session.Connection.ForceReconnect(reason))
                Debug.Log("[App] reconnecting after the background: " + reason);
        }

        /// <summary>Joins the world of the last session again, with the stored token (no prompt unless it must be asked).</summary>
        public bool Rejoin()
        {
            if (rejoin == null || State != AppState.FrontEnd || shutDown) return false;
            var r = rejoin.Value;
            Debug.Log("[App] rejoining " + r.address);
            Connect(r.address, r.name, r.password);
            return true;
        }

        /// <summary>Whether the screen is kept awake (the editor ignores <see cref="Screen.sleepTimeout"/>, so tests read this).</summary>
        public bool KeepScreenOn { get; private set; }

        public void SetKeepScreenOn(bool keepOn)
        {
            KeepScreenOn = keepOn;
            Screen.sleepTimeout = keepOn ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        }

        // ---------------------------------------------------------------- frame and shutdown

        public void Tick(float dt)
        {
            hosting.Tick();
            bool waiting = network.Waiting;
            if (waiting != shownWaitingForNetwork)
            {
                shownWaitingForNetwork = waiting;
                UI.StatusBar.SetWaitingForNetwork(waiting);
                if (waiting) Debug.Log("[App] " + NetworkRules.WaitingForWifiText);
            }
            Lifecycle.Tick();
            if (Session != null)
            {
                Session.Tick(dt);
                if (Session != null && Session.Orbit != null && Session.Orbit != appliedOrbit)
                    ApplySettings(settingsStore.Current.client);
                Appearance.Tick();
            }
        }

        /// <summary>After the avatars have moved: reports the own avatar.</summary>
        public void LateTick() => Session?.LateTick();

        public void Quit()
        {
            Shutdown();
            Application.Quit();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#endif
        }

        /// <summary>Leaves the world and stops a hosted server (blocking, so the world is saved). Idempotent.</summary>
        public void Shutdown()
        {
            if (shutDown) return;
            shutDown = true;
            connectCts?.Cancel();
            EndSession();
            hosting.Dispose();
        }

        public void Dispose()
        {
            Shutdown();
            if (UI != null) UnityEngine.Object.Destroy(UI.gameObject);
            if (Camera != null) UnityEngine.Object.Destroy(Camera.gameObject);
        }
    }
}
