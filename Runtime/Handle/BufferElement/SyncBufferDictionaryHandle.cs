using UStream.Internal;
using ObservableCollections;
using System;
using Unity.Entities;

namespace UStream
{
    public sealed class SyncBufferDictionaryHandle<TKey, T> : IDisposable
        where T : unmanaged, IBufferElementData
    {
        private readonly SyncBufferDictionaryManager<TKey, T> _manager;
        private bool _disposed;

        internal SyncBufferDictionaryHandle(SyncBufferDictionaryManager<TKey, T> manager)
        {
            _manager = manager;
        }

        public ObservableDictionary<TKey, T> Source => _manager.Source;

        public void Dispose() => SyncHandleHelper.Dispose(_manager, ref _disposed);
    }
}
