using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;
using UI = Tinyverse.UI;

namespace Tinyverse.Bootstrap.Tests
{
    public sealed class ProtoConvertTests
    {
        [Test]
        public void Vectors_RoundTrip()
        {
            var v = new Vector3(1.5f, -2.25f, 1000.125f);
            Assert.AreEqual(v, ProtoConvert.ToVector3(ProtoConvert.ToProto(v)));
            Assert.AreEqual(Vector3.zero, ProtoConvert.ToVector3(null));
        }

        [Test]
        public void Quaternions_RoundTrip_AndZeroIsIdentity()
        {
            var q = Quaternion.Euler(10f, 200f, -35f);
            var back = ProtoConvert.ToQuaternion(ProtoConvert.ToProto(q));
            Assert.AreEqual(q.x, back.x, 1e-6f);
            Assert.AreEqual(q.y, back.y, 1e-6f);
            Assert.AreEqual(q.z, back.z, 1e-6f);
            Assert.AreEqual(q.w, back.w, 1e-6f);
            Assert.AreEqual(Quaternion.identity, ProtoConvert.ToQuaternion(new P.Quat()));
            Assert.AreEqual(Quaternion.identity, ProtoConvert.ToQuaternion(null));
        }

        [Test]
        public void Colours_AreUnchanged_NoColourSpaceConversion()
        {
            var c = new Color(1f, 0.5019608f, 0f, 0.25f); // #ff8000 at 25 %
            var p = ProtoConvert.ToProto(c);
            Assert.AreEqual(1f, p.R);
            Assert.AreEqual(0.5019608f, p.G);
            Assert.AreEqual(0f, p.B);
            Assert.AreEqual(0.25f, p.A);
            Assert.AreEqual(c, ProtoConvert.ToColor(p));
        }

        [TestCase(0f)]
        [TestCase(90f)]
        [TestCase(181.5f)]
        [TestCase(359.9f)]
        public void Yaw_PassesThroughUnchanged(float yaw)
        {
            var pose = new AvatarPose(new Vector3(1, 2, 3), yaw, new Vector3(0, 0, 4), MoveKind.Run, "run");
            var t = ProtoConvert.ToProto(pose);
            Assert.AreEqual(yaw, t.Yaw);
            var back = ProtoConvert.ToPose(t);
            Assert.AreEqual(yaw, back.Yaw);
            Assert.AreEqual(pose.Position, back.Position);
            Assert.AreEqual(pose.Velocity, back.Velocity);
            Assert.AreEqual(MoveKind.Run, back.Mode);
            Assert.AreEqual("run", back.Animation);
            Assert.AreEqual(P.MoveMode.Run, t.MoveMode);
        }

        [Test]
        public void Shapes_EveryValue()
        {
            Assert.AreEqual(PrimShape.Box, ProtoConvert.ToPrimShape(P.Shape.Unspecified));
            foreach (PrimShape s in Enum.GetValues(typeof(PrimShape)))
            {
                Assert.AreEqual(s, ProtoConvert.ToPrimShape(ProtoConvert.ToProto(s)));
                Assert.AreEqual(s, ProtoConvert.ToPrimShape(ProtoConvert.ToUI(s)));
                Assert.AreEqual(s.ToString(), ProtoConvert.ToUI(s).ToString());
            }
            foreach (P.Shape s in Enum.GetValues(typeof(P.Shape)))
                if (s != P.Shape.Unspecified) Assert.AreEqual(s, ProtoConvert.ToProto(ProtoConvert.ToPrimShape(s)));
        }

        [Test]
        public void Materials_EveryValue()
        {
            Assert.AreEqual(PrimMaterial.Matte, ProtoConvert.ToPrimMaterial(P.Material.Unspecified));
            foreach (PrimMaterial m in Enum.GetValues(typeof(PrimMaterial)))
            {
                Assert.AreEqual(m, ProtoConvert.ToPrimMaterial(ProtoConvert.ToProto(m)));
                Assert.AreEqual(m.ToString(), ProtoConvert.ToUI(m).ToString());
                Assert.AreEqual(m, ProtoConvert.ToPrimMaterial(ProtoConvert.ToUI(m)));
            }
            foreach (P.Material m in Enum.GetValues(typeof(P.Material)))
                if (m != P.Material.Unspecified) Assert.AreEqual(m, ProtoConvert.ToProto(ProtoConvert.ToPrimMaterial(m)));
        }

