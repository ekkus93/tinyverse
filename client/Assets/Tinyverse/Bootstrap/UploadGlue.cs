using System;
using System.IO;
using Google.Protobuf;
using Tinyverse.Net;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Uploading pictures and meshes from this computer (SPEC 21.1, 22.1), and the system file picker that feeds the
    /// upload field on Android (SPEC_ANDROID 8).
    /// </summary>
    internal sealed class UploadGlue
    {
        readonly TinyverseConnection conn;
        readonly ISessionView view;
        readonly SessionRequests requests;
        readonly Subscriptions subs;
        readonly IFilePicker pickerOverride;

        public UploadGlue(TinyverseConnection conn, ISessionView view, SessionRequests requests, Subscriptions subs, IFilePicker pickerOverride)
        {
            this.conn = conn;
            this.view = view;
            this.requests = requests;
            this.subs = subs;
            this.pickerOverride = pickerOverride;
        }

        /// <summary>Connects the build panel's upload field and, on Android, its Choose... button.</summary>
        public void WirePanel(BuildPanel panel)
        {
            // The panel outlives sessions (a rejoin builds a new one on the same UI): nothing of an earlier session's
            // upload carries over, neither its message, its chosen file (deleted with it) nor a busy state it never ended.
            panel.SetUploadStatus("");
            panel.SetChosenFile(null, null);
            panel.SetUploadBusy(false);
            subs.On<Action<string, string>>(h => panel.ImageUploadRequested += h, h => panel.ImageUploadRequested -= h, (path, name) => UploadFromPanel(path, name, panel));
            WireFilePicker(panel);
        }

        /// <summary>
        /// Uploads a picture or a mesh from this computer (SPEC 21.1, 22.1). A file that starts with the GLB magic is a
        /// mesh, anything else a picture. The name and the file are checked here, before anything is sent. The server
        /// checks the upload again (role, format, size) and answers Ack; only then does the asset join this client's
        /// cache (the mesh cache for a mesh). Any refusal is shown in the panel, and the panel is never left busy.
        /// </summary>
        public async void UploadImage(string path, string name, BuildPanel panel) => await UploadImageAsync(path, name, panel);

        /// <summary>The same upload, as a task that completes when the upload has ended (for the file picker's cleanup).</summary>
        public async System.Threading.Tasks.Task UploadImageAsync(string path, string name, BuildPanel panel)
        {
            if (string.IsNullOrEmpty(name)) name = ImageUploadRules.NameFromFile(path);
            string problem = string.IsNullOrEmpty(path) ? "Choose a PNG, JPEG or GLB file first." : null;
            byte[] bytes = null;
            bool mesh = false;
            if (problem == null)
            {
                try
                {
                    // The first bytes say which kind it is, and so which size limit and name wording apply.
                    var head = new byte[4];
                    int got;
                    long length;
                    using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        length = file.Length;
                        got = file.Read(head, 0, 4);
                    }
                    mesh = ImageUploadRules.IsGlb(head, got);
                    problem = ImageUploadRules.CheckName(name, mesh) ?? ImageUploadRules.CheckSize(length, mesh);
                    if (problem == null) bytes = File.ReadAllBytes(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
                {
                    problem = ImageUploadRules.CheckName(name) ?? "The file cannot be read: " + e.Message;
                }
            }
            if (problem == null && bytes.Length > (mesh ? ImageUploadRules.MaxMeshBytes : ImageUploadRules.MaxBytes)) problem = ImageUploadRules.CheckSize(bytes.Length, mesh);
            if (problem == null && conn.State != Net.ConnectionState.Connected) problem = "Not connected to the world.";
            if (problem != null)
            {
                panel.SetUploadStatus(problem, error: true);
                return;
            }

            if (!requests.CanAdmit)
            {
                panel.SetUploadStatus(SessionRequests.BusyMessage, error: true);
                return;
            }
            var message = new P.ClientMessage { AssetPut = new P.AssetPut { Name = name, Data = ByteString.CopyFrom(bytes) } };
            panel.SetUploadBusy(true);
            panel.SetUploadStatus($"Uploading {name}...");
            // The seq exists only once RequestAsync has given it one: claim the reply then, so that a refusal shows
            // here in the panel and not also as the generic error toast.
            var task = conn.RequestAsync(message);
            uint seq = message.Seq;
            if (seq != 0) requests.Handled.Add(seq);
            bool replyMayStillCome = false;
            try
            {
                await task;
                if (view.IsDisposed) return;
                if (mesh)
                {
                    bool loaded = MeshAssets.Put(name, bytes, out string why);
                    panel.SetUploadStatus(loaded
                        ? $"Uploaded {name}. Type {name} in Mesh to show it on the selected object."
                        : $"The server stored {name}, but this client cannot read it ({why}). Upload it again.", error: !loaded);
                }
                else
                {
                    bool decoded = TextureAssets.Put(name, bytes);
                    panel.SetUploadStatus(decoded
                        ? $"Uploaded {name}. Type {name} in Picture to show it on the selected object."
                        : $"The server stored {name}, but this client cannot decode it. Upload it again.", error: !decoded);
                }
            }
            catch (TinyverseServerException e)
            {
                if (!view.IsDisposed) panel.SetUploadStatus(ErrorText.Describe(e.Code, e.ServerMessage), error: true);
            }
            catch (TimeoutException)
            {
                replyMayStillCome = true;
                if (!view.IsDisposed) panel.SetUploadStatus("The server did not answer in time. Try again.", error: true);
            }
            catch (OperationCanceledException) { replyMayStillCome = true; }
            catch (TinyverseConnectionException)
            {
                if (!view.IsDisposed) panel.SetUploadStatus("The connection was lost before the upload finished.", error: true);
            }
            finally
            {
                requests.Release(seq, replyMayStillCome);
                if (!view.IsDisposed) panel.SetUploadBusy(false);
            }
        }

        IFilePicker filePicker;
        bool pickerOpen;
        // The cache copy of the chosen file; Upload sends it and it is deleted afterwards, success or not.
        string chosenCopy;

        /// <summary>Whether the system file picker is open (it pauses the app; see <see cref="AppLifecycle"/>).</summary>
        public bool PickerOpen => pickerOpen;

        /// <summary>
        /// On Android the upload field is Choose... (SPEC_ANDROID 8): the system picker copies the document to the
        /// cache, Upload sends that copy through the usual upload path, and the copy is deleted. Elsewhere the panel
        /// keeps its path field and nothing here runs.
        /// </summary>
        void WireFilePicker(BuildPanel panel)
        {
            bool android = ClientPlatform.Current == RuntimePlatform.Android;
            panel.SetFilePickerMode(android);
            if (!android) return;
            filePicker = pickerOverride ?? new AndroidFilePicker();
            subs.On<System.Action>(h => panel.ChooseFileRequested += h, h => panel.ChooseFileRequested -= h, () => ChooseFile(panel));
        }

        void ChooseFile(BuildPanel panel)
        {
            if (pickerOpen || filePicker == null) return;
            pickerOpen = true;
            // The message is about the last upload; choosing again moves on from it, even if the choice is cancelled.
            panel.SetUploadStatus("");
            filePicker.Pick(result =>
            {
                pickerOpen = false;
                if (view.IsDisposed)
                {
                    if (result.Status == PickStatus.Picked) PickedFile.Delete(result.File.Path);
                    return;
                }
                switch (result.Status)
                {
                    case PickStatus.Picked:
                        // A second choice replaces the first, whose copy is no longer needed.
                        DropChosenCopy();
                        chosenCopy = result.File.Path;
                        panel.SetChosenFile(result.File.Path, result.File.DisplayName);
                        panel.SetUploadStatus("");
                        break;
                    case PickStatus.Failed:
                        panel.SetUploadStatus(string.IsNullOrEmpty(result.Error) ? "The file cannot be read." : result.Error, error: true);
                        break;
                    // Cancelled: nothing changes.
                }
            });
        }

        async void UploadFromPanel(string path, string name, BuildPanel panel)
        {
            bool ours = chosenCopy != null && path == chosenCopy;
            try
            {
                await UploadImageAsync(path, name, panel);
            }
            finally
            {
                if (ours)
                {
                    if (!view.IsDisposed) panel.SetChosenFile(null, null);
                    DropChosenCopy();
                }
            }
        }

        void DropChosenCopy()
        {
            if (chosenCopy == null) return;
            PickedFile.Delete(chosenCopy);
            chosenCopy = null;
        }


        /// <summary>Deletes the cache copy of a chosen file that was never uploaded.</summary>
        public void Dispose() => DropChosenCopy();
    }
}
