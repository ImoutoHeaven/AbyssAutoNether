#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// L6 catalog holding the Harmony patch types registered by L7 (<c>PatchManager</c> / <c>Plugin</c>),
/// allowing <see cref="NetherNativeCompatibilityPreflight"/> to validate the patch catalog without
/// an upward dependency from L6 into L7.
/// </summary>
internal static class NetherInteropTargetCatalog
{
    private static readonly object Gate = new();
    private static Type[] _patchTypes = Array.Empty<Type>();

    public static IReadOnlyList<Type> PatchTypes
    {
        get
        {
            lock (Gate)
                return _patchTypes;
        }
    }

    public static void RegisterPatchTypes(IEnumerable<Type> patchTypes)
    {
        if (patchTypes == null)
            throw new ArgumentNullException(nameof(patchTypes));
        lock (Gate)
            _patchTypes = patchTypes.ToArray();
    }
}
