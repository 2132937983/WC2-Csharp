using System.Runtime.CompilerServices;
using Myra.Graphics2D.UI;

namespace WC2.ScenarioEditor;

/// <summary>Editor XML creates a fixed widget tree. Share one ID index across its
/// controllers instead of recursively walking the tree for every field update.
/// The index expires with its root, including when F5 rebuilds the interface.</summary>
internal static class ScenarioWidgets
{
    private static readonly ConditionalWeakTable<Widget, Dictionary<string, Widget>> indices = new();
    internal static T Find<T>(Widget root, string id)
        where T : Widget => indices.GetValue(root, r => r.GetChildren(true, null)
            .Where(w => !string.IsNullOrEmpty(w.Id))
            .ToDictionary(w => w.Id)).GetValueOrDefault(id) as T;
}
