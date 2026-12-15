using System;
using System.Threading;
using System.Threading.Tasks;
using Tinyverse.Net;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// A transport that asks the <see cref="NetworkGate"/> before it connects, on every attempt, so a reconnect also
    /// follows the Wi-Fi rule (SPEC_ANDROID_WIFI 4). With no allowed network it waits, without using up one of the
    /// connection's reconnect attempts, until one appears or the attempt is cancelled. The connection's own connect
    /// timeout is switched off for it (<see cref="ConnectionSettings.ConnectTimeout"/>): the limit is applied here, to
    /// the connecting itself and not to the waiting.
    /// </summary>
    public sealed class NetworkGatedTransport : IWebSocketTransport
    {
        public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

        readonly IWebSocketTransport inner;
        readonly NetworkGate gate;
        readonly string host;
        readonly TimeSpan connectTimeout;
        readonly TimeSpan poll;

        public NetworkGatedTransport(IWebSocketTransport inner, NetworkGate gate, string host, TimeSpan connectTimeout, TimeSpan? poll = null)
        {
            this.inner = inner;
            this.gate = gate;
            this.host = host;
            this.connectTimeout = connectTimeout;
            this.poll = poll ?? PollInterval;
        }

        public async Task ConnectAsync(Uri uri, CancellationToken cancellationToken)
        {
            await gate.WaitAndApplyAsync(host, poll, cancellationToken).ConfigureAwait(false);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                cts.CancelAfter(connectTimeout);
                try
                {
                    await inner.ConnectAsync(uri, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && cts.IsCancellationRequested)
                {
                    throw new TimeoutException($"Connecting timed out after {connectTimeout.TotalSeconds:0.#} s.");
                }
            }
        }

        public Task SendBinaryAsync(byte[] data, CancellationToken cancellationToken) => inner.SendBinaryAsync(data, cancellationToken);
        public Task<WebSocketFrame> ReceiveAsync(CancellationToken cancellationToken) => inner.ReceiveAsync(cancellationToken);
        public Task CloseAsync(string reason, CancellationToken cancellationToken) => inner.CloseAsync(reason, cancellationToken);
        public void Abort() => inner.Abort();
        public void Dispose() => inner.Dispose();
    }
}
