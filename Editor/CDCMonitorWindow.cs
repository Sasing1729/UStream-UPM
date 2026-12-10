#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Unity.Entities;
using UnityEditor;
using UnityEngine;

namespace UStream.Editor
{
    public sealed class CDCMonitorWindow : EditorWindow
    {
        private static readonly (string TypeNamePrefix, string Kind)[] _monitoredTypes =
        {
            ("UStream.Internal.ComponentCDCManager`1", "Component"),
            ("UStream.Internal.BufferCDCManager`1", "Buffer"),
            ("UStream.Internal.EnableableStateManager`1", "Enableable"),
            ("UStream.Internal.EnableableBufferStateManager`1", "EnableableBuffer"),
        };

        private const double RefreshIntervalSeconds = 0.5;

        // ---- リフレクション結果の静的キャッシュ ----
        // 0.5秒ごとに全Manager × 全Handleを走査するため、FieldInfo/PropertyInfoの
        // 名前解決コストをキャッシュで削減する。
        // GetValue() 自体のコストは残るが、GetField() の線形探索が消える効果は大きい。

        // IsPresent フィールド（ManagedState の型ごと）。null もキャッシュ可能。
        private static readonly Dictionary<Type, FieldInfo> _isPresentFieldCache = new();

        // _disposed フィールド（Handle 型ごと）。null もキャッシュして「存在しない型」を表現。
        private static readonly Dictionary<Type, FieldInfo> _disposedFieldCache = new();

        // GetFields の結果（MonoBehaviour 型ごと）。
        private static readonly Dictionary<Type, FieldInfo[]> _fieldsCache = new();

        // ---- インスタンス状態 ----
        private Vector2 _scrollPos;
        private double _lastRefreshTime;
        private readonly List<ManagerInfo> _cachedInfos = new();
        private string _statusMessage;
        private ulong _selectedWorldSeq;
        private bool _hideEmptyWorldsInSelector = true;
        private readonly List<World> _knownWorlds = new();

        // ★ CountActiveBindings 用のキャッシュ。
        //    RefreshData の冒頭で1回だけ FindObjectsByType を呼び、その結果を共有する。
        //    従来は Manager × World の組み合わせごとに全シーンスキャンしていた。
        private MonoBehaviour[] _cachedBehaviours = Array.Empty<MonoBehaviour>();

        private struct ManagerInfo
        {
            public string WorldName;
            public string WorldFlags;
            public ulong WorldSeq;
            public string ComponentTypeName;
            public string ManagerKind;
            public int StateCount;
            public int ActiveBindingCount;
            public int PresentCount;
            public int AbsentCount;
            public bool IsRegistered;
            public string GroupName;
        }

        [MenuItem("Window/UStream/CDC Monitor")]
        private static void Open()
        {
            var window = GetWindow<CDCMonitorWindow>("UStream CDC Monitor");
            window.minSize = new Vector2(720, 300);
        }

        private void OnEnable()
        {
            EditorApplication.update += OnEditorUpdate;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorUpdate;
        }

        private void OnEditorUpdate()
        {
            if (!EditorApplication.isPlaying)
                return;

            if (EditorApplication.timeSinceStartup - _lastRefreshTime < RefreshIntervalSeconds)
                return;

            _lastRefreshTime = EditorApplication.timeSinceStartup;
            RefreshData();
            Repaint();
        }

        private void RefreshData()
        {
            _cachedInfos.Clear();
            _statusMessage = null;

            // ★ FindObjectsByType は全シーンスキャンで重い。
            //    従来は CountActiveBindings 内で Manager ごと × World ごとに呼んでいたが、
            //    RefreshData 1回につき1回だけ呼び、結果を使い回す。
            //    これにより「World数 × Manager数」回の全シーンスキャンが1回に削減される。
            _cachedBehaviours = FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include);

            RefreshWorldList();

            var errors = new List<string>();

            foreach (var world in _knownWorlds)
            {
                if (_selectedWorldSeq != 0 && world.SequenceNumber != _selectedWorldSeq)
                    continue;

                try
                {
                    CollectFromWorld(world);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    errors.Add($"[{world.Name}] {ex.GetType().Name}: {ex.Message}（詳細はConsoleを参照）");
                }
            }

            if (errors.Count > 0)
                _statusMessage = string.Join("\n", errors);

            _cachedInfos.Sort((a, b) =>
            {
                int worldCmp = a.WorldSeq.CompareTo(b.WorldSeq);
                if (worldCmp != 0) return worldCmp;
                int kindCmp = string.CompareOrdinal(a.ManagerKind, b.ManagerKind);
                if (kindCmp != 0) return kindCmp;
                return string.CompareOrdinal(a.ComponentTypeName, b.ComponentTypeName);
            });
        }

