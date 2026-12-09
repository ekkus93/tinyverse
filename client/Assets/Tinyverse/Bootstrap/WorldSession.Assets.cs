using System;
using System.IO;
using System.Threading;
using Google.Protobuf;
using Tinyverse.Net;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    public sealed partial class WorldSession
    {
        /// <summary>
        /// Uploads a picture or a mesh from this computer (SPEC 21.1, 22.1). A file that starts with the GLB magic is a
        /// mesh, anything else a picture. The name and the file are checked here, before anything is sent. The server
        /// checks the upload again (role, format, size) and answers Ack; only then does the asset join this client's
        /// cache (the mesh cache for a mesh). Any refusal is shown in the panel, and the panel is never left busy.
        /// </summary>
        public async void UploadImage(string path, string name, Tinyverse.UI.BuildPanel panel) => await UploadImageAsync(path, name, panel);

        /// <summary>The same upload, as a task that completes when the upload has ended (for the file picker's cleanup).</summary>
        public async System.Threading.Tasks.Task UploadImageAsync(string path, string name, Tinyverse.UI.BuildPanel panel)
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

            var message = new P.ClientMessage { AssetPut = new P.AssetPut { Name = name, Data = ByteString.CopyFrom(bytes) } };
            uint seq = message.Seq;
            if (seq != 0) requests.Handled.Add(seq);
            panel.SetUploadBusy(true);
            panel.SetUploadStatus($"Uploading {name}...");
            try
            {
                await conn.RequestAsync(message);
                if (disposed) return;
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
                if (!disposed) panel.SetUploadStatus(ErrorText.Describe(e.Code, e.ServerMessage), error: true);
            }
            catch (TimeoutException)
            {
                if (!disposed) panel.SetUploadStatus("The server did not answer in time. Try again.", error: true);
            }
            catch (OperationCanceledException) { }
            catch (TinyverseConnectionException)
            {
                if (!disposed) panel.SetUploadStatus("The connection was lost before the upload finished.", error: true);
            }
            finally
            {
                requests.Handled.Remove(seq);
                if (!disposed) panel.SetUploadBusy(false);
            }
        }

        void TerrainFailed(string name, string reason)
        {
            string message = $"Terrain {name} could not be loaded: {reason} Try joining again.";
            Debug.LogWarning("[Session] " + message);
            // Keep WaitingForGround set. The app ends the session and offers the connect screen.
            assets.Reset(clearDecoded: false, newConnection: true);
            OnDisconnected(message, false);
        }
    }
}
