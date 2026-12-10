using R3;
using System;
using System.Collections.Generic;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed partial class EnableableStateManager<T> : SystemBase, ICDCManager, IEnableableStateManager
        where T : unmanaged, IComponentData, IEnableableComponent
    {
        private Dictionary<Entity, EnableableManagedState<T>> _managedStates;
        private readonly List<Entity> _toRemoveCache = new();

        // Component/BufferCDCManager と同じ理由（Subject通知中のCapture.ReadEnabled<T>再入で
        // _managedStates.Add が発生しコレクション変更例外を起こす）を避けるためのバッチ。
        // RequestValueForceRefresh経由でComponentCDCManager側のOnNextが同期発火し、
        // その購読者コールバックからCapture.ReadEnabled<T>が再入し得るため、
        // Dictionary全件走査のみで完結する軽量設計でも省略できない。
        private readonly ReconciliationBatch<EnableableManagedState<T>, EnabledChange> _batch = new();
        private Action<Entity, EnableableManagedState<T>> _terminateDelegate;
        private Action<EnabledChange> _applyChangeDelegate;

        private struct EnabledChange
        {
            public Entity Entity;
            public EnableableManagedState<T> Managed;
            public bool NewEnabled;
            public bool RequestForceRefresh; // re-enable時のみtrue
        }

        protected override void OnCreate()
        {
            _managedStates = new Dictionary<Entity, EnableableManagedState<T>>();
            _terminateDelegate = TerminateState;
            _applyChangeDelegate = ApplyEnabledChange;
        }

        protected override void OnUpdate()
        {
            var lookup = GetComponentLookup<T>(true);
            _toRemoveCache.Clear();
            _batch.Clear();

            // --- 検出フェーズ：Subjectへの通知は一切行わない ---
            // IsPresent/IsEnabledフィールド自体の書き換えはコールバックを伴わない単純代入なので
            // ここで完結させてよい。危険なのはユーザーコールバックを同期的に呼ぶ
            // OnNext / OnCompleted のみ。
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

                if (!hasComponent)
                {
                    if (managed.IsPresent)
                    {
                        managed.IsPresent = false;
                        if (managed.IsEnabled)
                        {
                            managed.IsEnabled = false;
                            _batch.QueueChange(new EnabledChange
                            {
                                Entity = entity,
                                Managed = managed,
                                NewEnabled = false,
                                RequestForceRefresh = false
                            });
                        }
                    }
                    continue;
                }

                if (!managed.IsPresent)
                    managed.IsPresent = true;

                bool isEnabled = lookup.IsComponentEnabled(entity);
                if (isEnabled != managed.IsEnabled)
                {
                    managed.IsEnabled = isEnabled;
                    _batch.QueueChange(new EnabledChange
                    {
                        Entity = entity,
                        Managed = managed,
                        NewEnabled = isEnabled,
                        RequestForceRefresh = isEnabled // re-enable時のみ値側に再通知を要求
                    });
                }
            }

            // 削除（構造変更）はここで完結。まだ通知は一切発火していないため安全。
            foreach (var entity in _toRemoveCache)
                _managedStates.Remove(entity);

            // --- 通知フェーズ：foreachの外なので、コールバック内でCapture.ReadEnabled<T>等が
            // 呼ばれ_managedStates.Addが発生しても安全 ---
            _batch.Flush(_terminateDelegate, _applyChangeDelegate);
        }

        private void ApplyEnabledChange(EnabledChange change)
        {
            change.Managed.Subject.OnNext(change.NewEnabled);

            if (change.RequestForceRefresh)
                RequestValueForceRefresh(change.Entity);
        }

        protected override void OnDestroy()
        {
            foreach (var kv in _managedStates)
            {
                kv.Value.Subject.OnCompleted();
                kv.Value.Subject.Dispose();
            }
            _managedStates.Clear();
        }

        public Observable<bool> GetOrCreateStream(Entity entity)
        {
            if (_managedStates.TryGetValue(entity, out var existing))
                return existing.Subject;

            if (!EntityManager.HasComponent<T>(entity))
                throw new InvalidOperationException(
                    $"Entity {entity} does not have component {typeof(T)}.");

            bool initialEnabled = EntityManager.IsComponentEnabled<T>(entity);
            var managed = new EnableableManagedState<T>
            {
                IsPresent = true,
                IsEnabled = initialEnabled,
                Subject = new BehaviorSubject<bool>(initialEnabled)
            };
            _managedStates.Add(entity, managed);
            return managed.Subject;
        }

        private void RequestValueForceRefresh(Entity entity)
        {
            var valueSystem = World.GetExistingSystemManaged<ComponentCDCManager<T>>();
            if (valueSystem is ICDCManager valueManager)
                valueManager.ForceRefresh(entity);
        }

        private void TerminateState(Entity entity, EnableableManagedState<T> managed)
        {
            managed.Subject.OnCompleted();
            managed.Subject.Dispose();
        }

        void ICDCManager.ForceRefresh(Entity entity) { }

        object ICDCManager.GetSubject(Entity entity)
        {
            if (_managedStates.TryGetValue(entity, out var managed))
                return managed.Subject;
            return null;
        }
    }
}
