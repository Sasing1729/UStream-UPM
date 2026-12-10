using R3;
using System;
using System.Collections.Generic;
using Unity.Entities;

namespace UStream.Internal
{
    internal static class EnableableBufferStateHelper
    {
        private static readonly Dictionary<Type, Type> _managerTypeCache = new();

        public static Observable<bool> GetEnabledStream<T>(
            World world,
            Entity entity,
            string typeNameForErrorMessage)
            where T : unmanaged, IBufferElementData
        {
            Type managerType;
            try
            {
                managerType = GetCachedManagerType<T>();
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException(
                    $"includeDisabled: false を指定するには、{typeNameForErrorMessage} が IEnableableComponent を実装している必要があります。");
            }

            // Capture._systemCache を共有することで、Capture.ReadBufferEnabled<T> 経由の
            // 登録と完全に同一のインスタンス・同一のキャッシュ状態を保証する。
            // 以前はここで独自に GetOrCreateSystemManaged を呼んでおり、
            // 　① キャッシュヒット後も毎回 EnsureAddedToUpdateGroup を呼ぶ無駄
            // 　② 型キャストに失敗した場合に CreateSystemManaged で「別インスタンス」を
            // 　   黙って作ってしまう（同じ T に対して2つの Manager が並存しうる）
            // という2つの問題があったため、Capture 側の非ジェネリック版に一本化した。
            var system = Capture.EnsureSystemRegisteredByType(world, managerType);

            if (system is not IEnableableStateManager enableSystem)
                throw new InvalidOperationException(
                    $"{managerType} が IEnableableStateManager を実装していません（内部不整合）。");

            return enableSystem.GetOrCreateStream(entity);
        }

        private static Type GetCachedManagerType<T>()
        {
            var typeArg = typeof(T);
            lock (_managerTypeCache)
            {
                if (_managerTypeCache.TryGetValue(typeArg, out var cached))
                    return cached;

                var managerType = typeof(EnableableBufferStateManager<>).MakeGenericType(typeArg);
                _managerTypeCache[typeArg] = managerType;
                return managerType;
            }
        }
    }
}
