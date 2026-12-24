// Pure C# Phase 3 2-player Silk Combo rules (zero Unity/SSMP dependencies for standalone unit testing):
// Covers all 8 remaining Silk Combos (excluding upstream-disabled Crosscut; Twin Cocoon delivered in Phase 2):
//   1. Twin Storm / Storm Corridor + Storm Echo (双生风暴 / 风暴走廊 / 残丝接续)
//   2. Pierce / Cloud-Piercing Charge (穿云破阵)
//   3. Spiral Lance (贯天螺旋矛)
//   4. Storm Guard (风暴共御)
//   5. Rune Surge (万象归墟)
//   6. Double Stitch (双面绣)
//   7. Silk Web / Heaven-Earth Web (天罗地网)
//   8. Sever / Broken-String Slash (断弦斩)
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/SilkCombo.cs, SpiralLance.cs, StormGuard.cs, RuneSurge.cs, DoubleStitch.cs, CoopSave.StormEcho.cs
// Copyright (c) JadeWithinInk & SSMP contributors. Adapted for SilkConnect's independent expansion architecture.

using System;
using System.Collections.Generic;
using System.Numerics;

namespace SilkConnect.CoopActions;

public enum ComboAction : byte
{
    Storm = 0,
    Dart = 1,
    Silk = 2,
    Dash = 3,
    Extend = 4,
    StormEnd = 5,
    DartEnd = 6,
    Cancel = 7
}

public enum ComboForm : byte
{
    Web = 0,
    Storm = 1,
    Corridor = 2,
    Pierce = 3,
    Sever = 4,
    Lance = 5,
    StormGuard = 6,
    RuneSurge = 7,
    DoubleStitch = 8
}

public enum ComboLink : byte
{
    Blocked = 0,
    Free = 1,
    Linked = 2
}

public enum ComboPhase : byte
{
    Live = 0,
    Burst = 1,
    Stop = 2
}

[Flags]
public enum ComboSkillFlavor : byte
{
    None = 0,
    Spear = 1 << 0,
    Stitch = 1 << 1,
    Rage = 1 << 2,
    Nails = 1 << 3
}

public readonly struct ComboInputData
{
    public ComboAction Action { get; }
    public uint Serial { get; }
    public float Time { get; }
    public Vector2 Position { get; }
    public bool FacingRight { get; }
    public ComboSkillFlavor Flavor { get; }
    public uint LinkToken { get; }
    public float? EchoDelay { get; }
    public int[]? SpearSamples { get; }

    public bool IsSpear => (Flavor & ComboSkillFlavor.Spear) != 0 && SpearSamples is { Length: > 0 };
    public bool IsStitch => (Flavor & ComboSkillFlavor.Stitch) != 0;
    public bool IsRage => (Flavor & ComboSkillFlavor.Rage) != 0;
    public bool IsNails => (Flavor & ComboSkillFlavor.Nails) != 0;
    public bool CanWeave => Action is ComboAction.Silk or ComboAction.Storm or ComboAction.Dart;
    public bool CanEcho => Action is ComboAction.Dart or ComboAction.Storm || (Action == ComboAction.Silk && IsSpear);

    public ComboInputData(
        ComboAction action,
        uint serial,
        float time,
        Vector2 position,
        bool facingRight,
        ComboSkillFlavor flavor = ComboSkillFlavor.None,
        uint linkToken = 0,
        float? echoDelay = null,
        int[]? spearSamples = null)
    {
        Action = action;
        Serial = serial;
        Time = time;
        Position = position;
        FacingRight = facingRight;
        Flavor = flavor;
        LinkToken = linkToken;
        EchoDelay = echoDelay;
        SpearSamples = spearSamples;
    }
}

public readonly struct RunePointData
{
    public Vector2 Point { get; }
    public float At { get; }

    public RunePointData(Vector2 point, float at)
    {
        Point = point;
        At = at;
    }
}

public readonly struct LanceStateData : IEquatable<LanceStateData>
{
    public float Span { get; }
    public bool Locked { get; }
    public bool Solid { get; }
    public float Age { get; }
    public float Inserted { get; }
    public float Pin { get; }
    public float Pulse { get; }
    public int Steps { get; }
    public float Released { get; }
    public bool HasPass { get; }
    public Vector2 Pass { get; }

    public bool Drilling => Steps > 0 && Released == 0f;

    public LanceStateData(
        float span,
        bool locked,
        bool solid,
        float age = 0f,
        float inserted = 0f,
        float pin = 0f,
        float pulse = 0f,
        int steps = 0,
        float released = 0f,
        bool hasPass = false,
        Vector2 pass = default)
    {
        Span = span;
        Locked = locked;
        Solid = solid;
        Age = age;
        Inserted = inserted;
        Pin = pin;
        Pulse = pulse;
        Steps = steps;
        Released = released;
        HasPass = hasPass;
        Pass = pass;
    }

    public bool Due(float age) => Drilling && age + 0.0001f >= Inserted + Steps * SpiralLanceRules.Interval;

    public bool Follows(LanceStateData prior) =>
        MathF.Abs(Span - prior.Span) < 0.001f &&
        Locked == prior.Locked &&
        Solid == prior.Solid &&
        Age >= prior.Age &&
        Steps >= prior.Steps &&
        Pulse >= prior.Pulse &&
        (prior.Steps == 0 || (MathF.Abs(Inserted - prior.Inserted) < 0.001f && MathF.Abs(Pin - prior.Pin) < 0.001f)) &&
        (prior.Released == 0f || (MathF.Abs(Released - prior.Released) < 0.001f && Steps == prior.Steps));

    public LanceStateData WithPass(float age, Vector2 passPoint) =>
        new(Span, Locked, Solid, age, Inserted, Pin, Pulse, Steps, Released, true, passPoint);

    public LanceStateData Strike(float age, float pin)
    {
        if (Steps > 0 && !Due(age)) return this;
        int nextSteps = Steps + 1;
        return new LanceStateData(
            Span, Locked, Solid,
            age: age,
            inserted: Steps == 0 ? age : Inserted,
            pin: Steps == 0 ? pin : Pin,
            pulse: age,
            steps: nextSteps,
            released: Steps == 3 ? age : 0f,
            hasPass: false,
            pass: default);
    }

    public LanceStateData Release(float age) =>
        Drilling
            ? new LanceStateData(Span, Locked, Solid, age, Inserted, Pin, Pulse, Steps, age, false, default)
            : this;

    public bool Equals(LanceStateData other) =>
        MathF.Abs(Span - other.Span) < 0.001f && Locked == other.Locked && Solid == other.Solid &&
        Steps == other.Steps && HasPass == other.HasPass;

    public override bool Equals(object? obj) => obj is LanceStateData other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Span, Locked, Solid, Steps);
}

