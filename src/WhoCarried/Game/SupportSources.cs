using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using WhoCarried.Core;

namespace WhoCarried.Game;

internal static class SupportSources
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly Type[] HookBases = { typeof(AbstractModel), typeof(OrbModel) };

    private static readonly HashSet<string> WatchedHooks = new(StringComparer.Ordinal)
    {
        "AfterBlockGained",
        "AfterArrowShot",
        "AfterCardPlayed",
        "AfterCardDiscarded",
        "AfterCardExhausted",
        "AfterOrbEvoked",
        "AfterOrbChanneled",
        "AfterDamageReceived",
        "AfterDamageGiven",
        "Evoke",
        "Passive",
    };

    private static readonly EffectScopes Scopes = new();
    private static bool _installed;

    public static AbstractModel? Running => Scopes.Effect as AbstractModel;

    public static void NewFight() => Scopes.NewFight();

    public static void InstallOnce()
    {
        if (_installed) return;
        _installed = true;
        var methods = new HashSet<MethodInfo>();
        foreach (Type type in Models.Types())
        {
            if (type.IsAbstract || !typeof(AbstractModel).IsAssignableFrom(type) || typeof(CardModel).IsAssignableFrom(type)) continue;
            try
            {
                foreach (MethodInfo method in type.GetMethods(Instance))
                {
                    if (method.IsAbstract || !method.IsVirtual || method.ContainsGenericParameters) continue;
                    if (!typeof(Task).IsAssignableFrom(method.ReturnType) || HookBases.Contains(method.DeclaringType)) continue;
                    if (!WatchedHooks.Contains(method.Name) || !HookBases.Contains(method.GetBaseDefinition().DeclaringType)) continue;
                    MethodInfo declared = method.DeclaringType!.GetMethods(Instance | BindingFlags.DeclaredOnly)
                        .Single(m => m.MetadataToken == method.MetadataToken);
                    if (HookPatching.CanWatch(declared)) methods.Add(declared);
                }
            }
            catch (Exception) { }
        }
        var harmony = new Harmony("whocarried.support-sources");
        var enter = new HarmonyMethod(typeof(SupportSources).GetMethod(nameof(Enter), BindingFlags.NonPublic | BindingFlags.Static));
        var leave = new HarmonyMethod(typeof(SupportSources).GetMethod(nameof(Leave), BindingFlags.NonPublic | BindingFlags.Static));
        int watched = 0;
        foreach (MethodInfo method in methods)
        {
            try
            {
                harmony.Patch(method, prefix: enter, finalizer: leave);
                watched++;
            }
            catch (Exception) { }
        }
        Tracker.Note($"support sources: watching {watched}/{methods.Count} reactive hooks");
    }

    private static void Enter(AbstractModel __instance, out EffectScopes.Frame? __state) =>
        __state = Scopes.EnterEffect(__instance);

    private static void Leave(EffectScopes.Frame? __state, object? __result) => Scopes.LeaveEffect(__state, __result as Task);
}
