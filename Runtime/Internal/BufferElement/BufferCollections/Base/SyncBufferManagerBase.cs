using R3;
using System;
using Unity.Entities;

namespace UStream.Internal
{
    /// <summary>
    /// DynamicBuffer<T> を単一の ObservableCollection に同期する Manager の共通基底。
    ///
    /// 7 種類の SyncBufferXxxManager が共有する処理を集約する：
    ///   - BufferCDCManager<T> からの値 / Presence / Enableable ストリーム購読
    ///   - プレゼンス喪失 / 無効化時のコレクションクリア
    ///   - Dispose の冪等性と購読解除
    ///
    /// コンストラクタ引数の null チェックはここでは行わない。
    /// CaptureCollections の公開境界で EnsureNotNull 済みであり、内部では契約を信頼する
    /// （Design by Contract）。冗長な二重防衛を避ける。
    /// </summary>
    internal abstract class SyncBufferManagerBase<T, TCollection> : IDisposable
        where T : unmanaged, IBufferElementData
        where TCollection : class
    {
        protected readonly TCollection Collection;

        private IDisposable _valueSubscription;
        private IDisposable _presenceSubscription;
        private IDisposable _enabledSubscription;
        private bool _disposed;

        public TCollection Source => Collection;

        protected SyncBufferManagerBase(TCollection collection)
        {
            Collection = collection;
        }

        /// <summary>
        /// 派生クラスのコンストラクタから 1 回だけ呼ぶ。
        /// 値ストリームの購読は BehaviorSubject の即時発火により ApplySnapshot を
        /// 同期的に呼び出すため、派生クラス固有のフィールド
        /// （例：SyncBufferDictionaryManager の _keySelector）は
        /// Initialize より前に設定しておくこと。
        /// </summary>
        protected void Initialize(World world, Entity entity, bool includeDisabled)
        {
            var manager = world.GetOrCreateSystemManaged<BufferCDCManager<T>>();

            _valueSubscription = manager.GetOrCreateStream(entity)
                .Subscribe(ApplySnapshot);

            _presenceSubscription = manager.GetOrCreatePresenceStream(entity)
                .Where(present => !present)
                .Subscribe(_ => ClearCollection());

            if (!includeDisabled)
            {
                var enabledStream = EnableableBufferStateHelper.GetEnabledStream<T>(
                    world, entity, typeof(T).Name);
                _enabledSubscription = enabledStream
                    .Where(enabled => !enabled)
                    .Subscribe(_ => ClearCollection());
            }
        }

        /// <summary>
        /// スナップショットをコレクションに反映する。購読直後に同期的に呼ばれる。
        /// </summary>
        protected abstract void ApplySnapshot(T[] snapshot);

        /// <summary>
        /// コレクションを空にする。Presence 喪失時と Enableable 無効化時に呼ばれる。
        /// </summary>
        protected abstract void ClearCollection();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _valueSubscription?.Dispose();
            _presenceSubscription?.Dispose();
            _enabledSubscription?.Dispose();
        }
    }
}