        private void RefreshWorldList()
        {
            _knownWorlds.Clear();

            foreach (var world in World.All)
            {
                if (!world.IsCreated) continue;

                if (_hideEmptyWorldsInSelector
                    && world.SequenceNumber != _selectedWorldSeq
                    && !HasAnyMonitoredSystem(world))
                {
                    continue;
                }

                _knownWorlds.Add(world);
            }

            if (_selectedWorldSeq != 0)
            {
                bool stillExists = false;
                foreach (var world in _knownWorlds)
                {
                    if (world.SequenceNumber == _selectedWorldSeq)
                    {
                        stillExists = true;
                        break;
                    }
                }

                if (!stillExists)
                {
                    Debug.Log("[UStream CDC Monitor] 選択中のWorldが破棄されたため、「すべてのWorld」表示に戻します。");
                    _selectedWorldSeq = 0;
                }
            }
        }

        private static bool HasAnyMonitoredSystem(World world)
        {
            foreach (var system in world.Systems)
            {
                if (system == null) continue;
                var t = system.GetType();
                if (!t.IsGenericType) continue;

                var def = t.GetGenericTypeDefinition();
                foreach (var (prefix, _) in _monitoredTypes)
                {
                    if (def.FullName == prefix)
                        return true;
                }
            }
            return false;
        }

        private void CollectFromWorld(World world)
        {
            var presentationGroup = world.GetExistingSystemManaged<PresentationSystemGroup>() as ComponentSystemGroup;
            var simulationGroup = world.GetExistingSystemManaged<SimulationSystemGroup>();

            foreach (var system in world.Systems)
            {
                if (system == null) continue;

                try
                {
                    CollectFromSystem(world, system, presentationGroup, simulationGroup);
                }
                catch (Exception ex)
                {
                    // 1つのSystemで失敗しても他のSystemの収集を止めない。
                    Debug.LogException(ex);
                }
            }
        }

        private void CollectFromSystem(
            World world,
            ComponentSystemBase system,
            ComponentSystemGroup presentationGroup,
            ComponentSystemGroup simulationGroup)
        {
            var systemType = system.GetType();
            if (!systemType.IsGenericType) return;

            var genericDef = systemType.GetGenericTypeDefinition();
            string kind = null;
            foreach (var (prefix, k) in _monitoredTypes)
            {
                if (genericDef.FullName == prefix)
                {
                    kind = k;
                    break;
                }
            }
            if (kind == null) return;

            var componentType = systemType.GetGenericArguments()[0];
            var (stateCount, present) = CountManagedStates(system);

            int activeBindingCount = CountActiveBindings(kind, componentType);

            string groupName = "未登録";
            bool registered = false;

            if (presentationGroup != null && IsSystemInGroup(presentationGroup, system))
            {
                groupName = "PresentationSystemGroup";
                registered = true;
            }
            else if (simulationGroup != null && IsSystemInGroup(simulationGroup, system))
            {
                groupName = "SimulationSystemGroup";
                registered = true;
            }

            _cachedInfos.Add(new ManagerInfo
            {
                WorldName = world.Name,
                WorldFlags = world.Flags.ToString(),
                WorldSeq = world.SequenceNumber,
                ComponentTypeName = componentType.Name,
                ManagerKind = kind,
                StateCount = stateCount,
                ActiveBindingCount = activeBindingCount,
                PresentCount = present,
                AbsentCount = stateCount - present,
                IsRegistered = registered,
                GroupName = groupName,
            });
        }

        private static (int tracked, int present) CountManagedStates(object system)
        {
            var managedStatesObj = GetPrivateField(system, "_managedStates");
            if (managedStatesObj is not IDictionary dict)
                return (0, 0);

            int tracked = dict.Count;
            int present = 0;

            foreach (var value in dict.Values)
            {
                if (value == null) continue;

                // ★ IsPresent FieldInfo を型ごとにキャッシュ。
                //    dict.Values 全件に対してリフレクションが走るため、
                //    型ごとに GetField を1回に抑える。
                var valueType = value.GetType();
                if (!_isPresentFieldCache.TryGetValue(valueType, out var isPresentField))
                {
                    isPresentField = valueType.GetField("IsPresent", BindingFlags.Public | BindingFlags.Instance);
                    _isPresentFieldCache[valueType] = isPresentField;
                }

                if (isPresentField != null && isPresentField.GetValue(value) is bool isPresent && isPresent)
                    present++;
            }

            return (tracked, present);
        }

        private int CountActiveBindings(string managerKind, Type componentType)
        {
            int count = 0;

            // ★ RefreshData 冒頭で1回だけ取得したキャッシュ済み配列を走査する。
            foreach (var behaviour in _cachedBehaviours)
            {
                if (behaviour == null)
                    continue;

                count += CountHandleFields(behaviour, managerKind, componentType);
            }

            return count;
        }

