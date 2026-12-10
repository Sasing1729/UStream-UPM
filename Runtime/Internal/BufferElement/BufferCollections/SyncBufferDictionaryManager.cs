using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncBufferDictionaryManager<TKey, T>
        : SyncBufferManagerBase<T, ObservableDictionary<TKey, T>>
        where T : unmanaged, IBufferElementData
    {
        private readonly Func<T, TKey> _keySelector;

        public SyncBufferDictionaryManager(
            World world,
            Entity entity,
            ObservableDictionary<TKey, T> dictionary,
            Func<T, TKey> keySelector,
            bool includeDisabled = true)
            : base(dictionary)
        {
            // Initialize 内の Subscribe は BehaviorSubject の即時発火により
            // ApplySnapshot を同期的に呼ぶ。ApplySnapshot は _keySelector を使うため、
            // Initialize より先に設定する必要がある。
            _keySelector = keySelector;
            Initialize(world, entity, includeDisabled);
        }

        protected override void ApplySnapshot(T[] snapshot)
        {
            Collection.Clear();
            foreach (var item in snapshot)
            {
                Collection[_keySelector(item)] = item;
            }
        }

        protected override void ClearCollection() => Collection.Clear();
    }
}
