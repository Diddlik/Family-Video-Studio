using System.Globalization;

namespace FamilyVideoStudio.Core;

/// <summary>Time formats for messages and the user interface. Concert time is counted in frames.</summary>
public static class TimeFormat
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Exact position, e.g. "0:02,00" or "-0:01,20".</summary>
    public static string Clock(int frame, int fps)
    {
        var seconds = frame / (double)Math.Max(1, fps);
        var sign = seconds < 0 ? "-" : "";
        seconds = Math.Abs(seconds);
        var minutes = (int)(seconds / 60);
        return $"{sign}{minutes}:{(seconds - minutes * 60).ToString("00.00", German)}";
    }

    /// <summary>Seconds with two decimals, e.g. "4,00".</summary>
    public static string Seconds(int frame, int fps) => (frame / (double)Math.Max(1, fps)).ToString("0.00", German);

    /// <summary>Span in seconds, e.g. "4,00–6,00 s".</summary>
    public static string SecondsSpan(int startFrame, int endFrame, int fps) => $"{Seconds(startFrame, fps)}–{Seconds(endFrame, fps)} s";

    /// <summary>Short display on the timeline, e.g. "2,0 s" or "1:02,3".</summary>
    public static string Short(int frame, int fps)
    {
        var neg = frame < 0 ? "−" : "";
        var sec = Math.Abs(frame) / (double)Math.Max(1, fps);
        if (sec < 60)
            return $"{neg}{sec.ToString("0.0", German)} s";
        var mins = (int)(sec / 60);
        var rem = sec - mins * 60;
        return $"{neg}{mins}:{rem.ToString("00.0", German)}";
    }

    /// <summary>Frame-exact timecode for the zoomed-in timeline, e.g. "1:02:12" (minutes:seconds:frames) or "1:01:00:24".</summary>
    public static string Timecode(int frame, int fps)
    {
        fps = Math.Max(1, fps);
        var sign = frame < 0 ? "−" : "";
        frame = Math.Abs(frame);
        var totalSeconds = frame / fps;
        var frames = frame % fps;
        var hours = totalSeconds / 3600;
        var minutes = totalSeconds / 60 % 60;
        var seconds = totalSeconds % 60;
        return hours > 0
            ? $"{sign}{hours}:{minutes:00}:{seconds:00}:{frames:00}"
            : $"{sign}{minutes}:{seconds:00}:{frames:00}";
    }
}
