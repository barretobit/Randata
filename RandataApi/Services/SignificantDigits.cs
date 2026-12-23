using System.Globalization;

namespace RandataApi.Services;

public static class SignificantDigits
{
    /// <summary>Unlike Math.Round, this keeps small prices: 0.00067123 with 3 digits is 0.000671.</summary>
    public static double Round(double value, int digits) =>
        double.Parse(value.ToString($"G{digits}", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
