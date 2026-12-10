using System.Runtime.InteropServices;

namespace UStream.Internal
{
    /// <summary>
    /// コンポーネント版 unmanaged State。
    /// NativeParallelHashMap の値として格納され、Burst Job から読み書きされる。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ComponentTrackedState<T> where T : unmanaged
    {
        /// <summary>
        /// 前回スキャン時点の Cached Value。
        /// 次回スキャン時の比較基準となる。
        /// </summary>
        public T CachedValue;
    }
}
