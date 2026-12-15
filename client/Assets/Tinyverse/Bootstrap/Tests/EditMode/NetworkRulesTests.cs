using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Tinyverse.Net;
using UI = Tinyverse.UI;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The Wi-Fi rule (SPEC_ANDROID_WIFI 2 to 4) as plain code, with a fake network source.</summary>
    public sealed class NetworkRulesTests
    {
        sealed class FakeNetwork : INetworkSource
        {
            public volatile bool Local;
            public int Binds, Clears;
            public bool LocalNetworkAvailable => Local;
            public bool BindFails;
            public bool BindToLocal() { Binds++; return !BindFails; }
            public void ClearBinding() => Clears++;
        }

        // ------------------------------------------------------------ a failing library never means mobile data

        [Test]
        public void ABindingThatFailsIsARefusalNotAnUnboundConnection()
        {
            var net = new FakeNetwork { Local = true, BindFails = true };
            var gate = new NetworkGate(net, () => false);
            Assert.AreEqual(NetworkAction.Refuse, gate.Apply("192.168.1.5"));
            Assert.AreEqual(0, net.Clears, "the binding is not cleared, which would let Android choose mobile data");
            Assert.AreEqual(NetworkAction.ClearBinding, gate.Apply("127.0.0.1"), "loopback still connects");
            Assert.AreEqual(NetworkAction.ClearBinding, new NetworkGate(net, () => true).Apply("192.168.1.5"),
                "with mobile data allowed it connects");
        }

        [Test]
        public void WithoutTheLibraryOnlyLoopbackAndAllowedMobileDataConnect()
        {
            var gate = new NetworkGate(NoLocalNetwork.Instance, () => false);
            Assert.AreEqual(NetworkAction.Refuse, gate.Apply("192.168.1.5"));
            Assert.AreEqual(NetworkAction.Refuse, gate.Apply("example.org"));
            Assert.AreEqual(NetworkAction.ClearBinding, gate.Apply("localhost"));
            Assert.AreEqual(NetworkAction.ClearBinding, new NetworkGate(NoLocalNetwork.Instance, () => true).Apply("example.org"));
        }

        // ------------------------------------------------------------ the table: loopback x allow mobile x network

        [TestCase(true, false, false, NetworkAction.ClearBinding, Description = "loopback, no network: connects")]
        [TestCase(true, false, true, NetworkAction.ClearBinding, Description = "loopback, Wi-Fi: connects, binding cleared")]
        [TestCase(true, true, false, NetworkAction.ClearBinding)]
        [TestCase(true, true, true, NetworkAction.ClearBinding)]
        [TestCase(false, false, true, NetworkAction.BindToLocal, Description = "Wi-Fi or Ethernet, setting off: over that network")]
        [TestCase(false, false, false, NetworkAction.Refuse, Description = "only mobile data or nothing, setting off: refused")]
        [TestCase(false, true, true, NetworkAction.ClearBinding, Description = "setting on, Wi-Fi: Android chooses")]
        [TestCase(false, true, false, NetworkAction.ClearBinding, Description = "setting on, mobile data only: connects")]
        public void Decide_CoversEveryRowOfTheTable(bool loopback, bool allowMobile, bool local, NetworkAction expected)
        {
            Assert.AreEqual(expected, NetworkRules.Decide(loopback, allowMobile, local));
        }

        [TestCase("127.0.0.1")]
        [TestCase("127.1.2.3")]
        [TestCase("::1")]
        [TestCase("[::1]")]
        [TestCase("localhost")]
        [TestCase("LOCALHOST")]
        [TestCase("localhost.")]
        public void LoopbackHosts_AreRecognised(string host) => Assert.IsTrue(NetworkRules.IsLoopbackHost(host), host);

        [TestCase("192.168.1.20")]
        [TestCase("10.0.0.2")]
        [TestCase("128.0.0.1")]
        [TestCase("example.com")]
        [TestCase("localhost.example.com")]
        [TestCase("")]
        [TestCase(null)]
        public void OtherHosts_AreNotLoopback(string host) => Assert.IsFalse(NetworkRules.IsLoopbackHost(host), host);

        [TestCase("ws://127.0.0.1:7878/ws", "127.0.0.1")]
        [TestCase("ws://[::1]:7878/ws", "[::1]")]
        [TestCase("wss://host.example:443/ws#sha256=ab", "host.example")]
        [TestCase("not a url", "")]
        public void HostOf_ReadsTheUrl(string url, string host) => Assert.AreEqual(host, NetworkRules.HostOf(url));

        [Test]
        public void AnIpv6LoopbackUrl_IsLoopback() =>
            Assert.IsTrue(NetworkRules.IsLoopbackHost(NetworkRules.HostOf("ws://[::1]:7878/ws")));

        // ------------------------------------------------------------ the gate carries the answer out

        [Test]
        public void TheGate_BindsClearsOrRefuses_AndRefusingChangesNothing()
        {
            var net = new FakeNetwork { Local = true };
            bool allow = false;
            var gate = new NetworkGate(net, () => allow);

            Assert.AreEqual(NetworkAction.BindToLocal, gate.Apply("192.168.1.5"));
            Assert.AreEqual((1, 0), (net.Binds, net.Clears));
            Assert.AreEqual(NetworkAction.ClearBinding, gate.Apply("127.0.0.1"), "loopback clears the binding");
            Assert.AreEqual((1, 1), (net.Binds, net.Clears));

            net.Local = false;
            Assert.AreEqual(NetworkAction.Refuse, gate.Apply("192.168.1.5"));
            Assert.AreEqual((1, 1), (net.Binds, net.Clears), "a refusal binds and clears nothing");
            Assert.AreEqual(NetworkAction.ClearBinding, gate.Apply("localhost"), "loopback connects with no network");

            allow = true;
            Assert.AreEqual(NetworkAction.ClearBinding, gate.Apply("192.168.1.5"), "mobile data allowed: connects");
        }

        [Test]
        public void TheSetting_IsReadAtEachAsk_SoItAppliesToTheNextConnect()
        {
            var net = new FakeNetwork { Local = false };
            bool allow = false;
            var gate = new NetworkGate(net, () => allow);
            Assert.AreEqual(NetworkAction.Refuse, gate.Evaluate("host.example"));
            allow = true;
            Assert.AreEqual(NetworkAction.ClearBinding, gate.Evaluate("host.example"));
        }

        [Test]
        public void WithNoSource_EveryNetworkIsAllowed_AndNothingIsDone()
        {
            var gate = new NetworkGate(null, null);
            Assert.AreEqual(NetworkAction.BindToLocal, gate.Apply("192.168.1.5"));
            Assert.AreEqual(NetworkAction.ClearBinding, gate.Apply("127.0.0.1"));
            Assert.IsTrue(UnrestrictedNetwork.Instance.LocalNetworkAvailable);
        }

        // ------------------------------------------------------------ waiting (reconnect)

        [Test]
        public void Waiting_EndsWhenAnAllowedNetworkReturns_AndNeverMovesToMobileData()
        {
            var net = new FakeNetwork { Local = false };
            var gate = new NetworkGate(net, () => false);
            var wait = gate.WaitAndApplyAsync("192.168.1.5", TimeSpan.FromMilliseconds(5), CancellationToken.None);

            SpinUntil(() => gate.Waiting);
            Assert.IsFalse(wait.IsCompleted, "still waiting");
            Assert.AreEqual((0, 0), (net.Binds, net.Clears), "the binding is not touched while waiting");

            net.Local = true;
            Assert.IsTrue(wait.Wait(2000), "continues once Wi-Fi is back");
            Assert.AreEqual(1, net.Binds, "bound to the new network");
            Assert.AreEqual(0, net.Clears);
            Assert.IsFalse(gate.Waiting);
        }

        [Test]
        public void Waiting_CanBeCancelled()
        {
            var gate = new NetworkGate(new FakeNetwork(), () => false);
            using (var cts = new CancellationTokenSource())
            {
                var wait = gate.WaitAndApplyAsync("192.168.1.5", TimeSpan.FromMilliseconds(5), cts.Token);
                SpinUntil(() => gate.Waiting);
                cts.Cancel();
                Assert.Throws<AggregateException>(() => wait.Wait(2000));
                Assert.IsTrue(wait.IsCanceled);
                Assert.IsFalse(gate.Waiting);
            }
        }

        [Test]
        public void ALoopbackWorld_NeverWaits()
        {
            var gate = new NetworkGate(new FakeNetwork { Local = false }, () => false);
            Assert.IsTrue(gate.WaitAndApplyAsync("127.0.0.1", TimeSpan.FromMilliseconds(5), CancellationToken.None).Wait(1000));
            Assert.IsFalse(gate.Waiting);
        }

        sealed class RecordingTransport : IWebSocketTransport
        {
            public int Connects;
            public Task ConnectAsync(Uri uri, CancellationToken ct) { Connects++; return Task.CompletedTask; }
            public Task SendBinaryAsync(byte[] data, CancellationToken ct) => Task.CompletedTask;
            public Task<WebSocketFrame> ReceiveAsync(CancellationToken ct) => new TaskCompletionSource<WebSocketFrame>().Task;
            public Task CloseAsync(string reason, CancellationToken ct) => Task.CompletedTask;
            public void Abort() { }
            public void Dispose() { }
        }

        [Test]
        public void TheGatedTransport_WaitsForTheNetwork_ThenConnects()
        {
            var net = new FakeNetwork { Local = false };
            var gate = new NetworkGate(net, () => false);
            var inner = new RecordingTransport();
            var t = new NetworkGatedTransport(inner, gate, "192.168.1.5", TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(5));
            var connect = t.ConnectAsync(new Uri("ws://192.168.1.5:7878/ws"), CancellationToken.None);

            SpinUntil(() => gate.Waiting);
            Assert.AreEqual(0, inner.Connects, "nothing is sent over a network that is not allowed");
            net.Local = true;
            Assert.IsTrue(connect.Wait(2000));
            Assert.AreEqual(1, inner.Connects);
            Assert.AreEqual(1, net.Binds);
        }

        // ------------------------------------------------------------ the setting and the messages

        [Test]
        public void AllowMobileData_IsOffByDefault_AndSurvivesSavingAndLoading()
        {
            Assert.IsFalse(UI.ClientSettings.Default.AllowMobileData);
            Assert.IsFalse(new StoredSettings().client.AllowMobileData);

            string dir = Path.Combine(Path.GetTempPath(), "tv-net-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                var store = new SettingsStore(dir);
                Assert.IsFalse(store.Load().client.AllowMobileData, "no file: off");
                var s = store.Current;
                s.client.AllowMobileData = true;
                store.Save(s);
                Assert.IsTrue(new SettingsStore(dir).Load().client.AllowMobileData, "saved with the other settings");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Test]
        public void ASettingsFileWithoutTheField_ReadsAsOff()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tv-net-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), "{\"version\":1,\"client\":{\"FieldOfView\":80}}");
                Assert.IsFalse(new SettingsStore(dir).Load().client.AllowMobileData);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Test]
        public void TheMessages_AreTheSpecsWords()
        {
            Assert.AreEqual("You're not on Wi-Fi. Connect to Wi-Fi, or turn on Allow mobile data in Settings.", NetworkRules.NotOnWifiMessage);
            Assert.AreEqual("Waiting for Wi-Fi…", NetworkRules.WaitingForWifiText);
        }

        static void SpinUntil(Func<bool> condition)
        {
            Assert.IsTrue(SpinWait.SpinUntil(condition, 2000), "timed out");
        }
    }
}
