using System;
using System.Collections.Generic;
using Unity.Entities;

namespace UStream.Internal
{
    /// <summary>
    /// _managedStates（Dictionary&lt;Entity, TManaged&gt;）を foreach で走査しながら
    /// Presence / Enabled 等の変化を検出する際に使う、検出フェーズと通知フェーズを
    /// 分離するための汎用バッチ。
    ///
    /// なぜ必要か：
    /// _managedStates を foreach で走査している最中に Subject.OnNext / OnCompleted を
    /// 同期的に呼び出すと、購読者のコールバックから Capture.Read 系 API が再入的に
    /// 呼ばれた場合、同じ _managedStates に対して Add が発生し、コレクション変更例外
    /// (InvalidOperationException) を引き起こす可能性がある。
    ///
    /// 使い方：
    /// 1. _managedStates を foreach で走査する「検出フェーズ」では、
    ///    QueueTerminate / QueueChange で判定結果を貯めるだけにし、
    ///    Subject への通知は一切行わない。
    /// 2. _managedStates からの Remove（構造変更）は、foreach を抜けた直後、
    ///    通知フェーズより前に完結させる。
    /// 3. foreach を完全に抜けた後、Flush を呼んで初めて Terminate / ApplyChange を
    ///    まとめて実行する。この時点であれば、コールバック内で新規に
    ///    _managedStates.Add が発生しても問題ない。
    ///
    /// TChange は値型（struct）を想定している。通知1件ごとに Action をクロージャとして
    /// 割り当てるとエンティティ数に比例した GC アロケーションが発生するため、
    /// 変化内容は struct のリストとして貯め、実際に呼び出すデリゲート
    /// （terminate / applyChange）は呼び出し側で1つずつキャッシュして渡すことを想定する。
    /// </summary>
    /// <typeparam name="TManaged">managed state の型（クラス）。</typeparam>
    /// <typeparam name="TChange">通知1件分の情報を保持する構造体の型。</typeparam>
    internal sealed class ReconciliationBatch<TManaged, TChange>
    {
        private readonly List<(Entity Entity, TManaged Managed)> _pendingTerminate = new();
        private readonly List<TChange> _pendingChanges = new();

        /// <summary>
        /// Entity が破棄された等の理由で終了処理（OnCompleted 等）が必要な managed state を積む。
        /// 実際の終了処理は Flush が呼ばれるまで遅延される。
        /// </summary>
        public void QueueTerminate(Entity entity, TManaged managed)
            => _pendingTerminate.Add((entity, managed));

        /// <summary>
        /// 通知（OnNext 等）が必要な変化を積む。
        /// 実際の通知は Flush が呼ばれるまで遅延される。
        /// </summary>
        public void QueueChange(TChange change)
            => _pendingChanges.Add(change);

        /// <summary>
        /// 積まれている内容をすべて破棄する（新しい検出フェーズの開始前に呼ぶ）。
        /// </summary>
        public void Clear()
        {
            _pendingTerminate.Clear();
            _pendingChanges.Clear();
        }

        /// <summary>
        /// 積まれた終了処理・変化通知を、終了処理 → 変化通知の順ですべて実行し、
        /// 内部状態をクリアする。
        ///
        /// 呼び出し元は、この呼び出しの時点で対象の _managedStates の foreach を
        /// 完全に抜けていることを保証しなければならない（そうでない場合、再入時に
        /// コレクション変更例外が発生し得る）。
        /// </summary>
        /// <param name="terminate">終了処理を行うデリゲート。呼び出し側でキャッシュしたものを渡すこと。</param>
        /// <param name="applyChange">変化を適用・通知するデリゲート。呼び出し側でキャッシュしたものを渡すこと。</param>
        public void Flush(Action<Entity, TManaged> terminate, Action<TChange> applyChange)
        {
            foreach (var (entity, managed) in _pendingTerminate)
                terminate(entity, managed);

            foreach (var change in _pendingChanges)
                applyChange(change);

            Clear();
        }
    }
}
