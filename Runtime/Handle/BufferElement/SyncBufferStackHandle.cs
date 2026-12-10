using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncBufferStackHandle<T> : IDisposable
        where T : unmanaged, IBufferElementData
    {
        private readonly SyncBufferStackManager<T> _manager;
        private bool _disposed;

        internal SyncBufferStackHandle(SyncBufferStackManager<T> manager)
        {
            _manager = manager;
        }

        public ObservableStack<T> Source => _manager.Source;

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
