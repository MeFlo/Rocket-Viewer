namespace RocketViewer;

internal static class GoalFrontProjection
{
    internal static (double X, double Y)? Position(double x, double y, double z)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) ||
            Math.Abs(y) < 4800 || Math.Abs(x) > 1020 || z is < 0 or > 760) return null;

        // Standard-Soccar, Blick vom Spielfeld in das jeweilige Tor.
        const double halfWidth = 892.755;
        const double goalHeight = 642.775;
        return (130 + -Math.Sign(y) * x / halfWidth * 100, 110 - z / goalHeight * 72);
    }
}
