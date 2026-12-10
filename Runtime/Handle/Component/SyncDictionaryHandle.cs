using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncDictionaryHandle<T> : IDisposable
        where T : unmanaged, IComponentData
    {
        private readonly SyncDictionaryManager<T> _manager;
        private bool _disposed;

        internal SyncDictionaryHandle(SyncDictionaryManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableDictionary<Entity, T> Source => _manager.Source;

        public void Update(float deltaTime)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SyncDictionaryHandle<T>));
            _manager.Update(deltaTime);
        }

        public void Flush()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SyncDictionaryHandle<T>));
            _manager.Flush();
        }

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
