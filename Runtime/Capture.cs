using UStream.Internal;
using R3;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace UStream
{
    public static class Capture
    {
        private static readonly ConditionalWeakTable<World, Dictionary<Type, SystemBase>> _systemCache = new();

        // Tracks system types that have already logged a "missing update group" warning per World.
        // ConditionalWeakTable ensures entries are automatically removed when the World is GC'd.
        // This makes the warning idempotent per (World, System type) pair.
        private static readonly ConditionalWeakTable<World, HashSet<Type>> _warnedUnregistered = new();

        /// <summary>
        /// Registers a CDC system for component type <typeparamref name="T"/> on the given World.
        /// Idempotent: calling this multiple times for the same World/T is safe.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Thread safety</b>: Main thread only.
        /// </para>
        /// <para>
        /// <b>Update group requirement</b>: The World must contain either
        /// <see cref="PresentationSystemGroup"/> or <see cref="SimulationSystemGroup"/>.
        /// If neither exists, registration is skipped and the system's OnUpdate will never run
        /// (a one-time warning is emitted).
        /// </para>
        /// </remarks>
        public static void Register<T>(this World world)
            where T : unmanaged, IComponentData
            => EnsureSystemRegistered<ComponentCDCManager<T>>(world);

        /// <summary>
        /// Registers a CDC system for buffer element type <typeparamref name="T"/> on the given World.
        /// Idempotent: calling this multiple times for the same World/T is safe.
        /// </summary>
        /// <remarks>Thread safety and update group requirements are identical to <see cref="Register{T}"/>.</remarks>
        public static void RegisterBuffer<T>(this World world)
            where T : unmanaged, IBufferElementData
            => EnsureSystemRegistered<BufferCDCManager<T>>(world);

        /// <summary>
        /// Subscribes to the component value of a single Entity.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Thread safety</b>: Main thread only. Calling from a job or worker thread will
        /// trigger an <see cref="Unity.Collections.LowLevel.Unsafe.AtomicSafetyHandle"/> violation.
        /// </para>
        /// <para>
        /// <b>Initial emission</b>: Backed by <c>BehaviorSubject</c>, so the current value is
        /// emitted immediately on subscription. Use <c>.Skip(1)</c> to suppress it.
        /// </para>
        /// <para>
        /// <b>Exceptions</b>: Throws <see cref="InvalidOperationException"/> if the Entity does
        /// not exist or does not have <typeparamref name="T"/>.
        /// </para>
        /// </remarks>
        public static Observable<T> Read<T>(this World world, Entity entity)
            where T : unmanaged, IComponentData
        {
            var manager = EnsureSystemRegistered<ComponentCDCManager<T>>(world);
            return manager.GetOrCreateStream(entity);
        }

        /// <summary>
        /// Subscribes to the DynamicBuffer snapshot of a single Entity.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Initial emission</b>: As with <see cref="Read{T}"/>, the current snapshot is emitted
        /// immediately on subscription.
        /// </para>
        /// <para>
        /// <b>Not a diff</b>: DynamicBuffer has no per-element change versioning, so the entire
        /// buffer is re-emitted as a <c>T[]</c> snapshot on each change.
        /// </para>
        /// <para>
        /// <b>Exceptions</b>: Throws <see cref="InvalidOperationException"/> if the Entity does
        /// not exist or does not have <typeparamref name="T"/>.
        /// </para>
        /// </remarks>
        public static Observable<T[]> ReadBuffer<T>(this World world, Entity entity)
            where T : unmanaged, IBufferElementData
        {
            var manager = EnsureSystemRegistered<BufferCDCManager<T>>(world);
            return manager.GetOrCreateStream(entity);
        }

        /// <summary>
        /// Subscribes to the element at <paramref name="index"/> in the DynamicBuffer.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Thin wrapper over <see cref="ReadBuffer{T}"/>. Since DynamicBuffer has no per-element
        /// change versioning, the entire buffer is diffed internally and one element is projected.
        /// </para>
        /// <para>
        /// While <paramref name="index"/> is out of range, the stream goes silent
        /// (it neither errors nor completes).
        /// </para>
        /// </remarks>
        public static Observable<T> ReadBufferElement<T>(this World world, Entity entity, int index)
            where T : unmanaged, IBufferElementData
        {
            return world.ReadBuffer<T>(entity)
                .Where(arr => index < arr.Length)
                .Select(arr => arr[index])
                .DistinctUntilChanged();
        }

        /// <summary>
        /// Writes values from an Observable into the Entity's component.
        /// </summary>
        /// <remarks>
        /// Silently ignored if the Entity has been destroyed or no longer has
        /// <typeparamref name="T"/>. No exception is thrown: <c>HasComponent</c> returns false in
        /// both cases, so a single check covers them.
        /// </remarks>
        public static IDisposable Write<T>(this World world, Entity entity, Observable<T> source)
            where T : unmanaged, IComponentData
        {
            var em = world.EntityManager;
            return source.Subscribe(value =>
            {
                if (!em.HasComponent<T>(entity)) return;
                em.SetComponentData(entity, value);
            });
        }

        /// <summary>
        /// Writes a NativeArray snapshot from an Observable into the Entity's DynamicBuffer.
        /// </summary>
        /// <remarks>
        /// Silently ignored if the Entity has been destroyed or no longer has the buffer.
        /// Two overloads are provided (<see cref="NativeArray{T}"/> and <c>T[]</c>) so callers
        /// can write from either a native or managed source without an extra copy.
        /// </remarks>
        public static IDisposable WriteBuffer<T>(this World world, Entity entity, Observable<NativeArray<T>> source)
            where T : unmanaged, IBufferElementData
        {
            var em = world.EntityManager;
            return source.Subscribe(value =>
            {
                if (!em.HasBuffer<T>(entity)) return;
                em.GetBuffer<T>(entity).CopyFrom(value);
            });
        }

        /// <summary>
        /// Writes a managed array snapshot from an Observable into the Entity's DynamicBuffer.
        /// </summary>
        /// <remarks>Contract is identical to the <see cref="NativeArray{T}"/> overload.</remarks>
        public static IDisposable WriteBuffer<T>(this World world, Entity entity, Observable<T[]> source)
            where T : unmanaged, IBufferElementData
        {
            var em = world.EntityManager;
            return source.Subscribe(value =>
            {
                if (!em.HasBuffer<T>(entity)) return;
                em.GetBuffer<T>(entity).CopyFrom(value);
            });
        }

        /// <summary>
        /// Writes values from an Observable into a single element of the DynamicBuffer.
        /// </summary>
        /// <remarks>
        /// Silently ignored if the Entity has been destroyed, no longer has the buffer, or
        /// <paramref name="index"/> is out of range for the buffer's current length.
        /// </remarks>
        public static IDisposable WriteBufferElement<T>(this World world, Entity entity, int index, Observable<T> source)
            where T : unmanaged, IBufferElementData
        {
            var em = world.EntityManager;
            return source.Subscribe(value =>
            {
                if (!em.HasBuffer<T>(entity)) return;
                var buffer = em.GetBuffer<T>(entity);
                if (index >= buffer.Length) return;
                buffer[index] = value;
            });
        }

        /// <summary>
        /// Bidirectional binding combining <see cref="Read{T}"/> and <see cref="Write{T}"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The write side follows the same silent-ignore contract as <see cref="Write{T}"/>
        /// (ignored if the Entity is destroyed or the component is lost).
        /// </para>
        /// <para>
        /// <b>Echo suppression</b>: The returned ReadStream filters out notifications that match
        /// the value this call just wrote, so subscribers do not see their own writes bounce back.
        /// <c>lastWritten</c> is reset on the next non-echo notification.
        /// </para>
        /// </remarks>
        public static (Observable<T> ReadStream, IDisposable WriteSubscription) ReadWrite<T>(
            this World world, Entity entity, Observable<T> source)
            where T : unmanaged, IComponentData
        {
            var rawReadStream = world.Read<T>(entity);
            var em = world.EntityManager;

            T lastWritten = default;
            bool hasLastWritten = false;

            IDisposable writeSub = source.Subscribe(value =>
            {
                if (!em.HasComponent<T>(entity)) return;
                em.SetComponentData(entity, value);
                lastWritten = value;
                hasLastWritten = true;
            });

            Observable<T> filteredStream = rawReadStream.Where(current =>
                EchoFilter.ShouldPass(ref lastWritten, ref hasLastWritten, current));

            return (filteredStream, writeSub);
        }

        /// <summary>
        /// Bidirectional binding combining <see cref="ReadBuffer{T}"/> and
        /// <see cref="WriteBuffer{T}(World, Entity, Observable{NativeArray{T}})"/>.
        /// </summary>
        /// <remarks>
        /// The silent-ignore write contract and echo suppression are identical to
        /// <see cref="ReadWrite{T}"/>, applied to the whole buffer snapshot.
        /// </remarks>
        public static (Observable<T[]> ReadStream, IDisposable WriteSubscription) ReadWriteBuffer<T>(
            this World world, Entity entity, Observable<NativeArray<T>> source)
            where T : unmanaged, IBufferElementData
        {
            var rawReadStream = world.ReadBuffer<T>(entity);
            var em = world.EntityManager;

            T[] lastWritten = null;
            bool hasLastWritten = false;

            IDisposable writeSub = source.Subscribe(value =>
            {
                if (!em.HasBuffer<T>(entity)) return;
                em.GetBuffer<T>(entity).CopyFrom(value);
                EchoFilterBuffer.RecordWrite(ref lastWritten, ref hasLastWritten, value);
            });

            Observable<T[]> filteredStream = rawReadStream.Where(current =>
                EchoFilterBuffer.ShouldPass(ref lastWritten, ref hasLastWritten, current));

            return (filteredStream, writeSub);
        }

        /// <summary>
        /// Bidirectional binding combining <see cref="ReadBuffer{T}"/> and
        /// <see cref="WriteBuffer{T}(World, Entity, Observable{T[]})"/> (managed array variant).
        /// </summary>
        /// <remarks>Contract is identical to the <see cref="NativeArray{T}"/> overload.</remarks>
        public static (Observable<T[]> ReadStream, IDisposable WriteSubscription) ReadWriteBuffer<T>(
            this World world, Entity entity, Observable<T[]> source)
            where T : unmanaged, IBufferElementData
        {
            var rawReadStream = world.ReadBuffer<T>(entity);
            var em = world.EntityManager;

            T[] lastWritten = null;
            bool hasLastWritten = false;

            IDisposable writeSub = source.Subscribe(value =>
            {
                if (!em.HasBuffer<T>(entity)) return;
                em.GetBuffer<T>(entity).CopyFrom(value);
                EchoFilterBuffer.RecordWrite(ref lastWritten, ref hasLastWritten, value);
            });

            Observable<T[]> filteredStream = rawReadStream.Where(current =>
                EchoFilterBuffer.ShouldPass(ref lastWritten, ref hasLastWritten, current));

            return (filteredStream, writeSub);
        }

        /// <summary>
        /// Bidirectional binding combining <see cref="ReadBufferElement{T}"/> and
        /// <see cref="WriteBufferElement{T}"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The write side follows the same silent-ignore contract as
        /// <see cref="WriteBufferElement{T}"/>.
        /// </para>
        /// <para>
        /// Uses single-value echo suppression (like <see cref="ReadWrite{T}"/>) rather than the
        /// array-based filter, since a buffer element is itself just an unmanaged value.
        /// </para>
        /// </remarks>
        public static (Observable<T> ReadStream, IDisposable WriteSubscription) ReadWriteBufferElement<T>(
            this World world, Entity entity, int index, Observable<T> source)
            where T : unmanaged, IBufferElementData
        {
            var rawReadStream = world.ReadBufferElement<T>(entity, index);
            var em = world.EntityManager;

            T lastWritten = default;
            bool hasLastWritten = false;

            IDisposable writeSub = source.Subscribe(value =>
            {
                if (!em.HasBuffer<T>(entity)) return;
                var buffer = em.GetBuffer<T>(entity);
                if (index >= buffer.Length) return;
                buffer[index] = value;
                lastWritten = value;
                hasLastWritten = true;
            });

            Observable<T> filteredStream = rawReadStream.Where(current =>
                EchoFilter.ShouldPass(ref lastWritten, ref hasLastWritten, current));

            return (filteredStream, writeSub);
        }

        /// <summary>
        /// Subscribes to the enabled/disabled state of an IEnableableComponent.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Initial emission</b>: The current enabled state (<c>true</c>/<c>false</c>) is
        /// emitted immediately on subscription.
        /// </para>
        /// <para>
        /// <b>Transitions</b>: Each enabled→disabled→enabled transition is emitted.
        /// On re-enable, the value side (<see cref="Read{T}"/>) receives a <c>ForceRefresh</c>,
        /// re-emitting the latest value that may have changed while disabled.
        /// </para>
        /// <para>
        /// <b>Exceptions</b>: Throws <see cref="InvalidOperationException"/> if the Entity does
        /// not exist or does not have <typeparamref name="T"/>.
        /// </para>
        /// </remarks>
        public static Observable<bool> ReadEnabled<T>(this World world, Entity entity)
            where T : unmanaged, IComponentData, IEnableableComponent
        {
            var manager = EnsureSystemRegistered<EnableableStateManager<T>>(world);
            return manager.GetOrCreateStream(entity);
        }

        /// <summary>
        /// Subscribes to the enabled/disabled state of an IEnableableComponent buffer element.
        /// </summary>
        /// <remarks>Contract is identical to <see cref="ReadEnabled{T}"/> (buffer variant).</remarks>
        public static Observable<bool> ReadBufferEnabled<T>(this World world, Entity entity)
            where T : unmanaged, IBufferElementData, IEnableableComponent
        {
            var manager = EnsureSystemRegistered<EnableableBufferStateManager<T>>(world);
            return manager.GetOrCreateStream(entity);
        }

        /// <summary>
        /// Returns whether a <see cref="ComponentCDCManager{T}"/> exists for
        /// <typeparamref name="T"/> in the World.
        /// </summary>
        /// <remarks>
        /// A <c>true</c> result only means the system instance exists; it does not guarantee the
        /// system is registered in an update group. If registration failed, a warning is emitted
        /// on the first <see cref="Register{T}"/> call (silent failure mode).
        /// </remarks>
        public static bool IsRegistered<T>(this World world)
            where T : unmanaged, IComponentData
            => world.GetExistingSystemManaged<ComponentCDCManager<T>>() != null;

        /// <summary>
        /// Returns whether a <see cref="BufferCDCManager{T}"/> exists for
        /// <typeparamref name="T"/> in the World.
        /// </summary>
        public static bool IsRegisteredBuffer<T>(this World world)
            where T : unmanaged, IBufferElementData
            => world.GetExistingSystemManaged<BufferCDCManager<T>>() != null;

        /// <summary>
        /// Returns whether an <see cref="EnableableBufferStateManager{T}"/> exists for
        /// <typeparamref name="T"/> in the World.
        /// </summary>
        public static bool IsRegisteredBufferEnabled<T>(this World world)
            where T : unmanaged, IBufferElementData, IEnableableComponent
            => world.GetExistingSystemManaged<EnableableBufferStateManager<T>>() != null;

        private static TSystem EnsureSystemRegistered<TSystem>(World world)
            where TSystem : SystemBase, new()
        {
            var cache = _systemCache.GetOrCreateValue(world);
            var systemType = typeof(TSystem);

            if (cache.TryGetValue(systemType, out var cachedSystem))
                return (TSystem)cachedSystem;

            var system = world.GetOrCreateSystemManaged<TSystem>();

            // Only cache once the system is actually added to an update group.
            // If no group exists yet, skip the cache so the next call retries the registration.
            if (EnsureAddedToUpdateGroup(world, system))
                cache[systemType] = system;

            return system;
        }

        /// <summary>
        /// Non-generic counterpart of <see cref="EnsureSystemRegistered{TSystem}"/>.
        /// </summary>
        /// <remarks>
        /// Used when the system type cannot be resolved at compile time and must be constructed
        /// via <see cref="Type.MakeGenericType"/> (e.g. <see cref="EnableableBufferStateHelper"/>).
        /// Shares the cache (<c>_systemCache</c>) and update group registration logic with the
        /// generic version to avoid double registration or duplicate instances.
        /// </remarks>
        internal static SystemBase EnsureSystemRegisteredByType(World world, Type systemType)
        {
            var cache = _systemCache.GetOrCreateValue(world);

            if (cache.TryGetValue(systemType, out var cachedSystem))
                return cachedSystem;

            var systemObj = world.GetOrCreateSystemManaged(systemType);

            if (systemObj is not SystemBase system)
                throw new InvalidOperationException(
                    $"{systemType} does not inherit SystemBase.");

            // Same behavior as the generic version: do not cache if no group was found
            // (so the next call retries registration).
            if (EnsureAddedToUpdateGroup(world, system))
                cache[systemType] = system;

            return system;
        }

        /// <summary>
        /// Adds <paramref name="system"/> to the World's PresentationSystemGroup (preferred) or
        /// SimulationSystemGroup update list.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Any code path that creates a CDC-style system outside
        /// <see cref="EnsureSystemRegistered{TSystem}"/> (e.g. <see cref="EnableableBufferStateHelper"/>)
        /// must go through this method too; skipping it means the system's OnUpdate never runs.
        /// </para>
        /// <para>
        /// Returns <c>false</c> if no group exists and emits a one-time warning via
        /// <see cref="WarnMissingUpdateGroup"/>. In that state, the system's OnUpdate will never
        /// run and UStream notifications will silently stop working.
        /// </para>
        /// </remarks>
        /// <returns><c>true</c> if the system was added; <c>false</c> if no group exists.</returns>
        internal static bool EnsureAddedToUpdateGroup(World world, SystemBase system)
        {
            var group = world.GetExistingSystemManaged<PresentationSystemGroup>() as ComponentSystemGroup
                     ?? world.GetExistingSystemManaged<SimulationSystemGroup>();

            if (group == null)
            {
                WarnMissingUpdateGroup(world, system);
                return false;
            }

            group.AddSystemToUpdateList(system);
            return true;
        }

        // Emits a one-time warning per (World, System type) pair when no update group is found.
        // Idempotent via _warnedUnregistered, so repeated Register calls for the same pair
        // do not spam the console.
        //
        // Why this warning matters:
        //   Without an update group, the system's OnUpdate never runs and CDC notifications
        //   silently stop working. CDCMonitorWindow can detect this, but users should not be
        //   required to open the monitor to discover the problem. This Runtime-side warning
        //   makes the failure mode visible immediately.
        //
        // How to fix:
        //   Add either PresentationSystemGroup or SimulationSystemGroup to the World BEFORE
        //   calling Capture.Register<T>() / RegisterBuffer<T>() or CaptureCollections.Sync*().
        //   Example: world.GetOrCreateSystemManaged<SimulationSystemGroup>()
        private static void WarnMissingUpdateGroup(World world, SystemBase system)
        {
            var warned = _warnedUnregistered.GetOrCreateValue(world);
            if (!warned.Add(system.GetType()))
                return;

            Debug.LogWarning(
                $"[UStream] Could not add {FormatSystemType(system.GetType())} to the update list " +
                $"of World '{world.Name}' (#{world.SequenceNumber}). " +
                $"This World has neither PresentationSystemGroup nor SimulationSystemGroup. " +
                $"The system's OnUpdate will never run and UStream notifications will not work. " +
                $"Create one of these groups before calling Capture.Register<T>() / " +
                $"RegisterBuffer<T>() or CaptureCollections.Sync*().");
        }

        // Formats a type name as "ComponentCDCManager<Health>" for warning messages.
        // Type.Name returns "ComponentCDCManager`1" even for closed generic types,
        // which would drop the type argument from the message, so we format it manually.
        private static string FormatSystemType(Type type)
        {
            if (!type.IsGenericType)
                return type.Name;

            var name = type.Name;
            var backtickIndex = name.IndexOf('`');
            if (backtickIndex > 0)
                name = name[..backtickIndex];

            var args = type.GetGenericArguments();
            var argNames = new string[args.Length];
            for (int i = 0; i < args.Length; i++)
                argNames[i] = args[i].Name;

            return $"{name}<{string.Join(", ", argNames)}>";
        }
    }
}
