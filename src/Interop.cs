using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace BackpackGunSlot
{
    internal static class Interop
    {
        // A C# cast on the Transform wrapper throws, only the IL2CPP cast works.
        internal static RectTransform Rt(this Component component) => component.transform.Cast<RectTransform>();

        internal static RectTransform AsRect(this Transform transform) => transform.Cast<RectTransform>();

        // Wrappers are not identity, the native pointer is.
        internal static bool Same(IIl2CppObjectBase a, IIl2CppObjectBase b) =>
            (a?.Pointer ?? System.IntPtr.Zero) == (b?.Pointer ?? System.IntPtr.Zero);

        internal static IEnumerable<T> Each<T>(this Il2CppSystem.Collections.Generic.IEnumerable<T> source)
        {
            var items = source.GetEnumerator();
            var move = items.Cast<Il2CppSystem.Collections.IEnumerator>();
            while (move.MoveNext()) yield return items.Current;
        }
    }
}
