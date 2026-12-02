using System.Globalization;

namespace iRailTracker.Converters
{
    /// <summary>Dims a control when its bound flag is false (e.g. options that depend on a switch).</summary>
    public class BoolToOpacityConverter : IValueConverter
    {
        public double TrueOpacity { get; set; } = 1.0;
        public double FalseOpacity { get; set; } = 0.4;

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is true ? TrueOpacity : FalseOpacity;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
