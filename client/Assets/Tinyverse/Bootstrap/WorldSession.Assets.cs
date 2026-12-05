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
        readonly AssetFetchScheduler assetFetch;

        async void FetchAsset(string name, CancellationToken cancellation,
            Action<AssetPayload> ready, Action<AssetFetchFailure> failed)
        {
            var message = new P.ClientMessage { AssetGet = new P.AssetGet { Name = name } };
            var task = conn.RequestAsync(message, cancellationToken: cancellation);
            uint seq = message.Seq;
            if (seq != 0) handledSeqs.Add(seq);
            AssetPayload payload = default;
            AssetFetchFailure? failure = null;
            try
            {
                var reply = await task;
                if (reply.AssetData == null) failure = new AssetFetchFailure("The server did not return asset data.");
                else payload = new AssetPayload(reply.AssetData.Data.ToByteArray());
            }
            catch (TinyverseServerException e)
            {
                failure = new AssetFetchFailure(ErrorText.Describe(e.Code, e.ServerMessage), e.Code == P.ErrorCode.RateLimited);
            }
            catch (TimeoutException)
            {
                failure = new AssetFetchFailure("The server did not answer in time.", retryable: true);
            }
            catch (OperationCanceledException) { return; }
            catch (TinyverseConnectionException) { return; } // The connection event cancels this generation.
            finally { handledSeqs.Remove(seq); }
            if (disposed || cancellation.IsCancellationRequested) return;
            if (failure.HasValue) failed(failure.Value);
            else ready(payload);
        }

        void ResetAssets(bool clearDecoded)
        {
            assetFetch.Reset();
            if (!clearDecoded) return;
            TextureAssets.Clear();
            MeshAssets.Clear();
        }

        /// <summary>
        /// Uploads a picture from this computer (SPEC 21.1). The name and the file are checked here, before anything
        /// is read or sent. The server checks the upload again (role, format, size) and answers Ack; only then does the
        /// picture join this client's cache. Any refusal is shown in the panel, and the panel is never left busy.
        /// </summary>
        public async void UploadImage(string path, string name, Tinyverse.UI.BuildPanel panel)
        {
            if (string.IsNullOrEmpty(name)) name = ImageUploadRules.NameFromFile(path);
            string problem = string.IsNullOrEmpty(path) ? "Choose a PNG or JPEG file first." : ImageUploadRules.CheckName(name);
            byte[] bytes = null;
            if (problem == null)
            {
                try
                {
                    problem = ImageUploadRules.CheckSize(new FileInfo(path).Length);
                    if (problem == null) bytes = File.ReadAllBytes(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
                {
                    problem = "The file cannot be read: " + e.Message;
                }
            }
            if (problem == null && bytes.Length > ImageUploadRules.MaxBytes) problem = ImageUploadRules.CheckSize(bytes.Length);
            if (problem == null && conn.State != Net.ConnectionState.Connected) problem = "Not connected to the world.";
            if (problem != null)
            {
                panel.SetUploadStatus(problem, error: true);
                return;
            }

            var message = new P.ClientMessage { AssetPut = new P.AssetPut { Name = name, Data = ByteString.CopyFrom(bytes) } };
            uint seq = message.Seq;
            if (seq != 0) handledSeqs.Add(seq);
            panel.SetUploadBusy(true);
            panel.SetUploadStatus($"Uploading {name}...");
            try
            {
                await conn.RequestAsync(message);
                if (disposed) return;
                bool decoded = TextureAssets.Put(name, bytes);
                panel.SetUploadStatus(decoded
                    ? $"Uploaded {name}. Type {name} in Picture to show it on the selected object."
                    : $"The server stored {name}, but this client cannot decode it. Upload it again.", error: !decoded);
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
                handledSeqs.Remove(seq);
                if (!disposed) panel.SetUploadBusy(false);
            }
        }

        void TerrainFailed(string name, string reason)
        {
            string message = $"Terrain {name} could not be loaded: {reason} Try joining again.";
            Debug.LogWarning("[Session] " + message);
            // Keep WaitingForGround set. The app ends the session and offers the connect screen.
            assetFetch.Reset();
            OnDisconnected(message, false);
        }
    }
}
