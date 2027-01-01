using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace ButtplugSong;

[HarmonyPatch]
internal static class ModHooks
{
    //Damage
    public static event Func<PlayerData, int, int>? OnTakeDamageHook;

    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.TakeHealth))]
    [HarmonyPrefix]
    private static void PlayerData_TakeHealth(PlayerData __instance, ref int amount, ref bool hasBlueHealth, ref bool allowFracturedMaskBreak)
    {
        if (OnTakeDamageHook != null)
        {
            amount = OnTakeDamageHook.Invoke(__instance, amount);
        }
    }

    //Heal
    public static event Action<HeroController>? OnBindInterruptedHook;

    [HarmonyPatch(typeof(HeroController), nameof(HeroController.BindInterrupted))]
    [HarmonyPostfix]
    private static void OnBindInterrupted(HeroController __instance)
    {
        OnBindInterruptedHook?.Invoke(__instance); //note - can check for shield: __instance.WillDoBellBindHit();
    }

    public static event Func<PlayerData, int, int>? OnAddHealthHook;

    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.AddHealth))]
    [HarmonyPrefix]
    private static void PlayerData_AddHealth(PlayerData __instance, ref int amount)
    {
        if (OnAddHealthHook != null)
        {
            amount = OnAddHealthHook.Invoke(__instance, amount);
        }
    }

    //Strike
    public static event Func<HealthManager, HitInstance, int>? OnDealDamageHook;

    [HarmonyPatch(typeof(HealthManager), nameof(HealthManager.TakeDamage))]
    [HarmonyPrefix]
    private static void OnDealDamage(HealthManager __instance, ref HitInstance hitInstance)
    {
        if (OnDealDamageHook != null)
        {
            hitInstance.DamageDealt = OnDealDamageHook.Invoke(__instance, hitInstance);
        }
    }

    //Death
    public static event Action<HeroController, bool, bool>? OnBeforeDeathHook;

    [HarmonyPatch(typeof(HeroController), nameof(HeroController.Die))]
    [HarmonyPrefix]
    private static void OnBeforePlayerDead(HeroController __instance, bool nonLethal, bool frostDeath)
    {
        OnBeforeDeathHook?.Invoke(__instance, nonLethal, frostDeath);
    }
    public static event Action<GameManager>? OnAfterDeathHook;

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.PlayerDead))] //hooking onto different method as this one triggers fully after
    [HarmonyPrefix]
    private static void OnAfterPlayerDead(GameManager __instance, float waitTime)
    {
        OnAfterDeathHook?.Invoke(__instance);
    }

    //GetCocoon
    public static event Action<HeroController>? OnGetCocoonHook;
    [HarmonyPatch(typeof(HeroController), nameof(HeroController.CocoonBroken), typeof(bool), typeof(bool))]
    [HarmonyPrefix]
    private static void OnGetCocoon(HeroController __instance, bool doAirPause, bool forceCanBind)
    {
        OnGetCocoonHook?.Invoke(__instance);
    }

    public static event Action<string, bool>? OnSetBoolHook;
    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.SetBool))]
    [HarmonyPostfix]
    private static void OnSetBool(string boolName, bool value)
    {
        OnSetBoolHook?.Invoke(boolName, value);
    }

    public static event Action<string, int>? OnSetIntHook;
    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.SetInt))]
    [HarmonyPostfix]
    private static void OnSetInt(string intName, int value)
    {
        OnSetIntHook?.Invoke(intName, value);
    }

    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.IntAdd))]
    [HarmonyPostfix]
    private static void OnIntAdd(PlayerData __instance, string intName)
    {
        OnSetIntHook?.Invoke(intName, __instance.GetInt(intName));
    }

    internal static void RaiseSetBool(string name, bool value) => OnSetBoolHook?.Invoke(name, value);
    internal static void RaiseSetInt(string name, int value) => OnSetIntHook?.Invoke(name, value);

    internal static event Action? OnPlayerDataLoadedHook;
    [HarmonyPatch(typeof(GameManager), "SetLoadedGameData", typeof(SaveGameData), typeof(int))]
    [HarmonyPostfix]
    private static void OnSetLoadedGameData()
    {
        OnPlayerDataLoadedHook?.Invoke();
    }
    [HarmonyPatch(typeof(GameManager), nameof(GameManager.StartNewGame), typeof(bool), typeof(bool))]
    [HarmonyPostfix]
    private static void OnStartNewGame()
    {
        OnPlayerDataLoadedHook?.Invoke();
    }

    //Controller rumble
    public static event Action<string?>? OnRumbleHook;

    [HarmonyPatch(typeof(VibrationManager), nameof(VibrationManager.PlayVibrationClipOneShot), typeof(VibrationData), typeof(VibrationTarget?), typeof(bool), typeof(string), typeof(bool))]
    [HarmonyPrefix]
    private static void OnPlayVibrationClipOneShot(ref VibrationData vibrationData, ref VibrationTarget? vibrationTarget, ref bool isLooping, ref string tag, ref bool isRealtime)
    {
        OnRumbleHook?.Invoke(tag);
    }

    //currency
    public static event Func<PlayerData, int, int>? OnAddRosariesHook;
    public static event Func<PlayerData, int, int>? OnTakeRosariesHook;
    public static event Func<PlayerData, int, int>? OnAddShardsHook;
    public static event Func<PlayerData, int, int>? OnTakeShardsHook;

    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.AddGeo))]
    [HarmonyPrefix]
    private static void OnAddRosaries(PlayerData __instance, ref int amount)
    {
        if (OnAddRosariesHook != null) amount = OnAddRosariesHook.Invoke(__instance, amount);
    }
    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.TakeGeo))]
    [HarmonyPrefix]
    private static void OnTakeRosaries(PlayerData __instance, ref int amount)
    {
        if (OnTakeRosariesHook != null) amount = OnTakeRosariesHook.Invoke(__instance, amount);
    }
    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.AddShards))]
    [HarmonyPrefix]
    private static void OnAddShards(PlayerData __instance, ref int amount)
    {
        if (OnAddShardsHook != null) amount = OnAddShardsHook.Invoke(__instance, amount);
    }
    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.TakeShards))]
    [HarmonyPrefix]
    private static void OnTakeShards(PlayerData __instance, ref int amount)
    {
        if (OnTakeShardsHook != null) amount = OnTakeShardsHook.Invoke(__instance, amount);
    }

    //Bump
    public static event Action<HeroController>? OnHardLandingHook;

    [HarmonyPatch(typeof(HeroController), nameof(HeroController.DoHardLandingEffectNoHit))] //for purposes that aren't this mod, you probably want DoHardLanding
    [HarmonyPrefix]
    private static void OnHardLanding(HeroController __instance)
    {
        OnHardLandingHook?.Invoke(__instance);
    }


    //other
    public static event Action<DeliveryQuestItem>? OnCourierBreakItemHook;

    [HarmonyPatch(typeof(DeliveryQuestItem), nameof(DeliveryQuestItem.BreakEffect))]
    [HarmonyPrefix]
    private static void CourierBreakItem(DeliveryQuestItem __instance, Vector2 heroPos)
    {
        OnCourierBreakItemHook?.Invoke(__instance);
    }
    //mods loaded
    public static event Action? OnFinishedLoadingModsHook;
    [HarmonyPatch(typeof(OnScreenDebugInfo), nameof(OnScreenDebugInfo.Awake))]
    [HarmonyPrefix]
    private static void OnFinishedLoadingMods()
    {
        OnFinishedLoadingModsHook?.Invoke();
    }
    //Upgrade completion
    public static event Action? OnMaxHealthUpHook;
    [HarmonyPatch(typeof(PlayerData), nameof(PlayerData.AddToMaxHealth))]
    [HarmonyPostfix]
    private static void OnMaxHealthUp()
    {
        OnMaxHealthUpHook?.Invoke();
    }

    public static event Action? OnMaxSilkUpHook;
    [HarmonyPatch(typeof(HeroController), nameof(HeroController.AddToMaxSilk))]
    [HarmonyPostfix]
    private static void OnMaxSilkUp()
    {
        OnMaxSilkUpHook?.Invoke();
    }

    public static event Action<ToolItem>? OnToolUnlockHook;
    [HarmonyPatch(typeof(ToolItem), nameof(ToolItem.Unlock))]
    [HarmonyPostfix]
    private static void OnToolUnlock(ToolItem __instance)
    {
        OnToolUnlockHook?.Invoke(__instance);
    }
    public static event Action<SavedItem>? OnItemPickupHook;

    [HarmonyPatch]
    private static class SavedItemGetPatch
    {
        [ThreadStatic]
        private static int _dispatchDepth;

        static IEnumerable<MethodBase> TargetMethods()
        {
            var methods = new List<MethodBase>();

            var baseGet = typeof(SavedItem).GetMethod(nameof(SavedItem.Get), new[] { typeof(int), typeof(bool) });
            if (baseGet != null && !baseGet.IsAbstract)
                methods.Add(baseGet);

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                catch { continue; }

                foreach (var type in types)
                {
                    if (!typeof(SavedItem).IsAssignableFrom(type) || type == typeof(SavedItem))
                        continue;

                    foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                    {
                        // collectables grant through Collect directly without calling Get
                        if ((method.Name == nameof(SavedItem.Get) || method.Name == "Collect") && !method.IsAbstract)
                            methods.Add(method);
                    }
                }
            }
            return methods;
        }

        [HarmonyPrefix]
        static void Prefix(SavedItem __instance)
        {
            _dispatchDepth++;
            if (_dispatchDepth == 1 && __instance != null)
                OnItemPickupHook?.Invoke(__instance);
        }

        [HarmonyFinalizer]
        static void Finalizer()
        {
            if (_dispatchDepth > 0) _dispatchDepth--;
        }
    }

    public static event Action<string, object>? OnPlayerDataSetVariableHook;

    [HarmonyPatch(typeof(TeamCherry.SharedUtils.VariableExtensions), nameof(TeamCherry.SharedUtils.VariableExtensions.SetVariable), typeof(TeamCherry.SharedUtils.IIncludeVariableExtensions), typeof(string), typeof(object), typeof(Type))]
    [HarmonyPostfix]
    private static void OnSetVariable(TeamCherry.SharedUtils.IIncludeVariableExtensions __0, string __1, object __2)
    {
        if (__0 is PlayerData) OnPlayerDataSetVariableHook?.Invoke(__1, __2);
    }
}
