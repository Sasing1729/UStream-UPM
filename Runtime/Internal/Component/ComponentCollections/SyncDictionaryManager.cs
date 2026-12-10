using ObservableCollections;
using Unity.Entities;

namespace UStream.Internal
{
    internal sealed class SyncDictionaryManager<T>
        : SyncImmediateEntityCollectionManagerBase<T, ObservableDictionary<Entity, T>>
        where T : unmanaged, IComponentData
    {
        public SyncDictionaryManager(
            World world,
            ObservableDictionary<Entity, T> dictionary,
            float pollInterval,
            bool includeDisabled)
            : base(world, dictionary, pollInterval, includeDisabled)
        {
            Flush();  // 初期同期
        }

        protected override void OnAddEntity(Entity entity)
        {
            var value = World.EntityManager.GetComponentData<T>(entity);
            Collection[entity] = value;
            SubscribeToEntity(entity, newValue => UpdateEntityValue(entity, newValue));
        }

        protected override void OnRemoveEntity(Entity entity)
        {
            Collection.Remove(entity);
        }

        private void UpdateEntityValue(Entity entity, T value)
        {
            // 既に削除済みのエンティティからの遅延通知は無視する
            if (!KnownEntities.Contains(entity)) return;
            Collection[entity] = value;
        }
    }
}
