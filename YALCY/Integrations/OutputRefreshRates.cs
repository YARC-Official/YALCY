using System;
using System.Threading;

namespace YALCY.Integrations;

internal static class OutputRefreshRates
{
    private static int _networkDmx = 44, _serialDmx = 44, _hue = 20, _openRgb = 60;
    internal static int NormalizeDmx(int fps) => Math.Clamp(fps, 10, 44);
    internal static int NormalizeHue(int fps) => Math.Clamp(fps, 10, 50);
    internal static int NormalizeOpenRgb(int fps) => Math.Clamp(fps, 10, 60);
    internal static int NetworkDmx { get => Volatile.Read(ref _networkDmx); set => Volatile.Write(ref _networkDmx, NormalizeDmx(value)); }
    internal static int SerialDmx { get => Volatile.Read(ref _serialDmx); set => Volatile.Write(ref _serialDmx, NormalizeDmx(value)); }
    internal static int Hue { get => Volatile.Read(ref _hue); set => Volatile.Write(ref _hue, NormalizeHue(value)); }
    internal static int OpenRgb { get => Volatile.Read(ref _openRgb); set => Volatile.Write(ref _openRgb, NormalizeOpenRgb(value)); }
    internal static int HueIntervalMs => (int)Math.Ceiling(1000.0 / Hue);
    internal static int OpenRgbIntervalMs => (int)Math.Ceiling(1000.0 / OpenRgb);
}
