using R3;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;

namespace UStream.Internal
{
    internal sealed partial class BufferCDCManager<T> : SystemBase, ICDCManager
        where T : unmanaged, IBufferElementData
    {
        private NativeParallelHashMap<Entity, BufferTrackedState<T>> _unmanagedStates;
        private Dictionary<Entity, BufferManagedState<T>> _managedStates;
        private NativeList<Entity> _changedList;
        private EntityQuery _query;
        private readonly List<Entity> _toRemoveCache = new();

        // Phase3 で収集したスナップショットを Phase4 で通知するためのキャッシュ。
        // Phase3 では lookup を使い切ってここに貯めるだけにし、ユーザーコードは呼ばない。
        // Phase4 では lookup に一切触らず、収集済みのローカルデータだけで OnNext を呼ぶ。
        // これにより、購読者コールバックが構造変更を行っても BufferLookup の
        // AtomicSafetyHandle が invalidate される影響を受けない。
        private readonly List<(Entity Entity, BufferManagedState<T> Managed, T[] Snapshot)>
            _pendingNotifications = new();

        private readonly ReconciliationBatch<BufferManagedState<T>, PresenceChange> _batch = new();

        private Action<Entity, BufferManagedState<T>> _terminateDelegate;
        private Action<PresenceChange> _applyPresenceChangeDelegate;

        private struct PresenceChange
        {
            public Entity Entity;
            public BufferManagedState<T> Managed;
            public bool NowPresent;
            public T[] Snapshot;
        }

        protected override void OnCreate()
        {
            var builder = new EntityQueryBuilder(Allocator.Temp)
                .WithAll<T>()
                .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState);
            _query = GetEntityQuery(builder);
            _query.SetChangedVersionFilter(ComponentType.ReadOnly<T>());

            _unmanagedStates = new NativeParallelHashMap<Entity, BufferTrackedState<T>>(1024, Allocator.Persistent);
            _changedList = new NativeList<Entity>(Allocator.Persistent);
            _managedStates = new Dictionary<Entity, BufferManagedState<T>>();

            _terminateDelegate = TerminateState;
            _applyPresenceChangeDelegate = ApplyPresenceChange;
        }

        protected override void OnUpdate()
        {
            var lookup = GetBufferLookup<T>(true);

            Phase0_Reconcile(lookup);
            Phase1_EnsureCapacity();
            var handle = Phase2_Schedule();
            Phase3_CollectChangedSnapshots(lookup, handle);
            Phase4_NotifyChangedEntities();
        }

        private void Phase0_Reconcile(BufferLookup<T> lookup)
        {
            _toRemoveCache.Clear();
            _batch.Clear();

            // --- 検出フェーズ ---
            // _managedStates を foreach で走査するのみで、Subject への通知は一切行わない。
            // DynamicBuffer のスナップショット取得や UnsafeList (Allocator.Persistent) の
            // 確保・_unmanagedStates への登録はこのフェーズ内で完結させる。
            foreach (var kv in _managedStates)
            {
                var entity = kv.Key;
                var managed = kv.Value;

                if (!EntityManager.Exists(entity))
                {
                    _batch.QueueTerminate(entity, managed);
                    _toRemoveCache.Add(entity);
                    continue;
                }

                bool hasBuffer = lookup.HasBuffer(entity);
                if (hasBuffer != managed.IsPresent)
                {
                    DetectPresenceChange(entity, managed, hasBuffer, lookup);
                }
            }

            // 構造変更（Remove）はここで完結させる。まだ通知を発火していないため安全。
            foreach (var entity in _toRemoveCache)
                _managedStates.Remove(entity);

            // --- 通知フェーズ ---
            // foreach を完全に抜けた後なので、コールバック内で Capture.ReadBuffer<T> 等が
            // 呼ばれ _managedStates.Add が発生しても安全。
            _batch.Flush(_terminateDelegate, _applyPresenceChangeDelegate);
        }

        private void Phase1_EnsureCapacity()
        {
            int required = _query.CalculateEntityCount();
            if (_changedList.Capacity < required)
                _changedList.Capacity = required;
            _changedList.Clear();
        }

        private JobHandle Phase2_Schedule()
        {
            var job = new BufferScanAndCompareJob<T>
            {
                EntityTypeHandle = GetEntityTypeHandle(),
                BufferTypeHandle = GetBufferTypeHandle<T>(true),
                StateMap = _unmanagedStates.AsReadOnly(),
                ChangedEntities = _changedList.AsParallelWriter()
            };
            return job.Schedule(_query, Dependency);
        }

