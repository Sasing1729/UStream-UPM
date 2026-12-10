using ObservableCollections;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncBufferRingBufferManager<T>
        : SyncBufferManagerBase<T, ObservableRingBuffer<T>>
        where T : unmanaged, IBufferElementData
    {
        public SyncBufferRingBufferManager(
            World world,
            Entity entity,
            ObservableRingBuffer<T> ringBuffer,
            bool includeDisabled = true)
            : base(ringBuffer)
        {
            Initialize(world, entity, includeDisabled);
        }

        protected override void ApplySnapshot(T[] snapshot)
        {
            Collection.Clear();
            Collection.AddLastRange(snapshot);
        }

        protected override void ClearCollection() => Collection.Clear();
    }
}
