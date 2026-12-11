using System;
using System.Net.Sockets;

namespace Tinyverse.Net
{
    /// <summary>
    /// Words a failed TCP connect for the player. On Android, Mono cannot always name the socket error and the
    /// exception reads "mono-io-layer-error (111)"; the errno is still there, so both the .NET code and the raw
    /// Linux errno are checked.
    /// </summary>
    public static class SocketFailure
    {
        // Linux and Android errno values, as Mono passes them through when it cannot map them.
        const int ENETUNREACH = 101, ETIMEDOUT = 110, ECONNREFUSED = 111, EHOSTUNREACH = 113;

        public const string Refused = "Nothing is answering at that address (is the world running, and on this port?).";
        public const string HostUnreachable = "That address cannot be reached from this network (is it on the same Wi-Fi?).";
        public const string NetworkUnreachable = "This device has no network connection.";
        public const string TimedOut = "That address did not answer in time.";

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
                }
                switch (se.NativeErrorCode)
                {
                    case ECONNREFUSED: return Refused;
                    case EHOSTUNREACH: return HostUnreachable;
                    case ENETUNREACH: return NetworkUnreachable;
                    case ETIMEDOUT: return TimedOut;
                }
            }
            return null;
        }
    }
}
