using System.Collections;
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
    /// Two edits of one object sent without waiting for the first reply (SPEC_ANDROID_RELEASE_FIXES AF4): each
    /// reply settles its own edit and its own history step, so a refusal of the older edit cannot take the newer
    /// accepted one's Undo with it.
    /// </summary>
    public sealed class OverlappingEditSessionTests
    {
        const ulong Crate = 5;
        FakeSessionHarness h;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            MeshAssets.Clear();
            h = new FakeSessionHarness();
            var crate = FakeServer.Object(Crate, "Crate", new Vector3(1, 0.5f, 3));
            crate.Spec.Mesh = "pieta";
            h.Server.Objects.Add(crate);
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
        Building.BuildController Build => h.Session.Build;
        System.Collections.Generic.List<P.ClientMessage> UpdateMessages => h.Server.Of(Kind.ObjectUpdate);

        void Echo(string mesh)
        {
            var o = FakeServer.Object(Crate, "Crate", new Vector3(1, 0.5f, 3));
            o.Spec.Mesh = mesh;
            h.Server.Send(new P.ServerMessage { ObjectUpdated = new P.ObjectUpdated { Object = o, ByAvatarId = 7 } });
        }

        void Refuse(uint seq) => h.Server.Send(new P.ServerMessage
        {
            ReplyTo = seq,
            Error = new P.Error { Code = P.ErrorCode.PermissionDenied, Message = "not allowed" },
        });

        void Accept(uint seq) => h.Server.Send(new P.ServerMessage { ReplyTo = seq, Ack = new P.Ack() });

        bool Shown(string mesh) => MeshField.value == mesh && Build.TryGetShownData(Crate, out var d) && d.Mesh == mesh;

        // Sends mesh edits "a" and "b" with no reply in between; returns both update seqs.
        IEnumerator SendTwoEdits(System.Action<uint, uint> seqs)
        {
            yield return Wait.For(() => Shown("pieta") && !Build.HasUnconfirmedEdit(Crate), 5f, "the original mesh");
            Panel.CommitMesh("a");
            yield return Wait.For(() => UpdateMessages.Count == 1, 5f, "the first update");
            Panel.CommitMesh("b");
            yield return Wait.For(() => UpdateMessages.Count == 2, 5f, "the second update");
            Assert.That(UpdateMessages[0].ObjectUpdate.Mesh, Is.EqualTo("a"));
            Assert.That(UpdateMessages[1].ObjectUpdate.Mesh, Is.EqualTo("b"));
            Assert.That(Build.History.UndoCount, Is.EqualTo(2));
            seqs(UpdateMessages[0].Seq, UpdateMessages[1].Seq);
        }

        [UnityTest]
        public IEnumerator AnOlderRefusalLeavesTheNewerAcceptedEditUndoable()
        {
            uint older = 0, newer = 0;
            yield return SendTwoEdits((a, b) => { older = a; newer = b; });

            Refuse(older);
            yield return Wait.For(() => Build.History.UndoCount == 1, 5f, "the refused edit to leave the history");
            Assert.That(Shown("b"), Is.True, "the newer edit stays shown after the older refusal; field: " + MeshField.value);
            Assert.That(Build.HasUnconfirmedEdit(Crate), Is.True, "and still awaits its echo");
            Assert.That(Build.History.UndoSteps[0].After.Mesh, Is.EqualTo("b"));
            Assert.That(Build.History.UndoSteps[0].Before.Mesh, Is.EqualTo("pieta"), "its undo goes back to the committed state");

            Accept(newer);
            Echo("b");
            yield return Wait.For(() => Shown("b") && !Build.HasUnconfirmedEdit(Crate), 5f, "the newer edit's echo");
            Assert.That(Panel.CanUndo, Is.True, "the accepted edit can be undone");
            Assert.That(Build.History.UndoCount, Is.EqualTo(1));

            Build.Undo();
            yield return Wait.For(() => UpdateMessages.Count == 3, 5f, "the undo's update");
            Assert.That(UpdateMessages[2].ObjectUpdate.HasMesh && UpdateMessages[2].ObjectUpdate.Mesh == "pieta",
                "undo sends the committed original, not the refused edit; sent: " + UpdateMessages[2].ObjectUpdate);
            Assert.That(MeshField.value, Is.EqualTo("pieta"));
            Accept(UpdateMessages[2].Seq);
            Echo("pieta");
            yield return Wait.For(() => Shown("pieta") && !Build.HasUnconfirmedEdit(Crate), 5f, "the undo's echo");
            Assert.That(Panel.CanRedo, Is.True);
            Assert.That(Build.History.RedoCount, Is.EqualTo(1));

            Build.Redo();
            yield return Wait.For(() => UpdateMessages.Count == 4, 5f, "the redo's update");
            Assert.That(UpdateMessages[3].ObjectUpdate.HasMesh && UpdateMessages[3].ObjectUpdate.Mesh == "b",
                "redo sends the accepted edit; sent: " + UpdateMessages[3].ObjectUpdate);
            Accept(UpdateMessages[3].Seq);
            Echo("b");
            yield return Wait.For(() => Shown("b") && !Build.HasUnconfirmedEdit(Crate), 5f, "the redo's echo");
            Assert.That(Panel.CanUndo, Is.True);
        }

        [UnityTest]
        public IEnumerator AnOlderRefusalAfterTheNewerEditIsEchoedStillLeavesItUndoable()
        {
            uint older = 0, newer = 0;
            yield return SendTwoEdits((a, b) => { older = a; newer = b; });
            Accept(newer);
            Echo("b");
            yield return Wait.For(() => Shown("b") && !Build.HasUnconfirmedEdit(Crate), 5f, "the newer edit's echo");

            Refuse(older);
            yield return Wait.For(() => Build.History.UndoCount == 1, 5f, "the refused edit to leave the history");
            Assert.That(Shown("b"), Is.True);
            Build.Undo();
            yield return Wait.For(() => UpdateMessages.Count == 3, 5f, "the undo's update");
            Assert.That(UpdateMessages[2].ObjectUpdate.Mesh, Is.EqualTo("pieta"));
        }

        [UnityTest]
        public IEnumerator RefusingTheNewestOutstandingEditShowsTheOlderOneAndKeepsItsUndo()
        {
            uint older = 0, newer = 0;
            yield return SendTwoEdits((a, b) => { older = a; newer = b; });

            Refuse(newer);
            yield return Wait.For(() => Build.History.UndoCount == 1, 5f, "the refused edit to leave the history");
            Assert.That(Shown("a"), Is.True, "the older, still outstanding edit is shown; field: " + MeshField.value);
            Assert.That(Build.History.UndoSteps[0].After.Mesh, Is.EqualTo("a"));

            Accept(older);
            Echo("a");
            yield return Wait.For(() => Shown("a") && !Build.HasUnconfirmedEdit(Crate), 5f, "the older edit's echo");
            Build.Undo();
            yield return Wait.For(() => UpdateMessages.Count == 3, 5f, "the undo's update");
            Assert.That(UpdateMessages[2].ObjectUpdate.Mesh, Is.EqualTo("pieta"));
            Accept(UpdateMessages[2].Seq);
            Echo("pieta");
            yield return Wait.For(() => Shown("pieta") && !Build.HasUnconfirmedEdit(Crate), 5f, "the undo's echo");
            Build.Redo();
            yield return Wait.For(() => UpdateMessages.Count == 4, 5f, "the redo's update");
            Assert.That(UpdateMessages[3].ObjectUpdate.Mesh, Is.EqualTo("a"));
        }

        [UnityTest]
        public IEnumerator RefusingTheOnlyOutstandingEditShowsTheServersStateAndDropsItsStep()
        {
            yield return Wait.For(() => Shown("pieta") && !Build.HasUnconfirmedEdit(Crate), 5f, "the original mesh");
            Panel.CommitMesh("a");
            yield return Wait.For(() => UpdateMessages.Count == 1, 5f, "the update");
            Refuse(UpdateMessages[0].Seq);
            yield return Wait.For(() => Build.History.UndoCount == 0, 5f, "the refused edit to leave the history");
            Assert.That(Shown("pieta"), Is.True, "the server's state is shown again; field: " + MeshField.value);
            Assert.That(Build.HasUnconfirmedEdit(Crate), Is.False);
        }

        [UnityTest]
        public IEnumerator OrdinaryUndoAndRedoOfOneEditStillWork()
        {
            yield return Wait.For(() => Shown("pieta") && !Build.HasUnconfirmedEdit(Crate), 5f, "the original mesh");
            Panel.CommitMesh("a");
            yield return Wait.For(() => UpdateMessages.Count == 1, 5f, "the update");
            Accept(UpdateMessages[0].Seq);
            Echo("a");
            yield return Wait.For(() => Shown("a") && !Build.HasUnconfirmedEdit(Crate), 5f, "the echo");

            Build.Undo();
            yield return Wait.For(() => UpdateMessages.Count == 2, 5f, "the undo's update");
            Assert.That(UpdateMessages[1].ObjectUpdate.Mesh, Is.EqualTo("pieta"));
            Accept(UpdateMessages[1].Seq);
            Echo("pieta");
            yield return Wait.For(() => Shown("pieta") && !Build.HasUnconfirmedEdit(Crate), 5f, "the undo's echo");
            Build.Redo();
            yield return Wait.For(() => UpdateMessages.Count == 3, 5f, "the redo's update");
            Assert.That(UpdateMessages[2].ObjectUpdate.Mesh, Is.EqualTo("a"));
            Assert.That(Build.History.UndoCount, Is.EqualTo(1));
            Assert.That(Build.History.RedoCount, Is.EqualTo(0));
        }

        [UnityTest]
        public IEnumerator ARefusedUndoPutsItsStepBackForAnotherTry()
        {
            yield return Wait.For(() => Shown("pieta") && !Build.HasUnconfirmedEdit(Crate), 5f, "the original mesh");
            Panel.CommitMesh("a");
            yield return Wait.For(() => UpdateMessages.Count == 1, 5f, "the update");
            Accept(UpdateMessages[0].Seq);
            Echo("a");
            yield return Wait.For(() => Shown("a") && !Build.HasUnconfirmedEdit(Crate), 5f, "the echo");
            Build.Undo();
            yield return Wait.For(() => UpdateMessages.Count == 2, 5f, "the undo's update");
            Assert.That(Build.History.RedoCount, Is.EqualTo(1));
            Refuse(UpdateMessages[1].Seq);
            yield return Wait.For(() => Build.History.RedoCount == 0, 5f, "the refused undo to give its step back");
            Assert.That(Build.History.UndoCount, Is.EqualTo(1), "the edit is still the thing to undo");
        }
    }
}