public readonly struct ComboShowData
{
    public uint Token { get; }
    public uint Revision { get; }
    public ComboForm Form { get; }
    public ComboPhase Phase { get; }
    public byte Mask { get; }
    public ushort FirstPeer { get; }
    public ushort SecondPeer { get; }
    public uint FirstCast { get; }
    public uint SecondCast { get; }
    public Vector2 A { get; }
    public Vector2 B { get; }
    public Vector2 C { get; }
    public Vector2 D { get; }
    public float Radius { get; }
    public float Duration { get; }
    public bool FromEcho { get; }
    public bool EchoBeat { get; }
    public LanceStateData Lance { get; }
    public byte GuardBeat { get; }
    public RunePointData[]? Runes { get; }
    public byte StitchIndex { get; }
    public int StitchTarget { get; }

    public bool TwinStorm => Form is ComboForm.Storm or ComboForm.Corridor;
    public bool CanResonate => TwinStorm || Form is ComboForm.Pierce or ComboForm.Lance;
    public bool LiveStorm => Phase == ComboPhase.Live && TwinStorm;
    public bool LinkedWeb => Form == ComboForm.Web && Mask == 1;
    public bool NailWeb => Form == ComboForm.Web && Mask == 2;
    public bool WebImpact => Form == ComboForm.Web && Phase == ComboPhase.Live && D.X == 1f;

    public ComboShowData(
        uint token,
        uint revision,
        ComboForm form,
        ComboPhase phase,
        byte mask,
        ushort firstPeer,
        ushort secondPeer,
        uint firstCast,
        uint secondCast,
        Vector2 a,
        Vector2 b,
        Vector2 c,
        Vector2 d,
        float radius,
        float duration,
        bool fromEcho = false,
        bool echoBeat = false,
        LanceStateData lance = default,
        byte guardBeat = 0,
        RunePointData[]? runes = null,
        byte stitchIndex = 0,
        int stitchTarget = 0)
    {
        Token = token;
        Revision = revision;
        Form = form;
        Phase = phase;
        Mask = mask;
        FirstPeer = firstPeer;
        SecondPeer = secondPeer;
        FirstCast = firstCast;
        SecondCast = secondCast;
        A = a;
        B = b;
        C = c;
        D = d;
        Radius = radius;
        Duration = duration;
        FromEcho = fromEcho;
        EchoBeat = echoBeat;
        Lance = lance;
        GuardBeat = guardBeat;
        Runes = runes;
        StitchIndex = stitchIndex;
        StitchTarget = stitchTarget;
    }

    public bool Includes(ushort peerId) => FirstPeer == peerId || SecondPeer == peerId;
    public bool IncludesCast(ushort peerId, uint serial) =>
        (FirstPeer == peerId && FirstCast == serial) || (SecondPeer == peerId && SecondCast == serial);

    public ComboShowData WithRevision(uint revision) =>
        new(Token, revision, Form, Phase, Mask, FirstPeer, SecondPeer, FirstCast, SecondCast,
            A, B, C, D, Radius, Duration, FromEcho, EchoBeat, Lance, GuardBeat, Runes, StitchIndex, StitchTarget);

    public ComboShowData WithPhase(ComboPhase phase, byte? mask = null, float? duration = null, float? radius = null,
        Vector2? a = null, Vector2? b = null, Vector2? c = null, Vector2? d = null,
        bool? echoBeat = null, LanceStateData? lance = null, byte? guardBeat = null, RunePointData[]? runes = null) =>
        new(Token, Revision, Form, phase, mask ?? Mask, FirstPeer, SecondPeer, FirstCast, SecondCast,
            a ?? A, b ?? B, c ?? C, d ?? D, radius ?? Radius, duration ?? Duration,
            FromEcho, echoBeat ?? EchoBeat, lance ?? Lance, guardBeat ?? GuardBeat, runes ?? Runes, StitchIndex, StitchTarget);

    public ComboShowData WithWebHit(Vector2 point, float age) =>
        WithPhase(Phase, c: point, d: new Vector2(1f, age));

    public bool ReplacesPierceTrail(ComboShowData prior) =>
        Form == ComboForm.Pierce && Phase == ComboPhase.Burst &&
        prior.Form == ComboForm.Pierce && prior.Phase == ComboPhase.Live &&
        FirstPeer == prior.FirstPeer && SecondPeer == prior.SecondPeer &&
        FirstCast == prior.FirstCast && SecondCast == prior.SecondCast;

    public bool SupersedesWeb(ComboShowData web)
    {
        if (Phase != ComboPhase.Live || Form == ComboForm.Web) return false;
        if (web.NailWeb) return IncludesCast(web.FirstPeer, web.FirstCast) || IncludesCast(web.SecondPeer, web.SecondCast);
        if (!web.LinkedWeb) return false;
        return IncludesCast(web.FirstPeer, web.FirstCast) ||
            (!FromEcho && Form != ComboForm.DoubleStitch &&
             ((FirstPeer == web.FirstPeer && SecondPeer == web.SecondPeer) ||
              (SecondPeer == web.FirstPeer && FirstPeer == web.SecondPeer)));
    }
}

public static class SpearFlightRules
{
    public const int MaxSamples = 16;
    public const int MaxMillis = 350;
    public const int MaxReach = 16000;

    public static int Pack(int millis, int reachMm) => (millis << 16) | (reachMm & 0xFFFF);
    public static int Millis(int sample) => sample >> 16;
    public static int ReachMm(int sample) => sample & 0xFFFF;

    public static bool IsValid(IReadOnlyList<int>? samples)
    {
        if (samples == null || samples.Count == 0 || samples.Count > MaxSamples + 1) return false;
        int last = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            int s = samples[i];
            if (s == 0) return i > 0 && i == samples.Count - 1;
            if (i == MaxSamples || Millis(s) < Millis(last) || Millis(s) > MaxMillis ||
                ReachMm(s) <= ReachMm(last) || ReachMm(s) > MaxReach)
                return false;
            last = s;
        }
        return true;
    }

    public static bool Enters(ComboCastRecord spear, ComboCastRecord storm, out Vector2 entry)
    {
        entry = default;
        if (spear.State == ComboAction.Cancel || (!storm.Storming && storm.State != ComboAction.StormEnd) ||
            spear.SpearSamples is not { Length: > 0 } samples)
            return false;

        var origin = spear.Start.Position;
        int far = samples[^1] == 0 ? samples[^2] : samples[^1];
        var end = origin + Vector2.UnitX * ((spear.Start.FacingRight ? 1f : -1f) * ReachMm(far) * 0.001f);

        bool Crosses(Vector2 eye, float from, float until, out Vector2 point)
        {
            if (!SilkComboEngine.ThroughStorm(origin, end, eye, out point) || point == origin) return false;
            float at = EntryTime(spear, point);
            return at >= from && at < until;
        }

        float until = storm.EntryUntil(spear.StartedAt);
        if (storm.Storming || storm.Start.Position == storm.End)
            return Crosses(storm.Start.Position, storm.At, until, out entry);
        return Crosses(storm.Start.Position, storm.At, storm.ChangedAt, out entry) ||
               Crosses(storm.End, storm.ChangedAt, until, out entry);
    }

    public static Vector2 EntryEye(ComboCastRecord spear, ComboCastRecord storm, Vector2 entry) =>
        storm.State == ComboAction.StormEnd && EntryTime(spear, entry) >= storm.ChangedAt
            ? storm.End
            : storm.Start.Position;

    private static float EntryTime(ComboCastRecord spear, Vector2 entry)
    {
        float distMm = MathF.Abs(entry.X - spear.Start.Position.X) * 1000f;
        int last = 0;
        var samples = spear.SpearSamples!;
        for (int i = 0; i < samples.Length; i++)
        {
            int s = samples[i];
            if (s == 0) break;
            if (ReachMm(s) >= distMm)
            {
                float denom = MathF.Max(1f, ReachMm(s) - ReachMm(last));
                float frac = (distMm - ReachMm(last)) / denom;
                return spear.At + (Millis(last) + frac * (Millis(s) - Millis(last))) * 0.001f;
            }
            last = s;
        }
        return float.PositiveInfinity;
    }
}

