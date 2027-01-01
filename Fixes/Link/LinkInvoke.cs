using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;
using ResoniteLink;

namespace EsperTweaks.Fixes.Link;

// ResoniteLink op pls nerf
static class LinkInvoke {
    static readonly Func<ResoniteLinkService, Message, BatchResponse?, bool> CanWrite =
        AccessTools.MethodDelegate<Func<ResoniteLinkService, Message, BatchResponse?, bool>>(
            AccessTools.Method(typeof(ResoniteLinkService), "CheckWritePermission").MakeGenericMethod(typeof(MethodResult)));

    static readonly Action<ResoniteLinkService, Message, Response, BatchResponse?> Send =
        AccessTools.MethodDelegate<Action<ResoniteLinkService, Message, Response, BatchResponse?>>(
            AccessTools.Method(typeof(ResoniteLinkService), "SendResponse", new[] { typeof(Message), typeof(Response), typeof(BatchResponse) }));

    internal static void Answer(ResoniteLinkService service, Message message, Response response, BatchResponse? batch) => Send(service, message, response, batch);

    [HarmonyPatch(typeof(ResoniteLinkService), "CallMethod", typeof(CallSyncMethod), typeof(BatchResponse))]
    static class OnObjects {
        static bool Prefix(ResoniteLinkService __instance, CallSyncMethod callMethod, BatchResponse? batch) {
            Run(__instance, callMethod, batch, () => {
                var target = LinkIds.Resolve(__instance, callMethod.TargetID ?? "")
                    ?? throw new CallFailed($"Target {callMethod.TargetID} doesn't exist");
                return (target.GetType(), target);
            });
            return false;
        }
    }

    [HarmonyPatch(typeof(ResoniteLinkService), "CallStaticMethod")]
    static class OnTypes {
        static bool Prefix(ResoniteLinkService __instance, CallStaticSyncMethod callMethod, BatchResponse? batch) {
            Run(__instance, callMethod, batch, () =>
                (FindType(__instance.World, callMethod.TargetType) ?? throw new CallFailed($"No type called {callMethod.TargetType}"), null));
            return false;
        }
    }

    sealed class CallFailed : Exception {
        public CallFailed(string message) : base(message) { }
    }

    static void Run(ResoniteLinkService service, CallSyncMethodBase call, BatchResponse? batch, Func<(Type type, object? target)> resolve) {
        if (!CanWrite(service, call, batch)) return;
        try {
            var (type, target) = resolve();
            var world = (target as IWorldElement)?.World;
            if (world != null && world != service.World && !world.IsDisposed) {
                world.RunSynchronously(() => Finish(service, call, null, world, type, target));
                return;
            }
            Finish(service, call, batch, service.World, type, target);
        } catch (Exception e) {
            Fail(service, call, batch, e);
        }
    }

    static void Finish(ResoniteLinkService service, CallSyncMethodBase call, BatchResponse? batch, World world, Type type, object? target) {
        try {
            var (invoke, returnType) = Bind(service, world, type, target, call.MethodName ?? "", call.Arguments ?? new Dictionary<string, Data>());
            var result = invoke();
            if (result is Task or ValueTask || (result != null && IsValueTaskOf(result.GetType()))) {
                var task = result is Task t ? t : (Task)result.GetType().GetMethod("AsTask")!.Invoke(result, null)!;
                world.Coroutines.StartTask(async () => {
                    try {
                        await task;
                        var value = task.GetType().IsGenericType ? task.GetType().GetProperty("Result")!.GetValue(task) : null;
                        var valueType = task.GetType().IsGenericType ? task.GetType().GetGenericArguments()[0] : typeof(void);
                        Answer(service, call, Result(service, value, valueType), null);
                    } catch (Exception e) { Fail(service, call, null, e); }
                });
                return;
            }
            Answer(service, call, Result(service, result, returnType), batch);
        } catch (Exception e) {
            Fail(service, call, batch, e);
        }
    }

