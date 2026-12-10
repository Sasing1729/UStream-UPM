// SyncHandleHelper.cs (static 版)
using System;

namespace UStream.Internal
{
    internal static class SyncHandleHelper
    {
        /// <summary>
        /// Sync*Handle.Dispose の共通実装。
        /// Manager.Dispose を先、_disposed を後にする順序を一元管理する。
        /// 詳細は SyncHandleCore のドキュメントを参照。
        /// </summary>
        public static void Dispose<TManager>(TManager manager, ref bool disposed)
            where TManager : class, IDisposable
        {
            if (disposed) return;
            manager.Dispose();
            disposed = true;
        }

        public static void ThrowIfDisposed(bool disposed, string handleName)
        {
            if (disposed)
                throw new ObjectDisposedException(handleName);
        }
    }
}
