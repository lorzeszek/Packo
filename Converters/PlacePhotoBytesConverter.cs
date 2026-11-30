using System.Globalization;

namespace Packo.Converters;

public sealed class PlacePhotoBytesConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is byte[] { Length: > 0 } bytes
            ? ImageSource.FromStream(() => new MemoryStream(bytes, writable: false)) : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
