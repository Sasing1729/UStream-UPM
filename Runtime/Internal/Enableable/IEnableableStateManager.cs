using R3;
using Unity.Entities;

namespace UStream.Internal
{
    internal interface IEnableableStateManager
    {
        Observable<bool> GetOrCreateStream(Entity entity);
    }
}
