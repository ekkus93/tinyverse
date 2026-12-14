using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tinyverse.Host;
using UnityEngine;
using HostState = Tinyverse.Host.HostState;
using UIHostState = Tinyverse.UI.HostState;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Hosting from the client: checks the port, finds the bundled server, starts it with
    /// <see cref="ServerProcess"/>, forwards its log and state to a sink (the Host screen) and stops it
    /// gracefully. Main thread only; call <see cref="Tick"/> every frame while it exists.
    /// </summary>
    public sealed class HostingController : IDisposable
    {
        public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

        ServerProcess process;
        CancellationTokenSource startCts;

        /// <summary>One line of server output.</summary>
        public event Action<string> LogLine;

        /// <summary>The state as the Host screen shows it, with a status sentence.</summary>
        public event Action<UIHostState, string> StateChanged;

        /// <summary>The server stopped without being asked (after it was running).</summary>
        public event Action<string> Died;

        /// <summary>Overrides <see cref="ServerLocator"/> (tests); null searches as usual.</summary>
        public string ServerBinaryOverride { get; set; }

        public bool IsRunning => process != null && process.State == HostState.Running;
        public bool IsActive => process != null && process.State != HostState.Stopped && process.State != HostState.Failed;
        public HostStartResult Current => process?.Current;
        public ServerProcess Process => process;

        /// <summary>
        /// The address friends should type: the first LAN URL, or the local URL when there is none. With TLS it is
        /// the full <c>wss://…/ws#sha256=…</c> address, so a guest trusts this certificate without a prompt.
        /// </summary>
        public string ShareAddress
        {
            get
            {
                var r = Current;
                if (r == null) return "";
                if (r.CertificateSha256 != null) return r.LanJoinUrls.FirstOrDefault() ?? r.LocalJoinUrl;
                var lan = r.LanAddresses.FirstOrDefault();
                return lan != null ? (r.Port == 7878 ? lan : lan + ":" + r.Port) : r.LocalUrl;
            }
        }

        /// <summary>
        /// Starts hosting. Throws <see cref="HostException"/> with a sentence for the player when the port is
        /// taken, no server binary exists, or the server fails to start; <see cref="OperationCanceledException"/>
        /// when stopped meanwhile.
        /// </summary>
        public async Task<HostStartResult> StartAsync(HostSettings settings)
        {
            if (IsActive) throw new InvalidOperationException("Already hosting.");
            string portProblem = PortCheck.Check(settings.Port, settings.BindAddress);
            if (portProblem != null) throw new HostException(HostErrorKind.PortInUse, portProblem);

            var location = ServerLocator.Locate(ServerBinaryOverride);
            if (!location.Found) throw new HostException(HostErrorKind.LaunchFailed, location.Explanation);
            Emit(location.Explanation);

            DisposeProcess();
            process = new ServerProcess(location.Path);
            process.LogLine += l => LogLine?.Invoke(l);
            process.StateChanged += OnState;
            process.Failed += msg => { if (wasRunning) Died?.Invoke(msg); };
            wasRunning = false;
            startCts = new CancellationTokenSource();
            Report(UIHostState.Starting, "Starting the server…");
            internetMode = settings.Internet && !settings.DisableTls;
            var result = await process.StartAsync(settings, startCts.Token);
            return result;
        }

        bool wasRunning;

        void OnState(HostState s)
        {
            switch (s)
            {
                case HostState.Initialising: Report(UIHostState.Starting, "Creating the world…"); break;
                case HostState.Starting: Report(UIHostState.Starting, "Starting the server…"); break;
                case HostState.Running:
                    wasRunning = true;
                    Report(UIHostState.Running, "Running at " + (process.Current?.LocalUrl ?? "")); break;
                case HostState.Stopping: Report(UIHostState.Stopping, "Stopping and saving the world…"); break;
                case HostState.Failed: Report(UIHostState.Failed, process.LastError ?? "The server failed."); break;
                default: Report(UIHostState.Stopped, "Stopped."); break;
            }
        }

        void Report(UIHostState s, string text) => StateChanged?.Invoke(s, text);

        void Emit(string line)
        {
            Debug.Log("[Hosting] " + line);
            LogLine?.Invoke("[host] " + line);
        }

        public void Tick() => process?.Pump();

        /// <summary>
        /// The templates of the server binary <see cref="StartAsync"/> would run, from its
        /// <c>template list --json</c>. Throws <see cref="HostException"/> when there is no binary or it fails.
        /// </summary>
        public Task<IReadOnlyList<WorldTemplate>> ListTemplatesAsync()
        {
            var location = ServerLocator.Locate(ServerBinaryOverride);
            if (!location.Found) throw new HostException(HostErrorKind.LaunchFailed, location.Explanation);
            return WorldTemplates.ListAsync(location.Path);
        }

        // ---------------------------------------------------------------- invites (internet mode)

        /// <summary>Whether the running world was started in internet mode (so the invite commands apply).</summary>
        public bool IsInternetMode => IsRunning && internetMode;

        bool internetMode;

        string InviteBinary()
        {
            var location = ServerLocator.Locate(ServerBinaryOverride);
            if (!location.Found) throw new HostException(HostErrorKind.LaunchFailed, location.Explanation);
            return location.Path;
        }

        string WorldDirectory => Current?.WorldDirectory ?? throw new HostException(HostErrorKind.InvalidSettings, "No world is running.");

        /// <summary>
        /// Makes an invite with the packaged server's <c>invite create --json</c> for the running world. The link
        /// is returned to the caller and never logged. Throws <see cref="HostException"/> with the server's sentence.
        /// </summary>
        public Task<InviteCreated> CreateInviteAsync(string note, string role, string address) =>
            InviteCommands.CreateAsync(InviteBinary(), WorldDirectory, note, role, address);

        /// <summary><c>invite list --json</c> as the Host screen's rows.</summary>
        public async Task<IReadOnlyList<UI.InviteRow>> ListInvitesAsync()
        {
            var list = await InviteCommands.ListAsync(InviteBinary(), WorldDirectory);
            return ToRows(list, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        public Task RevokeInviteAsync(string id) => InviteCommands.RevokeAsync(InviteBinary(), WorldDirectory, id);

        /// <summary>Rows for the list, newest first, with a sentence for each state.</summary>
        public static IReadOnlyList<UI.InviteRow> ToRows(IEnumerable<InviteInfo> invites, long nowMs) =>
            (invites ?? Enumerable.Empty<InviteInfo>())
                .OrderByDescending(i => i.CreatedMs)
                .Select(i => new UI.InviteRow
                {
                    Id = i.Id,
                    Note = i.Note,
                    Role = i.Role,
                    Status = InviteStatus(i, nowMs),
                    CanRevoke = i.IsOpen,
                }).ToList();

        public static string InviteStatus(InviteInfo i, long nowMs)
        {
            switch (i.State)
            {
                case "open": return "open, expires " + InFuture(i.ExpiresMs - nowMs);
                case "redeemed": return string.IsNullOrEmpty(i.RedeemedBy) ? "used" : "used by " + i.RedeemedBy;
                case "revoked": return "revoked";
                case "expired": return "expired";
                default: return i.State;
            }
        }

        static string InFuture(long ms)
        {
            long s = Math.Max(0, ms) / 1000;
            if (s < 60) return "in " + s + "s";
            if (s < 3600) return "in " + s / 60 + "m";
            if (s < 86400) return "in " + s / 3600 + "h";
            return "in " + s / 86400 + "d";
        }

        /// <summary>The Host screen's view of the server's templates.</summary>
        public static UI.WorldTemplateChoice[] ToChoices(IEnumerable<WorldTemplate> templates) =>
            (templates ?? Enumerable.Empty<WorldTemplate>()).Select(t => new UI.WorldTemplateChoice(t.Name, t.Title, t.Description)).ToArray();

        /// <summary>Asks the server to stop (it saves the world) and waits up to <see cref="StopTimeout"/>.</summary>
        public async Task<StopResult> StopAsync()
        {
            if (process == null) return null;
            startCts?.Cancel();
            var r = await process.StopAsync(StopTimeout);
            process.Pump();
            Emit(r.Message);
            return r;
        }

        /// <summary>Stops synchronously, for <c>Application.quitting</c>.</summary>
        public StopResult StopNow()
        {
            if (process == null) return null;
            startCts?.Cancel();
            var r = process.Stop(StopTimeout);
            Debug.Log("[Hosting] " + r.Message);
            return r;
        }

        void DisposeProcess()
        {
            if (process == null) return;
            process.Dispose();
            process = null;
        }

        public void Dispose()
        {
            StopNow();
            DisposeProcess();
        }

        /// <summary>The Host screen's defaults: the newest world under the default root, or a new folder.</summary>
        public static UI.HostSettings Defaults(string profileDirectory, string displayName)
        {
            string root = WorldDirectories.DefaultRoot(profileDirectory);
            var worlds = WorldDirectories.List(root);
            var newest = worlds.OrderByDescending(w => SafeWriteTime(w.Directory)).FirstOrDefault();
            return new UI.HostSettings
            {
                WorldName = newest?.Name ?? "My World",
                Description = "",
                WorldFolder = newest?.Directory ?? WorldDirectories.NewWorldDirectory(root, "My World"),
                Port = UI.HostSettings.DefaultPort,
                Password = "",
                DisplayName = displayName ?? "",
            };
        }

        static DateTime SafeWriteTime(string dir)
        {
            try { return File.GetLastWriteTimeUtc(Path.Combine(dir, "world.db")); }
            catch (Exception) { return DateTime.MinValue; }
        }

        /// <summary>The Host module's settings from the Host screen's form.</summary>
        public static HostSettings ToHostSettings(UI.HostSettings s)
        {
            string dir = s.WorldFolder;
            bool exists = WorldDirectories.IsWorld(dir);
            return new HostSettings
            {
                WorldDirectory = dir,
                WorldName = s.WorldName,
                Description = s.Description,
                Port = s.Port > 0 ? s.Port : HostSettings.DefaultPort,
                // TLS unless asked not to: a self-signed certificate is made on first start.
                // A template only shapes a new world; an existing one opens as it is.
                Template = exists || string.IsNullOrWhiteSpace(s.Template) ? null : s.Template.Trim(),
                DisableTls = s.Unencrypted,
                // Internet mode needs the TLS the line above leaves on.
                Internet = s.Internet && !s.Unencrypted,
                CreateCertificate = !s.Unencrypted,
                // For an existing world an empty field keeps its password rather than silently clearing it.
                Password = exists && string.IsNullOrEmpty(s.Password) ? null : s.Password,
            };
        }
    }
}
