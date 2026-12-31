namespace LAdvancedConnect.Core;

/// <summary>Saved by number: add new ones at the end.</summary>
public enum LightEffect
{
    Fixed, Breathing, Cycle, Rainbow, Off,
    ColorWave, Paint, Runway, Tide, BlowUp, Meteor, Snooker, Mixing, PingPong, Stack, Twinkle, River, Hourglass, Electric, RainbowWave,
    Heartbeat, Scan, Door, Disco, Warning, Collide, Ripple, MeteorRainbow, MeteorShower, Taichi,
}

/// <param name="Speed">0 (slow) to 100 (fast).</param>
/// <param name="Colors">0xRRGGBB. Each effect uses as many as <see cref="LightEffects.ColorCount"/> says.</param>
public sealed record LightLook(LightEffect Effect, IReadOnlyList<uint> Colors, int Speed = 50, int Brightness = 100, bool Reverse = false);

/// <summary>Effects drawn by this program. Every one is a loop: the end joins the start, so devices can also repeat it alone.</summary>
public static class LightEffects
{
    public static bool IsStill(LightEffect effect) => effect is LightEffect.Fixed or LightEffect.Off;

    /// <summary>Colours the user can choose, from 0 to 4.</summary>
    public static int ColorCount(LightEffect effect) => effect switch
    {
        LightEffect.Off or LightEffect.Cycle or LightEffect.Rainbow or LightEffect.Stack or LightEffect.Twinkle or LightEffect.RainbowWave or LightEffect.MeteorRainbow => 0,
        LightEffect.Fixed or LightEffect.Breathing or LightEffect.Heartbeat or LightEffect.Scan => 1,
        LightEffect.Runway or LightEffect.Mixing or LightEffect.River or LightEffect.Door or LightEffect.Warning or LightEffect.Collide or LightEffect.Taichi => 2,
        LightEffect.Snooker => 3,
        _ => 4,
    };

    /// <summary>Seconds one loop takes. Effects that go through several colours take longer.</summary>
    public static double Period(LightLook look) => (10 - Math.Clamp(look.Speed, 0, 100) / 100.0 * 9) * look.Effect switch
    {
        LightEffect.Paint or LightEffect.Tide or LightEffect.BlowUp or LightEffect.Meteor => 3,
        LightEffect.Stack or LightEffect.Hourglass or LightEffect.Disco or LightEffect.Electric or LightEffect.Snooker or LightEffect.Twinkle => 2,
        _ => 1,
    };

    public static uint[] Render(LightLook look, double seconds, int count) => Frame(look, seconds / Period(look) % 1, count);

    /// <param name="turn">Place in the loop, from 0 to just under 1.</param>
    public static uint[] Frame(LightLook look, double turn, int count)
    {
        var level = Math.Clamp(look.Brightness, 0, 100) / 100.0;
        var result = new uint[count];
        for (var i = 0; i < count; i++)
        {
            var (color, light) = Pixel(look, turn, (double)i / count, i, count);
            result[look.Reverse ? count - 1 - i : i] = Scale(color, level * Math.Clamp(light, 0, 1));
        }
        return result;
    }

