using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace TiaOpenness.Gui.Controls;

/// <summary>Places a focused element in the visual tree.</summary>
internal static class FocusTree
{
    /// <summary>
    /// Whether <paramref name="element"/> lies inside <paramref name="ancestor"/>. Focus can rest on a content element such
    /// as a <see cref="System.Windows.Documents.Hyperlink"/>, which is not a Visual and makes
    /// <see cref="Visual.IsAncestorOf"/> throw; such an element counts by the nearest Visual that hosts it.
    /// </summary>
    internal static bool Contains(Visual ancestor, DependencyObject? element)
    {
        while (element is not null and not Visual and not Visual3D)
            element = LogicalTreeHelper.GetParent(element) ?? (element is ContentElement content ? ContentOperations.GetParent(content) : null);
        return element != null && ancestor.IsAncestorOf(element);
    }
}
