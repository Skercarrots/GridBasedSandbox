using System.Text;
using UnityEngine;

/// <summary>
/// Zero-allocation numeric formatting helpers for appending floats onto StringBuilders.
/// </summary>
public static class UIStringFormat
{
    public static void AppendFixed1(StringBuilder sb, float value, bool showPlus = false)
    {
        int scaled = Mathf.RoundToInt(value * 10f);
        if (scaled < 0)
        {
            sb.Append('-');
            scaled = -scaled;
        }
        else if (showPlus && scaled > 0)
        {
            sb.Append('+');
        }

        int whole = scaled / 10;
        int tenths = scaled % 10;
        sb.Append(whole).Append('.').Append(tenths);
    }

    public static void AppendFixed2(StringBuilder sb, float value, bool showPlus = false)
    {
        int scaled = Mathf.RoundToInt(value * 100f);
        if (scaled < 0)
        {
            sb.Append('-');
            scaled = -scaled;
        }
        else if (showPlus && scaled > 0)
        {
            sb.Append('+');
        }

        int whole = scaled / 100;
        int frac = scaled % 100;
        sb.Append(whole).Append('.');
        if (frac < 10)
            sb.Append('0');
        sb.Append(frac);
    }
}
