using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncBufferListHandle<T> : IDisposable
        where T : unmanaged, IBufferElementData
    {
        private readonly SyncBufferListManager<T> _manager;
        private bool _disposed;

        internal SyncBufferListHandle(SyncBufferListManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableList<T> Source => _manager.Source;

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