public static class SpiralLanceRules
{
    public const float Radius = 0.68f;
    public const float AngleLimit = 25f;
    public const float Reach = 30f;
    public const float Focus = 0.1165f;
    public const float Interval = 0.05f;
    public const float Lifetime = 1.25f;
    private const float Speed = 150f;

    public static Vector2 Origin(Vector2 start, Vector2 storm) =>
        new(storm.X, start.Y + 0.7f * (storm.Y - start.Y));

    public static int Damage(int power, int step)
    {
        int first = (int)MathF.Round(power * (8f / 33f));
        int cut = (int)MathF.Round(power * (5f / 33f));
        return step switch
        {
            0 => first,
            1 or 2 => cut,
            3 => Math.Max(1, power - first - 2 * cut),
            _ => 0
        };
    }

    public static LanceTravelSample Sample(float age, float range, LanceStateData state)
    {
        float lead = MathF.Min(1.68f, range * 0.175f);
        float drive = age - Focus;
        if (state.Steps > 0)
        {
            float pause = (state.Drilling ? age : state.Released) - state.Inserted;
            float remaining = (range - state.Pin) / Speed;
            float after = state.Drilling ? 0f : MathF.Max(0f, age - state.Released);
            return new LanceTravelSample(drive - pause, state.Inserted - Focus + remaining,
                MathF.Min(range, state.Pin + after * Speed), pause);
        }
        float duration = MathF.Max(0.033f, (range - lead) / (0.885f * Speed));
        float fraction = Math.Clamp(drive / duration, 0f, 1f);
        float advance = fraction < 0.23f ? 0.5f * fraction * fraction / 0.23f : fraction - 0.115f;
        return new LanceTravelSample(drive, duration, lead + (range - lead) * advance / 0.885f, 0f);
    }
}

public readonly struct LanceTravelSample
{
    public float Drive { get; }
    public float Duration { get; }
    public float Tip { get; }
    public float Pause { get; }

    public LanceTravelSample(float drive, float duration, float tip, float pause)
    {
        Drive = drive;
        Duration = duration;
        Tip = tip;
        Pause = pause;
    }
}

public enum StormGuardSignal : byte
{
    Contact = 0,
    Confirm = 1,
    Slash = 2,
    Catch = 3,
    Abort = 4,
    Denied = 5
}

public static class StormGuardRules
{
    public const float Window = 0.8f;
    public const float BurstTime = 2.25f;
    public const byte Clash = 1;
    public const byte Confirmed = 2;
    public const byte Slash = 3;
    public const byte Catch = 4;
    public const byte Final = 7;

    public static bool? ShieldResult(ComboShowData show)
    {
        if (show.Phase != ComboPhase.Burst || show.Mask != 1) return false;
        return show.GuardBeat >= Confirmed ? true : null;
    }

    public static bool Follows(ComboShowData prior, ComboShowData next) =>
        prior.Token == next.Token && prior.Form == ComboForm.StormGuard && next.Form == ComboForm.StormGuard &&
        prior.FirstPeer == next.FirstPeer && prior.SecondPeer == next.SecondPeer &&
        prior.Phase != ComboPhase.Stop &&
        (next.Phase == ComboPhase.Stop || (next.GuardBeat > prior.GuardBeat && (prior.Mask == 0 || next.Mask == prior.Mask)));

    public static ComboShowData? Counter(ComboShowData guard, ushort senderId, uint serial, float age, Vector2 contactPoint, Vector2 targetCenter)
    {
        if (guard.Form != ComboForm.StormGuard || guard.Phase != ComboPhase.Live || age < 0f || age >= Window)
            return null;
        bool isWind = senderId == guard.FirstPeer;
        if (!isWind && senderId != guard.SecondPeer) return null;
        if (serial != (isWind ? guard.FirstCast : guard.SecondCast)) return null;
        return guard.WithPhase(
            ComboPhase.Burst,
            mask: isWind ? (byte)1 : (byte)2,
            duration: BurstTime,
            c: contactPoint,
            d: targetCenter,
            guardBeat: isWind ? Clash : Confirmed);
    }

    public static ComboShowData? Advance(ComboShowData current, StormGuardSignal signal, ushort senderId, uint serial, Vector2 point)
    {
        if (current.Form != ComboForm.StormGuard || current.Phase != ComboPhase.Burst ||
            current.SecondPeer != senderId || serial != current.SecondCast)
            return null;
        return signal switch
        {
            StormGuardSignal.Confirm when current.GuardBeat == Clash =>
                current.WithPhase(ComboPhase.Burst, guardBeat: Confirmed),
            StormGuardSignal.Slash when current.GuardBeat is Clash or Confirmed =>
                current.WithPhase(ComboPhase.Burst, guardBeat: Slash),
            StormGuardSignal.Catch when current.GuardBeat is Clash or Confirmed or Slash &&
                Vector2.DistanceSquared(point, current.B) <= 16f * 16f =>
                current.WithPhase(ComboPhase.Burst, c: point, guardBeat: Catch),
            _ => null
        };
    }

    public static int NextDamage(byte beat, float ageSinceCatch) => beat switch
    {
        Catch when ageSinceCatch >= 0.1499f => 4,
        Catch + 1 when ageSinceCatch >= 0.1999f => 4,
        Catch + 2 when ageSinceCatch >= 0.2499f => 10,
        _ => 0
    };
}

