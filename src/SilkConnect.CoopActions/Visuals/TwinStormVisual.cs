// Procedural visuals for Twin Storm (双生风暴) & Storm Corridor (风暴走廊) + Final Wave burst.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/TwinStormView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed partial class SilkComboVisual
{
    private sealed class TwinStormPart
    {
        private const int Steps = 96;
        private const float Tau = PI * 2f;
        private static readonly Color Moon = new(0.95f, 0.97f, 0.992f);
        private static readonly Color Smoke = new(0.071f, 0.086f, 0.118f);
        private static readonly Color Ink = new(0.017f, 0.021f, 0.035f);
        private static readonly (float Width, float Alpha)[] SilkProfile =
            { (6.5f, 0f), (3.2f, 0.057f), (1.61f, 0.22f), (0.94f, 0.57f), (0.74f, 1f) };
        private static readonly (float Width, float Alpha)[] InkProfile = { (1.14f, 0f), (0.8f, 1f) };

        private readonly SilkComboVisual mesh;
        private readonly Vector2[] path = new Vector2[Steps + 1];
        private readonly float[] depth = new float[Steps + 1];
        private readonly float[] weight = new float[Steps + 1];
        private readonly Vector2[] spine = new Vector2[Steps + 1];
        private readonly float[] weights = new float[Steps + 1];
        private readonly float[] light = new float[Steps + 1];

        private Vector2 centre, dir, perp;
        private float angle, spanHalf, radius, age, fold, pulse, extension, opacity, strike;

        internal TwinStormPart(SilkComboVisual mesh) => this.mesh = mesh;

        internal void Draw(ComboShowData show, float effAge, StormMotionTracker? motion, float foldValue, float fade,
            float beatAge, Vector2? contactSpot)
        {
            dir = mesh.axis;
            perp = mesh.normal;
            spanHalf = mesh.half;
            angle = Atan2(dir.y, dir.x);
            centre = Vector2.zero;
            bool corridor = show.Form == ComboForm.Corridor;
            if (show.Phase == ComboPhase.Burst)
            {
                opacity = 1f;
                radius = show.Radius;
                Release(corridor, effAge, effAge / show.Duration);
                return;
            }

            float now = Time.time;
            age = effAge;
            radius = motion?.Radius(now) ?? show.Radius;
            fold = foldValue;
            opacity = fade * (1f - fold * fold);
            pulse = motion?.GrowthAge(now) ?? float.PositiveInfinity;
            extension = 1f - Ease(pulse / 0.18f);
            strike = 1f - Ease(beatAge / 0.10f);
            float remaining = show.Mask switch { 1 => spanHalf, 2 => -spanHalf, _ => 0f };
            if (corridor) Corridor(remaining);
            else Vortex(remaining);

            if (contactSpot is { } spot && beatAge < 0.10f)
            {
                if (corridor)
                {
                    float k = 1f - Ease(beatAge / 0.089f);
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        var d = Dir(angle + sign * 0.48f);
                        var v = d * (radius * (0.52f + 0.34f * Flow(beatAge / 0.09f)));
                        var bow = Perp(d) * 0.19f;
                        Lash(spot - v, spot - bow, spot + bow, spot + v, 0.235f * k, k * 0.88f, true);
                        Lash(spot - v, spot - bow, spot + bow, spot + v, 0.105f * k, k);
                    }
                }
                else
                {
                    float slash = 1f - Ease(beatAge / 0.10f);
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        var v = Dir(angle + sign * 0.78f) * (1.4f + 0.82f * (1f - slash));
                        Lash(spot - v, spot - Perp(v) * 0.19f, spot, spot + v, 0.19f * slash, slash);
                    }
                }
                Contact(spot, beatAge);
            }
        }

        private static float Ease(float t) => SmoothStep(0f, 1f, t);
        private static float Flow(float t) => 1f - Pow(1f - Clamp01(t), 3f);
        private static float Seed(int i) => Repeat(Sin(i * 23.41f + 61.21f) * 157.315f, 1f);
        private static float Square(float x) => x * x;
        private static Vector2 Perp(Vector2 v) => new(-v.y, v.x);
        private static Vector2 Dir(float a) => new(Cos(a), Sin(a));
        private Vector2 Local(float x, float y) => centre + dir * x + perp * y;
        private Vector2 Polar(float a, float r) => Local(Cos(a) * r, Sin(a) * r);

        private static Vector2 Bezier(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
        {
            float s = 1f - t;
            return (s * s * s) * a + (3f * t * s * s) * b + (3f * t * t * s) * c + (t * t * t) * d;
        }

        private Color Alpha(Color tint, float a)
        {
            tint.a *= Clamp01(a) * opacity;
            return tint;
        }

        private void DrawGlow(Vector2 p, float w, float h, Color tint, float rot = 0f)
        {
            var ax = Dir(rot);
            mesh.Glow(p, ax, Perp(ax), w, h, tint, tint.a);
        }

        private void Line(Vector2 a, Vector2 b, float start, float end, Color from, Color to)
        {
            var n = Perp((b - a).normalized) * 0.5f;
            mesh.Quad(a - n * start, a + n * start, b + n * end, b - n * end, from, to);
        }

        private void Curve(float width, Color tint, float strength, float softness = 1f, int steps = Steps)
        {
            if (strength < 0.004f || width < 0.0001f) return;
            var profile = softness > 0f ? SilkProfile : InkProfile;
            int columns = profile.Length * 2;
            for (int i = 0; i <= steps; i++)
            {
                var tangent = path[Min(steps, i + 1)] - path[Max(0, i - 1)];
                var offset = Perp(tangent.normalized) * (0.5f * width * weight[i]);
                float op = strength * depth[i];
                for (int j = 0; j < columns; j++)
                {
                    var band = profile[Min(j, columns - 1 - j)];
                    float dist = j < profile.Length ? band.Width : -band.Width;
                    float a = band.Alpha == 1f ? op : op * band.Alpha * softness;
                    mesh.GridVertex(path[i] + offset * dist, Alpha(tint, a), i, j, columns);
                }
            }
        }

        private void Lash(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float width, float alpha, bool dark = false)
        {
            if (alpha < 0.004f) return;
            int steps = dark ? 12 : 48;
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps;
                path[i] = Bezier(a, b, c, d, u);
                weight[i] = Pow(Max(0f, Sin(PI * u)), 0.63f) * (0.78f + 0.49f * u);
                depth[i] = 1f;
            }
            Curve(width, dark ? Ink : White, alpha, dark ? 0f : 1f, steps);
        }

        private void Drop(Vector2 p, Vector2 v, float r, float length, Color c, float alpha)
        {
            if (r < 0.002f || alpha < 0.01f) return;
            var n = Perp(v);
            var last = p + n * r;
            var tint = Alpha(c, alpha);
            for (int i = 1; i <= 12; i++)
            {
                float a = Tau * i / 12f;
                float s = Sin(a);
                var next = p + n * (r * Cos(a) * (1f + 0.34f * s)) + v * (length * s * (1f - 0.51f * s));
                mesh.Triangle(p, last, next, tint);
                last = next;
            }
        }

        private void Flick(Vector2 p, Vector2 v, float length, float width, float alpha)
        {
            if (alpha < 0.004f) return;
            var n = Perp(v);
            var core = Alpha(White, alpha);
            var tail = Alpha(Moon, alpha * 0.05f);
            mesh.Triangle(p - v * length, p + n * width, p - n * width, tail, core, core);
            mesh.Triangle(p + v * (length * 0.68f), p + n * width, p - n * width, tail, core, core);
            DrawGlow(p, length * 0.86f, width * 5f, Alpha(White, 0.87f * alpha), Atan2(v.y, v.x));
        }

        private void Knot(Vector2 p, float strength, float k)
        {
            if (strength < 0.02f) return;
            var v = Dir(angle + 0.16f);
            DrawGlow(p, k * 1.66f, k * 1.02f, Alpha(White, 0.84f * strength), angle);
            Flick(p, v, k * 1.75f, k * 0.091f, strength);
            Flick(p, Dir(angle + 1.85f), k * 0.75f, k * 0.043f, strength * 0.82f);
            for (int i = 0; i < 9; i++)
            {
                var ray = Dir(i * 2.4f + angle);
                var end = p + ray * (k * (0.7f + Seed(i) * 1.23f));
                Line(p, end, 0.058f * k, 0f, Alpha(White, 0.92f * strength), Alpha(White, 0.06f * strength));
            }
        }

        private void Contact(Vector2 where, float elapsed)
        {
            float flash = 1f - Ease(elapsed / 0.10f);
            float t = Flow(elapsed / 0.10f);
            var d = Dir(angle + 0.49f);
            Flick(where, d, 1.55f * (0.63f + 0.55f * t), 0.102f * flash, flash);
            Flick(where, Dir(angle - 0.87f), 0.94f, 0.081f * flash, flash);
            for (int i = 0; i < 7; i++)
            {
                var ray = Dir(i * 2.39f);
                float u = 0.3f + Seed(5 + i);
                var p = where + ray * (t * u);
                Line(p, p + ray * (0.87f * u), 0.067f * flash, 0f, Alpha(White, flash), Alpha(Moon, 0f));
            }
        }

        private void Blade(float width, float strength, float split, int threads)
        {
            if (strength < 0.012f) return;
            for (int i = 0; i <= Steps; i++) { spine[i] = path[i]; weights[i] = weight[i]; light[i] = depth[i]; }
            for (int part = 0; part < threads; part++)
            {
                float side = part == 0 ? 1f : -1f;
                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps;
                    var tangent = (spine[Min(i + 1, Steps)] - spine[Max(i - 1, 0)]).normalized;
                    float spread = (0.07f + Square(1f - u)) * (1f - Ease((u - 0.81f) / 0.19f));
                    float lace = 0.76f + 0.52f * Sin(7.84f * u + 0.45f * part + 7f * age);
                    path[i] = spine[i] + Perp(tangent) * (side * split * spread * lace);
                    depth[i] = light[i] * (0.72f + 0.28f * u);
                    weight[i] = Pow(Max(0f, Sin(u * PI)), 0.56f);
                }
                Curve(part == 0 ? 0.053f : 0.032f, Moon, strength * (part == 0 ? 0.88f : 0.62f));
            }
            for (int i = 0; i <= Steps; i++) { path[i] = spine[i]; weight[i] = weights[i]; depth[i] = light[i]; }
            Curve(width * 1.29f + 0.021f, Ink, 0.77f * strength, 0f);
            Curve(width, White, strength, 0.56f);
            const int head = Steps - 10;
            var ax = (path[head + 2] - path[head - 2]).normalized;
            Flick(path[head], ax, width * 2.54f, width * 0.24f, strength * 0.87f);
        }

        private static float Edge(float u) =>
            Pow(Max(0f, Sin(PI * u)), 0.64f) * (0.13f + 0.59f * u + 1.78f * Exp(-Square((u - 0.79f) * 5.4f)));

        private void Spiral(Vector2 origin, float r, float turn, float tilt, float inclination,
            float arc, float width, float op, int threads, float sweep, float hook)
        {
            var x = Dir(angle + inclination);
            var y = Perp(x);
            for (int i = 0; i <= Steps; i++)
            {
                float u = i / (float)Steps;
                float a = turn - sweep * arc * (1f - u);
                float edge = 0.985f - hook * Square(1f - u) - 0.15f * Ease((u - 0.80f) / 0.20f);
                float flutter = 0.044f * Sin(3f * a + 5.5f * age);
                float lift = tilt * Sin(a) + flutter;
                path[i] = origin + (x * Cos(a) + y * lift) * (r * edge);
                weight[i] = Edge(u);
                depth[i] = (0.51f + 0.49f * Ease(u)) * (0.86f + 0.14f * Sin(a));
            }
            Blade(width, op, r * 0.18f, threads);
        }

        private void Meeting(float span, float r)
        {
            float t = Clamp01(age / 0.155f);
            if (t >= 1f || fold > 0f) return;
            float strength = 1f - Ease((t - 0.32f) / 0.68f);
            for (int i = -1; i <= 1; i += 2)
            {
                var a = Local(i * span, 0f);
                var b = Local(i * (span + r * 0.34f), -i * r * 0.67f);
                var c = Local(-i * 0.35f * span, -i * r * 0.29f);
                var tip = Local(-i * span * Flow(t), i * r * 0.14f);
                Lash(a, b, c, tip, 0.13f, strength);
                Lash(a, b + perp * (0.24f * i), c, tip, 0.043f, strength * 0.76f);
            }
            Knot(centre, strength, 0.68f + 0.39f * Sin(t * PI));
        }

        private void Crescent(float aStart, float r, float arc, float width, float strength)
        {
            for (int i = 0; i <= Steps; i++)
            {
                float u = i / (float)Steps;
                float a = aStart + arc * (1f - u);
                float taper = Edge(u);
                float sweep = 0.28f * Square(1f - u) + 0.14f * Ease((u - 0.84f) / 0.16f);
                path[i] = Polar(a, r * (1f - sweep) - width * taper * 0.38f);
                weight[i] = taper;
                depth[i] = 0.44f + 0.56f * Ease(u * 1.5f);
            }
            Curve(width, White, strength, 0.55f);
            for (int j = 0; j < 2; j++)
            {
                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps;
                    float a = aStart + arc * (1f - u) * (1.16f + 0.18f * j);
                    float hook = 0.14f * Ease((u - 0.84f) / 0.16f);
                    float inset = j == 0 ? 0.035f * (1f - u) : 0.44f * Square(1f - u) + 0.12f * Sin(PI * u);
                    path[i] = Polar(a, r * (1f - inset - hook));
                    weight[i] = Sin(PI * u) * (1.2f - 0.45f * j);
                }
                Curve(width * 0.16f, Moon, strength * 0.9f);
            }
            var head = Polar(aStart + 0.19f * arc, r * 0.974f);
            Flick(head, Dir(angle + aStart + 0.19f * arc - PI * 0.5f), width * 2.1f, width * 0.18f, strength);
        }

        private void Vortex(float remaining)
        {
            float pull = Ease(fold);
            centre += dir * (remaining * pull);
            float open = Flow((age - 0.018f) / 0.082f);
            float r = radius * (1f - 0.88f * pull);
            float reach = r * (0.32f + 0.68f * open);
            float spin = Tau * age;
            float beat = Repeat(age, SilkComboEngine.StormInterval) / SilkComboEngine.StormInterval;
            float surge = Sin(Tau * beat);
            float cut = 1f + 0.38f * strike + 0.24f * extension;
            Meeting(spanHalf, reach);
            for (int blade = 0; blade < 3; blade++)
            {
                float offset = Tau * blade / 3f;
                float a = offset - 1.72f * spin - 0.14f * surge - 0.72f * open;
                Crescent(a, reach, 1.94f + 0.27f * strike, reach * 0.069f * cut, 0.62f + 0.38f * open);
                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps;
                    float ang = offset + 2.26f * spin - 3.55f * (1f - u);
                    float wave = Sin(2f * ang - spin * 3f);
                    float dist = 0.28f + 0.58f * u + 0.065f * wave + 0.065f * strike;
                    path[i] = Polar(ang, reach * dist);
                    weight[i] = Edge(u);
                    depth[i] = 0.52f + 0.32f * u + 0.16f * wave;
                }
                Curve(reach * 0.028f * cut, Moon, 0.91f);
                if (extension > 0f || open < 1f)
                {
                    float trail = open < 1f ? 1f - open : extension;
                    float edge = open < 1f ? r : r * (1f + 0.13f * (1f - trail));
                    for (int i = 0; i <= Steps; i++)
                    {
                        float u = i / (float)Steps;
                        path[i] = Polar(a + 2.09f * u, edge * (1f - 0.05f * u));
                        weight[i] = Sin(PI * u);
                        depth[i] = 1f;
                    }
                    Curve(0.105f, White, trail);
                }
            }
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var hand = Local(spanHalf * sign * (1f - pull), 0f);
                float theta = spin * 2.26f + (sign == 1 ? 0f : PI);
                var turn = Polar(theta - 1.92f, reach * 0.5f);
                var bend = Polar(theta - 0.94f, reach * 0.96f);
                var tip = Polar(theta, reach * 0.80f);
                Lash(hand, turn, bend, tip, 0.094f * cut, 0.9f);
                Lash(hand, turn, Vector2.Lerp(centre, bend, 0.78f), tip, 0.045f, 0.75f);
            }
            Dust(reach, open * (1f - pull));
        }

        private void Corridor(float remaining)
        {
            float shrink = Ease(fold);
            centre += dir * (remaining * shrink);
            float span = spanHalf * (1f - shrink);
            float rise = Flow(age / 0.097f);
            float scale = (0.66f + 0.34f * rise) * (1f - 0.82f * shrink);
            float strength = (0.72f + 0.28f * rise) * (1f - 0.55f * shrink);
            float beat = Repeat(age, 0.28f);
            float spin = age * Tau;
            float height = Lerp(2.8f, 4f, InverseLerp(1.65f, 2.7f, radius)) * scale;
            float snap = strike * strike;
            float recoil = Exp(-Square((beat - 0.090f) / 0.045f));
            float outer = height * (1f - 0.38f * snap + 0.07f * recoil);
            float core = height * (0.78f - 0.62f * snap + 0.11f * recoil);
            float phase = Tau * (age * 2.31f + 0.051f * Sin(Tau * beat / 0.28f));
            Meeting(span, height * 0.77f);
            DrawGlow(centre, span, outer * 0.84f, Alpha(Smoke, 0.105f * strength), angle);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var anchor = Local(-sign * span, 0f);
                float ang = spin * 3.91f * sign + 0.84f * sign;
                float size = 1.40f * Min(2.62f, radius * scale * (0.95f + 0.089f * Sin(spin * 4.52f) + 0.12f * strike));
                Spiral(anchor, size, ang, 0.88f, 0.38f * sign, 3.66f, 0.221f * strength, strength, 1, sign, 0.48f);
                Spiral(anchor, size * 1.14f, ang + PI, 0.60f, -0.77f * sign, 3.14f, 0.139f * strength, strength * 0.84f, 1, sign, 0.63f);

                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps;
                    float envelope = Max(0f, Sin(PI * u));
                    float wave = Sin(Tau * u - phase + 0.57f * sign);
                    float front = Exp(-Square((u - Repeat(age * 3.57f + (sign > 0 ? 0f : 0.33f), 1f)) * 5f));
                    float x = span * (2f * u - 1f) + 0.22f * size * Sin(Tau * u);
                    float y = outer * (0.18f + 0.79f * Pow(envelope, 0.65f)) * (0.96f + 0.09f * wave);
                    path[i] = Local(sign * x, sign * y);
                    depth[i] = (0.72f + 0.22f * wave) * strength;
                    weight[i] = Pow(envelope, 0.46f) * (0.56f + 0.86f * front + 0.41f * extension);
                }
                Curve(0.195f, Ink, 0.71f, 0f);
                Curve(0.110f, Moon, 0.99f, 0.89f);
                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps;
                    path[i] += perp * (sign * outer * (0.065f * Sin(u * 8.4f - phase) - 0.046f));
                }
                Curve(0.038f, White, 0.73f, 0.63f);

                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps;
                    float theta = Tau * (1.05f * u - 0.02f) - phase;
                    float d = Cos(theta) * sign;
                    float x = span * (2f * u - 1f);
                    float envelope = Max(0f, Sin(PI * u));
                    float y = core * (0.69f + 0.31f * envelope) * Sin(theta);
                    path[i] = Local(x, sign * y);
                    depth[i] = strength * (0.68f + 0.31f * d);
                    weight[i] = Pow(envelope, 0.42f) * (0.95f + 0.46f * d);
                }
                Curve(0.182f, Ink, 0.70f, 0f);
                Curve(0.098f, White, 0.93f, 0.75f);
                for (int k = 0; k < 2; k++)
                {
                    float cycle = Repeat(beat + k * 0.14f + 0.058f - (sign > 0 ? 0f : 0.009f), 0.28f);
                    float tip = cycle / 0.108f;
                    float tail = Max(0f, tip - 0.78f);
                    if (tail >= 1f) continue;
                    float end = Min(1f, tip);
                    float fade = Ease((end - tail) / 0.19f);
                    for (int i = 0; i <= Steps; i++)
                    {
                        float u = i / (float)Steps;
                        float x = Lerp(tail, end, u);
                        float envelope = 0.64f + 0.36f * Sin(PI * x);
                        float curve = Sin(Tau * (x - 0.016f) + 0.21f * sign + 0.25f * Sin(phase));
                        float y = core * (k == 0 ? 1f : -1f) * envelope * (1.08f * curve + 0.074f * Sin(u * 4.2f + 0.42f * sign));
                        path[i] = Local(sign * span * (2f * x - 1f), y);
                        depth[i] = 0.68f + 0.32f * u;
                        weight[i] = Edge(u);
                    }
                    Blade((0.296f + 0.101f * strike) * fade, strength * fade, core * 0.39f, 2);
                }
                float cross = Ease((beat - 0.061f) / 0.049f) * (1f - Ease((beat - 0.156f) / 0.091f));
                if (cross > 0.01f)
                {
                    var left = Local(-span * 0.87f, -outer * 0.61f * sign);
                    var right = Local(span * 0.87f, outer * 0.61f * sign);
                    var bend = perp * (outer * (0.71f + 0.22f * Sin(beat * 34f)) * sign);
                    Lash(left, left - bend, right + bend, right, 0.246f, 0.70f * cross, true);
                    Lash(left, left - bend, right + bend, right, 0.117f, 0.94f * cross);
                }
                if (strike > 0f)
                {
                    float z = sign * height * (0.11f + 0.64f * (1f - strike));
                    var a = Local(-sign * (span + 0.33f * size), z);
                    var d = Local(sign * (span + 0.33f * size), -z);
                    Lash(a, Local(-sign * span * 0.35f, 0.12f * z), Local(sign * span * 0.35f, -0.12f * z), d, 0.184f * strike, strike);
                }
            }
            if (strike > 0f) Flick(centre, dir, span * 0.93f, radius * 0.092f, strike);
            Dust(outer * 0.95f, strength, span);
        }

        private void Shear(float effAge, float fade)
        {
            float close = Ease(effAge / 0.088f);
            float burst = Flow((effAge - 0.054f) / 0.076f);
            float retract = Ease((effAge - 0.115f) / 0.24f);
            float p = Exp(-Square((effAge - 0.077f) / 0.047f));
            float height = 4.15f * (1f - close);
            float span = spanHalf + radius * (0.51f + 0.37f * burst);
            for (int s = -1; s <= 1; s += 2)
            {
                float bend = height - 0.67f * burst;
                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps;
                    float v = Lerp(-1f + 1.87f * retract, 1f, u);
                    float envelope = Max(0f, 1f - v * v);
                    float y = bend * Pow(envelope, 0.73f) + v * (0.45f + 0.50f * retract);
                    path[i] = Local(s * span * v, s * y);
                    weight[i] = Pow(Max(0f, Sin(PI * u)), 0.56f) * (0.58f + 0.94f * u);
                    depth[i] = 1f;
                }
                Blade(0.31f + 0.145f * p, fade, 0.96f * (1f - 0.76f * close), 2);
                var tip = Local(s * span, 0f);
                var foot = Local(s * span * retract, 0f);
                Line(foot, tip, 0.12f + 0.72f * p, 0f, Alpha(Ink, 0.91f * fade), Alpha(Ink, fade));
                Line(foot, tip, 0.06f + 0.39f * p, 0f, Alpha(White, fade), Alpha(White, fade));
                Flick(foot, dir, 1.35f * (1f - retract), 0.126f, fade);
                var width = perp * (s * (height * 1.13f + 0.88f * burst));
                Lash(foot, foot + width, tip + width * 0.76f, tip, 0.091f, fade);
            }
            if (p > 0.01f) Flick(centre, dir, span, 0.26f, p);
        }

        private void Dust(float r, float alpha, float span = 0f)
        {
            int count = span > 0f ? 32 : 35;
            for (int i = 0; i < count; i++)
            {
                float spin = i % 3 == 0 ? -1f : 1f;
                float z = Seed(i);
                float k = Repeat(age * (3.8f + 2.42f * z) + i * 0.39f, 1f);
                float bright = Sin(PI * k) * alpha;
                float edge = 0.69f + 0.36f * z + 0.10f * Sin(age * 10f + i);
                Vector2 p, v;
                if (span > 0f)
                {
                    p = Local((2f * k - 1f) * span * spin, r * edge * Sin(i * 1.47f + age * 6.2f));
                    v = dir * spin;
                }
                else
                {
                    float along = i * 2.39996f + age * (9f + 8.2f * z) * spin;
                    p = Polar(along, r * edge);
                    v = Dir(along + PI * 0.50f * spin + angle);
                }
                float w = 0.028f + 0.048f * Seed(i + 22);
                float length = (0.26f + 0.63f * Seed(i * 7)) * (1f + 0.54f * extension);
                bool black = span > 0f && i % 4 == 0;
                var tint = black ? Ink : White;
                Drop(p, v, w, w * 1.42f, tint, bright);
                if (black)
                {
                    var q = p - v * length;
                    Lash(q, v * 0.18f + q, p + Perp(v) * 0.16f, p, 0.067f, bright, true);
                }
                else
                {
                    Line(p - v * length, p, 0f, w * 1.18f, Alpha(tint, 0f), Alpha(tint, bright));
                    if (i % 5 == 0) DrawGlow(p, 0.38f, 0.27f, Alpha(tint, 0.56f * bright));
                }
            }
        }

        private void Release(bool corridor, float effAge, float progress)
        {
            age = effAge;
            float open = Flow((effAge - 0.043f) / 0.095f);
            float cut = 1f - Ease((effAge - 0.030f) / 0.104f);
            float fade = 1f - Ease((effAge - 0.088f) / 0.293f);
            if (corridor)
            {
                Shear(effAge, fade);
            }
            else
            {
                float r = radius * (0.78f - 0.49f * Ease(effAge / 0.043f) + 0.71f * open);
                for (int j = 0; j < 3; j++)
                {
                    float start = 1.09f + j * Tau / 3f - open * 1.65f - 4.23f * progress;
                    Crescent(start, r, 2.48f - 0.82f * progress, r * (0.035f + 0.079f * fade), fade);
                }
                for (int s = -1; s <= 1; s += 2)
                {
                    var a = Polar(0.29f + s * 0.92f, r);
                    var z = Perp(a) * (0.83f * (1f - open) + 0.10f);
                    Lash(-a, -z, z, a, 0.32f * cut, cut);
                }
            }
            Knot(centre, cut, corridor ? 1.02f : 1.54f);
            Scatter(corridor, progress);
        }

        private void Scatter(bool corridor, float progress)
        {
            for (int i = 0; i < 35; i++)
            {
                float seed = Seed(i + 19);
                var v = Dir(i * 2.39996f + angle);
                float u = Clamp01(progress * (1f + 0.32f * Seed(i + 3)));
                float dist = (0.48f + 0.55f * Flow(u)) * (0.58f + 0.46f * seed) * radius;
                var point = centre + v * dist - Vector2.up * (0.69f * u * u);
                if (corridor) point += dir * (spanHalf * (Seed(i + 5) * 2f - 1f));
                float a = 1f - Ease((u - 0.21f) / 0.775f);
                if (a <= 0.001f) continue;
                var e = Perp(v);
                float w = (0.035f + 0.063f * seed) * a;
                var shade = corridor && i % 4 == 0 ? Ink : White;
                Drop(point, v, w, w * (1.2f + 0.96f * (1f - u)), shade, a);
                var tail = point - (v - e * 0.4f) * ((0.17f + 0.66f * seed) * (1f - u));
                Line(tail, point, 0f, w, Alpha(shade, 0f), Alpha(shade, a));
            }
        }
    }
}
