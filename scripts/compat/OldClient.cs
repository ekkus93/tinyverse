// A binary client built from an earlier revision's generated C# (namespace renamed to Tinyverse.ProtoOld by
// old-client.sh), run against the current server (SPEC_FOLLOWUP_FINDINGS K10, task V2).
//
// Connection A speaks only the old schema: it builds every request from the old types and drives a session that
// makes the server send every kind of ServerMessage. Connection B uses the current types for what only a current
// client can ask (ObjectDeleteGuarded), so A also sees the broadcasts such requests cause. B is kicked at the end.
//
// Every frame either connection received is then checked:
//   1. the old types parse it without an exception;
//   2. the old body case is the same as the current one;
//   3. the old message, re-encoded, parses with the current types to an equal message (nothing was lost,
//      unknown fields such as ObjectInfo.origin are kept);
//   4. the old message's proto3 JSON equals the current message's with every ObjectInfo.origin cleared (the old
//      client reads every field it knows exactly as a current client does).
// It also requires that every ServerMessage body kind was seen and that some frames carried ObjectInfo.origin.
//
// Usage: dotnet OldClient.dll <ws-url> <owner-token>
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using N = Tinyverse.Proto;
using O = Tinyverse.ProtoOld;

static class Program
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    sealed class Conn
    {
        readonly ClientWebSocket ws = new ClientWebSocket();
        readonly List<byte[]> frames = new List<byte[]>();
        readonly object gate = new object();
        public readonly string Label;
        uint seq = 1;
        Task reader;

        Conn(string label) { Label = label; }

        public List<byte[]> Frames { get { lock (gate) return frames.ToList(); } }

        public static async Task<Conn> Open(string url, string label, Func<uint, IMessage> hello)
        {
            var c = new Conn(label);
            await c.ws.ConnectAsync(new Uri(url), CancellationToken.None);
            c.reader = Task.Run(c.Read);
            await c.SendRaw(hello(1).ToByteArray());
            await c.WaitFor(m => m.BodyCase == N.ServerMessage.BodyOneofCase.ChatHistory, "the join sequence");
            return c;
        }

        async Task Read()
        {
            var buf = new byte[1 << 16];
            try
            {
                while (true)
                {
                    using var ms = new System.IO.MemoryStream();
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(buf, CancellationToken.None);
                        if (r.MessageType == WebSocketMessageType.Close) return;
                        if (r.MessageType != WebSocketMessageType.Binary) throw new Exception(Label + ": a text frame on a binary connection");
                        ms.Write(buf, 0, r.Count);
                    } while (!r.EndOfMessage);
                    lock (gate) frames.Add(ms.ToArray());
                }
            }
            catch (WebSocketException) { }
        }

        public Task SendRaw(byte[] data) => ws.SendAsync(data, WebSocketMessageType.Binary, true, CancellationToken.None);

        public uint NextSeq() => ++seq;

        /// <summary>Waits for a frame (decoded with the current types) matching the predicate.</summary>
        public async Task<N.ServerMessage> WaitFor(Func<N.ServerMessage, bool> pred, string what, int from = 0)
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (DateTime.UtcNow < deadline)
            {
                var all = Frames;
                for (int i = from; i < all.Count; i++)
                {
                    var m = N.ServerMessage.Parser.ParseFrom(all[i]);
                    if (pred(m)) return m;
                }
                await Task.Delay(20);
            }
            throw new Exception($"{Label}: timed out waiting for {what}");
        }

        /// <summary>Sends a request built for this seq and returns the first reply carrying it.</summary>
        public async Task<N.ServerMessage> Request(Func<uint, IMessage> build, string what)
        {
            uint s = NextSeq();
            await SendRaw(build(s).ToByteArray());
            return await WaitFor(m => m.ReplyTo == s, what);
        }

        /// <summary>Sends a request and returns its reply of the expected kind; an Error reply fails.</summary>
        public async Task<N.ServerMessage> Expect(Func<uint, IMessage> build, N.ServerMessage.BodyOneofCase expected, string what)
        {
            uint s = NextSeq();
            await SendRaw(build(s).ToByteArray());
            var m = await WaitFor(x => x.ReplyTo == s && (x.BodyCase == expected || x.BodyCase == N.ServerMessage.BodyOneofCase.Error), what);
            if (m.BodyCase != expected) throw new Exception($"{what}: expected {expected}, got {m}");
            return m;
        }

        public async Task Close()
        {
            if (ws.State == WebSocketState.Open)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch (Exception) { }
            }
            if (reader != null) await Task.WhenAny(reader, Task.Delay(2000));
        }
    }

    static O.Vec3 V(float x, float y, float z) => new O.Vec3 { X = x, Y = y, Z = z };

    static O.ObjectSpec Box(string name, float x) => new O.ObjectSpec
    {
        Name = name, Shape = O.Shape.Box, Position = V(x, 0.5f, 4), Rotation = new O.Quat { W = 1 }, Scale = V(1, 1, 1),
        Color = new O.Color { R = 0.8f, G = 0.4f, B = 0.2f, A = 1 }, Material = O.Material.Matte, Solid = true,
    };

    const string Script = "local n = 0\nfunction on_touch(who)\n  n = n + 1\n  self:set_text(\"touched \" .. n)\n  say(who.name .. \" touched me\")\nend\n";

    // A 1x1 PNG.
    static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    static async Task<int> Main(string[] args)
    {
        if (args.Length != 2) { Console.Error.WriteLine("usage: OldClient <ws-url> <owner-token>"); return 2; }
        string url = args[0], token = args[1];

        // A: the old-schema client, the world owner.
        var a = await Conn.Open(url, "A", s => new O.ClientMessage
        {
            Seq = s,
            Hello = new O.Hello { ProtocolVersion = 1, Kind = O.ClientKind.Human, Name = "Oldie", Token = token, ClientName = "old-generated-csharp" },
        });
        var aWelcome = N.ServerMessage.Parser.ParseFrom(a.Frames[0]).Welcome;
        // B: a current-schema client, a guest builder. A sees it join.
        var b = await Conn.Open(url, "B", s => new N.ClientMessage
        {
            Seq = s,
            Hello = new N.Hello { ProtocolVersion = 1, Kind = N.ClientKind.Human, Name = "Newbie", ClientName = "current-generated-csharp" },
        });
        var bWelcome = N.ServerMessage.Parser.ParseFrom(b.Frames[0]).Welcome;
        await a.WaitFor(m => m.AvatarJoined?.Avatar?.Id == bWelcome.AvatarId, "B's AvatarJoined");

        await a.Expect(s => new O.ClientMessage { Seq = s, Ping = new O.Ping { ClientTimeMs = 5 } }, N.ServerMessage.BodyOneofCase.Pong, "ping");
        await a.Expect(s => new O.ClientMessage { Seq = s, Chat = new O.Chat { Channel = O.ChatChannel.World, Text = "hello from the past" } }, N.ServerMessage.BodyOneofCase.ChatMessage, "chat");
        await a.Expect(s => new O.ClientMessage { Seq = s, ChatHistoryRequest = new O.ChatHistoryRequest { Limit = 10 } }, N.ServerMessage.BodyOneofCase.ChatHistory, "chat history");

        // Objects: create two, update, link, duplicate the group, unlink, observe.
        ulong one = (await a.Expect(s => new O.ClientMessage { Seq = s, ObjectCreate = new O.ObjectCreate { Spec = Box("one", 0) } }, N.ServerMessage.BodyOneofCase.ObjectCreated, "create one")).ObjectCreated.Object.Id;
        ulong two = (await a.Expect(s => new O.ClientMessage { Seq = s, ObjectCreate = new O.ObjectCreate { Spec = Box("two", 2) } }, N.ServerMessage.BodyOneofCase.ObjectCreated, "create two")).ObjectCreated.Object.Id;
        await a.Expect(s => new O.ClientMessage { Seq = s, ObjectUpdate = new O.ObjectUpdate { Id = one, Name = "one renamed", Text = "hi" } }, N.ServerMessage.BodyOneofCase.ObjectUpdated, "update");
        await a.Expect(s => new O.ClientMessage { Seq = s, ObjectLink = new O.ObjectLink { ObjectIds = { one, two } } }, N.ServerMessage.BodyOneofCase.ObjectUpdated, "link");
        await a.Expect(s => new O.ClientMessage { Seq = s, ObjectDuplicate = new O.ObjectDuplicate { ObjectId = one, Offset = V(0, 0, 3) } }, N.ServerMessage.BodyOneofCase.ObjectCreated, "duplicate");
        await a.Expect(s => new O.ClientMessage { Seq = s, ObjectUnlink = new O.ObjectUnlink { ObjectId = two } }, N.ServerMessage.BodyOneofCase.ObjectUpdated, "unlink");
        await a.Expect(s => new O.ClientMessage { Seq = s, Observe = new O.Observe { Radius = 30 } }, N.ServerMessage.BodyOneofCase.Observation, "observe");

        // Scripts: set, get, touch (the script chats and updates the object).
        await a.Expect(s => new O.ClientMessage { Seq = s, ScriptSet = new O.ScriptSet { ObjectId = two, Source = Script } }, N.ServerMessage.BodyOneofCase.ScriptInfo, "script set");
        await a.Expect(s => new O.ClientMessage { Seq = s, ScriptGet = new O.ScriptGet { ObjectId = two } }, N.ServerMessage.BodyOneofCase.ScriptInfo, "script get");
        int before = a.Frames.Count;
        await a.Request(s => new O.ClientMessage { Seq = s, ObjectTouch = new O.ObjectTouch { ObjectId = two } }, "touch");
        await a.WaitFor(m => m.ChatMessage?.Entry?.Text?.Contains("touched me") == true, "the script's chat", before);

        // Appearance, an illegal jump (corrected), and B moving (AvatarStates to A).
        await a.Expect(s => new O.ClientMessage { Seq = s, SetAppearance = new O.SetAppearance { Appearance = new O.Appearance { BodyColor = new O.Color { R = 0.1f, G = 0.9f, B = 0.1f, A = 1 } } } }, N.ServerMessage.BodyOneofCase.AvatarUpdated, "appearance");
        before = a.Frames.Count;
        var far = new O.ClientMessage { Seq = 0, AvatarState = new O.AvatarState { Transform = new O.AvatarTransform { Position = V(200, 0, 200), MoveMode = O.MoveMode.Walk } } };
        await a.SendRaw(far.ToByteArray());
        await a.WaitFor(m => m.BodyCase == N.ServerMessage.BodyOneofCase.AvatarCorrection, "the correction", before);
        await b.SendRaw(new N.ClientMessage { MoveTo = new N.MoveTo { Target = new N.Vec3 { X = 3, Y = 0, Z = 3 }, Mode = N.MoveMode.Walk } }.ToByteArray());
        await a.WaitFor(m => m.AvatarStates?.States.Any(e => e.AvatarId == bWelcome.AvatarId) == true, "B's AvatarStates");

        // Inventory: take the scripted object, list, read its script, place a copy (its ObjectInfo carries origin),
        // wear and take off, rename, delete.
        var taken = (await a.Expect(s => new O.ClientMessage { Seq = s, InventoryTake = new O.InventoryTake { ObjectId = two } }, N.ServerMessage.BodyOneofCase.InventoryUpdated, "take")).InventoryUpdated.Item;
        await a.Expect(s => new O.ClientMessage { Seq = s, InventoryRequest = new O.InventoryRequest() }, N.ServerMessage.BodyOneofCase.InventoryList, "inventory");
        await a.Expect(s => new O.ClientMessage { Seq = s, InventoryScriptGet = new O.InventoryScriptGet { ItemId = taken.Id } }, N.ServerMessage.BodyOneofCase.InventoryScript, "inventory script");
        var placed = await a.Request(s => new O.ClientMessage { Seq = s, InventoryPlace = new O.InventoryPlace { ItemId = taken.Id, Position = V(-3, 0.5f, 4) } }, "place");
        if (placed.BodyCase == N.ServerMessage.BodyOneofCase.Error) throw new Exception("place: " + placed);
        await a.Expect(s => new O.ClientMessage { Seq = s, InventoryWear = new O.InventoryWear { ItemId = taken.Id, Point = O.AttachPoint.Head } }, N.ServerMessage.BodyOneofCase.AvatarWorn, "wear");
        await a.Expect(s => new O.ClientMessage { Seq = s, InventoryTakeOff = new O.InventoryTakeOff { ItemId = taken.Id } }, N.ServerMessage.BodyOneofCase.AvatarWorn, "take off");
        await a.Expect(s => new O.ClientMessage { Seq = s, InventoryRename = new O.InventoryRename { ItemId = taken.Id, Name = "kept" } }, N.ServerMessage.BodyOneofCase.InventoryUpdated, "rename");
        await a.Expect(s => new O.ClientMessage { Seq = s, InventoryDelete = new O.InventoryDelete { ItemId = taken.Id } }, N.ServerMessage.BodyOneofCase.InventoryRemoved, "inventory delete");

        // Assets.
        await a.Expect(s => new O.ClientMessage { Seq = s, AssetPut = new O.AssetPut { Name = "compat-dot", Data = ByteString.CopyFrom(Png) } }, N.ServerMessage.BodyOneofCase.Ack, "asset put");
        await a.Expect(s => new O.ClientMessage { Seq = s, AssetGet = new O.AssetGet { Name = "compat-dot" } }, N.ServerMessage.BodyOneofCase.AssetData, "asset get");

        // An error, and an ordinary delete.
        await a.Expect(s => new O.ClientMessage { Seq = s, ObjectDelete = new O.ObjectDelete { Id = 999999 } }, N.ServerMessage.BodyOneofCase.Error, "delete unknown");
        await a.Expect(s => new O.ClientMessage { Seq = s, ObjectDelete = new O.ObjectDelete { Id = one } }, N.ServerMessage.BodyOneofCase.ObjectDeleted, "delete");

        // B (current schema) makes a box and deletes it with the guarded delete; A sees both. Then a guarded delete
        // with the wrong member set is refused to B.
        ulong bs = (await b.Expect(s => new N.ClientMessage { Seq = s, ObjectCreate = new N.ObjectCreate { Spec = new N.ObjectSpec { Name = "b", Shape = N.Shape.Sphere, Position = new N.Vec3 { X = 5, Y = 0.5f, Z = 5 }, Scale = new N.Vec3 { X = 1, Y = 1, Z = 1 }, Rotation = new N.Quat { W = 1 }, Color = new N.Color { R = 1, G = 1, B = 1, A = 1 } } } }, N.ServerMessage.BodyOneofCase.ObjectCreated, "B create")).ObjectCreated.Object.Id;
        await b.Expect(s => new N.ClientMessage { Seq = s, ObjectDeleteGuarded = new N.ObjectDeleteGuarded { Id = bs, ExpectedIds = { bs, 424242 } } }, N.ServerMessage.BodyOneofCase.Error, "B guarded mismatch");
        await b.Expect(s => new N.ClientMessage { Seq = s, ObjectDeleteGuarded = new N.ObjectDeleteGuarded { Id = bs, ExpectedIds = { bs } } }, N.ServerMessage.BodyOneofCase.ObjectDeleted, "B guarded delete");
        await a.WaitFor(m => m.ObjectDeleted?.Id == bs, "B's deletion seen by A");

        // The owner kicks B: B gets Kicked, A sees B leave.
        await a.Request(s => new O.ClientMessage { Seq = s, Admin = new O.Admin { Kick = new O.Admin.Types.Kick { UserId = bWelcome.UserId, Reason = "compat test" } } }, "kick");
        await b.WaitFor(m => m.BodyCase == N.ServerMessage.BodyOneofCase.Kicked, "B kicked");
        await a.WaitFor(m => m.AvatarLeft?.AvatarId == bWelcome.AvatarId, "B's AvatarLeft");

        // A barrier: everything sent before is in.
        await a.Expect(s => new O.ClientMessage { Seq = s, Observe = new O.Observe { Radius = 0.01f } }, N.ServerMessage.BodyOneofCase.Observation, "barrier");
        await a.Close();
        await b.Close();

        // Check every frame.
        var seen = new SortedDictionary<string, int>();
        int total = 0, withOrigin = 0, problems = 0;
        foreach (var (label, frame) in a.Frames.Select(f => ("A", f)).Concat(b.Frames.Select(f => ("B", f))))
        {
            total++;
            N.ServerMessage cur = N.ServerMessage.Parser.ParseFrom(frame);
            O.ServerMessage old;
            try { old = O.ServerMessage.Parser.ParseFrom(frame); }
            catch (Exception e) { problems++; Console.WriteLine($"{label} frame {total}: the old types cannot parse it: {e.Message}"); continue; }
            string kind = cur.BodyCase.ToString();
            seen[kind] = seen.TryGetValue(kind, out var n) ? n + 1 : 1;
            if (old.BodyCase.ToString() != kind)
            {
                problems++; Console.WriteLine($"{label} frame {total}: old body {old.BodyCase}, current {kind}");
                continue;
            }
            if (!N.ServerMessage.Parser.ParseFrom(old.ToByteArray()).Equals(cur))
            {
                problems++; Console.WriteLine($"{label} frame {total} ({kind}): the old message lost data on re-encoding");
            }
            var stripped = cur.Clone();
            if (StripOrigin(stripped)) withOrigin++;
            string oldJson = JsonFormatter.Default.Format(old), curJson = JsonFormatter.Default.Format(stripped);
            if (oldJson != curJson)
            {
                problems++; Console.WriteLine($"{label} frame {total} ({kind}): old reads {oldJson}\n  current reads {curJson}");
            }
        }
        var missing = N.ServerMessage.Descriptor.Oneofs[0].Fields.Select(f => f.PropertyName).Where(k => !seen.ContainsKey(k)).ToList();
        Console.WriteLine($"frames: {total} (A {a.Frames.Count}, B {b.Frames.Count}); with ObjectInfo.origin: {withOrigin}; problems: {problems}");
        Console.WriteLine("kinds: " + string.Join(", ", seen.Select(kv => $"{kv.Key} {kv.Value}")));
        if (missing.Count > 0) Console.WriteLine("kinds never received: " + string.Join(", ", missing));
        bool ok = problems == 0 && missing.Count == 0 && withOrigin > 0 && seen.Count > 0;
        Console.WriteLine(ok ? "old-csharp: every message decoded" : "old-csharp: FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>Clears ObjectInfo.origin everywhere the server puts an object; true if any was set.</summary>
    static bool StripOrigin(N.ServerMessage m)
    {
        bool any = false;
        void Strip(N.ObjectInfo o) { if (o?.Origin != null) { any = true; o.Origin = null; } }
        switch (m.BodyCase)
        {
            case N.ServerMessage.BodyOneofCase.Snapshot: foreach (var o in m.Snapshot.Objects) Strip(o); break;
            case N.ServerMessage.BodyOneofCase.ObjectCreated: Strip(m.ObjectCreated.Object); break;
            case N.ServerMessage.BodyOneofCase.ObjectUpdated: Strip(m.ObjectUpdated.Object); break;
            case N.ServerMessage.BodyOneofCase.Observation: foreach (var s in m.Observation.Objects) Strip(s.Object); break;
        }
        return any;
    }
}