public static class RuneSurgeRules
{
    public const int MaxPoints = 9;
    public const int MaxRunes = 6;
    public const float Wait = 5.0f;
    public const float Reach = 17.0f;
    public const float Range = 11.85f;
    public const float Rim = 4.38f;
    public const int Pull = 29;
    public const int Spin = 40;
    public const int Collapse = 17;
    public const int Pause = 6;
    public const int Vent = Pull + Spin + Collapse + Pause;
    public const float Duration = (Vent + 62f) / 60f;

    public static bool Overlaps(ComboCastRecord a, ComboCastRecord b)
    {
        var (wind, rage) = a.Start.IsRage ? (b, a) : (a, b);
        return wind.At <= rage.At &&
            (wind.Storming || (wind.State == ComboAction.StormEnd && wind.ChangedAt > rage.At));
    }

    public static bool CanPair(ComboCastRecord a, ComboCastRecord b, float distSq, bool linked,
        Func<ComboCastRecord, ComboCastRecord, bool>? allowed)
    {
        var (wind, rage) = a.Start.IsRage ? (b, a) : (a, b);
        return Overlaps(wind, rage) &&
            (distSq <= 36f || (linked && rage.Start.LinkToken != 0)) &&
            (allowed == null || allowed(wind, rage));
    }

    public static bool CanRecall(RunePointData[]? points, float elapsed) =>
        points is { Length: > 0 } && elapsed + 0.0001f >= MathF.Max(points[0].At + 0.7f, points[^1].At + 0.1f);

    public static bool Extends(RunePointData[]? before, RunePointData[] next)
    {
        if (before == null) return next.Length > 0;
        if (next.Length <= before.Length) return false;
        for (int i = 0; i < before.Length; i++)
            if (Vector2.DistanceSquared(before[i].Point, next[i].Point) > 0.0001f || MathF.Abs(before[i].At - next[i].At) > 0.001f)
                return false;
        return true;
    }

    public static RunePointData[] Select(RunePointData[] points, Vector2 eye)
    {
        var chosen = new List<RunePointData>(MaxRunes);
        while (chosen.Count < MaxRunes)
        {
            int best = -1;
            float bestDist = 0f;
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i].Point;
                if (Vector2.DistanceSquared(p, eye) > Reach * Reach) continue;
                float nearest = float.PositiveInfinity;
                for (int j = 0; j < chosen.Count; j++)
                    nearest = MathF.Min(nearest, Vector2.DistanceSquared(p, chosen[j].Point));
                if (nearest <= bestDist) continue;
                bestDist = nearest;
                best = i;
            }
            if (best < 0) break;
            chosen.Add(points[best]);
        }
        chosen.Sort((a, b) => MathF.Atan2(a.Point.Y - eye.Y, a.Point.X - eye.X)
            .CompareTo(MathF.Atan2(b.Point.Y - eye.Y, b.Point.X - eye.X)));
        return chosen.ToArray();
    }

    public static float AngleOffset(RunePointData[] points, Vector2 eye)
    {
        if (points.Length == 0) return 0f;
        float total = 0f;
        for (int i = 0; i < points.Length; i++)
            total += MathF.Atan2(points[i].Point.Y - eye.Y, points[i].Point.X - eye.X) - i * 2f * MathF.PI / points.Length;
        return total / points.Length;
    }

    public static (float Radius, float Angle) Motion(float frame)
    {
        float spin = Math.Clamp((frame - Pull) / Spin, 0f, 1f);
        float collapse = Math.Clamp((frame - Pull - Spin) / Collapse, 0f, 1f);
        float angle = spin * (2f * MathF.PI);
        angle += 2.02f * collapse * collapse - 0.15f * MathF.Sin(angle);
        float radius = Rim * (1f - collapse * collapse * (3f - 2f * collapse)) + 0.16f * collapse;
        if (frame >= Vent)
        {
            float wave = Math.Clamp((frame - Vent) / 14f, 0f, 1f);
            radius = Range * (1f - MathF.Pow(1f - wave, 2.35f));
        }
        return (radius, angle);
    }

    public static int Damage(int runeCount) => runeCount <= 0 ? 0 : 12 + 2 * Math.Min(MaxRunes, runeCount);
}

public sealed class RuneWaveTracker
{
    private readonly HashSet<int> hit = new();
    private float reach;

    public bool Advance(float frame, float radius)
    {
        if (frame < RuneSurgeRules.Vent || radius <= reach || reach >= RuneSurgeRules.Range) return false;
        reach = radius;
        return true;
    }

    public bool TryEnter(int enemyInstanceId) => hit.Add(enemyInstanceId);
}

public readonly struct NailContactData
{
    public uint Serial { get; }
    public byte Index { get; }
    public Vector2 Point { get; }
    public Vector2 Direction { get; }
    public string EnemyPath { get; }

    public NailContactData(uint serial, byte index, Vector2 point, Vector2 direction, string enemyPath)
    {
        Serial = serial;
        Index = index;
        Point = point;
        Direction = direction;
        EnemyPath = enemyPath ?? "";
    }
}

public static class DoubleStitchRules
{
    public const float Lifetime = 4.0f;
    public const float Delay = 0.05f;
    public const float Radius = 0.35f;
    public const float Fade = 0.30f;

    public static int Damage(byte index) => index switch { 1 or 2 => 4, 3 => 6, _ => 0 };

    public static bool CanHit(ComboPairRecord pair, float age, float gapSquared) =>
        pair.Form == ComboForm.DoubleStitch && !pair.Cancelled && pair.B.Storming &&
        age >= Delay && gapSquared <= Radius * Radius;

    public static bool Flanks(NailContactData hit, Vector2 enemyCentre, Vector2 windEye)
    {
        var wind = windEye - enemyCentre;
        float dot = Vector2.Dot(hit.Direction, wind);
        return wind.LengthSquared() > 0.0001f && dot > 0f &&
            4f * dot * dot >= wind.LengthSquared() * hit.Direction.LengthSquared() &&
            Vector2.DistanceSquared(hit.Point, windEye) <= SilkComboEngine.StormRadius * SilkComboEngine.StormRadius;
    }
}

public sealed class PierceSpinTracker
{
    public const float Window = 0.54f;
    public const float Radius = 1.9f;
    public const float Margin = 0.38f;
    private const float Interval = 0.135f;

    private readonly Dictionary<int, (int Hits, float Next)> contacts = new();

    public static float Angle(float age) => 4f * MathF.PI * Math.Clamp(age / Window, 0f, 1f);

    public int Damage(int enemyId, float age)
    {
        if (age < 0f || age >= Window) return 0;
        contacts.TryGetValue(enemyId, out var t);
        if (age < t.Next || t.Hits >= 3) return 0;
        return t.Hits == 2 ? 3 : 2;
    }

    public void Confirm(int enemyId, float age)
    {
        contacts.TryGetValue(enemyId, out var t);
        contacts[enemyId] = (t.Hits + 1, age + Interval);
    }
}