        /// <summary>
        /// Phase3：変更された Entity のスナップショットを収集する。
        /// lookup はこのメソッド内でのみ使用し、ユーザーコード（Subject.OnNext）は呼ばない。
        ///
        /// なぜユーザーコードを呼ばないのか：
        ///   BufferLookup は AtomicSafetyHandle で保護されており、一度でも構造変更
        ///   （Entity 破棄、コンポーネント追加/削除など）が発生すると、既存の lookup は
        ///   すべて無効化される。無効化された lookup は HasBuffer / TryGetBuffer /
        ///   インデクサのいずれを呼んでも ObjectDisposedException を投げる。
        ///   （どの Entity を指定しても同じ。TryGet 系でも CheckReadAndThrow を通るため回避不可）
        ///
        ///   旧実装では foreach ループ内で lookup[entity] と OnNext を交互に呼んでいたため、
        ///   あるイテレーションの OnNext が購読者コールバック経由で構造変更を行うと、
        ///   次イテレーションの lookup[entity] が例外を投げていた。
        ///
        ///   そこで Phase3 では lookup を使い切って T[] をローカルにコピーするだけに留め、
        ///   通知は Phase4 に分離する。Phase4 は lookup を一切参照しないため、
        ///   購読者コールバックが何をしても安全である。
        /// </summary>
        private void Phase3_CollectChangedSnapshots(BufferLookup<T> lookup, JobHandle handle)
        {
            handle.Complete();

            _pendingNotifications.Clear();
            _pendingNotifications.Capacity = Math.Max(
                _pendingNotifications.Capacity, _changedList.Length);

            foreach (var entity in _changedList)
            {
                if (!EntityManager.Exists(entity))
                    continue;
                if (!_managedStates.TryGetValue(entity, out var managed))
                    continue;
                if (!managed.IsPresent)
                    continue;

                DynamicBuffer<T> buffer = lookup[entity];
                using var nativeSnapshot = buffer.ToNativeArray(Allocator.Temp);

                if (_unmanagedStates.TryGetValue(entity, out var tracked))
                {
                    tracked.CachedContents.CopyFrom(nativeSnapshot);
                    _unmanagedStates[entity] = tracked;
                }

                T[] snapshot = nativeSnapshot.ToArray();
                managed.CachedContents = snapshot;

                _pendingNotifications.Add((entity, managed, snapshot));
            }
        }

        /// <summary>
        /// Phase4：Phase3 で収集したスナップショットを購読者へ通知する。
        /// lookup には一切触らないため、購読者コールバックが構造変更を行っても安全。
        ///
        /// 通知直前の EntityManager.Exists 再確認は、安全性のためではなく
        /// 「直前の通知で破棄された Entity への不要な通知を避ける」ための最適化である。
        /// EntityManager.Exists は lookup ではなく EntityManager を直接参照するため、
        /// 構造変更の影響を受けない。
        /// </summary>
        private void Phase4_NotifyChangedEntities()
        {
            foreach (var (entity, managed, snapshot) in _pendingNotifications)
            {
                if (!EntityManager.Exists(entity))
                    continue;
                if (!managed.IsPresent)
                    continue;

                managed.Subject.OnNext(snapshot);
            }

            _pendingNotifications.Clear();
        }

        internal BufferManagedState<T> GetOrCreateState(Entity entity)
        {
            if (_managedStates.TryGetValue(entity, out var managed))
                return managed;

            bool hasBuffer = EntityManager.HasBuffer<T>(entity);
            var newManaged = new BufferManagedState<T> { IsPresent = hasBuffer };

            if (hasBuffer)
            {
                var buffer = EntityManager.GetBuffer<T>(entity);
                using var nativeSnapshot = buffer.ToNativeArray(Allocator.Temp);
                T[] snapshot = nativeSnapshot.ToArray();

                newManaged.Subject = new BehaviorSubject<T[]>(snapshot);
                newManaged.CachedContents = snapshot;

                var tracked = new BufferTrackedState<T>
                {
                    CachedContents = new UnsafeList<T>(buffer.Length, Allocator.Persistent)
                };
                tracked.CachedContents.CopyFrom(nativeSnapshot);
                _unmanagedStates.TryAdd(entity, tracked);
            }
            else
            {
                newManaged.Subject = null;
            }

            _managedStates.Add(entity, newManaged);
            return newManaged;
        }

        internal Observable<T[]> GetOrCreateStream(Entity entity)
        {
            if (!EntityManager.HasBuffer<T>(entity))
                throw new InvalidOperationException($"Entity {entity} does not have buffer component {typeof(T)}.");
            var managed = GetOrCreateState(entity);
            if (!managed.IsPresent)
                throw new InvalidOperationException($"Entity {entity} does not have buffer component {typeof(T)}.");
            return managed.Subject;
        }

        internal Observable<bool> GetOrCreatePresenceStream(Entity entity)
        {
            var managed = GetOrCreateState(entity);
            managed.PresenceSubject ??= new Subject<bool>();
            return managed.PresenceSubject;
        }

