namespace MoChiTodo;

internal static class UiTypography
{
    // WPF uses device-independent pixels (96 per inch); a typographic point is 1/72 inch.
    internal static double FromPoints(double points) => points * 96 / 72;
}
