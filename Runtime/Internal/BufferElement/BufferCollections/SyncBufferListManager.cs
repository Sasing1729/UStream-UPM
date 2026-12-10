using ObservableCollections;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncBufferListManager<T>
        : SyncBufferManagerBase<T, ObservableList<T>>
        where T : unmanaged, IBufferElementData
    {
        public SyncBufferListManager(
            World world,
            Entity entity,
            ObservableList<T> list,
            bool includeDisabled = true)
            : base(list)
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
