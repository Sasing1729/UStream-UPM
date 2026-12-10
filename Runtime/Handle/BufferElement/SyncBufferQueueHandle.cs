using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncBufferQueueHandle<T> : IDisposable
        where T : unmanaged, IBufferElementData
    {
        private readonly SyncBufferQueueManager<T> _manager;
        private bool _disposed;

        internal SyncBufferQueueHandle(SyncBufferQueueManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableQueue<T> Source => _manager.Source;

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
