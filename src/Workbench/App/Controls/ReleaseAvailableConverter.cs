using System;
using System.Globalization;
using System.Windows.Data;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;

namespace TiaOpenness.Gui.Controls;

/// <summary>Whether a release (first value) can be chosen with the installations of this computer (second value).</summary>
public sealed class ReleaseAvailableConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values is not [TiaVersionDescriptor release, InstalledReleases installed] || installed.CanSelect(release.Key);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