        [Test]
        public void MoveModes_Roles_Channels_States_EveryValue()
        {
            Assert.AreEqual(MoveKind.Walk, ProtoConvert.ToMoveKind(P.MoveMode.Unspecified));
            foreach (MoveKind m in Enum.GetValues(typeof(MoveKind)))
            {
                Assert.AreEqual(m, ProtoConvert.ToMoveKind(ProtoConvert.ToProto(m)));
                Assert.AreEqual(m.ToString(), ProtoConvert.ToUI(m).ToString());
            }

            Assert.AreEqual(UI.Role.Visitor, ProtoConvert.ToUI(P.Role.Unspecified));
            foreach (UI.Role r in Enum.GetValues(typeof(UI.Role)))
                Assert.AreEqual(r, ProtoConvert.ToUI(ProtoConvert.ToProto(r)));
            Assert.AreEqual(UI.Role.Owner, ProtoConvert.ToUI(P.Role.Owner));
            Assert.AreEqual(UI.Role.Builder, ProtoConvert.ToUI(P.Role.Builder));

            Assert.AreEqual(UI.ChatChannel.World, ProtoConvert.ToUI(P.ChatChannel.World));
            Assert.AreEqual(UI.ChatChannel.Local, ProtoConvert.ToUI(P.ChatChannel.Local));
            Assert.AreEqual(UI.ChatChannel.Local, ProtoConvert.ToUI(P.ChatChannel.Unspecified));
            Assert.AreEqual(P.ChatChannel.World, ProtoConvert.ToProto(UI.ChatChannel.World));
            Assert.AreEqual(P.ChatChannel.Local, ProtoConvert.ToProto(UI.ChatChannel.Local));

            Assert.AreEqual(UI.ConnectionState.Disconnected, ProtoConvert.ToUI(Net.ConnectionState.Disconnected));
            Assert.AreEqual(UI.ConnectionState.Connecting, ProtoConvert.ToUI(Net.ConnectionState.Connecting));
            Assert.AreEqual(UI.ConnectionState.Connecting, ProtoConvert.ToUI(Net.ConnectionState.Joining));
            Assert.AreEqual(UI.ConnectionState.Connected, ProtoConvert.ToUI(Net.ConnectionState.Connected));
            Assert.AreEqual(UI.ConnectionState.Reconnecting, ProtoConvert.ToUI(Net.ConnectionState.Reconnecting));

            Assert.IsTrue(ProtoConvert.IsAgent(P.ClientKind.Agent));
            Assert.IsFalse(ProtoConvert.IsAgent(P.ClientKind.Human));
        }

        [Test]
        public void Prims_RoundTripThroughSpec()
        {
            var d = new PrimData
            {
                Id = 42, OwnerId = "u1", Name = "door", Shape = PrimShape.Wedge, Material = PrimMaterial.Glass,
                Position = new Vector3(1, 2, 3), Rotation = Quaternion.Euler(0, 45, 0), Scale = new Vector3(2, 1, 0.5f),
                Color = new Color(1f, 0.5f, 0f, 0.8f), Solid = true, Locked = true,
            };
            var info = new P.ObjectInfo { Id = 42, OwnerId = "u1", Spec = ProtoConvert.ToSpec(d) };
            var back = ProtoConvert.ToPrim(info);
            Assert.AreEqual(d.Id, back.Id);
            Assert.AreEqual(d.OwnerId, back.OwnerId);
            Assert.AreEqual(d.Name, back.Name);
            Assert.AreEqual(d.Shape, back.Shape);
            Assert.AreEqual(d.Material, back.Material);
            Assert.AreEqual(d.Position, back.Position);
            Assert.AreEqual(d.Rotation, back.Rotation);
            Assert.AreEqual(d.Scale, back.Scale);
            Assert.AreEqual(d.Color, back.Color);
            Assert.AreEqual(d.Solid, back.Solid);
            Assert.AreEqual(d.Locked, back.Locked);
        }

