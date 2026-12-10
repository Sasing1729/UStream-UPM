using R3;

namespace UStream.Internal
{
    /// <summary>
    /// コンポーネント版 managed State。
    /// Dictionary の値として格納され、メインスレッドからのみアクセスされる。
    /// </summary>
    internal sealed class ComponentManagedState<T>
        where T : unmanaged
    {
        /// <summary>
        /// Component が現在存在するかどうか。
        /// Present / Absent 状態遷移の判定に使用する。
        /// </summary>
        public bool IsPresent;

        /// <summary>
        /// 値変更通知用の BehaviorSubject。
        /// Present 時に有効。Absent 中は保持されるが通知は行われない。
        /// </summary>
        public BehaviorSubject<T> Subject;

        /// <summary>
        /// コンストラクタ（Present 状態で初期化）。
        /// </summary>
        public ComponentManagedState(T initialValue)
        {
            IsPresent = true;
            Subject = new BehaviorSubject<T>(initialValue);
        }

        /// <summary>
        /// デフォルトコンストラクタ（Absent 状態で初期化）。
        /// Subject は null のまま。
        /// </summary>
        public ComponentManagedState()
        {
            IsPresent = false;
            Subject = null;
        }
    }
}