public sealed class StormMotionTracker
{
    public const float VortexRadius = 6.0f;
    public static float ExtendVortex(float radius) => MathF.Min(radius + 0.75f, 8.25f);
    public static float ExtendCorridor(float radius) => MathF.Min(radius + 0.48f, 2.7f);

    private readonly float started;
    private float from;
    private float target;
    private float grown = float.NegativeInfinity;
    private float released = float.PositiveInfinity;

    public StormMotionTracker(float started, float radius)
    {
        this.started = started;
        from = radius;
        target = radius;
    }

    public float Age(float now) => MathF.Max(0f, now - started);
    public float GrowthAge(float now) => MathF.Max(0f, now - grown);

    private static float Ease(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public float Radius(float now) => from + (target - from) * Ease(GrowthAge(now) / 0.075f);
    public float Fold(float now) => Ease((now - released) / 0.12f);
    public float Opacity(float now) => 1f - Ease(Age(now) / 0.12f) * (1f - Fold(now)) * 0.94f;

    public void Refresh(float now, float nextTarget, bool closing)
    {
        if (closing) released = MathF.Min(released, now);
        if (nextTarget <= target || !float.IsPositiveInfinity(released)) return;
        from = Radius(now);
        target = nextTarget;
        grown = now;
    }
}

public sealed class WebContactCooldown
{
    public const float Interval = 0.4f;
    private readonly Dictionary<int, float> nextAllowed = new();

    public bool Enter(int enemyId, float now)
    {
        if (nextAllowed.TryGetValue(enemyId, out float at) && now < at) return false;
        nextAllowed[enemyId] = now + Interval;
        return true;
    }

    public void Clear() => nextAllowed.Clear();
}

public sealed class StormEchoClock
{
    public const float Duration = 0.12f;
    private float nextAllowed;
    private uint lastToken;

    public bool Grant(ComboShowData show, float now)
    {
        if (!show.CanResonate || show.Phase != ComboPhase.Live || show.Token == 0 ||
            show.Token == lastToken || now < nextAllowed)
            return false;
        nextAllowed = now + 4.0f;
        lastToken = show.Token;
        return true;
    }

    public static float Remaining(ComboShowData show, float age) =>
        show.CanResonate && show.Phase == ComboPhase.Live && age >= 0f && age < Duration
            ? Duration - age
            : 0f;
}

public sealed class StormEchoUse
{
    private float? preview;
    private float? taken;

    public bool Spent => taken.HasValue;
    public void Preview(float now) => preview = now;
    public void CancelPreview() => preview = null;
    public float? FoldedAt(float now) => taken ?? (preview.HasValue && now - preview.Value < 0.16f ? preview : null);
    public void Consume(float now) => taken ??= FoldedAt(now) ?? now;
    public void Discard() => taken = float.NegativeInfinity;
}

public sealed class ComboCastRecord
{
    public ushort PeerId { get; }
    public string Scene { get; }
    public ComboInputData Start { get; }
    public float At { get; }
    public bool Used { get; set; }
    public ushort PendingWebPartner { get; set; } = ushort.MaxValue;
    public uint PendingWebLinkToken { get; set; }
    public bool WoveWeb { get; set; }
    public ComboCastRecord? NailStorm { get; set; }
    public int UsedNailsMask { get; set; }
    public ComboAction State { get; set; }
    public float ChangedAt { get; set; }
    public float ExtendedAt { get; set; } = float.NegativeInfinity;
    public Vector2 End { get; set; }
    public int[]? SpearSamples { get; set; }

    public bool Throwing(float now) => SpearSamples is [.., > 0] && now - At <= SpearFlightRules.MaxMillis * 0.001f;
    public bool Storming => State is ComboAction.Storm or ComboAction.Extend;
    public Vector2 Eye => State == ComboAction.StormEnd ? End : Start.Position;
    public float StartedAt => Start.EchoDelay is { } d ? At - d : At;

    public ComboCastRecord(ushort peerId, string scene, ComboInputData start, float at)
    {
        PeerId = peerId;
        Scene = scene ?? "";
        Start = start;
        At = at;
        State = start.Action;
        ChangedAt = at;
        End = start.Position;
        SpearSamples = start.SpearSamples;
    }

    public float EntryUntil(float? startedAt) => Storming
        ? float.PositiveInfinity
        : State == ComboAction.StormEnd ? SilkComboEngine.EchoUntil(ChangedAt, startedAt) : float.NegativeInfinity;

    public bool Matches(ushort peerId, uint serial) => PeerId == peerId && Start.Serial == serial;

    public bool Apply(ComboInputData signal, float at)
    {
        if (State is ComboAction.Cancel or ComboAction.DartEnd or ComboAction.StormEnd) return false;
        switch (signal.Action)
        {
            case ComboAction.Silk when !Used && SpearSamples is [.., > 0] && signal.SpearSamples is { } next &&
                next.Length > SpearSamples.Length:
                for (int i = 0; i < SpearSamples.Length; i++)
                    if (next[i] != SpearSamples[i]) return false;
                SpearSamples = next;
                return true;

            case ComboAction.Extend when Start.Action == ComboAction.Storm && at > ExtendedAt:
                ExtendedAt = at;
                break;

            case ComboAction.StormEnd when Start.Action == ComboAction.Storm:
                End = signal.Position;
                break;

            case ComboAction.Cancel:
                break;

            case ComboAction.DartEnd when Start.Action == ComboAction.Dart &&
                Vector2.DistanceSquared(Start.Position, signal.Position) <= 32f * 32f:
                End = signal.Position;
                break;

            default:
                return false;
        }
        State = signal.Action;
        ChangedAt = at;
        return true;
    }
}

public readonly struct ComboPairRecord
{
    public ComboCastRecord A { get; }
    public ComboCastRecord B { get; }
    public ComboForm Form { get; }
    public Vector2 Entry { get; }
    public Vector2 Eye { get; }
    public bool EchoTwin { get; }

    public ComboPairRecord(ComboCastRecord a, ComboCastRecord b, ComboForm form, Vector2 entry = default, Vector2 eye = default, bool echoTwin = false)
    {
        A = a;
        B = b;
        Form = form;
        Entry = entry;
        Eye = eye;
        EchoTwin = echoTwin;
    }

    public bool FoldEcho(float age) => EchoTwin && (!A.Storming || age >= SilkComboEngine.EchoTwinDuration);
    public bool Cancelled =>
        A.State == ComboAction.Cancel ||
        B.State == ComboAction.Cancel ||
        (Form == ComboForm.RuneSurge && !RuneSurgeRules.Overlaps(A, B));

    public bool Grow => !EchoTwin && MathF.Abs(A.ExtendedAt - B.ExtendedAt) <= SilkComboEngine.Window;
    public bool FinalWave => !EchoTwin && A.State == ComboAction.StormEnd && B.State == ComboAction.StormEnd &&
        MathF.Abs(A.ChangedAt - B.ChangedAt) <= 0.3f;
    public byte EndedStorm => A.State == ComboAction.StormEnd ? (byte)1 : B.State == ComboAction.StormEnd ? (byte)2 : (byte)0;
}

/// <summary>
/// Host-authoritative matcher for all 8 Phase 3 Silk Combos (Twin Storm/Corridor + Storm Echo,
/// Pierce, Spiral Lance, Storm Guard, Rune Surge, Double Stitch, Silk Web, Sever).
/// Strictly excludes upstream-disabled Crosscut and isolates pairings by scene name.
/// </summary>
public sealed class SilkComboEngine
{
    public const float Window = 0.5f;
    public const float StormRadius = 2.5f;
    public const float EchoDuration = 0.8f;
    public const float EchoGrace = 0.45f;
    public const float EchoTwinDuration = 0.46f;
    public const float StormInterval = 0.28f;
    public const float WebRadius = 0.065f;
    public const float WebDuration = 3.0f;