        [Test]
        public void Update_CarriesOnlyChangedFields()
        {
            var a = new PrimData { Id = 7, Name = "a", Position = Vector3.one, Rotation = Quaternion.identity, Scale = Vector3.one, Color = Color.red };
            var b = a;
            b.Position = new Vector3(2, 1, 1);
            b.Color = Color.blue;
            var u = ProtoConvert.ToUpdate(a, b);
            Assert.AreEqual(7ul, u.Id);
            Assert.IsNotNull(u.Position);
            Assert.IsNotNull(u.Color);
            Assert.IsNull(u.Rotation);
            Assert.IsNull(u.Scale);
            Assert.IsFalse(u.HasName);
            Assert.IsFalse(u.HasShape);
            Assert.IsFalse(u.HasMaterial);
            Assert.IsFalse(u.HasSolid);
            Assert.IsFalse(u.HasLocked);
        }

        [Test]
        public void Update_AlsoCarriesWhatDiffersFromTheUnechoedUpdate()
        {
            var world = new PrimData { Id = 7, Name = "a", Mesh = "pieta", Position = Vector3.one, Rotation = Quaternion.identity, Scale = Vector3.one, Color = Color.red };
            var cleared = world;
            cleared.Mesh = "";
            // An undo sent before the clear's echo: the world still shows "pieta", but the server will have "".
            var undo = ProtoConvert.ToUpdate(world, world, cleared);
            Assert.IsTrue(undo.HasMesh, "the mesh goes back even though the world's copy already shows it");
            Assert.AreEqual("pieta", undo.Mesh);
            Assert.IsFalse(undo.HasName);
            Assert.IsNull(undo.Position);
            Assert.IsFalse(ProtoConvert.ToUpdate(world, world, null).HasMesh, "nothing pending: only what differs from the world");

            // Both differences are carried, each with the new value.
            var moved = cleared;
            moved.Position = new Vector3(2, 1, 1);
            var next = moved;
            next.Color = Color.blue;
            var u = ProtoConvert.ToUpdate(world, next, moved);
            Assert.IsTrue(u.HasMesh);
            Assert.AreEqual("", u.Mesh);
            Assert.AreEqual(2f, u.Position.X);
            Assert.IsNotNull(u.Color);
            Assert.IsFalse(u.HasName);
        }

        [Test]
        public void Look_UsesAppearance_OrAStableColourFromTheUserId()
        {
            var derived = ProtoConvert.ToLook(null, "user-a").BodyColor;
            Assert.AreEqual(derived, ProtoConvert.ToLook(new P.Appearance(), "user-a").BodyColor);
            Assert.AreEqual(BodyColors.ForUser("user-a"), derived);
            Assert.AreNotEqual(BodyColors.ForUser("user-a"), BodyColors.ForUser("user-b"));
            // A left-out colour arrives all-zero (not chosen); white is a real choice.
            var zero = new P.Appearance { BodyColor = new P.Color() };
            Assert.AreEqual(derived, ProtoConvert.ToLook(zero, "user-a").BodyColor);
            var white = new P.Appearance { BodyColor = new P.Color { R = 1, G = 1, B = 1, A = 1 } };
            Assert.AreEqual(Color.white, ProtoConvert.ToLook(white, "user-a").BodyColor);
            var chosen = new P.Appearance { BodyColor = new P.Color { R = 0.2f, G = 0.4f, B = 0.6f, A = 1 } };
            Assert.AreEqual(new Color(0.2f, 0.4f, 0.6f, 1f), ProtoConvert.ToLook(chosen, "user-a").BodyColor);
        }

        [Test]
        public void Limits_FromWelcome()
        {
            var l = ProtoConvert.ToMoveLimits(new P.Limits { WalkSpeed = 3, RunSpeed = 7, FlySpeed = 12 },
                new P.WorldInfo { BoundsMin = new P.Vec3 { X = -10, Y = -1, Z = -10 }, BoundsMax = new P.Vec3 { X = 10, Y = 50, Z = 10 } });
            Assert.AreEqual(3f, l.WalkSpeed);
            Assert.AreEqual(7f, l.RunSpeed);
            Assert.AreEqual(12f, l.FlySpeed);
            Assert.AreEqual(new Vector3(-10, -1, -10), l.BoundsMin);
            Assert.AreEqual(new Vector3(10, 50, 10), l.BoundsMax);
            var d = ProtoConvert.ToMoveLimits(null, null);
            Assert.AreEqual(MoveLimits.Default.WalkSpeed, d.WalkSpeed);
        }

