using R3;
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

namespace UStream.Internal
{
    /// <summary>
    /// EntityQuery を使った「エンティティ集合の同期」を行う Manager の共通基底。
    ///
    /// 提供するもの：
    ///   - EntityQuery の生成（includeDisabled 対応）
    ///   - ポーリングタイマー（Update / Flush）
    ///   - エンティティ集合の追跡用フィールド（CurrentEntitySet / KnownEntities）
    ///   - エンティティ単位の値購読の管理（Subscriptions / SubscribeToEntity / DisposeSubscription）
    ///   - Dispose の冪等性とリソース解放（OnBeforeDispose / OnDisposeManagedState フック付き）
    ///
    /// 派生クラスが実装するもの：
    ///   - RefreshAndSync(): 差分検出とコレクション反映の方針（即時 or バッチ）
    ///   - FlushPending(): 保留中の変更を明示的に吐き出す必要がある場合のみ（既定は no-op）
    ///
    /// コンストラクタ引数の null チェックはここでは行わない。
    /// CaptureCollections の公開境界で EnsureNotNull 済みであり、内部では契約を信頼する。
    /// </summary>
    internal abstract class SyncEntityCollectionManagerBase<T, TCollection> : IDisposable
        where T : unmanaged, IComponentData
        where TCollection : class
    {
        protected readonly World World;
        protected readonly TCollection Collection;
        protected readonly EntityQuery Query;

        protected readonly HashSet<Entity> CurrentEntitySet = new();
        protected readonly HashSet<Entity> KnownEntities = new();
        protected readonly Dictionary<Entity, IDisposable> Subscriptions = new();
        protected readonly List<Entity> ToRemoveCache = new();

        private readonly float _pollInterval;
        private float _pollTimer;

        protected bool Disposed { get; private set; }

        public TCollection Source => Collection;

        protected SyncEntityCollectionManagerBase(
            World world,
            TCollection collection,
            float pollInterval,
            bool includeDisabled)
        {
            World = world;
            Collection = collection;
            _pollInterval = pollInterval;
            Query = CreateQuery(world, includeDisabled);
        }

        public void Update(float deltaTime)
        {
            if (Disposed) return;
            UpdateCore(deltaTime);
        }

        /// <summary>
        /// ポーリングタイマーを進め、閾値に達したら RefreshAndSync() を呼ぶ。
        /// SyncList のように独自のタイマー（バッチ）を持つ派生はオーバーライドして追加する。
        /// </summary>
        protected virtual void UpdateCore(float deltaTime)
        {
            _pollTimer += deltaTime;
            if (_pollTimer < _pollInterval) return;
            _pollTimer = 0f;
            RefreshAndSync();
        }

        /// <summary>
        /// 即座に同期を実行する。保留中の変更も含めて吐き出したい派生は
        /// FlushPending() をオーバーライドする。
        /// </summary>
        public void Flush()
        {
            if (Disposed) return;
            RefreshAndSync();
            FlushPending();
        }

        protected abstract void RefreshAndSync();

        /// <summary>
        /// Flush() 時に、RefreshAndSync() の後に呼ばれる。
        /// 既定は no-op。SyncList は保留中のバッチをここで吐き出す。
        /// </summary>
        protected virtual void FlushPending() { }

        protected void RefreshCurrentEntitySet(NativeArray<Entity> entities)
        {
            CurrentEntitySet.Clear();
            foreach (var entity in entities)
                CurrentEntitySet.Add(entity);
        }

        /// <summary>
        /// CurrentEntitySet と KnownEntities の差分から、削除対象を ToRemoveCache に詰める。
        /// 実際の削除処理は派生クラスが行う（即時 or 保留）。
        /// </summary>
        protected void DetectRemovals()
        {
            ToRemoveCache.Clear();
            foreach (var entity in KnownEntities)
            {
                if (!CurrentEntitySet.Contains(entity))
                    ToRemoveCache.Add(entity);
            }
        }

        protected void SubscribeToEntity(Entity entity, Action<T> onValueChanged)
        {
            var subscription = World.Read<T>(entity).Skip(1).Subscribe(onValueChanged);
            Subscriptions[entity] = subscription;
        }

        protected void DisposeSubscription(Entity entity)
        {
            if (Subscriptions.TryGetValue(entity, out var subscription))
            {
                subscription.Dispose();
                Subscriptions.Remove(entity);
            }
        }

        private static EntityQuery CreateQuery(World world, bool includeDisabled)
        {
            var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<T>();
            if (includeDisabled)
                builder = builder.WithOptions(EntityQueryOptions.IgnoreComponentEnabledState);
            return world.EntityManager.CreateEntityQuery(builder);
        }

        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;   // 再入 Flush / Update を無効化

            // SyncList は保留中のバッチをここで通知する（購読解除より前）。
            // 通知コールバック内で Handle 経由の Flush が呼ばれても、Disposed により no-op になる。
            OnBeforeDispose();

            foreach (var subscription in Subscriptions.Values)
                subscription.Dispose();
            Subscriptions.Clear();

            OnDisposeManagedState();

            KnownEntities.Clear();
            CurrentEntitySet.Clear();
            ToRemoveCache.Clear();

            if (World != null && World.IsCreated && Query != default)
                Query.Dispose();
        }

        protected virtual void OnBeforeDispose() { }
        protected virtual void OnDisposeManagedState() { }
    }
}
