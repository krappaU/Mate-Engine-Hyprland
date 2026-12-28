using System;
using System.Diagnostics;
using System.Threading;

/// <summary>
/// What the avatar can react to besides its animator states (AvatarRandomMessages listens), and when the user last did
/// something, for idle lines and "welcome back".
/// </summary>
public static class AvatarReactionEvents
{
    public const string HeadPat = "headpat";
    public const string LowerBodyHover = "lowerbody";
    public const string HandHold = "hand";
    /// <summary>She took something to eat or drink; what it is follows ("fed:a smoothie").</summary>
    public const string Fed = "fed:";

    /// <summary>A cursor interaction (<see cref="HeadPat"/>, ...). Raised on the main thread.</summary>
    public static event Action<string> Interaction;

    public static void RaiseInteraction(string kind) => Interaction?.Invoke(kind);

    static readonly Stopwatch clock = Stopwatch.StartNew();
    static long lastActivityMs;

    /// <summary>The user did something (moved the pointer, typed, focused a window). Any thread.</summary>
    public static void Activity() => Interlocked.Exchange(ref lastActivityMs, clock.ElapsedMilliseconds);

    /// <summary>Seconds since <see cref="Activity"/>.</summary>
    public static double IdleSeconds => (clock.ElapsedMilliseconds - Interlocked.Read(ref lastActivityMs)) / 1000.0;
}
