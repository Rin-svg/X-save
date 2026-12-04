using System.Globalization;
using System.Windows.Data;

namespace HyperFetch.UI;

public sealed class ByteRateConverter : IValueConverter
{
    private static readonly string[] Units = ["o/s", "Ko/s", "Mo/s", "Go/s", "To/s"];

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not IConvertible convertible)
        {
            return Binding.DoNothing;
        }

        var rate = Math.Max(0, convertible.ToDouble(CultureInfo.InvariantCulture));
        var unit = 0;
        while (rate >= 1024 && unit < Units.Length - 1)
        {
            rate /= 1024;
            unit++;
        }

        return $"{rate.ToString(unit == 0 ? "N0" : "N1", culture)} {Units[unit]}";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
