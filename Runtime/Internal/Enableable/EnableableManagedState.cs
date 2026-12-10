using R3;

namespace UStream.Internal
{
    internal sealed class EnableableManagedState<T>
    {
        public bool IsPresent;
        public bool IsEnabled;
        public BehaviorSubject<bool> Subject;
    }
}
