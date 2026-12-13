using System;
using System.Net.Sockets;

namespace Tinyverse.Net
{
    /// <summary>
    /// Words a failed TCP connect for the player. On Android, Mono cannot always name the socket error and the
    /// exception reads "mono-io-layer-error (111)"; the errno is still there, so both the .NET code and the raw
    /// Linux errno are checked. Any other errno Mono leaves unnamed is still worded, with its number.
    /// </summary>
    public static class SocketFailure
    {
        // Linux and Android errno values, as Mono passes them through when it cannot map them.
        const int ENETDOWN = 100, ENETUNREACH = 101, ENETRESET = 102, ECONNABORTED = 103, ECONNRESET = 104,
            ETIMEDOUT = 110, ECONNREFUSED = 111, EHOSTUNREACH = 113;

        public const string Refused = "Nothing is answering at that address (is the world running, and on this port?).";
        public const string HostUnreachable = "That address cannot be reached from this network (is it on the same Wi-Fi?).";
        public const string NetworkUnreachable = "This device has no network connection.";
        public const string TimedOut = "That address did not answer in time.";
        /// <summary>The attempt was cut off on this device, typically as Wi-Fi comes back or the network changes.</summary>
        public const string Interrupted = "The connection was cut off, perhaps by a network change. Try again.";

        /// <summary>A socket error Mono could not name and we do not know: still words, with the number for a report.</summary>
        public static string Unknown(int errno) => $"The network refused the connection (error {errno}).";

        /// <summary>The player's wording for the first socket error in <paramref name="e"/>'s chain, or null if it has none we know.</summary>
        public static string Describe(Exception e)
        {
            for (; e != null; e = e.InnerException)
            {
                if (!(e is SocketException se)) continue;
                switch (se.SocketErrorCode)
                {
                    case SocketError.ConnectionRefused: return Refused;
                    case SocketError.HostUnreachable: return HostUnreachable;
                    case SocketError.NetworkUnreachable: case SocketError.NetworkDown: return NetworkUnreachable;
                    case SocketError.TimedOut: return TimedOut;
                    case SocketError.ConnectionAborted: case SocketError.ConnectionReset: case SocketError.NetworkReset: return Interrupted;
                }
                switch (se.NativeErrorCode)
                {
                    case ECONNREFUSED: return Refused;
                    case EHOSTUNREACH: return HostUnreachable;
                    case ENETUNREACH: case ENETDOWN: return NetworkUnreachable;
                    case ETIMEDOUT: return TimedOut;
                    case ECONNABORTED: case ECONNRESET: case ENETRESET: return Interrupted;
                }
                // Mono's placeholder for an errno it cannot map ("mono-io-layer-error (103)") means nothing to a player.
                if ((se.Message ?? "").StartsWith("mono-io-layer-error", StringComparison.Ordinal)) return Unknown(se.NativeErrorCode);
            }
            return null;
        }
    }
}
