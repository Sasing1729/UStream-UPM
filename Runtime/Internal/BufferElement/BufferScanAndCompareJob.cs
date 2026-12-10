using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace UStream.Internal
{
    [BurstCompile]
    internal struct BufferScanAndCompareJob<T> : IJobChunk
        where T : unmanaged, IBufferElementData
    {
        [ReadOnly] public EntityTypeHandle EntityTypeHandle;
        [ReadOnly] public BufferTypeHandle<T> BufferTypeHandle;
        [ReadOnly] public NativeParallelHashMap<Entity, BufferTrackedState<T>>.ReadOnly StateMap;
        public NativeList<Entity>.ParallelWriter ChangedEntities;

        public unsafe void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var entities = chunk.GetNativeArray(EntityTypeHandle);
            var buffers = chunk.GetBufferAccessor(ref BufferTypeHandle);
            int elementSize = UnsafeUtility.SizeOf<T>();

            for (int i = 0; i < chunk.Count; i++)
            {
                Entity entity = entities[i];
                if (!StateMap.TryGetValue(entity, out BufferTrackedState<T> state))
                    continue;

                DynamicBuffer<T> buffer = buffers[i];
                int len = buffer.Length;
                int cachedLen = state.CachedContents.Length;

                if (len != cachedLen)
                {
                    ChangedEntities.AddNoResize(entity);
                    continue;
                }

                if (len == 0)
                    continue;

                bool changed = UnsafeUtility.MemCmp(
                    buffer.GetUnsafeReadOnlyPtr(),
                    state.CachedContents.GetUnsafeReadOnlyPtr(),
                    elementSize * len
                ) != 0;

                if (changed)
                    ChangedEntities.AddNoResize(entity);
            }
        }
    }
}
