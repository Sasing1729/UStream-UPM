using System;
using System.Collections.Generic;
using R3;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace UStream.Internal
{
    internal sealed partial class ComponentCDCManager<T> : SystemBase, ICDCManager
        where T : unmanaged, IComponentData
    {
        private NativeParallelHashMap<Entity, ComponentTrackedState<T>> _unmanagedStates;
        private Dictionary<Entity, ComponentManagedState<T>> _managedStates;
        private NativeList<Entity> _changedList;
        private EntityQuery _query;
        private readonly List<Entity> _toRemoveCache = new();

        // Phase3 で収集した値を Phase4 で通知するためのキャッシュ。
        // 詳細は Phase3_CollectChangedSnapshots のドキュメントを参照。
        private readonly List<(Entity Entity, ComponentManagedState<T> Managed, T Value)>
            _pendingNotifications = new();

        private readonly ReconciliationBatch<ComponentManagedState<T>, PresenceChange> _batch = new();

        private Action<Entity, ComponentManagedState<T>> _terminateDelegate;
        private Action<PresenceChange> _applyPresenceChangeDelegate;

        private struct PresenceChange
        {
            public Entity Entity;
            public ComponentManagedState<T> Managed;
            public bool NowPresent;
            public T Value; // NowPresent == true の場合のみ有効
        }

        protected override void OnCreate()
        {
            var builder = new EntityQueryBuilder(Allocator.Temp)
                .WithAll<T>()
                .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState);
            _query = GetEntityQuery(builder);
            _query.SetChangedVersionFilter(ComponentType.ReadOnly<T>());

            _unmanagedStates = new NativeParallelHashMap<Entity, ComponentTrackedState<T>>(1024, Allocator.Persistent);
            _changedList = new NativeList<Entity>(Allocator.Persistent);
            _managedStates = new Dictionary<Entity, ComponentManagedState<T>>();

            _terminateDelegate = TerminateState;
            _applyPresenceChangeDelegate = ApplyPresenceChange;
        }

        protected override void OnUpdate()
        {
            var lookup = GetComponentLookup<T>(true);

            Phase0_Reconcile(lookup);
            Phase1_EnsureCapacity();
            var handle = Phase2_Schedule();
            Phase3_CollectChangedSnapshots(lookup, handle);
            Phase4_NotifyChangedEntities();
        }

        protected override void OnDestroy()
        {
            _unmanagedStates.Dispose();
            _changedList.Dispose();

            foreach (var kv in _managedStates)
            {
                if (kv.Value.Subject != null)
                {
                    kv.Value.Subject.OnCompleted();
                    kv.Value.Subject.Dispose();
                }
            }
            _managedStates.Clear();

            _pendingNotifications.Clear();
        }

        private void Phase0_Reconcile(ComponentLookup<T> lookup)
        {
            _toRemoveCache.Clear();
            _batch.Clear();

            // --- 検出フェーズ ---
            // ここでは _managedStates を foreach で走査するのみで、Subject への通知は一切行わない。
            // lookup へのアクセス（値の読み取り）はこのフェーズ内で完結させ、必要な値はすべて
            // PresenceChange にコピーしておく。これにより、後段の通知フェーズで
            // ユーザーコールバックが構造変更を行っても lookup の有効性に依存しない。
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

                bool hasComponent = lookup.HasComponent(entity);
                if (hasComponent != managed.IsPresent)
                {
                    T value = hasComponent ? lookup[entity] : default;
                    _batch.QueueChange(new PresenceChange
                    {
                        Entity = entity,
                        Managed = managed,
                        NowPresent = hasComponent,
                        Value = value
                    });
                }
            }

            // _managedStates からの削除（構造変更）はここで完結させる。
            // この時点ではまだ通知を一切発火していないため、再入が起きても安全。
            foreach (var entity in _toRemoveCache)
                _managedStates.Remove(entity);

            // --- 通知フェーズ ---
            // foreach を完全に抜けた後なので、コールバック内で Capture.Read<T> 等が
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
            var job = new ComponentScanAndCompareJob<T>
            {
                EntityTypeHandle = GetEntityTypeHandle(),
                ComponentTypeHandle = GetComponentTypeHandle<T>(true),
                StateMap = _unmanagedStates.AsReadOnly(),
                ChangedEntities = _changedList.AsParallelWriter()
            };
            return job.Schedule(_query, Dependency);
        }

        /// <summary>
        /// Phase3：変更された Entity の値を収集する。
        /// lookup はこのメソッド内でのみ使用し、ユーザーコード（Subject.OnNext）は呼ばない。
        ///
        /// なぜユーザーコードを呼ばないのか：
        ///   ComponentLookup は AtomicSafetyHandle で保護されており、一度でも構造変更が
        ///   発生すると既存の lookup は無効化される。無効化された lookup は
        ///   HasComponent / TryGetComponent / インデクサのいずれを呼んでも
        ///   ObjectDisposedException を投げる（TryGet 系でも CheckReadAndThrow を通るため
        ///   回避不可。どの Entity を指定しても同じ）。
        ///
        ///   旧実装では foreach ループ内で lookup[entity] と OnNext を交互に呼んでいたため、
        ///   あるイテレーションの OnNext が購読者コールバック経由で構造変更を行うと、
        ///   次イテレーションの lookup[entity] が例外を投げていた。
        ///   BufferCDCManager と同一の理由・同一の解決方針（3a/3b 分割ではなく
        ///   Phase3（収集）と Phase4（通知）へのメソッド分離）を採る。
        /// </summary>
        private void Phase3_CollectChangedSnapshots(ComponentLookup<T> lookup, JobHandle handle)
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

                T current = lookup[entity];

                if (_unmanagedStates.TryGetValue(entity, out var tracked))
                {
                    tracked.CachedValue = current;
                    _unmanagedStates[entity] = tracked;
                }

                _pendingNotifications.Add((entity, managed, current));
            }
        }

        /// <summary>
        /// Phase4：Phase3 で収集した値を購読者へ通知する。
        /// lookup には一切触らないため、購読者コールバックが構造変更を行っても安全。
        ///
        /// 通知直前の EntityManager.Exists 再確認は、安全性のためではなく
        /// 「直前の通知で破棄された Entity への不要な通知を避ける」ための最適化である。
        /// EntityManager.Exists は lookup ではなく EntityManager を直接参照するため、
        /// 構造変更の影響を受けない。
        /// </summary>
        private void Phase4_NotifyChangedEntities()
        {
            foreach (var (entity, managed, current) in _pendingNotifications)
            {
                if (!EntityManager.Exists(entity))
                    continue;
                if (!managed.IsPresent)
                    continue;

                managed.Subject.OnNext(current);
            }

            _pendingNotifications.Clear();
        }

        internal Observable<T> GetOrCreateStream(Entity entity)
        {
            if (_managedStates.TryGetValue(entity, out var existing))
                return existing.Subject;

            if (!EntityManager.HasComponent<T>(entity))
                throw new InvalidOperationException($"Entity {entity} does not have component {typeof(T)}.");

            T current = EntityManager.GetComponentData<T>(entity);
            var managed = new ComponentManagedState<T> { IsPresent = true, Subject = new BehaviorSubject<T>(current) };
            _managedStates.Add(entity, managed);
            _unmanagedStates.TryAdd(entity, new ComponentTrackedState<T> { CachedValue = current });
            return managed.Subject;
        }

        private void TerminateState(Entity entity, ComponentManagedState<T> managed)
        {
            if (managed.Subject != null)
            {
                managed.Subject.OnCompleted();
                managed.Subject.Dispose();
            }
        }

        /// <summary>
        /// Phase0_Reconcile の検出フェーズで判定された Presence 変化を実際に適用する。
        /// 呼び出し元（ReconciliationBatch.Flush）は _managedStates の foreach の
        /// 外側であることを保証している必要がある。
        /// </summary>
        private void ApplyPresenceChange(PresenceChange change)
        {
            var entity = change.Entity;
            var managed = change.Managed;

            if (!change.NowPresent) // Present → Absent
            {
                managed.IsPresent = false;
                _unmanagedStates.Remove(entity);
                return;
            }

            // Absent → Present
            managed.IsPresent = true;

            if (managed.Subject != null)
                managed.Subject.OnNext(change.Value);
            else
                managed.Subject = new BehaviorSubject<T>(change.Value);

            _unmanagedStates.TryAdd(entity, new ComponentTrackedState<T> { CachedValue = change.Value });
        }

        void ICDCManager.ForceRefresh(Entity entity)
        {
            if (!_managedStates.TryGetValue(entity, out var managed))
                return;
            if (!managed.IsPresent)
                return;
            if (!EntityManager.Exists(entity))
                return;

            var lookup = GetComponentLookup<T>(true);
            if (!lookup.HasComponent(entity))
                return;

            T current = lookup[entity];

            if (_unmanagedStates.TryGetValue(entity, out var tracked))
            {
                tracked.CachedValue = current;
                _unmanagedStates[entity] = tracked;
            }

            managed.Subject.OnNext(current);
        }

        object ICDCManager.GetSubject(Entity entity)
        {
            if (_managedStates.TryGetValue(entity, out var managed))
                return managed.Subject;
            return null;
        }
    }
}
