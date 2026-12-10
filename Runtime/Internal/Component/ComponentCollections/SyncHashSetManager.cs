using ObservableCollections;
using System.Collections.Generic;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncHashSetManager<T>
        : SyncImmediateEntityCollectionManagerBase<T, ObservableHashSet<T>>
        where T : unmanaged, IComponentData
    {
        private readonly Dictionary<Entity, T> _knownValues = new();
        private readonly Dictionary<T, int> _valueRefCounts = new();

        public SyncHashSetManager(
            World world,
            ObservableHashSet<T> hashSet,
            float pollInterval,
            bool includeDisabled)
            : base(world, hashSet, pollInterval, includeDisabled)
        {
            Flush();  // 初期同期
        }

        protected override void OnAddEntity(Entity entity)
        {
            var value = World.EntityManager.GetComponentData<T>(entity);
            _knownValues[entity] = value;
            IncrementRefCount(value);
            SubscribeToEntity(entity, newValue => OnValueChanged(entity, newValue));
        }

        protected override void OnRemoveEntity(Entity entity)
        {
            if (_knownValues.TryGetValue(entity, out var value))
            {
                DecrementRefCount(value);
                _knownValues.Remove(entity);
            }
        }

        private void OnValueChanged(Entity entity, T newValue)
        {
            if (!_knownValues.TryGetValue(entity, out var oldValue))
                return;

            _knownValues[entity] = newValue;
            DecrementRefCount(oldValue);
            IncrementRefCount(newValue);
        }

        private void IncrementRefCount(T value)
        {
            _valueRefCounts.TryGetValue(value, out int count);
            _valueRefCounts[value] = count + 1;

            if (count == 0)
                Collection.Add(value);
        }

        private void DecrementRefCount(T value)
        {
            if (!_valueRefCounts.TryGetValue(value, out int count))
                return;

            count--;
            if (count <= 0)
            {
                _valueRefCounts.Remove(value);
                Collection.Remove(value);
            }
            else
            {
                _valueRefCounts[value] = count;
            }
        }

        protected override void OnDisposeManagedState()
        {
            _knownValues.Clear();
            _valueRefCounts.Clear();
        }
    }
}
