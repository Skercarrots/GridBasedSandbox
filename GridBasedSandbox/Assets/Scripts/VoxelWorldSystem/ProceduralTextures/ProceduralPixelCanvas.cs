using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

// ─────────────────────────────────────────────────────────────────────────────
//  ProceduralPixelCanvas — Pure C# RGBA32 pixel buffer with seamless wrapping,
//  upscaling, simple bitmap text rendering, and standalone PNG encoding.
//  Zero Unity runtime dependency so it works identically in Editor, runtime,
//  and headless .NET verification tests.
// ─────────────────────────────────────────────────────────────────────────────

public readonly struct Rgba32
{
    public readonly byte R, G, B, A;

    public Rgba32(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public static Rgba32 Rgb(int r, int g, int b) =>
        new Rgba32(ClampByte(r), ClampByte(g), ClampByte(b), 255);

    public static Rgba32 Lerp(Rgba32 a, Rgba32 b, float t)
    {
        if (t <= 0f) return a;
        if (t >= 1f) return b;
        return new Rgba32(
            (byte)(a.R + (b.R - a.R) * t + 0.5f),
            (byte)(a.G + (b.G - a.G) * t + 0.5f),
            (byte)(a.B + (b.B - a.B) * t + 0.5f),
            (byte)(a.A + (b.A - a.A) * t + 0.5f));
    }

    public Rgba32 Offset(int dr, int dg, int db) =>
        new Rgba32(ClampByte(R + dr), ClampByte(G + dg), ClampByte(B + db), A);

    public Rgba32 Scale(float factor) =>
        new Rgba32(
            ClampByte((int)(R * factor + 0.5f)),
            ClampByte((int)(G * factor + 0.5f)),
            ClampByte((int)(B * factor + 0.5f)),
            A);

    public float Luminance => (0.2126f * R + 0.7152f * G + 0.0722f * B) / 255f;

    private static byte ClampByte(int v) => (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
}

public sealed class ProceduralPixelCanvas
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Rgba { get; }

    public ProceduralPixelCanvas(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Rgba = new byte[Width * Height * 4];
    }

    public void Fill(Rgba32 color)
    {
        for (int i = 0; i < Rgba.Length; i += 4)
        {
            Rgba[i] = color.R;
            Rgba[i + 1] = color.G;
            Rgba[i + 2] = color.B;
            Rgba[i + 3] = color.A;
        }
    }

    public void SetPixel(int x, int y, Rgba32 color)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        int idx = (y * Width + x) * 4;
        Rgba[idx] = color.R;
        Rgba[idx + 1] = color.G;
        Rgba[idx + 2] = color.B;
        Rgba[idx + 3] = color.A;
    }

    public void SetPixelWrapped(int x, int y, Rgba32 color)
    {
        int wx = Mod(x, Width);
        int wy = Mod(y, Height);
        SetPixel(wx, wy, color);
    }

    public Rgba32 GetPixel(int x, int y)
    {
        int cx = x < 0 ? 0 : (x >= Width ? Width - 1 : x);
        int cy = y < 0 ? 0 : (y >= Height ? Height - 1 : y);
        int idx = (cy * Width + cx) * 4;
        return new Rgba32(Rgba[idx], Rgba[idx + 1], Rgba[idx + 2], Rgba[idx + 3]);
    }

    public Rgba32 GetPixelWrapped(int x, int y)
    {
        return GetPixel(Mod(x, Width), Mod(y, Height));
    }

    public void BlendPixel(int x, int y, Rgba32 color, float alpha)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        SetPixel(x, y, Rgba32.Lerp(GetPixel(x, y), color, alpha));
    }

    public void FillRect(int x, int y, int w, int h, Rgba32 color)
    {
        for (int py = y; py < y + h; py++)
        for (int px = x; px < x + w; px++)
            SetPixel(px, py, color);
    }

    public void StrokeRect(int x, int y, int w, int h, int thickness, Rgba32 color)
    {
        for (int t = 0; t < thickness; t++)
        {
            for (int px = x + t; px < x + w - t; px++)
            {
                SetPixel(px, y + t, color);
                SetPixel(px, y + h - 1 - t, color);
            }
            for (int py = y + t; py < y + h - t; py++)
            {
                SetPixel(x + t, py, color);
                SetPixel(x + w - 1 - t, py, color);
            }
        }
    }

    public void Blit(ProceduralPixelCanvas src, int dstX, int dstY)
    {
        for (int sy = 0; sy < src.Height; sy++)
        for (int sx = 0; sx < src.Width; sx++)
            SetPixel(dstX + sx, dstY + sy, src.GetPixel(sx, sy));
    }

    /// <summary>
    /// Alpha-composites <paramref name="src"/> onto a crisp sky-slate checkerboard backdrop.
    /// Used by preview contact sheets so cutout alpha pixels (A == 0) are immediately visible
    /// without altering the raw RGBA data baked into block atlases.
    /// </summary>
    public void BlitOverCheckerboard(ProceduralPixelCanvas src, int dstX, int dstY, int checkerSize = 6)
    {
        int cs = Math.Max(1, checkerSize);
        var bgA = Rgba32.Rgb(118, 166, 214); // Soft daylight sky tone (shows foliage silhouette clearly)
        var bgB = Rgba32.Rgb(98, 144, 192);

        for (int sy = 0; sy < src.Height; sy++)
        for (int sx = 0; sx < src.Width; sx++)
        {
            Rgba32 c = src.GetPixel(sx, sy);
            if (c.A >= 250)
            {
                SetPixel(dstX + sx, dstY + sy, new Rgba32(c.R, c.G, c.B, 255));
                continue;
            }

            bool even = (((sx / cs) + (sy / cs)) & 1) == 0;
            Rgba32 bg = even ? bgA : bgB;
            if (c.A == 0)
            {
                SetPixel(dstX + sx, dstY + sy, bg);
            }
            else
            {
                Rgba32 blended = Rgba32.Lerp(bg, c, c.A / 255f);
                SetPixel(dstX + sx, dstY + sy, new Rgba32(blended.R, blended.G, blended.B, 255));
            }
        }
    }

    public ProceduralPixelCanvas UpscaleNearest(int factor)
    {
        factor = Math.Max(1, factor);
        var dst = new ProceduralPixelCanvas(Width * factor, Height * factor);
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            Rgba32 c = GetPixel(x, y);
            dst.FillRect(x * factor, y * factor, factor, factor, c);
        }
        return dst;
    }

    public ProceduralPixelCanvas Tile(int repeatX, int repeatY)
    {
        var dst = new ProceduralPixelCanvas(Width * repeatX, Height * repeatY);
        for (int ry = 0; ry < repeatY; ry++)
        for (int rx = 0; rx < repeatX; rx++)
            dst.Blit(this, rx * Width, ry * Height);
        return dst;
    }

    // ── Minimal 3x5 / 5x7 Pixel Label Renderer (for preview contact sheets) ───
    private static readonly Dictionary<char, byte[]> Font5x7 = new()
    {
        ['A'] = new byte[] { 0b01110, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001 },
        ['B'] = new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10001, 0b10001, 0b11110 },
        ['C'] = new byte[] { 0b01110, 0b10001, 0b10000, 0b10000, 0b10000, 0b10001, 0b01110 },
        ['D'] = new byte[] { 0b11100, 0b10010, 0b10001, 0b10001, 0b10001, 0b10010, 0b11100 },
        ['E'] = new byte[] { 0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b11111 },
        ['F'] = new byte[] { 0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b10000 },
        ['G'] = new byte[] { 0b01110, 0b10001, 0b10000, 0b10111, 0b10001, 0b10001, 0b01110 },
        ['H'] = new byte[] { 0b10001, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001 },
        ['I'] = new byte[] { 0b01110, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110 },
        ['J'] = new byte[] { 0b00111, 0b00010, 0b00010, 0b00010, 0b10010, 0b10010, 0b01100 },
        ['K'] = new byte[] { 0b10001, 0b10010, 0b10100, 0b11000, 0b10100, 0b10010, 0b10001 },
        ['L'] = new byte[] { 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b11111 },
        ['M'] = new byte[] { 0b10001, 0b11011, 0b10101, 0b10101, 0b10001, 0b10001, 0b10001 },
        ['N'] = new byte[] { 0b10001, 0b11001, 0b10101, 0b10011, 0b10001, 0b10001, 0b10001 },
        ['O'] = new byte[] { 0b01110, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110 },
        ['P'] = new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10000, 0b10000, 0b10000 },
        ['Q'] = new byte[] { 0b01110, 0b10001, 0b10001, 0b10001, 0b10101, 0b10010, 0b01101 },
        ['R'] = new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10100, 0b10010, 0b10001 },
        ['S'] = new byte[] { 0b01111, 0b10000, 0b10000, 0b01110, 0b00001, 0b00001, 0b11110 },
        ['T'] = new byte[] { 0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100 },
        ['U'] = new byte[] { 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110 },
        ['V'] = new byte[] { 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01010, 0b00100 },
        ['W'] = new byte[] { 0b10001, 0b10001, 0b10001, 0b10101, 0b10101, 0b11011, 0b10001 },
        ['X'] = new byte[] { 0b10001, 0b10001, 0b01010, 0b00100, 0b01010, 0b10001, 0b10001 },
        ['Y'] = new byte[] { 0b10001, 0b10001, 0b01010, 0b00100, 0b00100, 0b00100, 0b00100 },
        ['Z'] = new byte[] { 0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b10000, 0b11111 },
        ['0'] = new byte[] { 0b01110, 0b10001, 0b10011, 0b10101, 0b11001, 0b10001, 0b01110 },
        ['1'] = new byte[] { 0b00100, 0b01100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110 },
        ['2'] = new byte[] { 0b01110, 0b10001, 0b00001, 0b00110, 0b01000, 0b10000, 0b11111 },
        ['3'] = new byte[] { 0b11110, 0b00001, 0b00001, 0b01110, 0b00001, 0b00001, 0b11110 },
        ['4'] = new byte[] { 0b00010, 0b00110, 0b01010, 0b10010, 0b11111, 0b00010, 0b00010 },
        ['5'] = new byte[] { 0b11111, 0b10000, 0b11110, 0b00001, 0b00001, 0b10001, 0b01110 },
        ['6'] = new byte[] { 0b01110, 0b10000, 0b10000, 0b11110, 0b10001, 0b10001, 0b01110 },
        ['7'] = new byte[] { 0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b01000, 0b01000 },
        ['8'] = new byte[] { 0b01110, 0b10001, 0b10001, 0b01110, 0b10001, 0b10001, 0b01110 },
        ['9'] = new byte[] { 0b01110, 0b10001, 0b10001, 0b01111, 0b00001, 0b00001, 0b01110 },
        ['-'] = new byte[] { 0b00000, 0b00000, 0b00000, 0b11111, 0b00000, 0b00000, 0b00000 },
        ['_'] = new byte[] { 0b00000, 0b00000, 0b00000, 0b00000, 0b00000, 0b00000, 0b11111 },
        ['.'] = new byte[] { 0b00000, 0b00000, 0b00000, 0b00000, 0b00000, 0b01100, 0b01100 },
        [':'] = new byte[] { 0b00000, 0b01100, 0b01100, 0b00000, 0b01100, 0b01100, 0b00000 },
        ['/'] = new byte[] { 0b00001, 0b00010, 0b00010, 0b00100, 0b01000, 0b01000, 0b10000 },
        ['('] = new byte[] { 0b00010, 0b00100, 0b01000, 0b01000, 0b01000, 0b00100, 0b00010 },
        [')'] = new byte[] { 0b01000, 0b00100, 0b00010, 0b00010, 0b00010, 0b00100, 0b01000 },
        ['+'] = new byte[] { 0b00000, 0b00100, 0b00100, 0b11111, 0b00100, 0b00100, 0b00000 },
        ['&'] = new byte[] { 0b01100, 0b10010, 0b10100, 0b01000, 0b10101, 0b10010, 0b01101 },
        [' '] = new byte[] { 0, 0, 0, 0, 0, 0, 0 },
    };

    public void DrawText(int x, int y, string text, Rgba32 color, int scale = 1)
    {
        if (string.IsNullOrEmpty(text)) return;
        scale = Math.Max(1, scale);
        int cursorX = x;
        foreach (char raw in text.ToUpperInvariant())
        {
            if (Font5x7.TryGetValue(raw, out byte[] rows))
            {
                for (int r = 0; r < 7; r++)
                {
                    byte bits = rows[r];
                    for (int c = 0; c < 5; c++)
                    {
                        if ((bits & (1 << (4 - c))) != 0)
                            FillRect(cursorX + c * scale, y + r * scale, scale, scale, color);
                    }
                }
            }
            cursorX += 6 * scale;
        }
    }

    // ── Standalone PNG Encoder (netstandard2.1 + .NET 9 compatible) ───────────

    public byte[] EncodePng()
    {
        int stride = Width * 4 + 1;
        byte[] raw = new byte[stride * Height];
        for (int y = 0; y < Height; y++)
        {
            int rowStart = y * stride;
            raw[rowStart] = 0; // filter type None
            Buffer.BlockCopy(Rgba, y * Width * 4, raw, rowStart + 1, Width * 4);
        }

        byte[] zlibData = CompressZlib(raw);

        using var ms = new MemoryStream();
        // PNG signature
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);

        // IHDR
        byte[] ihdr = new byte[13];
        WriteBigEndianInt(ihdr, 0, Width);
        WriteBigEndianInt(ihdr, 4, Height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(ms, "IHDR", ihdr);

        // IDAT
        WriteChunk(ms, "IDAT", zlibData);

        // IEND
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

#if UNITY_5_3_OR_NEWER
    public UnityEngine.Texture2D ToTexture2D(bool pointFilter = true)
    {
        var tex = new UnityEngine.Texture2D(Width, Height, UnityEngine.TextureFormat.RGBA32, false)
        {
            filterMode = pointFilter ? UnityEngine.FilterMode.Point : UnityEngine.FilterMode.Bilinear,
            wrapMode = UnityEngine.TextureWrapMode.Repeat
        };

        var pixels = new UnityEngine.Color32[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            int flippedY = Height - 1 - y; // Texture2D origin is bottom-left
            for (int x = 0; x < Width; x++)
            {
                Rgba32 c = GetPixel(x, y);
                pixels[flippedY * Width + x] = new UnityEngine.Color32(c.R, c.G, c.B, c.A);
            }
        }
        tex.SetPixels32(pixels);
        tex.Apply(false);
        return tex;
    }
#endif

    private static byte[] CompressZlib(byte[] raw)
    {
        using var ms = new MemoryStream();
        // Zlib header: CMF=0x78 (deflate 32K window), FLG=0x9C (default compression, FCHECK valid)
        ms.WriteByte(0x78);
        ms.WriteByte(0x9C);

        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(raw, 0, raw.Length);
        }

        uint adler = ComputeAdler32(raw);
        byte[] trailer = new byte[4];
        WriteBigEndianUInt(trailer, 0, adler);
        ms.Write(trailer, 0, 4);
        return ms.ToArray();
    }

    private static uint ComputeAdler32(byte[] data)
    {
        const uint mod = 65521;
        uint a = 1, b = 0;
        for (int i = 0; i < data.Length; i++)
        {
            a = (a + data[i]) % mod;
            b = (b + a) % mod;
        }
        return (b << 16) | a;
    }

    private static void WriteChunk(MemoryStream ms, string type, byte[] data)
    {
        byte[] lenBytes = new byte[4];
        WriteBigEndianInt(lenBytes, 0, data.Length);
        ms.Write(lenBytes, 0, 4);

        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        ms.Write(typeBytes, 0, 4);
        if (data.Length > 0) ms.Write(data, 0, data.Length);

        uint crc = ComputeCrc32(typeBytes, data);
        byte[] crcBytes = new byte[4];
        WriteBigEndianUInt(crcBytes, 0, crc);
        ms.Write(crcBytes, 0, 4);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();
    private static uint[] BuildCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(byte[] typeBytes, byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < typeBytes.Length; i++)
            crc = CrcTable[(crc ^ typeBytes[i]) & 0xFF] ^ (crc >> 8);
        for (int i = 0; i < data.Length; i++)
            crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static void WriteBigEndianInt(byte[] buf, int offset, int val) =>
        WriteBigEndianUInt(buf, offset, unchecked((uint)val));

    private static void WriteBigEndianUInt(byte[] buf, int offset, uint val)
    {
        buf[offset]     = (byte)((val >> 24) & 0xFF);
        buf[offset + 1] = (byte)((val >> 16) & 0xFF);
        buf[offset + 2] = (byte)((val >> 8) & 0xFF);
        buf[offset + 3] = (byte)(val & 0xFF);
    }

    private static int Mod(int v, int m)
    {
        int r = v % m;
        return r < 0 ? r + m : r;
    }
}
