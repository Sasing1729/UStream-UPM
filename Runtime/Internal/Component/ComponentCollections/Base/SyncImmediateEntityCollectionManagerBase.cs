using Unity.Collections;
using Unity.Entities;

namespace UStream.Internal
{
    /// <summary>
    /// 「差分を検出したら即座に add/remove する」フローを共通化した基底。
    /// SyncDictionaryManager / SyncHashSetManager が共有する。
    ///
    /// 派生クラスが実装するもの：
    ///   - OnAddEntity(entity): エンティティの現在値をコレクションに追加し、購読を開始する
    ///   - OnRemoveEntity(entity): エンティティをコレクションから除去する（購読解除は base が行う）
    ///
    /// 派生は OnAddEntity / OnRemoveEntity の中で、base.KnownEntities への追加・削除も
    /// 明示的に行う（値の保持方法がクラスごとに異なるため、base では抽象化しない）。
    /// </summary>
    internal abstract class SyncImmediateEntityCollectionManagerBase<T, TCollection>
        : SyncEntityCollectionManagerBase<T, TCollection>
        where T : unmanaged, IComponentData
        where TCollection : class
    {
        protected SyncImmediateEntityCollectionManagerBase(
            World world,
            TCollection collection,
            float pollInterval,
            bool includeDisabled)
            : base(world, collection, pollInterval, includeDisabled)
        {
        }

        protected override void RefreshAndSync()
        {
            using var entities = Query.ToEntityArray(Allocator.Temp);
            RefreshCurrentEntitySet(entities);
            DetectRemovals();

            foreach (var entity in ToRemoveCache)
            {
                OnRemoveEntity(entity);
                KnownEntities.Remove(entity);
                DisposeSubscription(entity);
            }
            ToRemoveCache.Clear();

            foreach (var entity in entities)
            {
                if (KnownEntities.Contains(entity))
                    continue;

                KnownEntities.Add(entity);
                OnAddEntity(entity);
            }
        }

        /// <summary>
        /// エンティティをコレクションに追加し、値変更の購読を開始する。
        /// 購読は base.SubscribeToEntity(entity, onValueChanged) で行う。
        /// </summary>
        protected abstract void OnAddEntity(Entity entity);

        /// <summary>
        /// エンティティをコレクションから除去する。
        /// base.KnownEntities からの削除と購読解除は base.RefreshAndSync が行うため、
        /// このメソッドでは「値の保持とコレクション更新」だけを行えばよい。
        /// </summary>
        protected abstract void OnRemoveEntity(Entity entity);
    }
}
