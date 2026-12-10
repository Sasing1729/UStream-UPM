using R3;
using System;
using System.Collections.Generic;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed partial class EnableableBufferStateManager<T> : SystemBase, ICDCManager, IEnableableStateManager
        where T : unmanaged, IBufferElementData, IEnableableComponent
    {
        private Dictionary<Entity, EnableableManagedState<T>> _managedStates;
        private readonly List<Entity> _toRemoveCache = new();

        private readonly ReconciliationBatch<EnableableManagedState<T>, EnabledChange> _batch = new();
        private Action<Entity, EnableableManagedState<T>> _terminateDelegate;
        private Action<EnabledChange> _applyChangeDelegate;

        private struct EnabledChange
        {
            public Entity Entity;
            public EnableableManagedState<T> Managed;
            public bool NewEnabled;
            public bool RequestForceRefresh;
        }

        protected override void OnCreate()
        {
            _managedStates = new Dictionary<Entity, EnableableManagedState<T>>();
            _terminateDelegate = TerminateState;
            _applyChangeDelegate = ApplyEnabledChange;
        }

        protected override void OnUpdate()
        {
            var lookup = GetBufferLookup<T>(true);
            _toRemoveCache.Clear();
            _batch.Clear();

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

                if (!hasBuffer)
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

                bool isEnabled = lookup.IsBufferEnabled(entity);
                if (isEnabled != managed.IsEnabled)
                {
                    managed.IsEnabled = isEnabled;
                    _batch.QueueChange(new EnabledChange
                    {
                        Entity = entity,
                        Managed = managed,
                        NewEnabled = isEnabled,
                        RequestForceRefresh = isEnabled
                    });
                }
            }

            foreach (var entity in _toRemoveCache)
                _managedStates.Remove(entity);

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

            if (!EntityManager.HasBuffer<T>(entity))
                throw new InvalidOperationException(
                    $"Entity {entity} does not have buffer component {typeof(T)}.");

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
            var valueSystem = World.GetExistingSystemManaged<BufferCDCManager<T>>();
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
