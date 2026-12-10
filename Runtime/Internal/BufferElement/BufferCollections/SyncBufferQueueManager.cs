using ObservableCollections;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncBufferQueueManager<T>
        : SyncBufferManagerBase<T, ObservableQueue<T>>
        where T : unmanaged, IBufferElementData
    {
        public SyncBufferQueueManager(
            World world,
            Entity entity,
            ObservableQueue<T> queue,
            bool includeDisabled = true)
            : base(queue)
        {
            Initialize(world, entity, includeDisabled);
        }

        protected override void ApplySnapshot(T[] snapshot)
        {
            Collection.Clear();
            Collection.EnqueueRange(snapshot);
        }

        protected override void ClearCollection() => Collection.Clear();
    }
}
