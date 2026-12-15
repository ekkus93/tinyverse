using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Tinyverse.Bootstrap
{
    /// <summary>What to do with the process's network binding before a connection (SPEC_ANDROID_WIFI 2).</summary>
    public enum NetworkAction
    {
        /// <summary>Connect over the bound Wi-Fi or Ethernet network.</summary>
        BindToLocal,
        /// <summary>Connect with the binding cleared: Android chooses the network.</summary>
        ClearBinding,
        /// <summary>Do not connect: no allowed network.</summary>
        Refuse,
    }

    /// <summary>The Wi-Fi rule and its sentences. Plain code: no Android types.</summary>
    public static class NetworkRules
    {
        public const string NotOnWifiMessage = "You're not on Wi-Fi. Connect to Wi-Fi, or turn on Allow mobile data in Settings.";
        public const string WaitingForWifiText = "Waiting for Wi-Fi…";

        /// <summary>
        /// Which network a connection may use. A loopback world needs no network and always connects (binding
        /// cleared). With mobile data allowed Android chooses (binding cleared). Otherwise only Wi-Fi or Ethernet:
        /// bound when there is one, refused when there is not.
        /// </summary>
        public static NetworkAction Decide(bool loopback, bool allowMobileData, bool localNetworkAvailable)
        {
            if (loopback || allowMobileData) return NetworkAction.ClearBinding;
            return localNetworkAvailable ? NetworkAction.BindToLocal : NetworkAction.Refuse;
        }

        /// <summary>Whether the host is this device: <c>localhost</c>, <c>::1</c> or any <c>127.x.x.x</c>.</summary>
        public static bool IsLoopbackHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string h = host.Trim().TrimEnd('.');
            if (h.StartsWith("[", StringComparison.Ordinal) && h.EndsWith("]", StringComparison.Ordinal)) h = h.Substring(1, h.Length - 2);
            if (h.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
            return IPAddress.TryParse(h, out var ip) && IPAddress.IsLoopback(ip);
        }

        /// <summary>The host of a world URL; empty when it has none.</summary>
        public static string HostOf(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "";
    }

    /// <summary>The phone's networks, as far as the rule needs. Thread-safe: asked from connection threads too.</summary>
    public interface INetworkSource
    {
        /// <summary>A Wi-Fi or Ethernet network is up (it need not reach the internet).</summary>
        bool LocalNetworkAvailable { get; }

        /// <summary>
        /// Sends every socket opened from now on over a Wi-Fi or Ethernet network. False when that could not be done:
        /// the connection is then refused, never sent unbound, which could mean mobile data.
        /// </summary>
        bool BindToLocal();

        /// <summary>Lets Android choose the network again.</summary>
        void ClearBinding();
    }

    /// <summary>Where nothing is bound (Linux, the editor): every network is allowed, nothing is done.</summary>
    public sealed class UnrestrictedNetwork : INetworkSource
    {
        public static readonly UnrestrictedNetwork Instance = new UnrestrictedNetwork();
        public bool LocalNetworkAvailable => true;
        public bool BindToLocal() => true;
        public void ClearBinding() { }
    }

    /// <summary>
    /// On a phone whose Wi-Fi library failed: as if there were no Wi-Fi. Loopback worlds and "Allow mobile data" still
    /// connect; nothing else does, so a broken library never means mobile data the person did not allow.
    /// </summary>
    public sealed class NoLocalNetwork : INetworkSource
    {
        public static readonly NoLocalNetwork Instance = new NoLocalNetwork();
        public bool LocalNetworkAvailable => false;
        public bool BindToLocal() => false;
        public void ClearBinding() { }
    }

    /// <summary>
    /// Asks the rule with the current setting and network, and carries out the answer. One per app; the setting is read
    /// at each ask, so changing it while connected applies to the next connect or reconnect and does not drop the
    /// current connection.
    /// </summary>
    public sealed class NetworkGate
    {
        readonly Func<bool> allowMobileData;
        volatile bool waiting;

        public NetworkGate(INetworkSource source, Func<bool> allowMobileData)
        {
            Source = source ?? UnrestrictedNetwork.Instance;
            this.allowMobileData = allowMobileData ?? (() => false);
        }

        /// <summary>The networks asked. Replaceable (tests use a fake).</summary>
        public INetworkSource Source { get; set; }

        /// <summary>Whether a host is this device. Replaceable, for tests that reach a local server as if it were on the network.</summary>
        public Func<string, bool> IsLoopback { get; set; } = NetworkRules.IsLoopbackHost;

        /// <summary>True while a connection attempt is waiting for an allowed network.</summary>
        public bool Waiting => waiting;

        /// <summary>The rule's answer for this host now, without changing anything.</summary>
        public NetworkAction Evaluate(string host) =>
            NetworkRules.Decide(IsLoopback(host), allowMobileData(), Source.LocalNetworkAvailable);

        /// <summary>
        /// The rule's answer, carried out: the binding is set or cleared. A refusal changes nothing, and a binding that
        /// fails is a refusal too: the connection is never sent unbound without the setting.
        /// </summary>
        public NetworkAction Apply(string host)
        {
            var action = Evaluate(host);
            if (action == NetworkAction.BindToLocal && !Source.BindToLocal()) return NetworkAction.Refuse;
            if (action == NetworkAction.ClearBinding) Source.ClearBinding();
            return action;
        }

        /// <summary>
        /// Returns when <see cref="Apply"/> no longer refuses, polling every <paramref name="poll"/>; <see cref="Waiting"/>
        /// is true meanwhile. Never moves to mobile data by itself: only the setting does that. Cancelled by the token.
        /// </summary>
        public async Task WaitAndApplyAsync(string host, TimeSpan poll, CancellationToken ct)
        {
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (Apply(host) != NetworkAction.Refuse) return;
                    waiting = true;
                    await Task.Delay(poll, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                waiting = false;
            }
        }
    }
}
