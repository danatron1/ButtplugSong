using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ButtplugSong;

// polls tracked PlayerData bool/int members for direct field writes that skip hooks
internal class PlayerDataPoller : MonoBehaviour
{
    private static PlayerDataPoller? _instance;

    private readonly HashSet<string> _names = new();
    private readonly Dictionary<string, MemberInfo> _members = new();
    private readonly Dictionary<string, object> _snapshot = new();
    private object? _lastPdRef;
    private bool _resolved;

    internal event Action<object, IReadOnlyDictionary<string, object>>? BaselineSeeded;

    public static PlayerDataPoller EnsureExists()
    {
        if (_instance != null) return _instance;
        var go = new GameObject("ButtplugSong_PDPoller");
        DontDestroyOnLoad(go);
        _instance = go.AddComponent<PlayerDataPoller>();
        return _instance;
    }

    public void Track(IEnumerable<string> names)
    {
        foreach (var name in names) _names.Add(name);
    }

    private void Awake()
    {
        ModHooks.OnPlayerDataLoadedHook += OnPlayerDataLoaded;
    }

    private void OnDestroy()
    {
        ModHooks.OnPlayerDataLoadedHook -= OnPlayerDataLoaded;
        if (_instance == this) _instance = null;
    }

    private void Start() => InvokeRepeating(nameof(Poll), 2f, 0.5f);

    private void OnPlayerDataLoaded()
    {
        if (PlayerData.HasInstance) Reseed(PlayerData.instance);
    }

    private void Reseed(PlayerData pd)
    {
        if (!_resolved) Resolve(pd.GetType());
        _lastPdRef = pd;
        _snapshot.Clear();

        foreach (var pair in _members)
        {
            object? raw = pair.Value is FieldInfo f ? f.GetValue(pd) : ((PropertyInfo)pair.Value).GetValue(pd);
            if (raw is bool || raw is int) _snapshot[pair.Key] = raw;
        }

        BaselineSeeded?.Invoke(pd, _snapshot);
    }

    private void Poll()
    {
        if (!PlayerData.HasInstance) return;
        var gm = GameManager.UnsafeInstance;
        if (gm == null || gm.IsMenuScene()) return;

        var pd = PlayerData.instance;
        if (!ReferenceEquals(pd, _lastPdRef))
        {
            Reseed(pd);
            return;
        }

        foreach (var pair in _members)
        {
            object? raw = pair.Value is FieldInfo f ? f.GetValue(pd) : ((PropertyInfo)pair.Value).GetValue(pd);
            if (raw is bool b)
            {
                bool prev = _snapshot.TryGetValue(pair.Key, out var p) && p is bool pb && pb;
                if (b == prev) continue;
                _snapshot[pair.Key] = b;
                ModHooks.RaiseSetBool(pair.Key, b);
            }
            else if (raw is int i)
            {
                int prev = _snapshot.TryGetValue(pair.Key, out var p) && p is int pi ? pi : 0;
                if (i == prev) continue;
                _snapshot[pair.Key] = i;
                ModHooks.RaiseSetInt(pair.Key, i);
            }
        }
    }

    private void Resolve(Type pdType)
    {
        _resolved = true;
        foreach (var name in _names)
        {
            MemberInfo? member = pdType.GetField(name, BindingFlags.Instance | BindingFlags.Public)
                              ?? (MemberInfo?)pdType.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (member == null) continue;

            Type type = member is FieldInfo f ? f.FieldType : ((PropertyInfo)member).PropertyType;
            if (type == typeof(bool) || type == typeof(int)) _members[name] = member;
        }
    }
}
