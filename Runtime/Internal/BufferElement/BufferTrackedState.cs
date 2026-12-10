using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;

namespace UStream.Internal
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct BufferTrackedState<T> where T : unmanaged
    {
        public UnsafeList<T> CachedContents;
    }
}
