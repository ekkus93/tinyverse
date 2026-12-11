using System;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using NUnit.Framework;

namespace Tinyverse.Net.Tests
{
    /// <summary>A failed connect reads as words, not "mono-io-layer-error (111)" (the Android phone check, December 10).</summary>
    [Timeout(30000)]
    public class SocketFailureTests
    {
        [Test]
        public void NamedSocketErrorsAreWorded()
        {
            Assert.That(SocketFailure.Describe(new SocketException((int)SocketError.ConnectionRefused)), Is.EqualTo(SocketFailure.Refused));
            Assert.That(SocketFailure.Describe(new SocketException((int)SocketError.HostUnreachable)), Is.EqualTo(SocketFailure.HostUnreachable));
            Assert.That(SocketFailure.Describe(new SocketException((int)SocketError.NetworkUnreachable)), Is.EqualTo(SocketFailure.NetworkUnreachable));
            Assert.That(SocketFailure.Describe(new SocketException((int)SocketError.TimedOut)), Is.EqualTo(SocketFailure.TimedOut));
        }

        [Test]
        public void RawLinuxErrnoIsWordedToo()
        {
            // What Mono on Android hands over when it cannot map the errno: the code is the errno itself.
            Assert.That(SocketFailure.Describe(new SocketException(111)), Is.EqualTo(SocketFailure.Refused));
            Assert.That(SocketFailure.Describe(new SocketException(113)), Is.EqualTo(SocketFailure.HostUnreachable));
            Assert.That(SocketFailure.Describe(new SocketException(101)), Is.EqualTo(SocketFailure.NetworkUnreachable));
            Assert.That(SocketFailure.Describe(new SocketException(110)), Is.EqualTo(SocketFailure.TimedOut));
        }

        [Test]
        public void TheSocketErrorIsFoundUnderWrappers()
        {
            var wrapped = new WebSocketException("Unable to connect to the remote server",
                new WebException("connect failed", new SocketException(111)));
            Assert.That(SocketFailure.Describe(wrapped), Is.EqualTo(SocketFailure.Refused));
        }

        [Test]
        public void OtherErrorsAreLeftAlone()
        {
            Assert.That(SocketFailure.Describe(null), Is.Null);
            Assert.That(SocketFailure.Describe(new InvalidOperationException("x")), Is.Null);
            Assert.That(SocketFailure.Describe(new SocketException((int)SocketError.AccessDenied)), Is.Null);
        }

        [TestCase("ws")]
        [TestCase("wss")]
        public void ConnectingToAClosedPortSaysNothingIsAnswering(string scheme)
        {
            int port = ClosedPort();
            using (var transport = new ClientWebSocketTransport())
            {
                var e = Wait.Failure(transport.ConnectAsync(new Uri($"{scheme}://127.0.0.1:{port}/ws"), CancellationToken.None), null, 10000);
                Assert.That(e, Is.InstanceOf<TinyverseConnectionException>(), e.ToString());
                Assert.That(e.Message, Is.EqualTo(SocketFailure.Refused));
            }
        }

        /// <summary>A loopback port nothing listens on: bound, read, and released.</summary>
        static int ClosedPort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
    }
}
