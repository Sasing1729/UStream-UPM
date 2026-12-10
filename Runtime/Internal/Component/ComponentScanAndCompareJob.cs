using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace UStream.Internal
{
    [BurstCompile(CompileSynchronously = true)]
    internal struct ComponentScanAndCompareJob<T> : IJobChunk
        where T : unmanaged, IComponentData
    {
        [ReadOnly] public EntityTypeHandle EntityTypeHandle;
        [ReadOnly] public ComponentTypeHandle<T> ComponentTypeHandle;
        [ReadOnly] public NativeParallelHashMap<Entity, ComponentTrackedState<T>>.ReadOnly StateMap;
        public NativeList<Entity>.ParallelWriter ChangedEntities;

        public unsafe void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var entities = chunk.GetNativeArray(EntityTypeHandle);
            var components = chunk.GetNativeArray(ref ComponentTypeHandle);
            int elementSize = UnsafeUtility.SizeOf<T>();

            for (int i = 0; i < chunk.Count; i++)
            {
                Entity entity = entities[i];
                if (!StateMap.TryGetValue(entity, out ComponentTrackedState<T> state))
                    continue;

                T current = components[i];
                bool changed = UnsafeUtility.MemCmp(
                    UnsafeUtility.AddressOf(ref state.CachedValue),
                    UnsafeUtility.AddressOf(ref current),
                    elementSize
                ) != 0;

                if (changed)
                    ChangedEntities.AddNoResize(entity);
            }
        }
    }
}