    private readonly List<ComboCastRecord> casts = new();
    private readonly Dictionary<(ushort, ushort), float> severCooldown = new();
    private readonly Dictionary<ushort, uint> latestStorm = new();
    private readonly HashSet<ushort> spentStormPeers = new();
    private uint nextToken;

    public IReadOnlyList<ComboCastRecord> Casts => casts;

    public uint NextToken()
    {
        uint t = ++nextToken;
        return t == 0 ? ++nextToken : t;
    }

    public static float EchoUntil(float ended, float? startedAt)
    {
        float until = ended + EchoDuration;
        if (!startedAt.HasValue) return until;
        return startedAt.Value < until ? MathF.Max(until, startedAt.Value + EchoGrace) : float.NegativeInfinity;
    }

    public bool Superseded(ushort peerId, uint serial) =>
        latestStorm.TryGetValue(peerId, out uint latest) && latest > serial;

    public bool NoteStorm(ushort peerId, uint serial)
    {
        if (latestStorm.TryGetValue(peerId, out uint latest) && serial <= latest) return false;
        latestStorm[peerId] = serial;
        spentStormPeers.Remove(peerId);
        for (int i = 0; i < casts.Count; i++)
        {
            var prior = casts[i];
            if (prior.PeerId == peerId && !prior.Used && prior.Start.Action == ComboAction.Storm && prior.Start.Serial < serial)
                prior.State = ComboAction.Cancel;
        }
        return true;
    }

    public bool CanEnterStorm(ushort peerId, bool isHost)
    {
        if (!isHost) return !spentStormPeers.Contains(peerId);
        for (int i = 0; i < casts.Count; i++)
            if (casts[i].PeerId == peerId && !casts[i].Used && casts[i].Storming) return true;
        return false;
    }

    public void ObserveStormUse(ComboShowData show, Func<ushort, bool> stillCasting)
    {
        if (show.LiveStorm)
        {
            NoteStorm(show.FirstPeer, show.FirstCast);
            if (!show.FromEcho) NoteStorm(show.SecondPeer, show.SecondCast);
        }
        if (show.FromEcho)
        {
            if (show.LiveStorm && show.Mask == 0 && !Superseded(show.FirstPeer, show.FirstCast) && stillCasting(show.FirstPeer))
                spentStormPeers.Add(show.FirstPeer);
            return;
        }
        if (show.LinkedWeb || show.NailWeb || show.WebImpact || show.Phase != ComboPhase.Live) return;
        if (show.Form == ComboForm.RuneSurge)
        {
            if (show.Mask == 0 && show.Runes is not { Length: > 0 } && stillCasting(show.FirstPeer))
                spentStormPeers.Add(show.FirstPeer);
            return;
        }
        if (show.Form == ComboForm.DoubleStitch)
        {
            if (stillCasting(show.SecondPeer)) spentStormPeers.Add(show.SecondPeer);
            return;
        }
        if (stillCasting(show.FirstPeer)) spentStormPeers.Add(show.FirstPeer);
        if (stillCasting(show.SecondPeer)) spentStormPeers.Add(show.SecondPeer);
    }

    public void ReleaseStorms(Func<ushort, bool> stillCasting)
    {
        spentStormPeers.RemoveWhere(p => !stillCasting(p));
    }

    public void Clear()
    {
        casts.Clear();
        severCooldown.Clear();
        latestStorm.Clear();
        spentStormPeers.Clear();
    }

    public void Forget(ushort peerId)
    {
        casts.RemoveAll(c => c.PeerId == peerId);
        latestStorm.Remove(peerId);
        spentStormPeers.Remove(peerId);
    }

    public bool Accept(ushort peerId, string scene, ComboInputData input, float now, ushort linkedPartnerId = ushort.MaxValue, uint linkedToken = 0)
    {
        if (peerId == ushort.MaxValue || input.Serial == 0 || string.IsNullOrEmpty(scene)) return false;
        if (input.EchoDelay is { } d && (!input.CanEcho || d < 0f || d > EchoGrace)) return false;
        if ((input.IsStitch || input.IsRage || input.IsNails) && (input.Action != ComboAction.Silk || input.IsSpear))
            return false;
        if (input.SpearSamples != null && (input.Action != ComboAction.Silk || !SpearFlightRules.IsValid(input.SpearSamples)))
            return false;

        Expire(now);
        bool isWind = input.Action is ComboAction.Storm or ComboAction.Extend or ComboAction.StormEnd;
        if (isWind && Superseded(peerId, input.Serial)) return false;

        for (int i = 0; i < casts.Count; i++)
        {
            if (casts[i].Matches(peerId, input.Serial))
                return casts[i].Apply(input, now);
        }

        if (input.Action > ComboAction.Dash) return false;
        if (casts.Count >= 128) return false;

        for (int i = 0; i < casts.Count; i++)
        {
            var prior = casts[i];
            if (prior.PeerId != peerId || prior.Used || !prior.Storming) continue;
            if (prior.Start.Serial > input.Serial) return false;
            prior.State = ComboAction.Cancel;
        }
        if (isWind) NoteStorm(peerId, input.Serial);

        var rec = new ComboCastRecord(peerId, scene, input, now);
        if (input.CanWeave && linkedPartnerId != ushort.MaxValue && linkedPartnerId != peerId &&
            linkedToken != 0 && input.LinkToken == linkedToken)
        {
            rec.PendingWebPartner = linkedPartnerId;
            rec.PendingWebLinkToken = linkedToken;
        }
        casts.Add(rec);
        return true;
    }