        private static int CountHandleFields(object target, string managerKind, Type componentType)
        {
            int count = 0;
            var type = target.GetType();

            // 継承階層も含める。Binding owner が基底クラスにHandleを持つ場合にも対応する。
            for (var current = type; current != null; current = current.BaseType)
            {
                // ★ GetFields の結果を型ごとにキャッシュ。
                //    MonoBehaviour 型は基本的に有限なので、キャッシュサイズは有界。
                if (!_fieldsCache.TryGetValue(current, out var fields))
                {
                    try
                    {
                        fields = current.GetFields(
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                            BindingFlags.DeclaredOnly);
                    }
                    catch
                    {
                        fields = Array.Empty<FieldInfo>();
                    }
                    _fieldsCache[current] = fields;
                }

                foreach (var field in fields)
                {
                    if (!IsHandleForManager(field.FieldType, managerKind, componentType))
                        continue;

                    object value;

                    try
                    {
                        value = field.GetValue(target);
                    }
                    catch
                    {
                        continue;
                    }

                    if (value != null && !IsHandleDisposed(value))
                        count++;
                }
            }

            return count;
        }

        private static bool IsHandleForManager(Type handleType, string managerKind, Type componentType)
        {
            if (handleType == null || !handleType.IsGenericType)
                return false;

            var name = handleType.Name;

            if (!name.StartsWith("Sync", StringComparison.Ordinal))
                return false;
            if (!name.EndsWith("Handle`1", StringComparison.Ordinal) &&
                !name.EndsWith("Handle`2", StringComparison.Ordinal))
                return false;

            bool isBufferHandle = name.StartsWith("SyncBuffer", StringComparison.Ordinal);

            switch (managerKind)
            {
                case "Component":
                    if (isBufferHandle) return false;
                    break;
                case "Buffer":
                    if (!isBufferHandle) return false;
                    break;
                case "Enableable":
                case "EnableableBuffer":
                    // 専用 Handle を持たない（Capture.ReadEnabled 等で直接購読するため）。
                    return false;
                default:
                    return false;
            }

            var args = handleType.GetGenericArguments();
            if (args.Length == 0)
                return false;

            Type valueType = args.Length >= 2 ? args[1] : args[0];
            return valueType == componentType;
        }

        private static bool IsHandleDisposed(object handle)
        {
            if (handle == null)
                return true;

            var type = handle.GetType();

            // ★ _disposed フィールドの検索結果を型ごとにキャッシュ。
            //    null（フィールドが存在しない型）もキャッシュとして保持する。
            if (!_disposedFieldCache.TryGetValue(type, out var field))
            {
                field = null;
                for (var current = type; current != null; current = current.BaseType)
                {
                    var f = current.GetField("_disposed", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f != null) { field = f; break; }
                }
                _disposedFieldCache[type] = field;
            }

            if (field == null)
                return false;

            try
            {
                return field.GetValue(handle) is bool disposed && disposed;
            }
            catch
            {
                // 読み取りに失敗した場合は「未 Dispose」扱い（安全側）。
                return false;
            }
        }

        private static object GetPrivateField(object target, string fieldName)
        {
            var field = target.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            return field?.GetValue(target);
        }

        private static bool IsSystemInGroup(ComponentSystemGroup group, ComponentSystemBase system)
        {
            foreach (var managedSystem in group.ManagedSystems)
            {
                if (ReferenceEquals(managedSystem, system))
                    return true;
            }

            return false;
        }


        private void OnGUI()
        {
            if (!EditorApplication.isPlaying)
            {
                EditorGUILayout.HelpBox("Play Mode中のみ表示されます。", MessageType.Info);
                return;
            }

            DrawToolbar();

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                EditorGUILayout.HelpBox(_statusMessage, MessageType.Warning);
            }

