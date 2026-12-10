# UStream user guide

## Observe a component

Install the [dependencies](Dependencies.md), save this example as `UStreamCounterExample.cs` in your project, and attach it to an active GameObject in a scene. Enter Play mode. The Console prints the initial counter value and logs each subsequent increment.

```csharp
using System;
using R3;
using Unity.Entities;
using UnityEngine;
using UStream;

namespace UStreamExamples
{
    public struct Counter : IComponentData
    {
        public int Value;
    }

    public sealed class UStreamCounterExample : MonoBehaviour
    {
        private World _world;
        private Entity _entity;
        private IDisposable _subscription;
        private int _value;

        private void Start()
        {
            _world = World.DefaultGameObjectInjectionWorld;
            _entity = _world.EntityManager.CreateEntity(typeof(Counter));
            _world.Register<Counter>();
            _subscription = _world.Read<Counter>(_entity)
                .Subscribe(counter => Debug.Log(counter.Value));
            InvokeRepeating(nameof(Increment), 1f, 1f);
        }

        private void Increment()
        {
            _world.EntityManager.SetComponentData(_entity, new Counter { Value = ++_value });
        }

        private void OnDestroy()
        {
            CancelInvoke();
            _subscription?.Dispose();
            if (_world != null && _world.IsCreated && _world.EntityManager.Exists(_entity))
                _world.EntityManager.DestroyEntity(_entity);
        }
    }
}
```

From an assembly definition, reference `UStream` and `Unity.Entities`. If your assembly uses **Override References**, explicitly add `R3.dll` and any ObservableCollections DLLs it uses.

## Capture API

- **Components.** `Read<T>` emits the current component value when you subscribe. Use `Write<T>` to apply values from an R3 observable. `ReadWrite<T>` pairs the read stream with a disposable write subscription and filters write echoes.
- **Dynamic buffers.** `ReadBuffer<T>` emits managed array snapshots. `ReadBufferElement<T>` follows a zero-based index and waits while that index is outside the buffer. Use `WriteBuffer<T>` to replace the contents or `WriteBufferElement<T>` to update a single element. The `ReadWriteBuffer` APIs also filter write echoes.
- **Enableable types.** `ReadEnabled<T>` and `ReadBufferEnabled<T>` expose the corresponding enable state as an observable.

Use these APIs on Unity's main thread, including the values sent to write subscriptions. Create the entity and add its component or buffer before subscribing. A custom World needs a running `PresentationSystemGroup` or `SimulationSystemGroup` for change tracking. Dispose subscriptions before releasing their owner or World.

## Synchronize a collection

Pass a collection you own into a synchronization method and retain the returned handle while the binding is active. Dispose the handle when you tear down the binding.

```csharp
var counters = new ObservableCollections.ObservableList<UStreamExamples.Counter>();
var handle = world.SyncList(counters, pollInterval: 0.1f, batchInterval: 0f);
```

- Across entities, `SyncList`, `SyncDictionary`, and `SyncHashSet` track entities with a component type. `SyncDictionary` is keyed by `Entity` and updates entries incrementally. `SyncList` rebuilds its contents on changes.
- For one dynamic buffer, use `SyncBufferList`, `SyncBufferDictionary`, `SyncBufferHashSet`, `SyncBufferQueue`, `SyncBufferStack`, `SyncBufferRingBuffer`, or `SyncBufferFixedSizeRingBuffer`. Supply a key selector for a dictionary.
- Where available, `pollInterval` controls the entity scan frequency and `batchInterval` controls when buffered changes are applied. Intervals are in seconds. Zero means scan every update or apply changes immediately.
- The default `includeDisabled: true` includes disabled components and buffers. To pass `false`, use a type that implements `IEnableableComponent`.
