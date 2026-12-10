using ObservableCollections;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncBufferFixedSizeRingBufferManager<T>
        : SyncBufferManagerBase<T, ObservableFixedSizeRingBuffer<T>>
        where T : unmanaged, IBufferElementData
    {
        public SyncBufferFixedSizeRingBufferManager(
            World world,
            Entity entity,
            ObservableFixedSizeRingBuffer<T> ringBuffer,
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