            if (_cachedInfos.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "登録済みのCDC Managerが見つかりません（Capture.Register等が未呼び出しの可能性）。",
                    MessageType.Info);
                return;
            }

            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

            ulong? lastWorldSeq = null;
            foreach (var info in _cachedInfos)
            {
                if (info.WorldSeq != lastWorldSeq)
                {
                    EditorGUILayout.Space(8);
                    EditorGUILayout.LabelField(
                        $"World: {info.WorldName}  [{info.WorldFlags}]  (#{info.WorldSeq})",
                        EditorStyles.boldLabel);
                    DrawHeader();
                    lastWorldSeq = info.WorldSeq;
                }
                DrawRow(info);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (GUILayout.Button("手動更新", EditorStyles.toolbarButton, GUILayout.Width(80)))
            {
                RefreshData();
            }
            if (GUILayout.Button("Group内容をログ出力", EditorStyles.toolbarButton, GUILayout.Width(140)))
            {
                DumpGroupContentsToConsole();
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField($"自動更新間隔: {RefreshIntervalSeconds:0.0}秒", EditorStyles.miniLabel, GUILayout.Width(140));
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            EditorGUILayout.LabelField("World:", GUILayout.Width(40));
            DrawWorldSelector();

            var newHideEmpty = GUILayout.Toggle(
                _hideEmptyWorldsInSelector, "CDC Managerを含むWorldのみ表示",
                EditorStyles.toolbarButton, GUILayout.Width(220));
            if (newHideEmpty != _hideEmptyWorldsInSelector)
            {
                _hideEmptyWorldsInSelector = newHideEmpty;
                RefreshData();
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawWorldSelector()
        {
            var labels = new string[_knownWorlds.Count + 1];
            labels[0] = "すべてのWorld";

            int selectedIndex = 0;
            for (int i = 0; i < _knownWorlds.Count; i++)
            {
                var w = _knownWorlds[i];
                labels[i + 1] = $"{w.Name} [{w.Flags}] (#{w.SequenceNumber})";
                if (w.SequenceNumber == _selectedWorldSeq)
                    selectedIndex = i + 1;
            }

            int newIndex = EditorGUILayout.Popup(
                selectedIndex, labels, EditorStyles.toolbarPopup, GUILayout.Width(320));

            ulong newSelectedSeq = newIndex == 0 ? 0 : _knownWorlds[newIndex - 1].SequenceNumber;
            if (newSelectedSeq != _selectedWorldSeq)
            {
                _selectedWorldSeq = newSelectedSeq;
                RefreshData();
            }
        }

        private void DumpGroupContentsToConsole()
        {
            foreach (var world in World.All)
            {
                if (!world.IsCreated) continue;
                if (_selectedWorldSeq != 0 && world.SequenceNumber != _selectedWorldSeq) continue;

                Debug.Log($"=== [UStream CDC Monitor] World: {world.Name} [{world.Flags}] (#{world.SequenceNumber}) ===");

                var presentationGroup = world.GetExistingSystemManaged<PresentationSystemGroup>() as ComponentSystemGroup;
                var simulationGroup = world.GetExistingSystemManaged<SimulationSystemGroup>();

                DumpGroup("PresentationSystemGroup", presentationGroup);
                DumpGroup("SimulationSystemGroup", simulationGroup);
            }
        }

        private static void DumpGroup(string label, ComponentSystemGroup group)
        {
            if (group == null)
            {
                Debug.Log($"  [{label}] このWorldには存在しません（null）");
                return;
            }

            var systems = group.ManagedSystems;
            Debug.Log($"  [{label}] Managed systems: {systems.Count}");
            foreach (var system in systems)
                Debug.Log($"    - {system.GetType().FullName}");
        }


        private static void DrawHeader()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
            GUILayout.Label("種別", EditorStyles.miniBoldLabel, GUILayout.Width(80));
            GUILayout.Label("型", EditorStyles.miniBoldLabel, GUILayout.Width(160));
            GUILayout.Label("State数", EditorStyles.miniBoldLabel, GUILayout.Width(60));
            GUILayout.Label("Active Binding", EditorStyles.miniBoldLabel, GUILayout.Width(100));
            GUILayout.Label("Present", EditorStyles.miniBoldLabel, GUILayout.Width(60));
            GUILayout.Label("Absent", EditorStyles.miniBoldLabel, GUILayout.Width(60));
            GUILayout.Label("登録先Group", EditorStyles.miniBoldLabel);
            EditorGUILayout.EndHorizontal();
        }

        private static void DrawRow(ManagerInfo info)
        {
            EditorGUILayout.BeginHorizontal("box");

            GUILayout.Label(info.ManagerKind, GUILayout.Width(80));
            GUILayout.Label(info.ComponentTypeName, GUILayout.Width(160));
            GUILayout.Label(info.StateCount.ToString(), GUILayout.Width(60));
            GUILayout.Label(info.ActiveBindingCount.ToString(), GUILayout.Width(100));
            GUILayout.Label(info.PresentCount.ToString(), GUILayout.Width(60));
            GUILayout.Label(info.AbsentCount.ToString(), GUILayout.Width(60));

            if (!info.IsRegistered)
            {
                var prevColor = GUI.color;
                GUI.color = Color.red;
                GUILayout.Label("⚠ 未登録（サイレント機能停止の可能性）", EditorStyles.boldLabel);
                GUI.color = prevColor;
            }
            else
            {
                GUILayout.Label(info.GroupName);
            }

            EditorGUILayout.EndHorizontal();
        }
    }
}
#endif