        [Test]
        public void ChatEntries_BecomeLines()
        {
            var line = ProtoConvert.ToChatLine(new P.ChatEntry
            {
                SenderName = "Scout", SenderKind = P.ClientKind.Agent, Channel = P.ChatChannel.World, Text = "hi", TimestampMs = 1_700_000_000_000,
            });
            Assert.AreEqual("Scout", line.SenderName);
            Assert.IsTrue(line.SenderIsAgent);
            Assert.AreEqual(UI.ChatChannel.World, line.Channel);
            Assert.AreEqual("hi", line.Text);
            Assert.AreEqual(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000).LocalDateTime, line.Time);
        }
    }

    public sealed class PermissionTests
    {
        [TestCase(P.Role.Visitor, false)]
        [TestCase(P.Role.Unspecified, false)]
        [TestCase(P.Role.Builder, true)]
        [TestCase(P.Role.Owner, true)]
        public void CanBuild(P.Role role, bool expected) => Assert.AreEqual(expected, Permissions.CanBuild(role));

        // role, own object, locked → may edit
        [TestCase(P.Role.Visitor, true, false, false)]
        [TestCase(P.Role.Visitor, false, false, false)]
        [TestCase(P.Role.Builder, true, false, true)]
        [TestCase(P.Role.Builder, true, true, true)]
        [TestCase(P.Role.Builder, false, false, true)]
        [TestCase(P.Role.Builder, false, true, false)]
        [TestCase(P.Role.Owner, false, true, true)]
        [TestCase(P.Role.Owner, true, true, true)]
        public void CanEdit(P.Role role, bool own, bool locked, bool expected) =>
            Assert.AreEqual(expected, Permissions.CanEdit(role, "me", own ? "me" : "other", locked));

        [Test]
        public void CanLock()
        {
            Assert.IsTrue(Permissions.CanLock(P.Role.Owner, "me", "other"));
            Assert.IsTrue(Permissions.CanLock(P.Role.Builder, "me", "me"));
            Assert.IsFalse(Permissions.CanLock(P.Role.Builder, "me", "other"));
            Assert.IsFalse(Permissions.CanLock(P.Role.Visitor, "me", "me"));
            Assert.IsFalse(Permissions.CanEdit(P.Role.Builder, "", "", true), "an empty user id owns nothing");
        }
    }

    public sealed class ErrorTextTests
    {
        [Test]
        public void APasswordRefusalSaysWhichItIsWithoutRepeatingTheServer()
        {
            Assert.AreEqual("Wrong password for this world.",
                ErrorText.DescribeConnect(P.ErrorCode.AuthFailed, "wrong password", sentPassword: true));
            Assert.AreEqual("This world needs a password. Enter it under Password.",
                ErrorText.DescribeConnect(P.ErrorCode.AuthFailed, "this world needs a password; set `password` in Hello", sentPassword: false));
        }

        [Test]
        public void OtherConnectRefusalsReadAsBefore()
        {
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.Banned, "banned by a world owner"),
                ErrorText.DescribeConnect(P.ErrorCode.Banned, "banned by a world owner", sentPassword: true));
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.WorldFull, ""),
                ErrorText.DescribeConnect(P.ErrorCode.WorldFull, "", sentPassword: false));
        }

        [Test]
        public void EveryCode_HasItsOwnSentence()
        {
            var codes = Enum.GetValues(typeof(P.ErrorCode)).Cast<P.ErrorCode>().ToList();
            var sentences = codes.Select(ErrorText.Describe).ToList();
            foreach (var s in sentences)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(s));
                Assert.IsTrue(s.EndsWith("."), s);
            }
            Assert.AreEqual(codes.Count, sentences.Distinct().Count(), "sentences are distinct");
            StringAssert.Contains("password", ErrorText.Describe(P.ErrorCode.AuthFailed));
            Assert.AreEqual(ErrorText.Describe(P.ErrorCode.NotFound) + " (object 9)", ErrorText.Describe(P.ErrorCode.NotFound, "object 9"));
            // A refused value: the server's reason is the message.
            Assert.AreEqual("An image is at most 1024 by 1024 pixels, got 1280 by 720.",
                ErrorText.Describe(P.ErrorCode.InvalidArgument, "an image is at most 1024 by 1024 pixels, got 1280 by 720"));
            Assert.AreEqual("The name is too long.", ErrorText.Describe(P.ErrorCode.InvalidArgument, "  The name is too long. "));
            Assert.AreEqual("That value is not allowed.", ErrorText.Describe(P.ErrorCode.InvalidArgument, ""));
        }
    }

    public sealed class CommandLineTests
    {
        [Test]
        public void ParsesEveryOption()
        {
            var c = CommandLine.Parse(new[]
            {
                "player", "-logFile", "x.log", "--connect", "192.168.1.5", "--name", "Ann", "--password=pw",
                "--screenshot-dir", "/tmp/s", "--screenshot-every", "2.5", "--quit-after", "30", "--demo-walk", "--demo-build", "--demo-swim",
                "--fresh-profile", "/tmp/p", "--screenshot-tour",
            }, skipFirst: true);
            CollectionAssert.IsEmpty(c.Errors);
            Assert.AreEqual("192.168.1.5", c.ConnectAddress);
            Assert.AreEqual("Ann", c.Name);
            Assert.AreEqual("pw", c.Password);
            Assert.AreEqual("/tmp/s", c.ScreenshotDirectory);
            Assert.AreEqual(2.5f, c.ScreenshotEvery);
            Assert.AreEqual(30f, c.QuitAfter);
            Assert.IsTrue(c.DemoWalk);
            Assert.IsTrue(c.DemoBuild);
            Assert.IsTrue(c.DemoSwim);
            Assert.IsTrue(c.ScreenshotTour);
            Assert.AreEqual("/tmp/p", c.ProfileDirectory);
            Assert.IsNull(c.HostWorldDirectory);
        }

        [Test]
        public void Host_WithPort()
        {
            var c = CommandLine.Parse(new[] { "--host", "/w", "--port", "9000" });
            Assert.AreEqual("/w", c.HostWorldDirectory);
            Assert.AreEqual(9000, c.Port);
        }

        [Test]
        public void Host_WithTemplate_AndScreenshotViews()
        {
            var c = CommandLine.Parse(new[] { "--host", "/w", "--template", "island", "--screenshot-views", "1,1.7,-3,90,10; -4.5,2,0,-45,-5 ;bad" });
            Assert.AreEqual("island", c.Template);
            Assert.AreEqual(2, c.ScreenshotViews.Count);
            Assert.AreEqual(new Vector3(-4.5f, 2f, 0f), c.ScreenshotViews[1].Position);
            Assert.AreEqual(-45f, c.ScreenshotViews[1].Yaw);
            Assert.AreEqual(-5f, c.ScreenshotViews[1].Pitch);
            Assert.AreEqual(1, c.Errors.Count, string.Join("; ", c.Errors));
            StringAssert.Contains("bad", c.Errors[0]);
        }

        [Test]
        public void BenchmarkView_TakesSeconds()
        {
            Assert.AreEqual(90f, CommandLine.Parse(new[] { "--benchmark-view", "90" }).BenchmarkView);
            Assert.AreEqual(0f, CommandLine.Parse(new string[0]).BenchmarkView);
            var bad = CommandLine.Parse(new[] { "--benchmark-view", "-3" });
            Assert.AreEqual(0f, bad.BenchmarkView);
            StringAssert.StartsWith("--benchmark-view", bad.Errors.Single());
        }

        [Test]
        public void APhoneDevelopmentBuild_TakesOnlyTheBenchmarkView_FromItsLaunchExtra()
        {
            var c = CommandLine.ForPhoneDevelopment("--connect wss://elsewhere:7777 --token-file /sdcard/t --benchmark-view 75 --screenshot-dir /sdcard/x --demo-build");
            Assert.AreEqual(75f, c.BenchmarkView);
            Assert.IsNull(c.ConnectAddress);
            Assert.IsNull(c.TokenFile);
            Assert.IsNull(c.ScreenshotDirectory);
            Assert.IsFalse(c.DemoBuild);
            Assert.IsEmpty(c.Errors);

            Assert.AreEqual(0f, CommandLine.ForPhoneDevelopment(null).BenchmarkView);
            Assert.AreEqual(0f, CommandLine.ForPhoneDevelopment("  ").BenchmarkView);
            var bad = CommandLine.ForPhoneDevelopment("--port nope --benchmark-view soon");
            Assert.AreEqual(0f, bad.BenchmarkView);
            Assert.AreEqual(1, bad.Errors.Count, string.Join("; ", bad.Errors));
            StringAssert.StartsWith("--benchmark-view", bad.Errors[0]);
        }

        [Test]
        public void BadValues_AreReported()
        {
            var c = CommandLine.Parse(new[] { "--port", "99999", "--quit-after", "soon", "--connect" });
            Assert.AreEqual(3, c.Errors.Count, string.Join("; ", c.Errors));
            Assert.IsNull(c.Port);
            Assert.AreEqual(0f, c.QuitAfter);
            Assert.IsNull(c.ConnectAddress);
            Assert.AreEqual(1, CommandLine.Parse(new[] { "--connect", "a", "--host", "b" }).Errors.Count);
        }

        [Test]
        public void Empty_IsFine()
        {
            var c = CommandLine.Parse(new string[0]);
            CollectionAssert.IsEmpty(c.Errors);
            Assert.IsFalse(c.DemoWalk);
            Assert.IsFalse(c.DemoSwim);
        }
    }

    public sealed class SettingsStoreTests
    {
        string dir;

        [SetUp]
        public void SetUp()
        {
            dir = Path.Combine(Path.GetTempPath(), "tv-settings-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        [Test]
        public void Missing_ReadsAsDefaults()
        {
            var s = new SettingsStore(dir).Load();
            Assert.AreEqual(UI.ClientSettings.Default.FieldOfView, s.client.FieldOfView);
            Assert.AreEqual("", s.lastName);
        }

        [Test]
        public void SaveAndLoad_RoundTrip()
        {
            var store = new SettingsStore(dir);
            var s = store.Load();
            s.client.MouseSensitivity = 2.5f;
            s.client.InvertY = true;
            s.client.FieldOfView = 90f;
            s.client.QualityIndex = 1;
            s.client.Fullscreen = true;
            s.client.MasterVolume = 0.3f;
            s.client.UIScale = 1.25f;
            s.lastName = "Ann";
            s.lastAddress = "myhost:9000";
            s.bodyColor = "#336699";
            store.Save(s);

            var loaded = new SettingsStore(dir).Load();
            Assert.AreEqual(2.5f, loaded.client.MouseSensitivity);
            Assert.IsTrue(loaded.client.InvertY);
            Assert.AreEqual(90f, loaded.client.FieldOfView);
            Assert.AreEqual(1, loaded.client.QualityIndex);
            Assert.IsTrue(loaded.client.Fullscreen);
            Assert.AreEqual(0.3f, loaded.client.MasterVolume);
            Assert.AreEqual(1.25f, loaded.client.UIScale);
            Assert.AreEqual("Ann", loaded.lastName);
            Assert.AreEqual("myhost:9000", loaded.lastAddress);
            Assert.AreEqual(new Color(0.2f, 0.4f, 0.6f, 1f), SettingsStore.ParseBodyColor(loaded.bodyColor));
        }

        [Test]
        public void AmbientOcclusion_IsOffByDefault_RoundTrips_AndOldFilesReadAsOff()
        {
            Assert.IsFalse(UI.ClientSettings.Default.AmbientOcclusion, "off by default");
            Assert.IsFalse(new SettingsStore(dir).Load().client.AmbientOcclusion, "no file reads as off");

            var store = new SettingsStore(dir);
            var s = store.Load();
            s.client.AmbientOcclusion = true;
            store.Save(s);
            Assert.IsTrue(new SettingsStore(dir).Load().client.AmbientOcclusion, "saved on, loaded on");
            s.client.AmbientOcclusion = false;
            store.Save(s);
            Assert.IsFalse(new SettingsStore(dir).Load().client.AmbientOcclusion, "saved off, loaded off");

            // A file written before the setting existed has no such field.
            File.WriteAllText(Path.Combine(dir, SettingsStore.FileName),
                "{\"client\":{\"MouseSensitivity\":1.5,\"InvertY\":true,\"FieldOfView\":80,\"QualityIndex\":0,\"Fullscreen\":false,\"MasterVolume\":0.5,\"UIScale\":1,\"HideViewCube\":false}}");
            var old = new SettingsStore(dir).Load();
            Assert.IsFalse(old.client.AmbientOcclusion, "an old settings file reads as off");
            Assert.IsTrue(old.client.InvertY, "and the rest of the old file is read");
        }

        [Test]
        public void Corrupt_ReadsAsDefaults_AndOutOfRangeIsClamped()
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), "{ not json");
            Assert.AreEqual(UI.ClientSettings.Default.UIScale, new SettingsStore(dir).Load().client.UIScale);

            var c = UI.ClientSettings.Default;
            c.FieldOfView = 500f;
            c.UIScale = 0.1f;
            c.MasterVolume = float.NaN;
            c.QualityIndex = -3;
            var s = SettingsStore.Sanitise(c);
            Assert.AreEqual(UI.SettingsPanel.MaxFov, s.FieldOfView);
            Assert.AreEqual(UI.SettingsPanel.MinUIScale, s.UIScale);
            Assert.AreEqual(UI.ClientSettings.Default.MasterVolume, s.MasterVolume);
            Assert.AreEqual(0, s.QualityIndex);
            Assert.IsNull(SettingsStore.ParseBodyColor(""));
            Assert.IsNull(SettingsStore.ParseBodyColor("nonsense"));
        }
    }

    public sealed class AvatarStateSenderTests
    {
        static AvatarPose At(float x) => new AvatarPose(new Vector3(x, 0, 0), 0f);

        [Test]
        public void Moving_SendsAt15Hz_Idle_At1Hz_AndTheStopAtOnce()
        {
            var s = new AvatarStateSender();
            double t = 0;
            int sent = 0;
            // One second of movement at 60 fps.
            for (int i = 0; i < 60; i++, t += 1 / 60.0)
                if (s.ShouldSend(At(i * 0.05f), t)) sent++;
            Assert.That(sent, Is.InRange(14, 16), "about 15 per second while moving");

            // Stopped: the first unchanged frame after a send goes out at once.
            var still = At(60 * 0.05f);
            Assert.IsTrue(s.ShouldSend(still, t) || s.ShouldSend(still, t + 1 / 60.0));
            t += 2 / 60.0;
            int idle = 0;
            for (int i = 0; i < 300; i++, t += 1 / 60.0)
                if (s.ShouldSend(still, t)) idle++;
            Assert.That(idle, Is.InRange(4, 6), "about once a second while idle");
        }

        [Test]
        public void FirstPose_AndAfterReset_SendImmediately()
        {
            var s = new AvatarStateSender();
            Assert.IsTrue(s.ShouldSend(At(0), 0));
            Assert.IsFalse(s.ShouldSend(At(0), 0.01));
            s.Reset();
            Assert.IsTrue(s.ShouldSend(At(0), 0.02));
        }
    }

    public sealed class TemplateGlueTests
    {
        [Test]
        public void TheTemplateGoesToInit_OnlyForANewWorld()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tv-glue-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                var form = new UI.HostSettings { WorldName = "W", WorldFolder = Path.Combine(dir, "new"), Port = 7878, Template = " island " };
                Assert.AreEqual("island", HostingController.ToHostSettings(form).Template);
                form.Template = "";
                Assert.IsNull(HostingController.ToHostSettings(form).Template, "empty: the server's default");

                Directory.CreateDirectory(Path.Combine(dir, "old"));
                File.WriteAllText(Path.Combine(dir, "old", "world.toml"), "name = \"Old\"\n");
                form.WorldFolder = Path.Combine(dir, "old");
                form.Template = "room";
                Assert.IsNull(HostingController.ToHostSettings(form).Template, "an existing world opens as it is");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        [Test]
        public void TemplatesBecomeHostScreenChoices()
        {
            var choices = HostingController.ToChoices(new[]
            {
                new Tinyverse.Host.WorldTemplate("empty", "Empty", "Nothing.", 0),
                new Tinyverse.Host.WorldTemplate("town", "Town", "A square.", 300),
            });
            Assert.AreEqual(new[] { "empty", "town" }, choices.Select(c => c.Name).ToArray());
            Assert.AreEqual("Town", choices[1].Title);
            Assert.AreEqual("A square.", choices[1].Description);
            Assert.IsEmpty(HostingController.ToChoices(null));
        }

        [Test]
        public void TheGroundPresetReachesTheEnvironment()
        {
            var env = ProtoConvert.ToEnvironment(new P.WorldInfo { Ground = "water", Sky = "day", GroundSize = 512 });
            Assert.AreEqual("water", env.Ground);
            Assert.AreEqual("", ProtoConvert.ToEnvironment(new P.WorldInfo()).Ground ?? "");
        }
    }
    public sealed class OriginPermissionTests
    {
        [Test]
        public void LegacyAbsenceAndExplicitFalseOriginRemainDistinct()
        {
            var legacy = ProtoConvert.ToPrim(new P.ObjectInfo { OwnerId = "maker" });
            Assert.IsFalse(legacy.Origin.HasValue);
            Assert.AreEqual("maker", legacy.EffectiveOrigin.CreatorId);
            Assert.IsTrue(legacy.EffectiveOrigin.Copy && legacy.EffectiveOrigin.Transfer && legacy.EffectiveOrigin.Modify);
            var current = ProtoConvert.ToPrim(new P.ObjectInfo { OwnerId = "holder", Origin = new P.ObjectOrigin { CreatorId = "maker" } });
            Assert.IsTrue(current.Origin.HasValue);
            Assert.IsFalse(current.EffectiveOrigin.Copy || current.EffectiveOrigin.Transfer || current.EffectiveOrigin.Modify);
        }

        [Test]
        public void AllFlagsRespectCreatorHolderAndCurrentRole()
        {
            for (int bits = 0; bits < 8; bits++)
            {
                var data = new PrimData { OwnerId = "holder", Origin = new PrimOrigin
                { CreatorId = "maker", Copy = (bits & 1) != 0, Transfer = (bits & 2) != 0, Modify = (bits & 4) != 0 } };
                Assert.AreEqual((bits & 4) != 0, Permissions.CanEdit(P.Role.Builder, "holder", data));
                Assert.AreEqual((bits & 1) != 0, Permissions.CanDuplicate(P.Role.Builder, "holder", data));
                Assert.IsTrue(Permissions.CanEdit(P.Role.Builder, "maker", data));
                Assert.IsTrue(Permissions.CanDuplicate(P.Role.Builder, "maker", data));
                Assert.IsTrue(Permissions.CanEdit(P.Role.Owner, "admin", data));
                Assert.IsFalse(Permissions.CanEdit(P.Role.Visitor, "maker", data));
                Assert.IsFalse(Permissions.CanDuplicate(P.Role.Visitor, "maker", data));
                Assert.AreEqual(bits == 7, Permissions.CanRestoreOrigin("maker", data));
                Assert.IsFalse(Permissions.CanRestoreOrigin("holder", data));
            }
        }
    }

}

namespace Tinyverse.Bootstrap.Tests
{
    public sealed class CameraViewRuleTests
    {
        static PrimData Prim(Color color, bool water = false) =>
            new PrimData { Id = 1, Color = color, Water = water, Solid = false, Scale = Vector3.one };

        [Test]
        public void AnOpaqueNonSolidObjectKeepsTheCameraOut()
        {
            Assert.That(WorldSession.HidesView(Prim(new Color(0.95f, 0.94f, 0.9f, 1f))), Is.True, "an awning");
        }

        [Test]
        public void WaterAndSeeThroughObjectsLetTheCameraThrough()
        {
            Assert.That(WorldSession.HidesView(Prim(new Color(0.2f, 0.4f, 0.8f, 1f), water: true)), Is.False, "water");
            Assert.That(WorldSession.HidesView(Prim(new Color(0.7f, 0.8f, 0.9f, 0.4f))), Is.False, "glass");
            Assert.That(WorldSession.HidesView(Prim(new Color(1f, 1f, 1f, 0f))), Is.False, "an invisible marker");
        }
    }
}
