namespace AutoPolarAlign.NinaPlugin;

internal static class Dms
{
    /// <summary>
    /// Converts an angle in arcminutes to D° M' S.s" format.
    /// Degrees are omitted when zero (all PA errors are sub-degree).
    /// </summary>
    internal static string Format(double arcmin)
    {
        double totalSec = Math.Abs(arcmin) * 60.0;
        int    deg = (int)(totalSec / 3600.0);
        int    min = (int)(totalSec % 3600.0 / 60.0);
        double sec = totalSec % 60.0;
        return deg > 0
            ? $"{deg}° {min}' {sec:F1}\""
            : $"{min}' {sec:F1}\"";
    }
}