    public ComboShowData? TakeLinkedWeb(Func<ushort, (ushort Partner, uint LinkToken)> currentLink)
    {
        for (int i = 0; i < casts.Count; i++)
        {
            var cast = casts[i];
            if (cast.PendingWebPartner == ushort.MaxValue || cast.PendingWebLinkToken == 0) continue;
            ushort partner = cast.PendingWebPartner;
            uint linkToken = cast.PendingWebLinkToken;
            cast.PendingWebPartner = ushort.MaxValue;
            cast.PendingWebLinkToken = 0;

            if (cast.Used || cast.State == ComboAction.Cancel) continue;
            var cur = currentLink(cast.PeerId);
            if (cur.Partner != partner || cur.LinkToken != linkToken) continue;

            cast.WoveWeb = true;
            if (cast.Start.Action == ComboAction.Silk && !cast.Start.IsSpear &&
                !cast.Start.IsStitch && !cast.Start.IsRage && !cast.Start.IsNails)
                cast.Used = true;

            return new ComboShowData(
                NextToken(), 1, ComboForm.Web, ComboPhase.Live, mask: 1,
                cast.PeerId, partner, cast.Start.Serial, linkToken,
                cast.Start.Position, default, default, default,
                WebRadius, WebDuration);
        }
        return null;
    }

    public ComboPairRecord? PairNail(
        ushort peerId,
        string scene,
        NailContactData hit,
        float now,
        Vector2 enemyCentre,
        Func<ushort, ushort, ComboLink> getLink,
        Func<ComboCastRecord, Vector2?> getWindEye)
    {
        if (hit.Index is < 1 or > 3) return null;
        for (int i = 0; i < casts.Count; i++)
        {
            var nails = casts[i];
            if (nails.PeerId != peerId || nails.Scene != scene || !nails.Start.IsNails || nails.Start.Serial != hit.Serial)
                continue;
            if (nails.State == ComboAction.Cancel || now < nails.At || now - nails.At > DoubleStitchRules.Lifetime ||
                (nails.UsedNailsMask & (1 << hit.Index)) != 0)
                return null;

            ComboCastRecord? best = null;
            Vector2 bestEye = default;
            bool bestLinked = false;

            for (int j = 0; j < casts.Count; j++)
            {
                var storm = casts[j];
                if (storm.PeerId == peerId || storm.Scene != scene || !storm.Storming || now < storm.At) continue;
                if (nails.NailStorm != null ? storm != nails.NailStorm : storm.Used) continue;
                var rel = getLink(peerId, storm.PeerId);
                if (rel == ComboLink.Blocked || getWindEye(storm) is not { } eye) continue;
                if (!DoubleStitchRules.Flanks(hit, enemyCentre, eye)) continue;
                bool paired = rel == ComboLink.Linked;
                if (best != null && (paired != bestLinked ? bestLinked :
                    Vector2.DistanceSquared(hit.Point, eye) >= Vector2.DistanceSquared(hit.Point, bestEye)))
                    continue;
                best = storm;
                bestEye = eye;
                bestLinked = paired;
            }
            if (best == null) return null;
            nails.Used = best.Used = true;
            nails.NailStorm = best;
            nails.UsedNailsMask |= 1 << hit.Index;
            return new ComboPairRecord(nails, best, ComboForm.DoubleStitch, entry: bestEye);
        }
        return null;
    }

    public ComboPairRecord? Match(
        float now,
        bool allowWebAndSever,
        Func<ushort, ushort, ComboLink> getLink,
        Func<ushort, bool>? stillCasting = null,
        Func<ComboCastRecord, ComboCastRecord, Vector2, bool>? lanceOpen = null,
        Func<ComboCastRecord, ComboCastRecord, bool>? guardOpen = null,
        Func<ComboCastRecord, ComboCastRecord, bool>? runeOpen = null,
        Func<ComboCastRecord, ComboCastRecord, ComboLink>? echoLink = null)
    {
        Expire(now, stillCasting);
        ComboPairRecord? best = null;
        int bestRank = -1;
        float nearest = float.PositiveInfinity;

        for (int i = 0; i < casts.Count; i++)
        {
            var a = casts[i];
            if (a.Used || a.State == ComboAction.Cancel) continue;
            for (int j = i + 1; j < casts.Count; j++)
            {
                var b = casts[j];
                if (b.Used || b.State == ComboAction.Cancel || a.PeerId == b.PeerId || a.Scene != b.Scene) continue;

                bool together = MathF.Abs(a.At - b.At) <= Window;
                bool guard = (a.Start.IsStitch && b.Storming) || (b.Start.IsStitch && a.Storming);
                bool rage = (a.Start.IsRage && b.Start.Action == ComboAction.Storm) ||
                            (b.Start.IsRage && a.Start.Action == ComboAction.Storm);
                bool twins = a.Start.Action == ComboAction.Storm && b.Start.Action == ComboAction.Storm;

                if (!together && !guard && !rage && !twins &&
                    !((a.State == ComboAction.DartEnd || a.SpearSamples != null) && b.Start.Action == ComboAction.Storm) &&
                    !((b.State == ComboAction.DartEnd || b.SpearSamples != null) && a.Start.Action == ComboAction.Storm))
                    continue;

                bool echoTwin = twins && !(a.Storming && b.Storming);
                var (wind, echo) = a.Storming ? (a, b) : (b, a);
                if (echoTwin && (!wind.Storming || wind.At < echo.ChangedAt ||
                    wind.At >= echo.EntryUntil(wind.StartedAt) || HasLivePartner(wind, getLink)))
                    continue;

                float distSq = echoTwin
                    ? Vector2.DistanceSquared(wind.Start.Position, echo.End)
                    : Vector2.DistanceSquared(a.Start.Position, b.Start.Position);

                var rel = echoTwin && echoLink != null ? echoLink(wind, echo) : getLink(a.PeerId, b.PeerId);
                if (rel == ComboLink.Blocked) continue;
                bool paired = rel == ComboLink.Linked;

                Vector2 entry = default, eye = default;
                ComboForm? candidate;
                if (guard && CanGuard(a, b, now, distSq, paired, guardOpen))
                    candidate = ComboForm.StormGuard;
                else if (rage && RuneSurgeRules.CanPair(a, b, distSq, paired, runeOpen))
                    candidate = ComboForm.RuneSurge;
                else
                    candidate = Select(a, b, distSq, paired, allowWebAndSever && together && !a.Throwing(now) && !b.Throwing(now),
                        lanceOpen, out entry, out eye);

                if (!candidate.HasValue) continue;
                var form = candidate.Value;
                if (form == ComboForm.Web && (a.WoveWeb || b.WoveWeb || a.PendingWebLinkToken != 0 || b.PendingWebLinkToken != 0))
                    continue;
                if (form is ComboForm.Pierce or ComboForm.Lance)
                {
                    var src = a.Start.Action == ComboAction.Storm ? b : a;
                    distSq = Vector2.DistanceSquared(src.Start.Position, eye);
                }

                int rank = (paired ? 3 : 0) + (form == ComboForm.Web ? 0 : 1);
                if (rank < bestRank || (rank == bestRank && distSq >= nearest)) continue;
                if (form == ComboForm.Sever && severCooldown.TryGetValue(PairKey(a.PeerId, b.PeerId), out float until) &&
                    MathF.Max(a.At, b.At) < until)
                    continue;

                best = echoTwin
                    ? new ComboPairRecord(wind, echo, form, default, echo.End, echoTwin: true)
                    : new ComboPairRecord(a, b, form, entry, eye, echoTwin: false);
                bestRank = rank;
                nearest = distSq;
            }
        }

        if (best is { } pair)
        {
            if (pair.Form == ComboForm.Web && (pair.A.Start.IsNails || pair.B.Start.IsNails))
            {
                pair.A.WoveWeb = pair.B.WoveWeb = true;
                pair.A.Used = !pair.A.Start.IsNails && !pair.A.Storming;
                pair.B.Used = !pair.B.Start.IsNails && !pair.B.Storming;
            }
            else
            {
                pair.A.Used = pair.B.Used = true;
            }
            if (pair.Form == ComboForm.Sever)
                severCooldown[PairKey(pair.A.PeerId, pair.B.PeerId)] = MathF.Max(pair.A.At, pair.B.At) + 4.0f;
        }
        return best;
    }

