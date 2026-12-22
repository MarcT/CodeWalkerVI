using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using CodeWalker.GameFiles;
using CodeWalker.World;
using CodeWalker.Properties;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of RenderableCache.cs. Reuses the existing
    /// RenderableCacheItem&lt;TKey&gt; base (Key/IsLoaded/LoadQueued/LastUseTime/
    /// DataSize bookkeeping) purely for its fields -- its abstract Load(Device)/
    /// Unload() are D3D11-typed and are stubbed no-ops/forwarders on every item
    /// type (see Renderable.cs/RenderableTexture12.cs). This cache calls the
    /// Load12()/Unload12() siblings instead, via delegates supplied per lookup
    /// (no shared interface needed since those methods aren't on the base
    /// class). D3D12 has no per-device resource ownership the way D3D11 did
    /// (D3D12Utility/D3D12Core are static), so there's no OnDeviceCreated/
    /// OnDeviceDestroyed equivalent -- items just load/unload against the
    /// single global device.
    /// </summary>
    public class RenderableCache12
    {
        public DateTime LastUpdate = DateTime.UtcNow;
        public DateTime LastUnload = DateTime.UtcNow;
        public double CacheTime = Settings.Default.GPUCacheTime;
        public double UnloadTime = Settings.Default.GPUCacheFlushTime;
        public int MaxItemsPerLoop = 1;

        public long TotalGraphicsMemoryUse
        {
            get
            {
                return renderables.CacheUse
                    + textures.CacheUse
                    + boundcomps.CacheUse
                    + instbatches.CacheUse
                    + lodlights.CacheUse
                    + distlodlights.CacheUse
                    + pathbatches.CacheUse
                    + waterquads.CacheUse;
            }
        }
        public int TotalItemCount
        {
            get
            {
                return renderables.CurrentLoadedCount
                    + textures.CurrentLoadedCount
                    + boundcomps.CurrentLoadedCount
                    + instbatches.CurrentLoadedCount
                    + lodlights.CurrentLoadedCount
                    + distlodlights.CurrentLoadedCount
                    + pathbatches.CurrentLoadedCount
                    + waterquads.CurrentLoadedCount;
            }
        }
        public int TotalQueueLength
        {
            get
            {
                return renderables.QueueLength
                    + textures.QueueLength
                    + boundcomps.QueueLength
                    + instbatches.QueueLength
                    + lodlights.QueueLength
                    + distlodlights.QueueLength
                    + pathbatches.QueueLength
                    + waterquads.QueueLength;
            }
        }
        public int LoadedRenderableCount => renderables.CurrentLoadedCount;
        public int LoadedTextureCount => textures.CurrentLoadedCount;
        public int MemCachedRenderableCount => renderables.CurrentCacheCount;
        public int MemCachedTextureCount => textures.CurrentCacheCount;


        private RenderableCacheLookup12<DrawableBase, Renderable> renderables =
            new RenderableCacheLookup12<DrawableBase, Renderable>(Settings.Default.GPUGeometryCacheSize, Settings.Default.GPUCacheTime, r => r.Load12(), r => r.Unload12());
        private RenderableCacheLookup12<Texture, RenderableTexture12> textures =
            new RenderableCacheLookup12<Texture, RenderableTexture12>(Settings.Default.GPUTextureCacheSize, Settings.Default.GPUCacheTime, t => t.Load12(), t => t.Unload12());
        private RenderableCacheLookup12<Bounds, RenderableBoundComposite> boundcomps =
            new RenderableCacheLookup12<Bounds, RenderableBoundComposite>(Settings.Default.GPUBoundCompCacheSize, Settings.Default.GPUCacheTime, b => b.Load12(), b => b.Unload12());
        private RenderableCacheLookup12<YmapGrassInstanceBatch, RenderableInstanceBatch> instbatches =
            new RenderableCacheLookup12<YmapGrassInstanceBatch, RenderableInstanceBatch>(67108864, Settings.Default.GPUCacheTime, i => i.Load12(), i => i.Unload12());
        private RenderableCacheLookup12<YmapFile, RenderableLODLights> lodlights =
            new RenderableCacheLookup12<YmapFile, RenderableLODLights>(33554432, Settings.Default.GPUCacheTime, l => l.Load12(), l => l.Unload12());
        private RenderableCacheLookup12<YmapDistantLODLights, RenderableDistantLODLights> distlodlights =
            new RenderableCacheLookup12<YmapDistantLODLights, RenderableDistantLODLights>(33554432, Settings.Default.GPUCacheTime, d => d.Load12(), d => d.Unload12());
        private RenderableCacheLookup12<BasePathData, RenderablePathBatch> pathbatches =
            new RenderableCacheLookup12<BasePathData, RenderablePathBatch>(536870912, Settings.Default.GPUCacheTime, p => p.Load12(), p => p.Unload12());
        private RenderableCacheLookup12<WaterQuad, RenderableWaterQuad> waterquads =
            new RenderableCacheLookup12<WaterQuad, RenderableWaterQuad>(4194304, Settings.Default.GPUCacheTime, w => w.Load12(), w => w.Unload12());


        private object updateSyncRoot = new object();


        public bool ContentThreadProc()
        {
            Monitor.Enter(updateSyncRoot);

            int renderablecount = renderables.LoadProc(MaxItemsPerLoop);
            int texturecount = textures.LoadProc(MaxItemsPerLoop);
            int boundcompcount = boundcomps.LoadProc(MaxItemsPerLoop);
            int instbatchcount = instbatches.LoadProc(MaxItemsPerLoop);
            int lodlightcount = lodlights.LoadProc(MaxItemsPerLoop);
            int distlodlightcount = distlodlights.LoadProc(MaxItemsPerLoop);
            int pathbatchcount = pathbatches.LoadProc(MaxItemsPerLoop);
            int waterquadcount = waterquads.LoadProc(MaxItemsPerLoop);

            bool itemsStillPending =
                (renderablecount >= MaxItemsPerLoop) ||
                (texturecount >= MaxItemsPerLoop) ||
                (boundcompcount >= MaxItemsPerLoop) ||
                (instbatchcount >= MaxItemsPerLoop) ||
                (lodlightcount >= MaxItemsPerLoop) ||
                (distlodlightcount >= MaxItemsPerLoop) ||
                (pathbatchcount >= MaxItemsPerLoop) ||
                (waterquadcount >= MaxItemsPerLoop);

            var now = DateTime.UtcNow;
            var deltat = (now - LastUpdate).TotalSeconds;
            var unloadt = (now - LastUnload).TotalSeconds;
            if ((unloadt > UnloadTime) && (deltat < 0.25))
            {
                renderables.UnloadProc();
                textures.UnloadProc();
                boundcomps.UnloadProc();
                instbatches.UnloadProc();
                lodlights.UnloadProc();
                distlodlights.UnloadProc();
                pathbatches.UnloadProc();
                waterquads.UnloadProc();

                LastUnload = DateTime.UtcNow;
            }

            LastUpdate = DateTime.UtcNow;

            Monitor.Exit(updateSyncRoot);

            return itemsStillPending;
        }

        public void RenderThreadSync()
        {
            renderables.RenderThreadSync();
            textures.RenderThreadSync();
            boundcomps.RenderThreadSync();
            instbatches.RenderThreadSync();
            lodlights.RenderThreadSync();
            distlodlights.RenderThreadSync();
            pathbatches.RenderThreadSync();
            waterquads.RenderThreadSync();
        }

        //cheap (ConcurrentQueue.IsEmpty) check so BeginRender can skip the full
        //GPU-stall WaitForAllFrames() on frames where nothing's actually being
        //disposed -- that wait is only needed to protect an eviction's resource
        //teardown from an in-flight draw still referencing it.
        //itemsToUnload no longer needs this (see RenderableCacheLookup12's
        //deferred-release pendingReleases) -- only keysToInvalidate's
        //immediate unload+reload-in-place still does.
        public bool HasPendingDisposals =>
            renderables.HasPendingInvalidates ||
            textures.HasPendingInvalidates ||
            boundcomps.HasPendingInvalidates ||
            instbatches.HasPendingInvalidates ||
            lodlights.HasPendingInvalidates ||
            distlodlights.HasPendingInvalidates ||
            pathbatches.HasPendingInvalidates ||
            waterquads.HasPendingInvalidates;

        public Renderable GetRenderable(DrawableBase drawable) => renderables.Get(drawable);
        public RenderableTexture12 GetRenderableTexture(Texture texture) => textures.Get(texture);
        public RenderableBoundComposite GetRenderableBoundComp(Bounds bound) => boundcomps.Get(bound);
        public RenderableInstanceBatch GetRenderableInstanceBatch(YmapGrassInstanceBatch batch) => instbatches.Get(batch);
        public RenderableDistantLODLights GetRenderableDistantLODLights(YmapDistantLODLights lights) => distlodlights.Get(lights);
        public RenderableLODLights GetRenderableLODLights(YmapFile ymap) => lodlights.Get(ymap);
        public RenderablePathBatch GetRenderablePathBatch(BasePathData pathdata) => pathbatches.Get(pathdata);
        public RenderableWaterQuad GetRenderableWaterQuad(WaterQuad quad) => waterquads.Get(quad);

        public void Invalidate(Bounds bounds) => boundcomps.Invalidate(bounds);
        public void Invalidate(BasePathData path) => pathbatches.Invalidate(path);
        public void Invalidate(YmapGrassInstanceBatch batch) => instbatches.Invalidate(batch);
        public void Invalidate(YmapLODLight lodlight)
        {
            lodlights.Invalidate(lodlight.LodLights?.Ymap);
            distlodlights.Invalidate(lodlight.DistLodLights);
        }
        public void InvalidateImmediate(YmapLODLights lodlightsonly) => lodlights.UpdateImmediate(lodlightsonly?.Ymap);

        /// <summary>
        /// Drops every cached GPU resource across all 8 lookups without disposing
        /// the underlying D3D12 objects individually -- used by device-removed
        /// recovery, where the device they were created against is already gone
        /// (disposing a resource from a dead device is a no-op/harmless, but the
        /// important part is forgetting IsLoaded/cacheitems so everything lazily
        /// reloads against the freshly recreated device on next use).
        /// </summary>
        public void ClearAll()
        {
            renderables.Clear();
            textures.Clear();
            boundcomps.Clear();
            instbatches.Clear();
            lodlights.Clear();
            distlodlights.Clear();
            pathbatches.Clear();
            waterquads.Clear();
        }
    }


    public class RenderableCacheLookup12<TKey, TVal> where TVal : RenderableCacheItem<TKey>, new()
    {
        private ConcurrentQueue<TVal> itemsToLoad = new ConcurrentQueue<TVal>();
        private ConcurrentQueue<TVal> itemsToUnload = new ConcurrentQueue<TVal>();
        private ConcurrentQueue<TKey> keysToInvalidate = new ConcurrentQueue<TKey>();
        private LinkedList<TVal> loadeditems = new LinkedList<TVal>();//only use from content thread!
        private Dictionary<TKey, TVal> cacheitems = new Dictionary<TKey, TVal>();//only use from render thread!
        private struct PendingRelease { public TVal Item; public int FramesLeft; }
        private List<PendingRelease> pendingReleases = new List<PendingRelease>();//only use from render thread!
        public long CacheLimit;
        public long CacheUse = 0;
        public double CacheTime;
        public int LoadedCount = 0;
        private long LastFrameTime = 0;

        private readonly Action<TVal> loadAction;
        private readonly Action<TVal> unloadAction;

        public RenderableCacheLookup12(long limit, double time, Action<TVal> load, Action<TVal> unload)
        {
            CacheLimit = limit;
            CacheTime = time;
            LastFrameTime = DateTime.UtcNow.ToBinary();
            loadAction = load;
            unloadAction = unload;
        }

        public int QueueLength => itemsToLoad.Count;
        public int CurrentLoadedCount => loadeditems.Count;
        public int CurrentCacheCount => cacheitems.Count;
        public bool HasPendingInvalidates => !keysToInvalidate.IsEmpty;

        public void Clear()
        {
            itemsToLoad = new ConcurrentQueue<TVal>();
            foreach (TVal rnd in loadeditems)
            {
                unloadAction(rnd);
            }
            loadeditems.Clear();
            cacheitems.Clear();
            itemsToUnload = new ConcurrentQueue<TVal>();
            keysToInvalidate = new ConcurrentQueue<TKey>();
            CacheUse = 0;
        }

        public int LoadProc(int maxitemsperloop)
        {
            if (D3D12Core.Recovering) return 0; //device-removed recovery is tearing down/recreating the device -- don't race it
            if (D3D12Core.DeviceUnavailable) return 0; //device recreation definitively failed -- nothing left to load against

            TVal item;
            LoadedCount = 0;
            while (itemsToLoad.TryDequeue(out item))
            {
                if (item.IsLoaded) continue;
                LoadedCount++;
                long gcachefree = CacheLimit - Interlocked.Read(ref CacheUse);
                if (gcachefree > item.DataSize)
                {
                    try
                    {
                        loadAction(item);
                        loadeditems.AddLast(item);
                        Interlocked.Add(ref CacheUse, item.DataSize);
                    }
                    catch (Exception ex)
                    {
                        if (D3D12Core.IsDeviceRemoved(ex))
                        {
                            //Logged, not shown -- a blocking MessageBox here would stall
                            //recovery until dismissed, making an already-recovering device
                            //look hung (see DXManager12.RenderLoop's matching catch).
                            string removedInfo = "D3D12 device removed (content thread LoadProc).\n" + D3D12Core.DescribeDeviceRemoved() + "\n\nOriginal exception:\n" + ex;
                            System.Diagnostics.Debug.WriteLine(removedInfo);
                            D3D12Core.LogToFile(removedInfo);

                            item.LoadQueued = false;
                            try
                            {
                                DXManager12.HandleDeviceRemoved();
                            }
                            catch (Exception recreateEx)
                            {
                                //HandleDeviceRemoved()'s own device recreation can fail (seen:
                                //CreateDeviceObjects() exhausting its retries) -- this call used
                                //to be unguarded, so that failure propagated straight out of
                                //LoadProc, up through ContentThreadProc, to this content
                                //thread's top (no try/catch there either) -- an unhandled
                                //exception on a non-UI thread kills the whole process
                                //immediately, with no dialog and no chance to log anything
                                //after the fact. Logged here instead, before giving up on this
                                //form's rendering (there's no device left to recover with).
                                D3D12Core.LogToFile("D3D12 device recreation failed after device-removed; giving up.\n" + recreateEx);
                                D3D12Core.DeviceUnavailable = true;
                                System.Windows.Forms.MessageBox.Show("D3D12 device was lost and could not be recreated!\n" + recreateEx);
                            }
                            return LoadedCount; //device is being/was just recreated -- this item will reload from the now-cleared cache on a later pass
                        }

                        //Diagnostic only, for the Phase 4 real-asset debugging pass -- this
                        //catch normally swallows load errors silently (matches the D3D11
                        //original's "todo: error handling..."), which made a geometry-never-
                        //loads bug look identical to a camera/visibility bug. Surface it instead.
                        System.Windows.Forms.MessageBox.Show("Error loading D3D12 renderable item (" + typeof(TVal).Name + ")!\n" + ex.ToString());
                    }
                }
                else
                {
                    item.LoadQueued = false;
                }
                if (LoadedCount >= maxitemsperloop) break;
            }
            return LoadedCount;
        }

        public void UnloadProc()
        {
            var now = DateTime.UtcNow;
            var rnode = loadeditems.First;
            while (rnode != null)
            {
                var lu = DateTime.FromBinary(Interlocked.Read(ref rnode.Value.LastUseTime));
                if ((now - lu).TotalSeconds > CacheTime)
                {
                    var nextnode = rnode.Next;
                    itemsToUnload.Enqueue(rnode.Value);
                    loadeditems.Remove(rnode);
                    rnode = nextnode;
                }
                else
                {
                    rnode = rnode.Next;
                }
            }
        }

        public void RenderThreadSync()
        {
            LastFrameTime = DateTime.UtcNow.ToBinary();
            TVal item;
            TKey key;
            while (keysToInvalidate.TryDequeue(out key))
            {
                if (cacheitems.TryGetValue(key, out item))
                {
                    Interlocked.Add(ref CacheUse, -item.DataSize);
                    unloadAction(item);
                    item.Init(key);
                    loadAction(item);
                    Interlocked.Add(ref CacheUse, item.DataSize);
                }
            }
            //age/free releases queued by an EARLIER call first, before this
            //call's own dequeue loop below adds anything new -- otherwise a
            //just-added entry gets its first decrement in this same call,
            //leaving it only GpuFramesInFlight-1 real frames of margin instead
            //of the full count, which isn't enough separation from an
            //in-flight GPU frame under a heavy upload burst (observed: a hard
            //crash, not just a debug-layer warning, since this frees real GPU
            //resources the GPU can still be using).
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
            {
                var pr = pendingReleases[i];
                if (--pr.FramesLeft <= 0)
                {
                    unloadAction(pr.Item);
                    pendingReleases.RemoveAt(i);
                }
                else
                {
                    pendingReleases[i] = pr;
                }
            }
            while (itemsToUnload.TryDequeue(out item))
            {
                if ((item.Key != null) && (cacheitems.ContainsKey(item.Key)))
                {
                    cacheitems.Remove(item.Key);
                }
                item.LoadQueued = false;
                Interlocked.Add(ref CacheUse, -item.DataSize);
                //defer the actual GPU resource free (unloadAction) instead of
                //calling it here and relying on a synchronous WaitForAllFrames()
                //upstream to make that safe -- that wait genuinely blocks the
                //render thread until the GPU catches up, which reads as a
                //freeze (observed severe enough to glitch another app's audio)
                //whenever an eviction happens during a load burst (e.g.
                //switching to a vehicle's hi-detail variant mid-load). Waiting
                //GpuFramesInFlight real frames instead of blocking guarantees
                //the GPU is done with whatever last referenced this item (it
                //can only ever have that many frames in flight) without ever
                //stalling the render thread to find out.
                pendingReleases.Add(new PendingRelease { Item = item, FramesLeft = D3D12Core.GpuFramesInFlight });
            }
        }

        public TVal Get(TKey key)
        {
            if (key == null) return null;
            TVal item = null;
            if (!cacheitems.TryGetValue(key, out item))
            {
                item = new TVal();
                item.Init(key);
                cacheitems.Add(key, item);
            }
            Interlocked.Exchange(ref item.LastUseTime, LastFrameTime);
            if ((!item.IsLoaded) && (!item.LoadQueued))
            {
                item.LoadQueued = true;
                itemsToLoad.Enqueue(item);
            }
            return item;
        }

        public void Invalidate(TKey key)
        {
            if (key == null) return;
            keysToInvalidate.Enqueue(key);
        }

        public void UpdateImmediate(TKey key)
        {
            TVal item;
            if (cacheitems.TryGetValue(key, out item))
            {
                Interlocked.Add(ref CacheUse, -item.DataSize);
                unloadAction(item);
                item.Init(key);
                loadAction(item);
                Interlocked.Add(ref CacheUse, item.DataSize);
            }
        }
    }
}
