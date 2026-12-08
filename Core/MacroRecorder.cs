using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace KeyboardTyper;

internal sealed class MacroRecordOptions
{
    internal bool RecordDelays { get; set; } = true;
    internal int MinGapMs { get; set; } = 25;
    internal int FixedGapMs { get; set; } = 50;
    internal int MaxDelayMs { get; set; } = 30_000;
    internal int HoldThresholdMs { get; set; } = 220;
    internal bool IncludeMouse { get; set; } = true;
    internal ClickCoordinate MouseCoordinate { get; set; } = ClickCoordinate.Screen;
    internal Keys StopKey { get; set; } = Keys.Escape;
}

internal readonly struct RecordedInputEvent(
    TriggerKind kind,
    bool down,
    long timestampMs,
    Keys key = Keys.None,
    TriggerButton button = TriggerButton.Left,
    Point? point = null)
{
    internal TriggerKind Kind { get; } = kind;
    internal bool Down { get; } = down;
    internal long TimestampMs { get; } = timestampMs;
    internal Keys Key { get; } = MacroKeys.Normalize(key);
    internal TriggerButton Button { get; } = button;
    internal Point? Point { get; } = point;
}

/// <summary>
/// Converts raw physical keyboard/mouse press-release events into clean, editable macro steps.
/// Inspired by Logitech OMM's inline keystroke capture, extended to full multi-step sequences.
/// </summary>
internal sealed class MacroRecorder
{
    private readonly MacroRecordOptions options;
    private readonly List<RecordedInputEvent> events = [];
    private readonly HashSet<(TriggerKind, Keys, TriggerButton)> downInputs = [];

    internal MacroRecorder(MacroRecordOptions? options = null)
    {
        this.options = options ?? new MacroRecordOptions();
    }

    internal int RawEventCount => events.Count;
    internal bool StopRequested { get; private set; }

    internal bool Record(TriggerHooks.TriggerEvent input, Point? point, long timestampMs)
    {
        if (StopRequested)
            return false;
        if (input.Kind == TriggerKind.Key)
        {
            var key = MacroKeys.Normalize(input.Key);
            if (options.StopKey != Keys.None && key == options.StopKey)
            {
                if (input.Down)
                    StopRequested = true;
                return false;
            }
            if (!MacroKeys.IsSupported(key))
                return false;
            var id = (TriggerKind.Key, key, TriggerButton.Left);
            if (input.Down)
            {
                if (!downInputs.Add(id))
                    return false;
            }
            else if (!downInputs.Remove(id))
                return false;

            events.Add(new RecordedInputEvent(TriggerKind.Key, input.Down, timestampMs, key: key));
            return true;
        }

        if (input.Kind == TriggerKind.MouseButton)
        {
            if (!options.IncludeMouse)
                return false;
            if (input.Button is TriggerButton.WheelUp or TriggerButton.WheelDown)
            {
                if (!input.Down)
                    return false;
                events.Add(new RecordedInputEvent(TriggerKind.MouseButton, true, timestampMs,
                    button: input.Button, point: point));
                return true;
            }
            if (!TryToClickButton(input.Button, out _))
                return false;
            var id = (TriggerKind.MouseButton, Keys.None, input.Button);
            if (input.Down)
            {
                if (!downInputs.Add(id))
                    return false;
            }
            else if (!downInputs.Remove(id))
                return false;

            events.Add(new RecordedInputEvent(TriggerKind.MouseButton, input.Down, timestampMs,
                button: input.Button, point: point));
            return true;
        }

        return false;
    }

