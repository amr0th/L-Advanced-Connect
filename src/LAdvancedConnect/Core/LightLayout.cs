namespace LAdvancedConnect.Core;

public enum LightShape { Fan, SquareFan, Pump, Screen, Strip }

/// <summary>Where each light of a device is, for the preview. The places come from lian-li-linux (MIT, see THIRD-PARTY.txt).</summary>
/// <param name="Parts">The shapes, from left to right, and the width of each for a height of 1.</param>
/// <param name="Lights">One for each LED, in the order of the device: its part, and its place there, from 0 to 1.</param>
public sealed record LightLayout(IReadOnlyList<(LightShape Shape, double Aspect)> Parts, IReadOnlyList<(int Part, double X, double Y)> Lights)
{
    public static LightLayout Create(LightDevice device)
    {
        var parts = new List<(LightShape, double)>();
        var lights = new List<(int, double, double)>();
        void Add(double x, double y) => lights.Add((parts.Count - 1, x, y));
        void Ring(int count, double radius)
        {
            for (var i = 0; i < count; i++) Add(0.5 + radius * Math.Sin(Math.Tau * i / count), 0.5 - radius * Math.Cos(Math.Tau * i / count));
        }
        // Half a circle, given by how far across each light is, from 0 to 7.
        void Half(IEnumerable<int> across, double radius, Func<int, bool> isUpper)
        {
            var i = 0;
            foreach (var place in across)
            {
                var x = 2.0 * place / 7 - 1;
                Add(0.5 + radius * x, 0.5 + (isUpper(i++) ? -1 : 1) * radius * Math.Sqrt(Math.Max(0, 1 - x * x)));
            }
        }
        void Bar(IEnumerable<int> across, int last, double y) { foreach (var place in across) Add(0.1 + 0.8 * place / last, y); }
        void Strip(int perRow)
        {
            var rows = (device.LedCount + perRow - 1) / perRow;
            parts.Add((LightShape.Strip, Math.Max(1, perRow / (rows * 1.6))));
            for (var i = 0; i < device.LedCount; i++) Add((i % perRow + 0.5) / perRow, (i / perRow + 0.5) / rows);
        }

        void Fan(int count)
        {
            int[] side = [0, 1, 3, 5, 6, 8, 10, 11], inner = [3, 5, 7, 6, 4, 2, 0, 1], wide = [0, 1, 2, 2, 3, 4, 5, 6, 6, 7];
            parts.Add((count is 24 or 9 ? LightShape.Fan : LightShape.SquareFan, 1));
            switch (count)
            {
                case 24: // CL
                    Ring(8, 0.18);
                    Half([7, 6, 5, 4, 3, 2, 1, 0, 7, 6, 5, 4, 3, 2, 1, 0], 0.43, i => i < 8);
                    break;
                case 9: Ring(9, 0.42); break; // P28
                case 40: // SL
                    Bar(Enumerable.Range(0, 12), 11, 0.14); Bar(side, 11, 0.05); Bar(Enumerable.Range(0, 12), 11, 0.86); Bar(side, 11, 0.95);
                    break;
                case 52: // SL V4
                    foreach (var y in new[] { 0.14, 0.05, 0.86, 0.95 }) Bar(Enumerable.Range(0, 13), 12, y);
                    break;
                case 44: // SL-INF
                    Half(inner, 0.17, i => i is < 3 or > 5);
                    Bar(wide, 7, 0.16); Bar(Enumerable.Range(0, 8), 7, 0.06); Bar(wide, 7, 0.84); Bar(Enumerable.Range(0, 8), 7, 0.94);
                    break;
                case 26: // TL: each bar climbs a corner, runs straight, and goes down the other corner
                    foreach (var isLow in new[] { false, true })
                        for (var i = 0; i <= 12; i++)
                        {
                            var x = i <= 3 ? 0.07 + 0.2 * i / 3 : i <= 9 ? 0.27 + 0.46 * (i - 3) / 6 : 0.73 + 0.2 * (i - 9) / 3;
                            var y = i <= 3 ? 0.27 - 0.2 * i / 3 : i <= 9 ? 0.07 : 0.07 + 0.2 * (i - 9) / 3;
                            Add(x, isLow ? 1 - y : y);
                        }
                    break;
                default: Ring(count, 0.42); break;
            }
        }

        var isBlock = device.Mac is not null && device.Kind == LightKind.Cooler && device.LedCount >= 24;
        if (isBlock) { parts.Add((LightShape.Pump, 1)); Ring(24, 0.42); }
        var left = device.LedCount - lights.Count;
        if (device.FanCount > 0 && left > 0 && left % device.FanCount == 0) for (var f = 0; f < device.FanCount; f++) Fan(left / device.FanCount);
        else if (device.Kind == LightKind.Screen && device.LedCount == 60)
        {
            parts.Add((LightShape.Screen, 4));
            var i = 0;
            foreach (var place in Enumerable.Range(13, 18).Concat(Enumerable.Range(0, 30).Reverse()).Concat(Enumerable.Range(1, 12)))
            {
                var along = place / 30.0 * 5; // from the middle of the left side to the middle of the right side
                var (x, fromEdge) = along < 0.5 ? (0.0, 0.5 - along) : along <= 4.5 ? ((along - 0.5) / 4, 0.0) : (1.0, along - 4.5);
                Add(x, i++ is >= 18 and < 48 ? 1 - fromEdge : fromEdge);
            }
        }
        else if (left > 0) Strip(device.Mac is null ? Math.Min(device.LedCount, 30) : device.LedCount switch { 116 or 174 => 29, 88 or 132 => 22, _ => Math.Max(1, device.LedCount / 2) });
        return new(parts, lights);
    }
}
