using R3;

namespace UStream.Internal
{
    internal sealed class BufferManagedState<T>
        where T : unmanaged
    {
        public bool IsPresent;
        public T[] CachedContents;
        public BehaviorSubject<T[]> Subject;
        public Subject<bool> PresenceSubject;

        /// <summary>
        /// Present 状態で初期化するコンストラクタ。
        /// </summary>
        public BufferManagedState(T[] initialValue)
        {
            IsPresent = true;
            CachedContents = initialValue;
            Subject = new BehaviorSubject<T[]>(initialValue);
            PresenceSubject = null; // 遅延生成（null 初期）
        }

        /// <summary>
        /// Absent 状態で初期化するデフォルトコンストラクタ。
        /// </summary>
        public BufferManagedState()
        {
            IsPresent = false;
            CachedContents = null;
            Subject = null;
            PresenceSubject = null;
        }
    }
}
