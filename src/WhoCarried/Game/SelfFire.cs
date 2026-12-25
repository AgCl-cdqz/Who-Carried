using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using WhoCarried.Core;

namespace WhoCarried.Game;

internal static class SelfFire
{
    private static Dictionary<Creature, List<DirectCallerEntry>> Direct => Fight.Now.DirectCallers;

    public static AbstractModel? Take(Creature target)
    {
        if (!Direct.TryGetValue(target, out List<DirectCallerEntry>? stack)) return null;
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            if (stack[i].Consumed) continue;
            stack[i].Consumed = true;
            return stack[i].Source;
        }
        return null;
    }

    public static List<(Creature Target, DirectCallerEntry Entry)> OnDamageCommand(IEnumerable<Creature> targets, bool hasCard)
    {
        AbstractModel? source = hasCard ? null : Caller();
        if (source is MonsterModel or CardModel) source = null;
        var added = new List<(Creature, DirectCallerEntry)>();
        foreach (Creature target in targets)
        {
            if (target == null) continue;
            if (!Direct.TryGetValue(target, out List<DirectCallerEntry>? stack)) Direct[target] = stack = new();
            var entry = new DirectCallerEntry(source);
            stack.Add(entry);
            added.Add((target, entry));
        }
        return added;
    }

    public static void FinishDamageCommand(List<(Creature Target, DirectCallerEntry Entry)>? entries, Task? result)
    {
        if (entries == null || entries.Count == 0) return;
        Dictionary<Creature, List<DirectCallerEntry>> ledger = Direct;
        void Clear()
        {
            foreach ((Creature target, DirectCallerEntry entry) in entries)
            {
                if (!ledger.TryGetValue(target, out List<DirectCallerEntry>? stack)) continue;
                stack.Remove(entry);
                if (stack.Count == 0) ledger.Remove(target);
            }
        }
        if (result == null || result.IsCompleted) Clear();
        else _ = result.ContinueWith(_ => Clear(), TaskContinuationOptions.ExecuteSynchronously);
    }

    internal static AbstractModel? Caller(Type? skip = null)
    {
        foreach (StackFrame frame in new StackTrace(2, false).GetFrames())
        {
            Type? type = frame.GetMethod()?.DeclaringType;
            while (type != null && type.IsDefined(typeof(CompilerGeneratedAttribute), false)) type = type.DeclaringType;
            if (type == null || type.IsAbstract || type == skip || !typeof(AbstractModel).IsAssignableFrom(type)) continue;
            if (Models.Of(type) is AbstractModel model) return model;
        }
        return null;
    }
}

internal static class Models
{
    private static Dictionary<Type, AbstractModel>? _byType;
    private static Dictionary<string, AbstractModel>? _byEntry;

    public static AbstractModel? Of(Type type)
    {
        if (_byType == null || !_byType.ContainsKey(type)) Build();
        return _byType!.GetValueOrDefault(type);
    }

    public static AbstractModel? OfEntry(string entry)
    {
        if (_byEntry == null || !_byEntry.ContainsKey(entry)) Build();
        return _byEntry!.GetValueOrDefault(entry);
    }

    public static IReadOnlyCollection<Type> Types()
    {
        Build();
        return _byType!.Keys;
    }

    public static Texture2D? Icon(string entry)
    {
        try { return OfEntry(entry) is AbstractModel model ? model.GetType().GetProperty("Icon")?.GetValue(model) as Texture2D : null; }
        catch (Exception) { return null; }
    }

    public static string KindWord(AbstractModel model)
    {
        try
        {
            string name = ModelDb.GetCategoryType(model.GetType()).Name;
            return name.EndsWith("Model", StringComparison.Ordinal) ? name[..^5] : name;
        }
        catch (Exception) { return ""; }
    }

    private static void Build()
    {
        _byType = new Dictionary<Type, AbstractModel>();
        _byEntry = new Dictionary<string, AbstractModel>();
        try
        {
            if (typeof(ModelDb).GetField("_contentById", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is not System.Collections.IDictionary all) return;
            foreach (object? value in all.Values)
            {
                if (value is not AbstractModel model) continue;
                _byType.TryAdd(model.GetType(), model);
                _byEntry.TryAdd(model.Id.Entry, model);
            }
        }
        catch (Exception e)
        {
            Tracker.LogError("model list", e);
        }
    }
}

[HarmonyPatch]
internal static class DamageCommandPatch
{
    private static IEnumerable<MethodBase> TargetMethods() =>
        typeof(CreatureCmd).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == nameof(CreatureCmd.Damage));

    private static void Prefix(MethodBase __originalMethod, object?[] __args, out List<(Creature Target, DirectCallerEntry Entry)>? __state)
    {
        __state = null;
        try
        {
            ParameterInfo[] parameters = __originalMethod.GetParameters();
            var targets = new List<Creature>();
            bool hasCard = false;
            for (int i = 0; i < parameters.Length && i < __args.Length; i++)
            {
                switch (parameters[i].Name)
                {
                    case "target":
                        if (__args[i] is Creature one) targets.Add(one);
                        break;
                    case "targets":
                        if (__args[i] is IEnumerable<Creature> many) targets.AddRange(many);
                        break;
                    case "targetData":
                        if (__args[i] is IEnumerable<DamageTargetData> data) targets.AddRange(data.Select(d => d.target));
                        break;
                    case "cardSource":
                        hasCard = __args[i] != null;
                        break;
                }
            }
            if (targets.Count > 0) __state = SelfFire.OnDamageCommand(targets, hasCard);
        }
        catch (Exception e)
        {
            Tracker.LogError("damage command", e);
        }
    }

    private static void Finalizer(List<(Creature Target, DirectCallerEntry Entry)>? __state, Task? __result)
    {
        if (__state == null) return;
        try { SelfFire.FinishDamageCommand(__state, __result); }
        catch (Exception e) { Tracker.LogError("damage command end", e); }
    }
}
