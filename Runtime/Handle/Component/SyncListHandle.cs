using UStream.Internal;
using R3;
using System;
using Unity.Entities;
using ObservableCollections;

namespace UStream
{
    public sealed class SyncListHandle<T> : IDisposable
        where T : unmanaged, IComponentData
    {
        private readonly SyncListManager<T> _manager;
        private bool _disposed;

        internal SyncListHandle(SyncListManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableList<T> Source => _manager.Source;

        /// <summary>
        /// 即座に同期を実行する（バッファを強制フラッシュ）。
        /// </summary>
        public void Flush()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SyncListHandle<T>));
            _manager.Flush();
        }

        /// <summary>
        /// タイマー制御付き更新。
        /// pollInterval / batchInterval の管理は CollectionSyncManager が行う。
        /// </summary>
        public void Update(float deltaTime)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SyncListHandle<T>));
            _manager.Update(deltaTime);
        }

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}