using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using ObservableCollections;

namespace UStream.Internal
{
    /// <summary>
    /// SyncList はバッチング（batchInterval）とインデックス追跡を持つため、
    /// SyncImmediateEntityCollectionManagerBase の「即時反映」フローには乗らない。
    /// SyncEntityCollectionManagerBase のインフラ（クエリ / ポーリング / 購読 / Dispose）
    /// のみを利用し、RefreshAndSync とバッチ処理は独自に実装する。
    /// </summary>
    internal sealed class SyncListManager<T>
        : SyncEntityCollectionManagerBase<T, ObservableList<T>>
        where T : unmanaged, IComponentData
    {
        private readonly Dictionary<Entity, int> _entityIndexMap = new();

        private readonly List<Entity> _pendingRemoveEntities = new();
        private readonly HashSet<Entity> _pendingRemoveSet = new();

        private readonly List<(Entity Entity, T Value)> _pendingAdds = new();
        private readonly HashSet<Entity> _pendingAddSet = new();

        private readonly List<T> _valuesCache = new();
        private readonly List<(Entity Entity, int Index)> _removeIndicesCache = new();
        private readonly List<int> _removedIndicesCache = new();
        private readonly List<Entity> _entityKeysCache = new();

        private readonly float _batchInterval;
        private float _batchTimer;

        public SyncListManager(
            World world,
            ObservableList<T> list,
            float pollInterval,
            float batchInterval,
            bool includeDisabled)
            : base(world, list, pollInterval, includeDisabled)
        {
            _batchInterval = batchInterval;
            Flush();  // 初期同期（detect + flush batch）
        }

        protected override void UpdateCore(float deltaTime)
        {
            base.UpdateCore(deltaTime);   // ポーリング
            UpdateBatching(deltaTime);    // バッチ
        }

        protected override void RefreshAndSync()
        {
            // 検出のみ。実際の反映は FlushPending → FlushBatch で行う。
            using var entities = Query.ToEntityArray(Allocator.Temp);
            RefreshCurrentEntitySet(entities);

            foreach (var entity in _entityIndexMap.Keys)
            {
                if (CurrentEntitySet.Contains(entity)) continue;
                if (_pendingRemoveSet.Add(entity))
                    _pendingRemoveEntities.Add(entity);
            }

            foreach (var entity in entities)
            {
                if (_entityIndexMap.ContainsKey(entity)) continue;
                if (!_pendingAddSet.Add(entity)) continue;

                var value = World.EntityManager.GetComponentData<T>(entity);
                _pendingAdds.Add((entity, value));
            }
        }

        protected override void FlushPending() => FlushBatch();

        protected override void OnBeforeDispose() => FlushBatch();

        protected override void OnDisposeManagedState()
        {
            _entityIndexMap.Clear();
            _pendingRemoveEntities.Clear();
            _pendingRemoveSet.Clear();
            _pendingAdds.Clear();
            _pendingAddSet.Clear();
            _valuesCache.Clear();
            _removeIndicesCache.Clear();
            _removedIndicesCache.Clear();
            _entityKeysCache.Clear();
        }

        private void UpdateBatching(float deltaTime)
        {
            if (_batchInterval <= 0f)
            {
                FlushBatch();
                return;
            }

            _batchTimer += deltaTime;
            if (_batchTimer < _batchInterval) return;

            _batchTimer = 0f;
            FlushBatch();
        }

        private void FlushBatch()
        {
            if (_pendingRemoveEntities.Count > 0)
                FlushRemovals();

            if (_pendingAdds.Count > 0)
                FlushAdditions();
        }

        // ---- 以下、バッチ反映の詳細（既存実装と同じロジック） ----

        private void FlushRemovals()
        {
            CollectRemoveIndices();
            RemoveListRanges();
            UpdateIndicesAfterRemovals();
            DisposeRemovedSubscriptions();
            ClearPendingRemovals();
        }

        private void CollectRemoveIndices()
        {
            _removeIndicesCache.Clear();
            EnsureCapacity(_removeIndicesCache, _pendingRemoveEntities.Count);

            foreach (var entity in _pendingRemoveEntities)
            {
                if (_entityIndexMap.TryGetValue(entity, out var index))
                    _removeIndicesCache.Add((entity, index));
            }

            _removeIndicesCache.Sort(
                static (a, b) => b.Index.CompareTo(a.Index));
        }

        private void RemoveListRanges()
        {
            int rangeStart = -1;
            int rangeCount = 0;

            foreach (var (_, index) in _removeIndicesCache)
            {
                if (rangeStart < 0) { rangeStart = index; rangeCount = 1; continue; }

                if (index == rangeStart - rangeCount) { rangeCount++; continue; }

                ApplyRemoveRange(rangeStart, rangeCount);
                rangeStart = index;
                rangeCount = 1;
            }

            ApplyRemoveRange(rangeStart, rangeCount);
        }

        private void ApplyRemoveRange(int highestIndex, int count)
        {
            if (count <= 0) return;
            int firstIndex = highestIndex - count + 1;
            if (count == 1) Collection.RemoveAt(firstIndex);
            else Collection.RemoveRange(firstIndex, count);
        }

        private void UpdateIndicesAfterRemovals()
        {
            CollectRemovedIndices();
            if (_removedIndicesCache.Count == 0) return;

            foreach (var entity in GetEntityKeysSnapshot())
            {
                int currentIndex = _entityIndexMap[entity];
                int removedBeforeOrAt = GetRemovedIndexCountAtOrBefore(currentIndex);
                _entityIndexMap[entity] = currentIndex - removedBeforeOrAt;
            }

            RemoveEntitiesFromIndexMap();
        }

        private void CollectRemovedIndices()
        {
            _removedIndicesCache.Clear();
            foreach (var entity in _pendingRemoveEntities)
            {
                if (_entityIndexMap.TryGetValue(entity, out var index))
                    _removedIndicesCache.Add(index);
            }
            _removedIndicesCache.Sort();
        }

        private List<Entity> GetEntityKeysSnapshot()
        {
            _entityKeysCache.Clear();
            EnsureCapacity(_entityKeysCache, _entityIndexMap.Count);
            _entityKeysCache.AddRange(_entityIndexMap.Keys);
            return _entityKeysCache;
        }

        private int GetRemovedIndexCountAtOrBefore(int index)
        {
            int position = _removedIndicesCache.BinarySearch(index);
            if (position >= 0) return position + 1;
            return ~position;
        }

        private void RemoveEntitiesFromIndexMap()
        {
            foreach (var entity in _pendingRemoveEntities)
                _entityIndexMap.Remove(entity);
        }

        private void DisposeRemovedSubscriptions()
        {
            foreach (var entity in _pendingRemoveEntities)
                DisposeSubscription(entity);
        }

        private void ClearPendingRemovals()
        {
            _pendingRemoveEntities.Clear();
            _pendingRemoveSet.Clear();
        }

        private void FlushAdditions()
        {
            AppendPendingValues();
            RegisterPendingIndices();
            SubscribeToPendingEntities();

            _pendingAdds.Clear();
            _pendingAddSet.Clear();
        }

        private void AppendPendingValues()
        {
            _valuesCache.Clear();
            EnsureCapacity(_valuesCache, _pendingAdds.Count);
            foreach (var (_, value) in _pendingAdds)
                _valuesCache.Add(value);
            Collection.AddRange(_valuesCache);
        }

        private void RegisterPendingIndices()
        {
            int startIndex = Collection.Count - _pendingAdds.Count;
            for (int i = 0; i < _pendingAdds.Count; i++)
            {
                var entity = _pendingAdds[i].Entity;
                _entityIndexMap[entity] = startIndex + i;
            }
        }

        private void SubscribeToPendingEntities()
        {
            foreach (var (entity, _) in _pendingAdds)
            {
                SubscribeToEntity(entity, newValue =>
                {
                    if (!_entityIndexMap.TryGetValue(entity, out var index))
                        return;
                    Collection[index] = newValue;
                });
            }
        }

        private static void EnsureCapacity<TValue>(List<TValue> list, int requiredCapacity)
        {
            if (list.Capacity < requiredCapacity)
                list.Capacity = requiredCapacity;
        }
    }
}
