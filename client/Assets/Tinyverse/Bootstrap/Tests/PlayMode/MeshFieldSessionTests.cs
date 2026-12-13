using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using P = Tinyverse.Proto;
using Kind = Tinyverse.Proto.ClientMessage.BodyOneofCase;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>
    /// The inspector's Mesh field (SPEC 22.2): like Picture, it is a name typed in the panel that sets the selected
    /// object's mesh with <c>ObjectUpdate.mesh</c>, with undo and redo; empty puts the plain shape back.
    /// As for Picture, a group's other members are only moved, resized and turned with the selected one.
    /// </summary>
    public sealed class MeshFieldSessionTests
    {
        const ulong Crate = 5;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            h = new FakeSessionHarness();
            h.Server.Objects.Add(FakeServer.Object(Crate, "Crate", new Vector3(1, 0.5f, 3)));
            yield return h.Join();
            yield return Wait.For(() => h.Session.Build != null && h.UI.Build != null, 5f, "the session");
            h.Session.SetBuildMode(true);
            h.Session.Build.Select(Crate);
            yield return Wait.For(() => h.UI.Build.HasSelection, 5f, "the crate to be selected");
        }

        [TearDown]
        public void TearDown()
        {
            h?.Dispose();
            MeshAssets.Clear();
        }

        Tinyverse.UI.BuildPanel Panel => h.UI.Build;
        TextField MeshField => Panel.Root.Q<TextField>("inspectorMesh");

        P.ObjectUpdate LastUpdate() => h.Server.Of(Kind.ObjectUpdate).Last().ObjectUpdate;
        int Updates() => h.Server.Of(Kind.ObjectUpdate).Count;

        /// <summary>
        /// The server's echo has reached the world. The field alone is not enough: an edit shows in it at once, before
        /// the echo, and the next edit's update only carries what differs from the world's copy. So an undo sent before
        /// the echo of a clear has arrived leaves the mesh out (the flaky failures at "undo puts the mesh back" and
        /// "redo clears it again").
        /// </summary>
        bool Echoed(string mesh) => MeshField.value == mesh && !h.Session.Build.HasUnconfirmedEdit(Crate);

        void Echo(string mesh)
        {
            var o = FakeServer.Object(Crate, "Crate", new Vector3(1, 0.5f, 3));
            o.Spec.Mesh = mesh;
            h.Server.Send(new P.ServerMessage { ObjectUpdated = new P.ObjectUpdated { Object = o, ByAvatarId = 7 } });
        }

        [UnityTest]
        public IEnumerator SettingTheMeshSendsAnUpdateWithTheNameAndTheFieldShowsIt()
        {
            Assert.That(MeshField, Is.Not.Null, "the panel has a Mesh field");
            Assert.That(MeshField.value, Is.Empty);
            Panel.CommitMesh("pieta");
            yield return Wait.For(() => Updates() == 1, 5f, "the update");
            Assert.That(LastUpdate().Id, Is.EqualTo(Crate));
            Assert.That(LastUpdate().HasMesh, Is.True);
            Assert.That(LastUpdate().Mesh, Is.EqualTo("pieta"));
            Assert.That(LastUpdate().HasTexture, Is.False, "only the mesh changes");
            Assert.That(MeshField.value, Is.EqualTo("pieta"));

            // Typing the same name again sends nothing.
            Panel.CommitMesh("pieta");
            yield return FakeSessionHarness.Frames(3);
            Assert.That(Updates(), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator SelectingAnObjectShowsItsMesh()
        {
            Echo("pieta");
            yield return Wait.For(() => MeshField.value == "pieta", 5f, "the field to show the object's mesh");
            h.Session.Build.Select(null);
            yield return Wait.For(() => !Panel.HasSelection, 5f, "nothing selected");
            h.Session.Build.Select(Crate);
            yield return Wait.For(() => Panel.HasSelection && MeshField.value == "pieta", 5f, "the mesh again");
        }

        [UnityTest]
        public IEnumerator ClearingTheMeshSendsAnEmptyName_AndUndoAndRedoRestoreAndRepeatIt()
        {
            Echo("pieta");
            yield return Wait.For(() => MeshField.value == "pieta", 5f, "the mesh to be shown");

            Panel.CommitMesh("");
            yield return Wait.For(() => Updates() == 1, 5f, "the clearing update");
            Assert.That(LastUpdate().HasMesh && LastUpdate().Mesh == "", "an empty name removes the mesh");
            Echo("");
            yield return Wait.For(() => Echoed(""), 5f, "the clearing echo");
            Assert.That(Panel.CanUndo);

            h.Session.Build.Undo();
            yield return Wait.For(() => Updates() == 2, 5f, "the undo's update");
            Assert.That(LastUpdate().Mesh, Is.EqualTo("pieta"), "undo puts the mesh back");
            Echo("pieta");
            yield return Wait.For(() => Echoed("pieta"), 5f, "the undo's echo");
            Assert.That(Panel.CanRedo);

            h.Session.Build.Redo();
            yield return Wait.For(() => Updates() == 3, 5f, "the redo's update");
            Assert.That(LastUpdate().HasMesh && LastUpdate().Mesh == "", "redo clears it again; sent: " + LastUpdate());
        }

        [UnityTest]
        public IEnumerator AnUndoBeforeTheClearingEchoStillPutsTheMeshBack()
        {
            Echo("pieta");
            yield return Wait.For(() => Echoed("pieta"), 5f, "the mesh to be shown");
            Panel.CommitMesh("");
            yield return Wait.For(() => Updates() == 1, 5f, "the clearing update");
            Assert.That(h.Session.Build.HasUnconfirmedEdit(Crate), Is.True, "the clear's echo has not arrived");
            h.Session.Build.Undo();
            yield return Wait.For(() => Updates() == 2, 5f, "the undo's update");
            Assert.That(LastUpdate().HasMesh && LastUpdate().Mesh == "pieta",
                "the undo's update carries the mesh, though the world's copy still shows it; sent: " + LastUpdate());
            Echo("");
            Echo("pieta");
            yield return Wait.For(() => Echoed("pieta"), 5f, "the server's echoes, the undo last");
        }

        [UnityTest]
        public IEnumerator ANameTooLongIsCut_AndNothingHappensWithoutASelection()
        {
            Panel.CommitMesh(new string('a', 60));
            yield return Wait.For(() => Updates() == 1, 5f, "the update");
            Assert.That(LastUpdate().Mesh.Length, Is.EqualTo(32));

            Panel.ClearSelection();
            Panel.CommitMesh("x");
            yield return FakeSessionHarness.Frames(3);
            Assert.That(Updates(), Is.EqualTo(1));
        }
    }

    /// <summary>A GLB uploaded from the panel and set on an object, on the real server (SPEC 22.4 checks it strictly).</summary>
    public sealed class MeshFieldRealServerTests
    {
        ServerFixture server;
        SessionHarness builder;
        Observer reader;
        string folder;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            server = new ServerFixture("MeshField", template: "empty");
            yield return server.Start();
            builder = new SessionHarness();
            reader = new Observer();
            folder = Path.Combine(Path.GetTempPath(), "mesh-field-" + System.Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
        }

        [TearDown]
        public void TearDown()
        {
            reader?.Dispose();
            builder?.Dispose();
            server?.Dispose();
            server?.AssertNothingLeft();
            if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
            MeshAssets.Clear();
        }

        [UnityTest]
        public IEnumerator AnUploadedMeshIsSetOnAnObjectThroughThePanelAndEveryoneSeesIt()
        {
            yield return builder.Join(server.Url, "Builder", server.OwnerToken);
            string helper = server.Tool("token", "create", "--name", "Helper", "--role", "builder", "--kind", "human", server.WorldDir);
            string helperToken = helper.Split('\n', '\r').Select(l => l.Trim())
                .First(l => l.StartsWith("token:")).Substring("token:".Length).Trim();
            yield return reader.Join(server.Url, "Helper", helperToken);
            reader.Conn.ObjectUpdated += (m, _) => reader.Objects[m.Object.Id] = m.Object;
            var panel = builder.UI.Build;

            string path = Path.Combine(folder, "tri.glb");
            File.WriteAllBytes(path, MeshSessionTests.Glb());
            builder.Session.UploadImage(path, "tri", panel);
            for (float waited = 0f; waited < 15f && !panel.UploadStatus.StartsWith("Uploaded"); waited += Time.unscaledDeltaTime)
                yield return null;
            Assert.That(panel.UploadStatus, Does.StartWith("Uploaded"), "the server to accept the mesh");

            var created = reader.Conn.RequestAsync(new P.ClientMessage
            {
                ObjectCreate = new P.ObjectCreate
                {
                    Spec = new P.ObjectSpec
                    {
                        Name = "statue", Shape = P.Shape.Box, Position = new P.Vec3 { X = 0, Y = 1, Z = -3 },
                        Scale = new P.Vec3 { X = 1, Y = 1, Z = 1 }, Color = new P.Color { R = 1, G = 1, B = 1, A = 1 },
                        Material = P.Material.Matte,
                    },
                },
            });
            yield return Wait.For(() => created.IsCompleted, 15f, "the create");
            ulong id = created.Result.ObjectCreated.Object.Id;
            yield return Wait.For(() => builder.Session.Build.TryGetShownData(id, out _), 15f, "the builder to see the object");
            builder.Session.SetBuildMode(true);
            builder.Session.Build.Select(id);
            yield return Wait.For(() => panel.HasSelection, 5f, "the object to be selected");

            panel.CommitMesh("tri");
            yield return Wait.For(() => reader.Objects.TryGetValue(id, out var o) && o.Spec.Mesh == "tri", 15f,
                "the server to store the mesh and tell the others");
            yield return Wait.For(() =>
            {
                var go = builder.Session.Objects.GetGameObject(id);
                return go != null && go.GetComponent<MeshFilter>().sharedMesh == MeshAssets.Get("tri");
            }, 5f, "the object to be drawn as the uploaded mesh");

            panel.CommitMesh("");
            yield return Wait.For(() => reader.Objects[id].Spec.Mesh == "", 15f, "the mesh to be removed");
        }
    }
}
