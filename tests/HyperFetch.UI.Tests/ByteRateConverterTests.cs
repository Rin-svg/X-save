using System.Globalization;
using HyperFetch.UI;

namespace HyperFetch.UI.Tests;

public sealed class ByteRateConverterTests
{
    [Theory]
    [InlineData(0L, "0 o/s")]
    [InlineData(565556L, "552.3 Ko/s")]
    [InlineData(104857600L, "100.0 Mo/s")]
    public void Convert_FormatsRatesUsingReadableUnits(long bytesPerSecond, string expected)
    {
        var converter = new ByteRateConverter();

        var result = converter.Convert(
            bytesPerSecond,
            typeof(string),
            parameter: null!,
            CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
    }
}