    private void Expire(float now, Func<ushort, bool>? stillCasting = null)
    {
        for (int i = casts.Count - 1; i >= 0; i--)
        {
            var cast = casts[i];
            if (cast.Start.IsNails && now - cast.At <= DoubleStitchRules.Lifetime + 1f) continue;
            if (cast.State == ComboAction.StormEnd && now - cast.ChangedAt <= EchoDuration + EchoGrace + 1f) continue;
            if (now - cast.ChangedAt <= (cast.Used ? 6f : Window + 1f)) continue;
            if (!cast.Used && cast.Storming && (stillCasting == null || stillCasting(cast.PeerId))) continue;
            casts.RemoveAt(i);
        }
    }

    private bool HasLivePartner(ComboCastRecord wind, Func<ushort, ushort, ComboLink> getLink)
    {
        for (int i = 0; i < casts.Count; i++)
        {
            var other = casts[i];
            if (wind.PeerId != other.PeerId && other.Scene == wind.Scene && !other.Used && other.Storming &&
                getLink(wind.PeerId, other.PeerId) != ComboLink.Blocked)
                return true;
        }
        return false;
    }

    private static bool CanGuard(ComboCastRecord a, ComboCastRecord b, float now, float distSq, bool linked,
        Func<ComboCastRecord, ComboCastRecord, bool>? guardOpen)
    {
        var (wind, stitch) = a.Storming ? (a, b) : (b, a);
        return wind.At <= stitch.At && now - stitch.At < StormGuardRules.Window &&
            (distSq <= 36f || (linked && stitch.Start.LinkToken != 0)) &&
            (guardOpen == null || guardOpen(wind, stitch));
    }

    private static (ushort, ushort) PairKey(ushort a, ushort b) => a < b ? (a, b) : (b, a);

    private static ComboForm? Select(
        ComboCastRecord a,
        ComboCastRecord b,
        float distSq,
        bool linked,
        bool allowWebAndSever,
        Func<ComboCastRecord, ComboCastRecord, Vector2, bool>? lanceOpen,
        out Vector2 entry,
        out Vector2 eye)
    {
        entry = eye = default;
        var x = a.Start;
        var y = b.Start;

        if (x.Action == ComboAction.Dash || y.Action == ComboAction.Dash)
        {
            return x.Action == y.Action && allowWebAndSever && linked && x.FacingRight != y.FacingRight &&
                (x.FacingRight ? x.Position.X > y.Position.X : x.Position.X < y.Position.X)
                ? ComboForm.Sever
                : null;
        }
        if (x.Action == ComboAction.Storm && y.Action == ComboAction.Storm)
            return distSq <= 36f ? ComboForm.Storm : ComboForm.Corridor;

        if (a.SpearSamples != null || b.SpearSamples != null)
        {
            var (spear, storm) = a.SpearSamples != null ? (a, b) : (b, a);
            if (storm.Start.Action == ComboAction.Storm && SpearFlightRules.Enters(spear, storm, out entry) &&
                (lanceOpen == null || lanceOpen(spear, storm, entry)))
            {
                eye = SpearFlightRules.EntryEye(spear, storm, entry);
                return ComboForm.Lance;
            }
        }

        if (x.Action == ComboAction.Dart || y.Action == ComboAction.Dart)
        {
            if ((x.Action == ComboAction.Dart && a.State != ComboAction.DartEnd) ||
                (y.Action == ComboAction.Dart && b.State != ComboAction.DartEnd))
                return null;
            var (dart, storm) = x.Action == ComboAction.Dart ? (a, b) : (b, a);
            if (storm.Start.Action == ComboAction.Storm && EntersStorm(dart, storm, out entry, out eye))
                return ComboForm.Pierce;
        }

        return allowWebAndSever ? ComboForm.Web : null;
    }

    private static bool EntersStorm(ComboCastRecord dart, ComboCastRecord storm, out Vector2 entry, out Vector2 eye)
    {
        entry = default;
        eye = storm.Start.Position;
        float duration = dart.ChangedAt - dart.At;
        if (duration <= 0f) return false;

        bool Crosses(Vector2 centre, float start, float until, out Vector2 point)
        {
            point = default;
            float from = MathF.Max(0f, (start - dart.At) / duration);
            float to = MathF.Min(1f, (until - dart.At) / duration);
            return from < to && ThroughStorm(
                Vector2.Lerp(dart.Start.Position, dart.End, from),
                Vector2.Lerp(dart.Start.Position, dart.End, to),
                centre, out point);
        }

        float until = storm.EntryUntil(dart.StartedAt);
        if (storm.Storming || storm.End == eye) return Crosses(eye, storm.At, until, out entry);
        if (Crosses(eye, storm.At, storm.ChangedAt, out entry)) return true;
        eye = storm.End;
        return Crosses(eye, storm.ChangedAt, until, out entry);
    }

    public static bool ThroughStorm(Vector2 a, Vector2 b, Vector2 centre, out Vector2 entry)
    {
        entry = default;
        var delta = b - a;
        float length = delta.Length();
        if (length < 0.01f) return false;
        var dir = delta / length;
        float along = Vector2.Dot(centre - a, dir);
        float chord = StormRadius * StormRadius - Vector2.DistanceSquared(a + along * dir, centre);
        if (chord <= 0f) return false;
        float half = MathF.Sqrt(chord);
        float begin = MathF.Max(0f, along - half);
        if (MathF.Min(length, along + half) - begin < 0.0001f) return false;
        entry = a + begin * dir;
        return true;
    }
}
