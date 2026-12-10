using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncBufferRingBufferHandle<T> : IDisposable
        where T : unmanaged, IBufferElementData
    {
        private readonly SyncBufferRingBufferManager<T> _manager;
        private bool _disposed;

        internal SyncBufferRingBufferHandle(SyncBufferRingBufferManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableRingBuffer<T> Source => _manager.Source;

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