        /// <summary>
        /// Presence 変化を検出し、通知に必要なデータ（スナップショット等）を収集する。
        /// _unmanagedStates への読み書きはここで完結させて良いが、
        /// managed（_managedStates の値）が持つ Subject への通知はここでは行わない
        /// （_batch に積むだけ）。
        /// </summary>
        private void DetectPresenceChange(Entity entity, BufferManagedState<T> managed, bool hasBuffer, BufferLookup<T> lookup)
        {
            switch (hasBuffer, managed.IsPresent)
            {
                // Present → Absent
                case (false, true):
                    {
                        if (_unmanagedStates.TryGetValue(entity, out var tracked))
                        {
                            if (tracked.CachedContents.IsCreated)
                                tracked.CachedContents.Dispose();
                            _unmanagedStates.Remove(entity);
                        }

                        _batch.QueueChange(new PresenceChange
                        {
                            Entity = entity,
                            Managed = managed,
                            NowPresent = false,
                            Snapshot = null
                        });
                        break;
                    }

                // Absent → Present
                case (true, false):
                    {
                        DynamicBuffer<T> buffer = lookup[entity];
                        using var nativeSnapshot = buffer.ToNativeArray(Allocator.Temp);
                        T[] snapshot = nativeSnapshot.ToArray();

                        var newTracked = new BufferTrackedState<T>
                        {
                            CachedContents = new UnsafeList<T>(buffer.Length, Allocator.Persistent)
                        };
                        newTracked.CachedContents.CopyFrom(nativeSnapshot);
                        _unmanagedStates.TryAdd(entity, newTracked);

                        _batch.QueueChange(new PresenceChange
                        {
                            Entity = entity,
                            Managed = managed,
                            NowPresent = true,
                            Snapshot = snapshot
                        });
                        break;
                    }

                default:
                    break;
            }
        }

        /// <summary>
        /// Phase0_Reconcile の検出フェーズで判定された Presence 変化を実際に適用し、通知する。
        /// 呼び出し元（ReconciliationBatch.Flush）は _managedStates の foreach の
        /// 外側であることを保証している必要がある。
        /// </summary>
        private void ApplyPresenceChange(PresenceChange change)
        {
            var managed = change.Managed;

            if (!change.NowPresent) // Present → Absent
            {
                managed.IsPresent = false;
                managed.CachedContents = null;
                managed.PresenceSubject?.OnNext(false);
                return;
            }

            // Absent → Present
            managed.IsPresent = true;
            managed.CachedContents = change.Snapshot;
            managed.PresenceSubject?.OnNext(true);

            if (managed.Subject != null)
                managed.Subject.OnNext(change.Snapshot);
            else
                managed.Subject = new BehaviorSubject<T[]>(change.Snapshot);
        }

        private void TerminateState(Entity entity, BufferManagedState<T> managed)
        {
            if (managed.Subject != null)
            {
                managed.Subject.OnCompleted();
                managed.Subject.Dispose();
            }

            if (managed.PresenceSubject != null)
            {
                managed.PresenceSubject.OnCompleted();
                managed.PresenceSubject.Dispose();
            }

            managed.CachedContents = null;

            // _unmanagedStates は _managedStates とは別のコレクションであるため、
            // ここで直接 Remove しても Phase0_Reconcile の foreach 安全性には影響しない。
            if (_unmanagedStates.TryGetValue(entity, out var tracked))
            {
                if (tracked.CachedContents.IsCreated)
                    tracked.CachedContents.Dispose();
                _unmanagedStates.Remove(entity);
            }
        }

        void ICDCManager.ForceRefresh(Entity entity)
        {
            if (!_managedStates.TryGetValue(entity, out var managed))
                return;
            if (!managed.IsPresent)
                return;
            if (!EntityManager.Exists(entity))
                return;

            var lookup = GetBufferLookup<T>(true);
            if (!lookup.HasBuffer(entity))
                return;

            DynamicBuffer<T> buffer = lookup[entity];
            using var nativeSnapshot = buffer.ToNativeArray(Allocator.Temp);

            if (_unmanagedStates.TryGetValue(entity, out var tracked))
            {
                tracked.CachedContents.CopyFrom(nativeSnapshot);
                _unmanagedStates[entity] = tracked;
            }

            T[] snapshot = nativeSnapshot.ToArray();
            managed.CachedContents = snapshot;
            managed.Subject.OnNext(snapshot);
        }

        object ICDCManager.GetSubject(Entity entity)
        {
            if (_managedStates.TryGetValue(entity, out var managed))
                return managed.Subject;
            return null;
        }

        protected override void OnDestroy()
        {
            foreach (var kv in _unmanagedStates)
                if (kv.Value.CachedContents.IsCreated)
                    kv.Value.CachedContents.Dispose();

            _unmanagedStates.Dispose();
            _changedList.Dispose();

            foreach (var kv in _managedStates)
            {
                if (kv.Value.Subject != null)
                {
                    kv.Value.Subject.OnCompleted();
                    kv.Value.Subject.Dispose();
                }
                if (kv.Value.PresenceSubject != null)
                {
                    kv.Value.PresenceSubject.OnCompleted();
                    kv.Value.PresenceSubject.Dispose();
                }
            }
            _managedStates.Clear();

            _pendingNotifications.Clear();
        }
    }
}