    static bool IsValueTaskOf(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ValueTask<>);

    static void Fail(ResoniteLinkService service, Message call, BatchResponse? batch, Exception e) {
        var inner = e is TargetInvocationException { InnerException: { } thrown } ? thrown : e;
        var text = inner is CallFailed ? inner.Message : $"Method threw an exception:\n{inner}";
        Answer(service, call, new MethodResult { Success = false, ErrorInfo = text }, batch);
    }

    static (Func<object?>, Type) Bind(ResoniteLinkService service, World world, Type type, object? target, string name, Dictionary<string, Data> args) {
        var (plainName, typeArgs) = SplitGeneric(world, name);
        var isStatic = target == null;
        var flags = AccessTools.allDeclared & ~(isStatic ? BindingFlags.Instance : BindingFlags.Static);

        (Func<object?>, Type)? best = null;
        var bestDefaults = int.MaxValue;
        for (var t = type; t != null; t = t.BaseType)
            foreach (var declared in t.GetMethods(flags)) {
                if (declared.Name != plainName) continue;
                var method = declared;
                if (typeArgs.Length > 0) {
                    if (!method.IsGenericMethodDefinition || method.GetGenericArguments().Length != typeArgs.Length) continue;
                    try { method = method.MakeGenericMethod(typeArgs); } catch (ArgumentException) { continue; }
                } else if (method.IsGenericMethodDefinition) continue;
                if (!TryArguments(service, world, method.GetParameters(), args, out var values, out var defaults) || defaults >= bestDefaults) continue;
                var chosen = method;
                best = (() => chosen.Invoke(target, values), chosen.ReturnType);
                bestDefaults = defaults;
            }
        if (best is { } found) return found;

        if (typeArgs.Length == 0 && plainName.Length > 4 && (plainName.StartsWith("get_", StringComparison.Ordinal) || plainName.StartsWith("set_", StringComparison.Ordinal))) {
            var field = FindField(type, plainName.Substring(4), isStatic);
            if (field != null) {
                if (plainName[0] == 'g' && args.Count == 0) return (() => field.GetValue(target), field.FieldType);
                if (plainName[0] == 's' && args.Count == 1 && args.TryGetValue("value", out var data) && TryConvert(service, world, data, field.FieldType, out var value))
                    return (() => { field.SetValue(target, value); return null; }, typeof(void));
            }
        }
        throw new CallFailed($"{type.GetNiceName()} has no {(isStatic ? "static " : "")}method, property or field {name} that takes ({string.Join(", ", args.Keys)})");
    }

    static FieldInfo? FindField(Type type, string name, bool isStatic) {
        for (var t = type; t != null; t = t.BaseType) {
            var field = t.GetField(name, AccessTools.allDeclared);
            if (field != null && field.IsStatic == isStatic) return field;
        }
        return null;
    }

    static (string, Type[]) SplitGeneric(World world, string name) {
        var open = name.IndexOf('<');
        if (open < 0 || !name.EndsWith(">", StringComparison.Ordinal)) return (name, Type.EmptyTypes);
        var inner = name.Substring(open + 1, name.Length - open - 2);
        var types = SplitTopLevel(inner).Select(s => FindType(world, s.Trim()) ?? throw new CallFailed($"No type called {s.Trim()}")).ToArray();
        return (name.Substring(0, open), types);
    }

