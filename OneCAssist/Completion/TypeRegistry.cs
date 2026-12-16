using System;

namespace OneCAssist.Completion;

/// <summary>
/// Single lookup point for type definitions: types generated from configuration metadata
/// (СправочникСсылка.Номенклатура, СправочникиМенеджер, ОбщийМодуль.X...) first, then the built-in library.
/// </summary>
internal static class TypeRegistry
{
    /// <summary>Provider of metadata types; set by the worker thread when metadata is loaded.</summary>
    public static volatile Func<string, TypeDef?>? Dynamic;

    public static bool TryGet(string? name, out TypeDef def)
    {
        def = null!;
        if (string.IsNullOrEmpty(name)) return false;
        if (Dynamic?.Invoke(name) is { } d) { def = d; return true; }
        if (BslLibrary.Types.TryGetValue(name, out var b)) { def = b; return true; }
        return false;
    }

    public static bool Contains(string? name) => TryGet(name, out _);
}