    /// <param name="p">Place along the strip, from 0 to just under 1.</param>
    private static (uint Color, double Light) Pixel(LightLook look, double turn, double p, int index, int count)
    {
        uint C(int i) => look.Colors.Count == 0 ? 0xFFFFFF : look.Colors[i % Math.Min(look.Colors.Count, Math.Max(1, ColorCount(look.Effect)))];
        var fromMiddle = Math.Abs(p - 0.5) * 2;
        var (stage, part) = ((int)(turn * 4), turn * 4 % 1); // for effects that show the four colours in turn
        switch (look.Effect)
        {
            case LightEffect.Fixed: return (C(0), 1);
            case LightEffect.Breathing: return (C(0), Wave(turn));
            case LightEffect.Cycle: return (Hue(turn), 1);
            case LightEffect.Rainbow: return (Hue((turn + p) % 1), 1);
            case LightEffect.ColorWave:
            {
                var place = (p + turn) % 1 * 4;
                return (Blend(C((int)place), C((int)place + 1), place % 1), 1);
            }
            case LightEffect.Paint: return (C(p < part ? stage : stage + 3), 1);
            case LightEffect.Runway: return (Turn(p * 2 - turn) < 0.4 ? C(0) : C(1), 1);
            case LightEffect.Tide: return (C(stage), Soft((Triangle(part) * 1.1 - p) * count));
            case LightEffect.BlowUp:
            {
                var behind = part * 1.7 - fromMiddle;
                return (C(stage), behind < 0 ? 0 : 1 - behind * 1.45);
            }
            case LightEffect.Meteor: return (C(stage), Tail(part * 1.35 - p));
            case LightEffect.MeteorRainbow: return (Hue((turn + p) % 1), Tail(turn * 1.35 - p));
            case LightEffect.MeteorShower:
            {
                var best = (Color: 0u, Light: 0.0);
                for (var m = 0; m < 4; m++)
                {
                    var light = Tail(Turn(turn * 2 + m * 0.27) * 1.35 - p);
                    if (light > best.Light) best = (C(m), light);
                }
                return best;
            }
            case LightEffect.Snooker:
            {
                // The white ball meets the one in the middle, which goes to the edge and comes back.
                var travel = Triangle(turn);
                var (white, red) = (Math.Min(travel, 0.5) * 0.9 + 0.02, Math.Max(travel, 0.5) * 0.9 + 0.07);
                var (a, b) = (Dot(p - white, count), Dot(p - red, count));
                return a >= b && a > 0 ? (C(0), a) : b > 0 ? (travel > 0.5 ? C(1) : C(2), b) : (0, 0);
            }
            case LightEffect.Mixing:
            {
                if (turn < 0.5) return (p < 0.5 ? C(0) : C(1), Soft((fromMiddle - (1 - turn * 2)) * count / 2));
                return (Blend(p < 0.5 ? C(0) : C(1), Blend(C(0), C(1), 0.5), Math.Min(1, (turn - 0.5) * 4)), turn < 0.85 ? 1 : (1 - turn) / 0.15);
            }
            case LightEffect.PingPong:
            {
                var (ball, forward) = (Triangle(turn), turn < 0.5);
                return (C(forward ? 0 : 1), Math.Max(Dot(p - ball * 0.98, count), Tail((forward ? 1 : -1) * (ball * 0.98 - p), 0.15) * 0.6));
            }
            case LightEffect.Stack:
            {
                const int cells = 8;
                var time = turn * (cells + 1);
                var (done, cell) = ((int)time, (int)(p * cells));
                if (done == cells) return (Hue((double)cell / cells), 1 - time % 1);
                var moving = (int)(time % 1 * (cells - done));
                return (Hue((double)cell / cells), cell >= cells - done || cell == moving ? 1 : 0);
            }
            case LightEffect.Twinkle:
            {
                var star = index / 2;
                var light = Math.Pow(Wave(Turn(turn * (1 + (int)(Hash(star, 3) * 3)) + Hash(star, 1))), 4);
                return (Hue(Hash(star, 7)), Math.Round(light * 8) / 8); // few levels, so that it packs well
            }
            case LightEffect.River: return (Blend(C(0), C(1), Wave(Turn(p * 2 - turn))), 0.7 + 0.3 * Wave(Turn(p * 4 - turn * 2)));
            case LightEffect.Hourglass:
            {
                var (half, sand) = (turn < 0.5 ? 0 : 1, turn * 2 % 1);
                var place = half == 0 ? p : 1 - p;
                return place < 0.5 ? (C(half * 2), Soft((place * 2 - sand) * count / 2)) : (C(half * 2 + 1), Soft((place * 2 - 2 + sand) * count / 2));
            }
            case LightEffect.Electric:
            {
                var (step, cell) = ((int)(turn * 40), index / 3);
                return Hash(cell, step) > 0.75 ? (C(1 + (int)(Hash(step, cell + 99) * 3)), 1) : (C(0), 0.25);
            }
            case LightEffect.RainbowWave: return (Hue((p + turn) % 1), 0.15 + 0.85 * Wave(Turn(p * 2 + turn * 2)));
            case LightEffect.Heartbeat: return (C(0), Math.Max(Beat(turn, 0.15), Beat(turn, 0.4) * 0.8));
            case LightEffect.Scan: return (C(0), Math.Max(0, 1 - Math.Abs(p - Triangle(turn)) * 8));
            case LightEffect.Door: return (fromMiddle < Triangle(turn) * 1.05 ? C(0) : C(1), 1);
            case LightEffect.Disco: return (C((int)(Hash(index / 4, (int)(turn * 16)) * 4)), 1);
            case LightEffect.Warning:
            {
                var step = (int)(turn * 8);
                return (step < 4 ? C(0) : C(1), step % 2 == 0 && p < 0.5 == step < 4 ? 1 : 0);
            }
            case LightEffect.Collide:
            {
                var side = p < 0.5 ? C(0) : C(1);
                if (turn < 0.6) return (side, Tail(fromMiddle - (1 - turn / 0.6)));
                var burst = (turn - 0.6) / 0.4;
                return (Blend(side, 0xFFFFFF, 0.5), fromMiddle < burst * 1.2 ? 1 - burst : 0);
            }
            case LightEffect.Ripple: return (C((int)Math.Floor(Turn((fromMiddle - turn * 2) / 2) * 4)), Wave(Turn(fromMiddle * 2 - turn * 4)));
            case LightEffect.Taichi: return (Turn(p - turn) < 0.5 ? C(0) : C(1), 0.1 + 0.9 * (Turn(p - turn) % 0.5 * 2));
            default: return (0, 0);
        }
    }

