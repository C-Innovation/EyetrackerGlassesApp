using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Data.Converters;

namespace EyetrackerGlasses.ValueConverters;

public sealed class RegistrationWorkspaceWidthConverter : IMultiValueConverter
{
    private const double MinimumWideWorkspaceWidth = 984;
    private const double SceneWidthFraction = 0.64;
    private const double ColumnSpacing = 12;
    private const double SceneReferenceWidth = 640;

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is not [true, double availableHeight, double sceneHeight] || availableHeight <= 0 || sceneHeight <= 0)
            return double.PositiveInfinity;

        double sceneWidth = availableHeight * SceneReferenceWidth / sceneHeight;
        return Math.Max(MinimumWideWorkspaceWidth, sceneWidth / SceneWidthFraction + ColumnSpacing);
    }
}
