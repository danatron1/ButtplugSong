using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ButtplugSong;

//polls the rows that are real PlayerData fields, for writes that skip every hook
internal class PlayerDataPoller : MonoBehaviour
{
    private static PlayerDataPoller? _instance;
    private static readonly BepInEx.Logging.ManualLogSource _log =
        BepInEx.Logging.Logger.CreateLogSource("ButtplugSong.Poller");

    private readonly HashSet<string> _names = new();
    private readonly Dictionary<string, MemberInfo> _members = new();
    private readonly Dictionary<string, object> _snapshot = new();
    private object? _lastPdRef;
    private bool _resolved;

    public static PlayerDataPoller EnsureExists()
    {
        if (_instance != null) return _instance;
        var go = new GameObject("ButtplugSong_PDPoller");
        DontDestroyOnLoad(go);
        _instance = go.AddComponent<PlayerDataPoller>();
        _log.LogInfo("PlayerData poller started.");
        return _instance;
    }

    public void Track(IEnumerable<string> names)
    {
        foreach (var name in names) _names.Add(name);
    }

    private void Start() => InvokeRepeating(nameof(Poll), 2f, 0.5f);

    private void Poll()
    {
        if (!PlayerData.HasInstance) return;
        var pd = PlayerData.instance;

        if (!ReferenceEquals(pd, _lastPdRef)) //new save, drop stale baselines
        {
            _snapshot.Clear();
            _lastPdRef = pd;
        }
        if (!_resolved) Resolve(pd.GetType());

        foreach (var pair in _members)
        {
            object? raw = pair.Value is FieldInfo f ? f.GetValue(pd) : ((PropertyInfo)pair.Value).GetValue(pd);
            if (raw == null) continue;

            if (raw is bool b)
            {
                bool prev = _snapshot.TryGetValue(pair.Key, out var p) && p is bool pb && pb;
                if (b == prev) continue;
                _snapshot[pair.Key] = b;
                if (b) //only false -> true is a pickup
                {
                    _log.LogInfo($"POLL BOOL CHANGED: {pair.Key} = {b}");
                    ModHooks.RaiseSetBool(pair.Key, b);
                }
            }
            else if (raw is int i)
            {
                int prev = _snapshot.TryGetValue(pair.Key, out var p) && p is int pi ? pi : 0;
                if (i == prev) continue;
                _snapshot[pair.Key] = i;
                if (i > prev) //only an increase is a pickup
                {
                    _log.LogInfo($"POLL INT CHANGED: {pair.Key} = {i} (was {prev})");
                    ModHooks.RaiseSetInt(pair.Key, i);
                }
            }
        }
    }

    //resolve once, rows that aren't bool/int PlayerData members are dropped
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
        _log.LogInfo($"Polling {_members.Count} of {_names.Count} row names.");
    }
}
