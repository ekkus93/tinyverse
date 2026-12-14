using System;
using System.Threading;
using Google.Protobuf;
using Tinyverse.Net;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// Fetching the world's assets (SPEC 21, 22, 23): pictures and meshes that objects name, and the terrain. The
    /// <see cref="AssetFetchScheduler"/> paces the requests; arrivals go to the texture and mesh caches, which redraw
    /// the objects that show them.
    /// </summary>
    internal sealed class AssetGlue
    {
        readonly TinyverseConnection conn;
        readonly ISessionView view;
        readonly SessionRequests requests;
        readonly ObjectRegistry objects;
        readonly AssetFetchScheduler fetch;
        readonly Action<string> onImageLoaded;
        readonly Action<string> onMeshLoaded;

        public AssetGlue(TinyverseConnection conn, ISessionView view, SessionRequests requests, ObjectRegistry objects)
        {
            this.conn = conn;
            this.view = view;
            this.requests = requests;
            this.objects = objects;
            fetch = new AssetFetchScheduler(() => Time.realtimeSinceStartupAsDouble, FetchAsset);
            // An image or a mesh arrived: the objects that show it are drawn again.
            onImageLoaded = name => objects.RefreshTexture(name);
            onMeshLoaded = name => objects.RefreshMesh(name);
            TextureAssets.Loaded += onImageLoaded;
            MeshAssets.Loaded += onMeshLoaded;
        }

        /// <summary>Asks for an asset by name; <paramref name="required"/> ones go first.</summary>
        public void Queue(string name, bool required, Action<AssetPayload> ready, Action<AssetFetchFailure> failed) =>
            fetch.Queue(name, required, ready, failed);

        /// <summary>Once per frame while connected.</summary>
        public void Tick() => fetch.Tick();

        /// <summary>Puts an object into the registry, asking for its image and mesh if it names ones not yet loaded.</summary>
        public void Upsert(PrimData d, bool smooth = false)
        {
            objects.Upsert(d, smooth: smooth);
            RequestImage(d.Texture);
            RequestMesh(d.Mesh);
        }

        async void FetchAsset(string name, CancellationToken cancellation,
            Action<AssetPayload> ready, Action<AssetFetchFailure> failed)
        {
            if (!requests.CanAdmit)
            {
                failed(new AssetFetchFailure(SessionRequests.BusyMessage, retryable: true));
                return;
            }
            var message = new P.ClientMessage { AssetGet = new P.AssetGet { Name = name } };
            var task = conn.RequestAsync(message, cancellationToken: cancellation);
            uint seq = message.Seq;
            if (seq != 0) requests.Handled.Add(seq);
            AssetPayload payload = default;
            AssetFetchFailure? failure = null;
            bool replyMayStillCome = false;
            try
            {
                var reply = await task;
                if (reply.AssetData == null) failure = new AssetFetchFailure("The server did not return asset data.");
                else payload = new AssetPayload(reply.AssetData.Data.ToByteArray());
            }
            catch (Exception e) when (FailureOf(e).HasValue) { failure = FailureOf(e); replyMayStillCome = SessionRequests.ReplyMayStillCome(e); }
            finally { requests.Release(seq, replyMayStillCome); }
            if (view.IsDisposed) return;
            // Every path settles the request, so the scheduler can free its slot (a stale result is discarded there).
            if (failure.HasValue) failed(failure.Value);
            else ready(payload);
        }

        /// <summary>How a failed asset request is reported; null for an exception that is not a request outcome.</summary>
        public static AssetFetchFailure? FailureOf(Exception e)
        {
            switch (e)
            {
                case TinyverseServerException s:
                    return new AssetFetchFailure(ErrorText.Describe(s.Code, s.ServerMessage), s.Code == P.ErrorCode.RateLimited);
                case TimeoutException _:
                    return new AssetFetchFailure("The server did not answer in time.", retryable: true);
                case OperationCanceledException _:
                    return new AssetFetchFailure("The request was cancelled.");
                case TinyverseConnectionException _:
                    return new AssetFetchFailure("The connection was lost before the server answered.", retryable: true);
                default:
                    return null;
            }
        }

        /// <summary>
        /// A Welcome arrives on the same connection, so the requests in flight and the pacing budget carry over
        /// (SPEC_REVIEW_FIXES 4.2). Reconnecting or disconnected means the connection is gone: start afresh.
        /// The caller says which, because the connection's own state may already have moved on.
        /// </summary>
        public void Reset(bool clearDecoded, bool newConnection)
        {
            fetch.Reset(newConnection);
            if (!clearDecoded) return;
            TextureAssets.Clear();
            MeshAssets.Clear();
        }

        void RequestMesh(string name)
        {
            if (!MeshAssets.NeedsRequest(name)) return;
            fetch.Queue(name, false,
                payload =>
                {
                    if (MeshAssets.Put(name, payload.Bytes, out string reason)) return;
                    MeshAssets.FailedPermanently(name);
                    Debug.LogWarning($"[Session] mesh {name} could not be read: {reason}");
                },
                failure =>
                {
                    MeshAssets.FailedPermanently(name);
                    Debug.LogWarning($"[Session] mesh {name} not fetched: {failure.Message}");
                });
        }

        void RequestImage(string name)
        {
            if (!TextureAssets.NeedsRequest(name)) return;
            fetch.Queue(name, false,
                payload =>
                {
                    if (TextureAssets.Put(name, payload.Bytes)) return;
                    TextureAssets.FailedPermanently(name);
                    Debug.LogWarning($"[Session] image {name} could not be read");
                },
                failure =>
                {
                    TextureAssets.FailedPermanently(name);
                    Debug.LogWarning($"[Session] image {name} not fetched: {failure.Message}");
                });
        }

        /// <summary>Stops the scheduler and no longer redraws objects for arrivals. The caches are cleared by the session.</summary>
        public void Dispose()
        {
            TextureAssets.Loaded -= onImageLoaded;
            MeshAssets.Loaded -= onMeshLoaded;
            fetch.Dispose();
        }
    }
}
