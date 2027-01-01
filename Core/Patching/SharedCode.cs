using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace EsperTweaks.Core.Patching;
static class SharedCode {
    static readonly Type? Canon = typeof(object).Assembly.GetType("System.__Canon");

    public static MethodInfo Method(Type openGeneric, string name) {
        var type = CanonType(openGeneric) ?? throw new InvalidOperationException($"no shared version of {openGeneric.Name}");
        return AccessTools.Method(type, name) ?? throw new MissingMethodException(type.Name, name);
    }

    static Type? CanonType(Type open) {
        if (Canon == null) return null;
        try { return open.MakeGenericType(Canon); } catch (ArgumentException) { }
        foreach (var m in typeof(RuntimeTypeHandle).GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == "Instantiate")) {
            var ps = m.GetParameters();
            object? arg = ps.Length == 1 && ps[0].ParameterType == typeof(Type[]) ? new[] { Canon }
                : ps.Length == 1 && ps[0].ParameterType.IsInstanceOfType(Canon) ? Canon
                : null;
            if (arg == null) continue;
            try {
                var result = m.Invoke(open.TypeHandle, new[] { arg });
                if (result is Type t) return t;
                if (result is RuntimeTypeHandle h) return Type.GetTypeFromHandle(h);
            } catch (TargetInvocationException) { }
        }
        return null;
    }
}
