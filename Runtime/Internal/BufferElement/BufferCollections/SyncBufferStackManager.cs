using ObservableCollections;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncBufferStackManager<T>
        : SyncBufferManagerBase<T, ObservableStack<T>>
        where T : unmanaged, IBufferElementData
    {
        public SyncBufferStackManager(
            World world,
            Entity entity,
            ObservableStack<T> stack,
            bool includeDisabled = true)
            : base(stack)
        {
            Initialize(world, entity, includeDisabled);
        }

        protected override void ApplySnapshot(T[] snapshot)
        {
            Collection.Clear();
            Collection.PushRange(snapshot);
        }

        protected override void ClearCollection() => Collection.Clear();
    }
}