    private static double Turn(double x) => (x % 1 + 1) % 1;
    private static double Wave(double turn) => (1 - Math.Cos(turn * 2 * Math.PI)) / 2;
    private static double Triangle(double turn) => 1 - Math.Abs(turn * 2 - 1);
    private static double Soft(double x) => Math.Clamp(x, 0, 1);
    private static double Tail(double behind, double length = 0.35) => behind < 0 || behind >= length ? 0 : Math.Pow(1 - behind / length, 2);
    private static double Dot(double distance, int count) => Math.Max(0, 1 - Math.Abs(distance) / Math.Max(0.06, 1.5 / count));
    private static double Beat(double turn, double at) => Math.Max(0, 1 - Math.Abs(turn - at) / 0.12);

    /// <summary>The same "random" number, from 0 to 1, for the same pair.</summary>
    private static double Hash(int a, int b)
    {
        var x = unchecked((uint)(a * 73856093) ^ (uint)(b * 19349663) ^ 0x9E3779B9u);
        x = unchecked((x ^ x >> 16) * 0x45D9F3Bu);
        x = unchecked((x ^ x >> 16) * 0x45D9F3Bu);
        return (x ^ x >> 16) / 4294967296.0;
    }

    public static uint Blend(uint a, uint b, double t)
    {
        uint Channel(int shift) => (uint)Math.Round((a >> shift & 255) * (1 - t) + (b >> shift & 255) * t) << shift;
        return Channel(16) | Channel(8) | Channel(0);
    }

    public static uint Scale(uint color, double level) =>
        (uint)((color >> 16 & 255) * level) << 16 | (uint)((color >> 8 & 255) * level) << 8 | (uint)((color & 255) * level);

    /// <summary>Full colour of the wheel at 0..1, starting in red.</summary>
    public static uint Hue(double turn)
    {
        static uint Channel(double t) { t = Turn(t); return (uint)Math.Round(255 * Math.Clamp(Math.Abs(t * 6 - 3) - 1, 0, 1)); }
        return Channel(turn) << 16 | Channel(turn - 1 / 3.0) << 8 | Channel(turn - 2 / 3.0);
    }
}