    internal List<MacroStep> BuildSteps()
    {
        var steps = new List<MacroStep>();
        if (events.Count == 0)
            return steps;

        // Track which events have been consumed by smart folding (chords, taps, clicks, drags).
        var consumed = new bool[events.Count];
        var activeModifiers = new List<(int DownIndex, Keys Key, Modifiers Mod)>();
        var modifierUsedInChord = new HashSet<int>();
        long? lastEmittedTime = null;

        void AppendGap(long currentTime)
        {
            if (lastEmittedTime is null)
                return;
            int gap;
            if (options.RecordDelays)
            {
                long raw = Math.Max(0, currentTime - lastEmittedTime.Value);
                if (raw < options.MinGapMs)
                    return;
                gap = (int)Math.Min(options.MaxDelayMs, raw);
            }
            else
            {
                gap = Math.Max(0, options.FixedGapMs);
                if (gap == 0)
                    return;
            }
            if (gap >= 1)
                steps.Add(new MacroStep { Kind = ActionKind.Wait, Milliseconds = gap });
        }

        for (int i = 0; i < events.Count; i++)
        {
            if (consumed[i])
                continue;
            var ev = events[i];

            if (ev.Kind == TriggerKind.Key)
            {
                if (MacroKeys.IsModifier(ev.Key))
                {
                    if (ev.Down)
                    {
                        // Look ahead to see if this modifier is ONLY used to modify one or more non-modifier key taps.
                        int releaseIdx = FindMatchingRelease(i, TriggerKind.Key, ev.Key, TriggerButton.Left);
                        if (releaseIdx > i && IsPureChordModifier(i, releaseIdx))
                        {
                            activeModifiers.Add((i, ev.Key, MacroKeys.ModifierOf(ev.Key)));
                            consumed[i] = true;
                            consumed[releaseIdx] = true;
                            continue;
                        }
                        // Otherwise emit as standalone tap/hold or down/up.
                        if (releaseIdx == i + 1)
                        {
                            AppendGap(ev.TimestampMs);
                            int holdMs = ComputeHold(ev.TimestampMs, events[releaseIdx].TimestampMs);
                            steps.Add(new MacroStep { Kind = ActionKind.Keys, Key = ev.Key, Hold = holdMs });
                            consumed[releaseIdx] = true;
                            lastEmittedTime = events[releaseIdx].TimestampMs;
                        }
                        else
                        {
                            AppendGap(ev.TimestampMs);
                            steps.Add(new MacroStep { Kind = ActionKind.KeyDown, Key = ev.Key });
                            lastEmittedTime = ev.TimestampMs;
                        }
                    }
                    else
                    {
                        AppendGap(ev.TimestampMs);
                        steps.Add(new MacroStep { Kind = ActionKind.KeyUp, Key = ev.Key });
                        lastEmittedTime = ev.TimestampMs;
                    }
                    continue;
                }

                // Prune any chord modifiers whose release index has already passed.
                activeModifiers.RemoveAll(m =>
                {
                    int rel = FindMatchingRelease(m.DownIndex, TriggerKind.Key, m.Key, TriggerButton.Left);
                    return rel >= 0 && rel < i;
                });

                if (ev.Down)
                {
                    int releaseIdx = FindMatchingRelease(i, TriggerKind.Key, ev.Key, TriggerButton.Left);
                    Modifiers chordMods = 0;
                    foreach (var m in activeModifiers)
                    {
                        int rel = FindMatchingRelease(m.DownIndex, TriggerKind.Key, m.Key, TriggerButton.Left);
                        if (rel > i)
                        {
                            chordMods |= m.Mod;
                            modifierUsedInChord.Add(m.DownIndex);
                        }
                    }

                    bool cleanSpan = releaseIdx > i && !HasOtherActionBetween(i, releaseIdx, consumed);
                    if (cleanSpan)
                    {
                        AppendGap(ev.TimestampMs);
                        int holdMs = ComputeHold(ev.TimestampMs, events[releaseIdx].TimestampMs);
                        steps.Add(new MacroStep
                        {
                            Kind = ActionKind.Keys,
                            Modifiers = chordMods,
                            Key = ev.Key,
                            Hold = holdMs,
                        });
                        consumed[releaseIdx] = true;
                        lastEmittedTime = events[releaseIdx].TimestampMs;
                    }
                    else
                    {
                        AppendGap(ev.TimestampMs);
                        steps.Add(new MacroStep { Kind = ActionKind.KeyDown, Key = ev.Key });
                        lastEmittedTime = ev.TimestampMs;
                    }
                }
                else
                {
                    AppendGap(ev.TimestampMs);
                    steps.Add(new MacroStep { Kind = ActionKind.KeyUp, Key = ev.Key });
                    lastEmittedTime = ev.TimestampMs;
                }
            }
            else if (ev.Kind == TriggerKind.MouseButton)
            {
                if (ev.Button is TriggerButton.WheelUp or TriggerButton.WheelDown)
                {
                    AppendGap(ev.TimestampMs);
                    var pt = ev.Point ?? Point.Empty;
                    steps.Add(new MacroStep
                    {
                        Kind = ActionKind.Wheel,
                        Coordinate = ClickCoordinate.Screen,
                        X = pt.X,
                        Y = pt.Y,
                        Delta = ev.Button == TriggerButton.WheelUp ? 120 : -120,
                    });
                    lastEmittedTime = ev.TimestampMs;
                    continue;
                }

                if (!TryToClickButton(ev.Button, out var clickButton))
                    continue;

                if (ev.Down)
                {
                    int releaseIdx = FindMatchingRelease(i, TriggerKind.MouseButton, Keys.None, ev.Button);
                    bool cleanSpan = releaseIdx > i && !HasOtherActionBetween(i, releaseIdx, consumed);
                    var downPt = ev.Point ?? Point.Empty;
                    if (cleanSpan)
                    {
                        var upPt = events[releaseIdx].Point ?? downPt;
                        int dx = Math.Abs(upPt.X - downPt.X);
                        int dy = Math.Abs(upPt.Y - downPt.Y);
                        long rawDur = Math.Max(0, events[releaseIdx].TimestampMs - ev.TimestampMs);
                        AppendGap(ev.TimestampMs);
                        if (clickButton == ClickButton.Left && options.MouseCoordinate == ClickCoordinate.Screen && (dx > 12 || dy > 12))
                        {
                            steps.Add(new MacroStep
                            {
                                Kind = ActionKind.Drag,
                                Coordinate = ClickCoordinate.Screen,
                                FromX = downPt.X,
                                FromY = downPt.Y,
                                X = upPt.X,
                                Y = upPt.Y,
                                Milliseconds = (int)Math.Min(options.MaxDelayMs, Math.Max(40, rawDur)),
                            });
                        }
                        else
                        {
                            int holdMs = ComputeHold(ev.TimestampMs, events[releaseIdx].TimestampMs);
                            steps.Add(new MacroStep
                            {
                                Kind = ActionKind.Click,
                                Button = clickButton,
                                Coordinate = options.MouseCoordinate,
                                X = options.MouseCoordinate == ClickCoordinate.CurrentPosition ? 0 : downPt.X,
                                Y = options.MouseCoordinate == ClickCoordinate.CurrentPosition ? 0 : downPt.Y,
                                Hold = holdMs,
                            });
                        }
                        consumed[releaseIdx] = true;
                        lastEmittedTime = events[releaseIdx].TimestampMs;
                    }
                    else
                    {
                        AppendGap(ev.TimestampMs);
                        steps.Add(new MacroStep
                        {
                            Kind = ActionKind.MouseDown,
                            Button = clickButton,
                            Coordinate = options.MouseCoordinate,
                            X = options.MouseCoordinate == ClickCoordinate.CurrentPosition ? 0 : downPt.X,
                            Y = options.MouseCoordinate == ClickCoordinate.CurrentPosition ? 0 : downPt.Y,
                        });
                        lastEmittedTime = ev.TimestampMs;
                    }
                }
                else
                {
                    var upPt = ev.Point ?? Point.Empty;
                    AppendGap(ev.TimestampMs);
                    steps.Add(new MacroStep
                    {
                        Kind = ActionKind.MouseUp,
                        Button = clickButton,
                        Coordinate = options.MouseCoordinate,
                        X = options.MouseCoordinate == ClickCoordinate.CurrentPosition ? 0 : upPt.X,
                        Y = options.MouseCoordinate == ClickCoordinate.CurrentPosition ? 0 : upPt.Y,
                    });
                    lastEmittedTime = ev.TimestampMs;
                }
            }
        }

        return steps.Where(step => step.IsValid()).ToList();
    }

