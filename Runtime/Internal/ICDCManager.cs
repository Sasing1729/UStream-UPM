using Unity.Entities;

namespace UStream.Internal
{
    /// <summary>
    /// CDC Manager の共通インターフェース。
    /// 各 Manager（ComponentCDCManager / BufferCDCManager）はこれを実装する。
    /// </summary>
    internal interface ICDCManager
    {
        /// <summary>
        /// 指定された Entity に関連する State を強制的にリフレッシュする。
        /// 主に Enableable 連携（ForceRefresh）から呼ばれる。
        /// </summary>
        void ForceRefresh(Entity entity);

        /// <summary>
        /// 指定された Entity の Subject を取得する（キャスト用）。
        /// </summary>
        object GetSubject(Entity entity);
    }
}