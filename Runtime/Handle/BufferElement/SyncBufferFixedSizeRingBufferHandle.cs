using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncBufferFixedSizeRingBufferHandle<T> : IDisposable
        where T : unmanaged, IBufferElementData
    {
        private readonly SyncBufferFixedSizeRingBufferManager<T> _manager;
        private bool _disposed;

        internal SyncBufferFixedSizeRingBufferHandle(SyncBufferFixedSizeRingBufferManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableFixedSizeRingBuffer<T> Source => _manager.Source;

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
