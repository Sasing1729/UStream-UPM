using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace UStream.Internal
{
    internal static class EchoFilter
    {
        public unsafe static bool ShouldPass<T>(
            ref T lastWritten, ref bool hasLastWritten, T current)
            where T : unmanaged
        {
            if (!hasLastWritten)
                return true;

            bool isEcho = UnsafeUtility.MemCmp(
                UnsafeUtility.AddressOf(ref current),
                UnsafeUtility.AddressOf(ref lastWritten),
                UnsafeUtility.SizeOf<T>()
            ) == 0;

            if (isEcho)
                return false;

            hasLastWritten = false;
            return true;
        }
    }

    internal static class EchoFilterBuffer
    {
        public static bool ShouldPass<T>(
            ref T[] lastWritten,
            ref bool hasLastWritten,
            T[] current)
            where T : unmanaged
        {
            if (!hasLastWritten)
                return true;

            bool isEcho = SequenceEqualFast(lastWritten, current);

            if (isEcho)
                return false;

            hasLastWritten = false;
            return true;
        }

        public static void RecordWrite<T>(
            ref T[] lastWritten,
            ref bool hasLastWritten,
            NativeArray<T> value)
            where T : unmanaged
        {
            // ★ 長さが一致する場合は配列を使い回し、再アロケーションを回避
            if (lastWritten == null || lastWritten.Length != value.Length)
                lastWritten = new T[value.Length];

            value.CopyTo(lastWritten);
            hasLastWritten = true;
        }

        public static unsafe void RecordWrite<T>(
            ref T[] lastWritten,
            ref bool hasLastWritten,
            T[] value)
            where T : unmanaged
        {
            if (lastWritten == null || lastWritten.Length != value.Length)
                lastWritten = new T[value.Length];

            if (value.Length == 0)
            {
                hasLastWritten = true;
                return;
            }

            // ★ Buffer.BlockCopy はプリミティブ型配列専用のため、
            //    ユーザー定義 struct の T[] では ArgumentException になる。
            //    UnsafeUtility.MemCpy でバイト単位コピーする
            //    （SequenceEqualFast と同じく fixed でピン留め）。
            fixed (T* src = value)
            fixed (T* dst = lastWritten)
            {
                UnsafeUtility.MemCpy(dst, src, UnsafeUtility.SizeOf<T>() * value.Length);
            }

            hasLastWritten = true;
        }

        private static unsafe bool SequenceEqualFast<T>(T[] a, T[] b)
            where T : unmanaged
        {
            if (a == null || b == null)
                return ReferenceEquals(a, b);
            if (a.Length != b.Length)
                return false;
            if (a.Length == 0)
                return true;

            fixed (T* pa = a)
            fixed (T* pb = b)
            {
                return UnsafeUtility.MemCmp(pa, pb, UnsafeUtility.SizeOf<T>() * a.Length) == 0;
            }
        }
    }
}