    private int ComputeHold(long downTime, long upTime)
    {
        long elapsed = Math.Max(0, upTime - downTime);
        return elapsed >= options.HoldThresholdMs ? (int)Math.Min(options.MaxDelayMs, elapsed) : 0;
    }

    private int FindMatchingRelease(int downIndex, TriggerKind kind, Keys key, TriggerButton button)
    {
        for (int j = downIndex + 1; j < events.Count; j++)
        {
            var e = events[j];
            if (!e.Down && e.Kind == kind && e.Key == key && e.Button == button)
                return j;
        }
        return -1;
    }

    private bool IsPureChordModifier(int downIndex, int releaseIndex)
    {
        bool sawNonModifierKey = false;
        for (int j = downIndex + 1; j < releaseIndex; j++)
        {
            var e = events[j];
            if (e.Kind == TriggerKind.MouseButton)
                return false;
            if (e.Kind == TriggerKind.Key && !MacroKeys.IsModifier(e.Key))
            {
                sawNonModifierKey = true;
                if (e.Down)
                {
                    int keyRel = FindMatchingRelease(j, TriggerKind.Key, e.Key, TriggerButton.Left);
                    if (keyRel < 0 || keyRel > releaseIndex)
                        return false;
                }
            }
        }
        return sawNonModifierKey;
    }

    private bool HasOtherActionBetween(int downIndex, int releaseIndex, bool[] consumed)
    {
        for (int j = downIndex + 1; j < releaseIndex; j++)
        {
            if (consumed[j])
                continue;
            var e = events[j];
            if (e.Kind == TriggerKind.Key && MacroKeys.IsModifier(e.Key))
                continue;
            return true;
        }
        return false;
    }

    private static bool TryToClickButton(TriggerButton button, out ClickButton result)
    {
        switch (button)
        {
            case TriggerButton.Left: result = ClickButton.Left; return true;
            case TriggerButton.Right: result = ClickButton.Right; return true;
            case TriggerButton.Middle: result = ClickButton.Middle; return true;
            case TriggerButton.XButton1: result = ClickButton.XButton1; return true;
            case TriggerButton.XButton2: result = ClickButton.XButton2; return true;
            default: result = ClickButton.Left; return false;
        }
    }
}
