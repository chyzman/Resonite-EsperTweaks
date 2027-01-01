using System.Collections.Generic;
using System.Runtime.CompilerServices;
using FrooxEngine;

namespace EsperTweaks.Core;

sealed class ByRefID<T> : IEqualityComparer<T> where T : class {
    public static readonly ByRefID<T> Instance = new();

    public bool Equals(T? a, T? b) => ReferenceEquals(a, b);

    public int GetHashCode(T o) => o is IWorldElement e ? e.ReferenceID.GetHashCode() : RuntimeHelpers.GetHashCode(o);
}
