using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    /// <summary>
    /// Keeps an ObservableCollection continuously synced with ECS data and returns a disposable
    /// Handle for the sync.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unlike <see cref="Capture"/>, which hands back a bare Observable for a single value,
    /// every method here owns an ObservableCollection instance and updates it over time.
    /// </para>
    /// <para>
    /// <b>Thread safety</b>: All methods are main thread only.
    /// </para>
    /// <para>
    /// Two families of methods are provided:
    /// <list type="bullet">
    /// <item>Entity collection sync (<c>SyncList</c>, <c>SyncDictionary</c>, <c>SyncHashSet</c>)
    /// — tracks a set of entities that have component <c>T</c>.</item>
    /// <item>Buffer collection sync (<c>SyncBuffer*</c>) — mirrors a single entity's
    /// <c>DynamicBuffer&lt;T&gt;</c>.</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>includeDisabled</b> (where present) controls whether entities/elements with a disabled
    /// <see cref="IEnableableComponent"/> are included. For Buffer methods, <c>T</c> must
    /// implement <see cref="IEnableableComponent"/> when <c>includeDisabled: false</c> is used;
    /// otherwise construction throws <see cref="InvalidOperationException"/>.
    /// </para>
    /// </remarks>
    public static class CaptureCollections
    {
        // ---- Entity collection sync (Component T across many entities, via EntityQuery diff) ----

        /// <summary>
        /// Synchronizes an <see cref="ObservableList{T}"/> with all entities that have
        /// component <typeparamref name="T"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The list is rebuilt via <c>Clear()</c> + <c>AddRange()</c>
        /// whenever the tracked entity set or values change. This is not a diff-based update;
        /// for large collections, prefer <see cref="SyncDictionary{T}"/> (keyed by Entity) to
        /// avoid O(n) reallocation on every change.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: Existing entities are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Polling and batching</b>: <paramref name="pollInterval"/> controls how often the
        /// entity set is re-scanned. <paramref name="batchInterval"/> controls how long detected
        /// changes are buffered before being applied to the collection. Both are in seconds;
        /// 0 means "every Update call" and "apply immediately", respectively.
        /// </para>
        /// <para>
        /// <b>includeDisabled</b>: When <c>false</c>, entities whose
        /// <typeparamref name="T"/> is disabled are excluded, and the list is cleared while all
        /// matching entities are disabled. <typeparamref name="T"/> must implement
        /// <see cref="IEnableableComponent"/> in this case, otherwise construction throws.
        /// </para>
        /// </remarks>
        /// <param name="world">The World to query.</param>
        /// <param name="collection">The list to populate. Must not be null.</param>
        /// <param name="pollInterval">Seconds between entity-set scans. 0 means every Update call.</param>
        /// <param name="batchInterval">Seconds to buffer changes before applying. 0 means apply immediately.</param>
        /// <param name="includeDisabled">Whether to include entities with a disabled <typeparamref name="T"/>.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="collection"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">If <paramref name="pollInterval"/> or <paramref name="batchInterval"/> is negative or NaN.</exception>
        public static SyncListHandle<T> SyncList<T>(
            this World world,
            ObservableList<T> collection,
            float pollInterval = 0.1f,
            float batchInterval = 0f,
            bool includeDisabled = true)
            where T : unmanaged, IComponentData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(collection, nameof(collection));
            EnsurePollInterval(pollInterval);
            EnsureBatchInterval(batchInterval);

            world.Register<T>();

            var manager = new SyncListManager<T>(
                world,
                collection,
                pollInterval,
                batchInterval,
                includeDisabled
            );

            return new SyncListHandle<T>(manager);
        }

        /// <summary>
        /// Synchronizes an <see cref="ObservableDictionary{TKey, TValue}"/> keyed by Entity with
        /// all entities that have component <typeparamref name="T"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: Additions and removals are applied incrementally. Value changes
        /// on existing entities update the corresponding dictionary entry in place. This is more
        /// efficient than <see cref="SyncList{T}"/> for large entity sets because no O(n)
        /// reallocation occurs on each change.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: Existing entities are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>includeDisabled</b>: Same semantics as <see cref="SyncList{T}"/>.
        /// </para>
        /// </remarks>
        /// <param name="world">The World to query.</param>
        /// <param name="dictionary">The dictionary to populate. Must not be null.</param>
        /// <param name="pollInterval">Seconds between entity-set scans. 0 means every Update call.</param>
        /// <param name="includeDisabled">Whether to include entities with a disabled <typeparamref name="T"/>.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="dictionary"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">If <paramref name="pollInterval"/> is negative or NaN.</exception>
        public static SyncDictionaryHandle<T> SyncDictionary<T>(
            this World world,
            ObservableDictionary<Entity, T> dictionary,
            float pollInterval = 0.1f,
            bool includeDisabled = true)
            where T : unmanaged, IComponentData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(dictionary, nameof(dictionary));
            EnsurePollInterval(pollInterval);

            world.Register<T>();

            var manager = new SyncDictionaryManager<T>(
                world,
                dictionary,
                pollInterval,
                includeDisabled
            );

            return new SyncDictionaryHandle<T>(manager);
        }

        /// <summary>
        /// Synchronizes an <see cref="ObservableHashSet{T}"/> with the distinct values of component
        /// <typeparamref name="T"/> across all entities that have it.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: Uses reference counting so that a value is added to the set
        /// when its first entity appears, and removed when its last entity disappears. This means
        /// duplicate values across entities are represented once.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: Existing entities are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>includeDisabled</b>: Same semantics as <see cref="SyncList{T}"/>.
        /// </para>
        /// </remarks>
        /// <param name="world">The World to query.</param>
        /// <param name="hashSet">The set to populate. Must not be null.</param>
        /// <param name="pollInterval">Seconds between entity-set scans. 0 means every Update call.</param>
        /// <param name="includeDisabled">Whether to include entities with a disabled <typeparamref name="T"/>.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="hashSet"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">If <paramref name="pollInterval"/> is negative or NaN.</exception>
        public static SyncHashSetHandle<T> SyncHashSet<T>(
            this World world,
            ObservableHashSet<T> hashSet,
            float pollInterval = 0.1f,
            bool includeDisabled = true)
            where T : unmanaged, IComponentData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(hashSet, nameof(hashSet));
            EnsurePollInterval(pollInterval);

            world.Register<T>();

            var manager = new SyncHashSetManager<T>(world, hashSet, pollInterval, includeDisabled);
            return new SyncHashSetHandle<T>(manager);
        }

        // ---- Buffer collection sync (single entity's DynamicBuffer<T>, via BufferCDCManager) ----
        //
        // Buffer methods mirror the DynamicBuffer of ONE entity, not a set of entities.
        // They are event-driven (driven by BufferCDCManager's OnUpdate), so there is no
        // pollInterval or batchInterval. The entity must have the buffer at construction time;
        // otherwise construction throws InvalidOperationException.
        //
        // When the buffer is removed from the entity (Presence -> Absent), the collection is
        // cleared. If it is re-added later, the collection is repopulated from the new snapshot.
        //
        // includeDisabled: When false, the collection is cleared while the buffer's
        // IEnableableComponent state is disabled, and repopulated on re-enable. T must implement
        // IEnableableComponent in this case, otherwise construction throws InvalidOperationException.

        /// <summary>
        /// Mirrors the <c>DynamicBuffer&lt;T&gt;</c> of <paramref name="entity"/> into an
        /// <see cref="ObservableList{T}"/>, preserving insertion order.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The list is rebuilt via <c>Clear()</c> + <c>AddRange()</c> on
        /// every buffer change. This is not a diff-based update.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: The current buffer contents are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Presence</b>: If the buffer is removed from the entity, the list is cleared.
        /// If re-added, the list is repopulated from the new snapshot.
        /// </para>
        /// <para>
        /// <b>includeDisabled</b>: See the family-level notes above.
        /// </para>
        /// </remarks>
        /// <param name="world">The World that owns <paramref name="entity"/>.</param>
        /// <param name="entity">The entity whose buffer is mirrored. Must have the buffer.</param>
        /// <param name="collection">The list to populate. Must not be null.</param>
        /// <param name="includeDisabled">Whether to include the buffer while its enableable state is disabled.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="collection"/> is null.</exception>
        /// <exception cref="InvalidOperationException">If <paramref name="entity"/> does not have the buffer, or if <paramref name="includeDisabled"/> is <c>false</c> and <typeparamref name="T"/> does not implement <see cref="IEnableableComponent"/>.</exception>
        public static SyncBufferListHandle<T> SyncBufferList<T>(
            this World world,
            Entity entity,
            ObservableList<T> collection,
            bool includeDisabled = true)
            where T : unmanaged, IBufferElementData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(collection, nameof(collection));

            world.RegisterBuffer<T>();

            var manager = new SyncBufferListManager<T>(world, entity, collection, includeDisabled);
            return new SyncBufferListHandle<T>(manager);
        }

        /// <summary>
        /// Mirrors the <c>DynamicBuffer&lt;T&gt;</c> of <paramref name="entity"/> into an
        /// <see cref="ObservableDictionary{TKey, TValue}"/>, keyed by <paramref name="keySelector"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The dictionary is rebuilt via <c>Clear()</c> + per-element
        /// <c>Add</c> on every buffer change.
        /// </para>
        /// <para>
        /// <b>Key uniqueness</b>: If two buffer elements produce the same key, the last one wins
        /// (because <c>dictionary[key] = value</c> overwrites).
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: The current buffer contents are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Presence and includeDisabled</b>: See the family-level notes above.
        /// </para>
        /// </remarks>
        /// <param name="world">The World that owns <paramref name="entity"/>.</param>
        /// <param name="entity">The entity whose buffer is mirrored. Must have the buffer.</param>
        /// <param name="dictionary">The dictionary to populate. Must not be null.</param>
        /// <param name="keySelector">Produces the key for each element. Must not be null.</param>
        /// <param name="includeDisabled">Whether to include the buffer while its enableable state is disabled.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/>, <paramref name="dictionary"/>, or <paramref name="keySelector"/> is null.</exception>
        /// <exception cref="InvalidOperationException">If <paramref name="entity"/> does not have the buffer, or if <paramref name="includeDisabled"/> is <c>false</c> and <typeparamref name="T"/> does not implement <see cref="IEnableableComponent"/>.</exception>
        public static SyncBufferDictionaryHandle<TKey, T> SyncBufferDictionary<TKey, T>(
            this World world,
            Entity entity,
            ObservableDictionary<TKey, T> dictionary,
            Func<T, TKey> keySelector,
            bool includeDisabled = true)
            where T : unmanaged, IBufferElementData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(dictionary, nameof(dictionary));
            EnsureNotNull(keySelector, nameof(keySelector));

            world.RegisterBuffer<T>();

            var manager = new SyncBufferDictionaryManager<TKey, T>(
                world, entity, dictionary, keySelector, includeDisabled);
            return new SyncBufferDictionaryHandle<TKey, T>(manager);
        }

        /// <summary>
        /// Mirrors the <c>DynamicBuffer&lt;T&gt;</c> of <paramref name="entity"/> into an
        /// <see cref="ObservableHashSet{T}"/>, deduplicating values.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The set is rebuilt via <c>Clear()</c> + <c>AddRange()</c> on
        /// every buffer change.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: The current buffer contents are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Presence and includeDisabled</b>: See the family-level notes above.
        /// </para>
        /// </remarks>
        /// <param name="world">The World that owns <paramref name="entity"/>.</param>
        /// <param name="entity">The entity whose buffer is mirrored. Must have the buffer.</param>
        /// <param name="hashSet">The set to populate. Must not be null.</param>
        /// <param name="includeDisabled">Whether to include the buffer while its enableable state is disabled.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="hashSet"/> is null.</exception>
        /// <exception cref="InvalidOperationException">If <paramref name="entity"/> does not have the buffer, or if <paramref name="includeDisabled"/> is <c>false</c> and <typeparamref name="T"/> does not implement <see cref="IEnableableComponent"/>.</exception>
        public static SyncBufferHashSetHandle<T> SyncBufferHashSet<T>(
            this World world,
            Entity entity,
            ObservableHashSet<T> hashSet,
            bool includeDisabled = true)
            where T : unmanaged, IBufferElementData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(hashSet, nameof(hashSet));

            world.RegisterBuffer<T>();

            var manager = new SyncBufferHashSetManager<T>(world, entity, hashSet, includeDisabled);
            return new SyncBufferHashSetHandle<T>(manager);
        }

        /// <summary>
        /// Mirrors the <c>DynamicBuffer&lt;T&gt;</c> of <paramref name="entity"/> into an
        /// <see cref="ObservableQueue{T}"/>, preserving FIFO order (buffer[0] is the front).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The queue is rebuilt via <c>Clear()</c> + <c>EnqueueRange()</c>
        /// on every buffer change.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: The current buffer contents are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Presence and includeDisabled</b>: See the family-level notes above.
        /// </para>
        /// </remarks>
        /// <param name="world">The World that owns <paramref name="entity"/>.</param>
        /// <param name="entity">The entity whose buffer is mirrored. Must have the buffer.</param>
        /// <param name="queue">The queue to populate. Must not be null.</param>
        /// <param name="includeDisabled">Whether to include the buffer while its enableable state is disabled.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="queue"/> is null.</exception>
        /// <exception cref="InvalidOperationException">If <paramref name="entity"/> does not have the buffer, or if <paramref name="includeDisabled"/> is <c>false</c> and <typeparamref name="T"/> does not implement <see cref="IEnableableComponent"/>.</exception>
        public static SyncBufferQueueHandle<T> SyncBufferQueue<T>(
            this World world,
            Entity entity,
            ObservableQueue<T> queue,
            bool includeDisabled = true)
            where T : unmanaged, IBufferElementData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(queue, nameof(queue));

            world.RegisterBuffer<T>();

            var manager = new SyncBufferQueueManager<T>(world, entity, queue, includeDisabled);
            return new SyncBufferQueueHandle<T>(manager);
        }

        /// <summary>
        /// Mirrors the <c>DynamicBuffer&lt;T&gt;</c> of <paramref name="entity"/> into an
        /// <see cref="ObservableStack{T}"/>, preserving LIFO order (buffer[^1] is the top).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The stack is rebuilt via <c>Clear()</c> + <c>PushRange()</c>
        /// on every buffer change. <c>PushRange</c> iterates the snapshot in array order, so the
        /// last buffer element becomes the top of the stack.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: The current buffer contents are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Presence and includeDisabled</b>: See the family-level notes above.
        /// </para>
        /// </remarks>
        /// <param name="world">The World that owns <paramref name="entity"/>.</param>
        /// <param name="entity">The entity whose buffer is mirrored. Must have the buffer.</param>
        /// <param name="stack">The stack to populate. Must not be null.</param>
        /// <param name="includeDisabled">Whether to include the buffer while its enableable state is disabled.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="stack"/> is null.</exception>
        /// <exception cref="InvalidOperationException">If <paramref name="entity"/> does not have the buffer, or if <paramref name="includeDisabled"/> is <c>false</c> and <typeparamref name="T"/> does not implement <see cref="IEnableableComponent"/>.</exception>
        public static SyncBufferStackHandle<T> SyncBufferStack<T>(
            this World world,
            Entity entity,
            ObservableStack<T> stack,
            bool includeDisabled = true)
            where T : unmanaged, IBufferElementData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(stack, nameof(stack));

            world.RegisterBuffer<T>();

            var manager = new SyncBufferStackManager<T>(world, entity, stack, includeDisabled);
            return new SyncBufferStackHandle<T>(manager);
        }

        /// <summary>
        /// Mirrors the <c>DynamicBuffer&lt;T&gt;</c> of <paramref name="entity"/> into an
        /// <see cref="ObservableRingBuffer{T}"/>, preserving insertion order (no capacity limit).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The ring buffer is rebuilt via <c>Clear()</c> +
        /// <c>AddLastRange()</c> on every buffer change.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: The current buffer contents are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Presence and includeDisabled</b>: See the family-level notes above.
        /// </para>
        /// </remarks>
        /// <param name="world">The World that owns <paramref name="entity"/>.</param>
        /// <param name="entity">The entity whose buffer is mirrored. Must have the buffer.</param>
        /// <param name="ringBuffer">The ring buffer to populate. Must not be null.</param>
        /// <param name="includeDisabled">Whether to include the buffer while its enableable state is disabled.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="ringBuffer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">If <paramref name="entity"/> does not have the buffer, or if <paramref name="includeDisabled"/> is <c>false</c> and <typeparamref name="T"/> does not implement <see cref="IEnableableComponent"/>.</exception>
        public static SyncBufferRingBufferHandle<T> SyncBufferRingBuffer<T>(
            this World world,
            Entity entity,
            ObservableRingBuffer<T> ringBuffer,
            bool includeDisabled = true)
            where T : unmanaged, IBufferElementData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(ringBuffer, nameof(ringBuffer));

            world.RegisterBuffer<T>();

            var manager = new SyncBufferRingBufferManager<T>(world, entity, ringBuffer, includeDisabled);
            return new SyncBufferRingBufferHandle<T>(manager);
        }

        /// <summary>
        /// Mirrors the <c>DynamicBuffer&lt;T&gt;</c> of <paramref name="entity"/> into a
        /// capacity-limited <see cref="ObservableFixedSizeRingBuffer{T}"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Update strategy</b>: The ring buffer is rebuilt via <c>Clear()</c> +
        /// <c>AddLastRange()</c> on every buffer change. If the buffer has more elements than
        /// the ring buffer's fixed capacity, the oldest elements are evicted; only the newest
        /// <c>capacity</c> elements remain.
        /// </para>
        /// <para>
        /// <b>Initial sync</b>: The current buffer contents are captured synchronously in the constructor.
        /// </para>
        /// <para>
        /// <b>Presence and includeDisabled</b>: See the family-level notes above.
        /// </para>
        /// </remarks>
        /// <param name="world">The World that owns <paramref name="entity"/>.</param>
        /// <param name="entity">The entity whose buffer is mirrored. Must have the buffer.</param>
        /// <param name="ringBuffer">The fixed-size ring buffer to populate. Its capacity governs eviction.</param>
        /// <param name="includeDisabled">Whether to include the buffer while its enableable state is disabled.</param>
        /// <exception cref="ArgumentNullException">If <paramref name="world"/> or <paramref name="ringBuffer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">If <paramref name="entity"/> does not have the buffer, or if <paramref name="includeDisabled"/> is <c>false</c> and <typeparamref name="T"/> does not implement <see cref="IEnableableComponent"/>.</exception>
        public static SyncBufferFixedSizeRingBufferHandle<T> SyncBufferFixedSizeRingBuffer<T>(
            this World world,
            Entity entity,
            ObservableFixedSizeRingBuffer<T> ringBuffer,
            bool includeDisabled = true)
            where T : unmanaged, IBufferElementData
        {
            EnsureNotNull(world, nameof(world));
            EnsureNotNull(ringBuffer, nameof(ringBuffer));

            world.RegisterBuffer<T>();

            var manager = new SyncBufferFixedSizeRingBufferManager<T>(world, entity, ringBuffer, includeDisabled);
            return new SyncBufferFixedSizeRingBufferHandle<T>(manager);
        }

        private static void EnsureNotNull<T>(T obj, string paramName) where T : class
        {
            if (obj == null) throw new ArgumentNullException(paramName);
        }

        private static void EnsurePollInterval(float pollInterval)
        {
            if (float.IsNaN(pollInterval) || pollInterval < 0f)
                throw new ArgumentOutOfRangeException(nameof(pollInterval), "pollInterval must be >= 0.");
        }

        private static void EnsureBatchInterval(float batchInterval)
        {
            if (float.IsNaN(batchInterval) || batchInterval < 0f)
                throw new ArgumentOutOfRangeException(nameof(batchInterval), "batchInterval must be >= 0.");
        }
    }
}