    static IEnumerable<string> SplitTopLevel(string s) {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < s.Length; i++) {
            if (s[i] == '<') depth++;
            else if (s[i] == '>') depth--;
            else if (s[i] == ',' && depth == 0) {
                yield return s.Substring(start, i - start);
                start = i + 1;
            }
        }
        yield return s.Substring(start);
    }

    static Type? FindType(World world, string? name) {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try { if (world.Types.DecodeType(name) is { } known) return known; } catch { /* bowomp */ }
        if (name.StartsWith("[", StringComparison.Ordinal) && name.IndexOf(']') is var end and > 0) name = name.Substring(end + 1);
        return AccessTools.TypeByName(name);
    }

    static bool TryArguments(ResoniteLinkService service, World world, ParameterInfo[] parameters, Dictionary<string, Data> args, out object?[] values, out int defaults) {
        values = new object?[parameters.Length];
        defaults = 0;
        var used = 0;
        for (var i = 0; i < parameters.Length; i++) {
            var p = parameters[i];
            if (p.Name != null && args.TryGetValue(p.Name, out var data)) {
                if (!TryConvert(service, world, data, p.ParameterType, out values[i])) return false;
                used++;
            } else if (p.HasDefaultValue) { values[i] = p.DefaultValue; defaults++; } else if (CanLeaveOut(p.ParameterType)) { values[i] = p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null; defaults++; } else return false;
        }
        return used == args.Count;
    }

    static bool CanLeaveOut(Type t) => t.Name.EndsWith("EventData", StringComparison.Ordinal) || t == typeof(IButton) || t == typeof(FrooxEngine.UIX.Button);

    static bool TryConvert(ResoniteLinkService service, World world, Data data, Type type, out object? value) {
        value = null;
        var nullable = !type.IsValueType || Nullable.GetUnderlyingType(type) != null;
        switch (data) {
            case Data_Reference reference:
                if (string.IsNullOrEmpty(reference.TargetID)) return nullable;
                value = LinkIds.Resolve(service, reference.TargetID);
                return value != null && type.IsInstanceOfType(value);
            case DataValue plain:
                var raw = plain.BoxedValue?.LinkToEngine();
                if (raw == null) return nullable;
                if (type.IsInstanceOfType(raw)) { value = raw; return true; }
                var target = Nullable.GetUnderlyingType(type) ?? type;
                try {
                    if (raw is string s) {
                        if (target.IsEnum) { value = Enum.Parse(target, s, ignoreCase: true); return true; }
                        if (target == typeof(Type)) { value = FindType(world, s); return value != null; }
                        if (target == typeof(Uri)) { value = new Uri(s, UriKind.RelativeOrAbsolute); return true; }
                        if (target == typeof(RefID)) { value = RefID.Parse(s); return true; }
                        return false;
                    }
                    if (target.IsEnum && raw is IConvertible) { value = Enum.ToObject(target, raw); return true; }
                    if (raw is IConvertible && target.IsPrimitive || target == typeof(decimal)) { value = Convert.ChangeType(raw, target, CultureInfo.InvariantCulture); return true; }
                } catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException or ArgumentException) { }
                return false;
            default:
                return false;
        }
    }

    static MethodResult Result(ResoniteLinkService service, object? value, Type declared) {
        var result = new MethodResult { Success = true };
        if (declared == typeof(void)) return result;
        result.Result = ToData(service, value, declared);
        return result;
    }

    static Data ToData(ResoniteLinkService service, object? value, Type declared) {
        switch (value) {
            case null:
                return Plain(declared, null) ?? new Data_Reference();
            case IWorldElement element:
                return new Data_Reference { TargetID = service.References.GetID(element) };
            case Enum e:
                return new Data_string { Value = e.ToString() };
            case Type t:
                string name;
                try { name = service.World.Types.EncodeType(t); } catch { name = t.FullName ?? t.Name; }
                return new Data_string { Value = name };
        }
        return Plain(value.GetType(), value) ?? new Data_Reference { TargetID = LinkIds.Handle(service, value) };
    }

    static Data? Plain(Type type, object? value) {
        if (typeof(IWorldElement).IsAssignableFrom(type)) return null;
        try {
            var data = ResoniteLinkTypeMapper.InstantiateData(type);
            data.BoxedValue = value?.EngineToLink();
            return data;
        } catch (NotSupportedException) { return null; }
    }
}
