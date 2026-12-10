using ObservableCollections;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncBufferHashSetManager<T>
        : SyncBufferManagerBase<T, ObservableHashSet<T>>
        where T : unmanaged, IBufferElementData
    {
        public SyncBufferHashSetManager(
            World world,
            Entity entity,
            ObservableHashSet<T> hashSet,
            bool includeDisabled = true)
            : base(hashSet)
        {
            Initialize(world, entity, includeDisabled);
        }

        protected override void ApplySnapshot(T[] snapshot)
        {
            Collection.Clear();
            Collection.AddRange(snapshot);
        }

        protected override void ClearCollection() => Collection.Clear();
    }
}
