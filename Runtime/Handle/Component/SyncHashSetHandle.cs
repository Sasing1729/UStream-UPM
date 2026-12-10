using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncHashSetHandle<T> : IDisposable
        where T : unmanaged, IComponentData
    {
        private readonly SyncHashSetManager<T> _manager;
        private bool _disposed;

        internal SyncHashSetHandle(SyncHashSetManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableHashSet<T> Source => _manager.Source;

        public void Update(float deltaTime)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SyncHashSetHandle<T>));
            _manager.Update(deltaTime);
        }

        public void Flush()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SyncHashSetHandle<T>));
            _manager.Flush();
        }

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
