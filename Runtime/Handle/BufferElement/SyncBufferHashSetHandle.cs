using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncBufferHashSetHandle<T> : IDisposable
        where T : unmanaged, IBufferElementData
    {
        private readonly SyncBufferHashSetManager<T> _manager;
        private bool _disposed;

        internal SyncBufferHashSetHandle(SyncBufferHashSetManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableHashSet<T> Source => _manager.Source;

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
