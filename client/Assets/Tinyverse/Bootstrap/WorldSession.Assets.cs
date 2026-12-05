using System;
using System.Threading;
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
