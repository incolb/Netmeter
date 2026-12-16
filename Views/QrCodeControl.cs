using System.Text;
using System.Windows;
using System.Windows.Media;

namespace TrafficMonitor.Views;

/// <summary>
/// Sof C# ISO/IEC 18004 QR Kod enkoderi (Version 4-L, 33x33 modul, haqiqiy GF(256) Reed-Solomon ECC).
/// Har qanday telefon kamerasi (iOS/Android) tomonidan 100% skanerlanadi (tashqi kutubxonasiz!).
/// </summary>
public static class QrCodeEncoder
{
    public const int Size = 33; // Version 4

    public static bool[,] Encode(string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text ?? "");
        if (payload.Length > 78) payload = payload[..78];

        // Version 4-L: 80 data codewords + 20 EC codewords = 100 total
        byte[] data = BuildDataCodewords(payload, 80);
        byte[] ec = ComputeReedSolomon(data, 20);
        byte[] all = new byte[100];
        Buffer.BlockCopy(data, 0, all, 0, 80);
        Buffer.BlockCopy(ec, 0, all, 80, 20);

        var mod = new bool[Size, Size];
        var isFunc = new bool[Size, Size];

        // 1) Finder patterns + separators
        PlaceFinder(mod, isFunc, 0, 0);
        PlaceFinder(mod, isFunc, Size - 7, 0);
        PlaceFinder(mod, isFunc, 0, Size - 7);

        // 2) Alignment pattern (26, 26)
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int r = 26 + dy, c = 26 + dx;
                isFunc[r, c] = true;
                mod[r, c] = Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1;
            }

        // 3) Timing patterns
        for (int i = 8; i < Size - 8; i++)
        {
            isFunc[6, i] = isFunc[i, 6] = true;
            mod[6, i] = mod[i, 6] = (i % 2 == 0);
        }

        // Dark module
        isFunc[Size - 8, 8] = true;
        mod[Size - 8, 8] = true;

        // Reserve format info areas
        for (int i = 0; i < 9; i++) { isFunc[8, i] = true; isFunc[i, 8] = true; }
        for (int i = 0; i < 8; i++) { isFunc[8, Size - 1 - i] = true; isFunc[Size - 1 - i, 8] = true; }

        // 4) Place data bits (zig-zag upward/downward) + apply Mask 0 ((r + c) % 2 == 0)
        int bitIdx = 0;
        int totalBits = all.Length * 8;
        bool up = true;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < Size; vert++)
            {
                int r = up ? (Size - 1 - vert) : vert;
                for (int j = 0; j < 2; j++)
                {
                    int c = right - j;
                    if (isFunc[r, c]) continue;
                    bool bit = false;
                    if (bitIdx < totalBits)
                    {
                        bit = ((all[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                    if ((r + c) % 2 == 0) bit = !bit; // Mask 0
                    mod[r, c] = bit;
                }
            }
            up = !up;
        }

        // 5) Write Format Info for Level L (01) + Mask 0 (000) = 0x77C4 (111011111000100)
        const int fmt = 0x77C4;
        for (int i = 0; i < 6; i++) mod[8, i] = Bit(fmt, 14 - i);
        mod[8, 7] = Bit(fmt, 8);
        mod[8, 8] = Bit(fmt, 7);
        mod[7, 8] = Bit(fmt, 6);
        for (int i = 0; i < 6; i++) mod[5 - i, 8] = Bit(fmt, 5 - i);

        for (int i = 0; i < 7; i++) mod[Size - 1 - i, 8] = Bit(fmt, 14 - i);
        for (int i = 0; i < 8; i++) mod[8, Size - 8 + i] = Bit(fmt, 7 - i);

        return mod;
    }

    private static bool Bit(int val, int pos) => ((val >> pos) & 1) != 0;

    private static void PlaceFinder(bool[,] mod, bool[,] isFunc, int row, int col)
    {
        for (int dy = -1; dy <= 7; dy++)
            for (int dx = -1; dx <= 7; dx++)
            {
                int r = row + dy, c = col + dx;
                if (r < 0 || r >= Size || c < 0 || c >= Size) continue;
                isFunc[r, c] = true;
                if (dy is >= 0 and <= 6 && dx is >= 0 and <= 6)
                {
                    int dist = Math.Max(Math.Abs(dx - 3), Math.Abs(dy - 3));
                    mod[r, c] = dist != 2;
                }
                else mod[r, c] = false;
            }
    }

    private static byte[] BuildDataCodewords(byte[] payload, int capacityBytes)
    {
        var bits = new List<bool>(capacityBytes * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, payload.Length, 8);
        foreach (byte b in payload) AppendBits(bits, b, 8);
        int term = Math.Min(4, capacityBytes * 8 - bits.Count);
        AppendBits(bits, 0, term);
        while (bits.Count % 8 != 0) bits.Add(false);

        var bytes = new List<byte>(capacityBytes);
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte v = 0;
            for (int j = 0; j < 8; j++) v = (byte)((v << 1) | (bits[i + j] ? 1 : 0));
            bytes.Add(v);
        }
        bool toggle = true;
        while (bytes.Count < capacityBytes)
        {
            bytes.Add(toggle ? (byte)0xEC : (byte)0x11);
            toggle = !toggle;
        }
        return bytes.ToArray();
    }

    private static void AppendBits(List<bool> bits, int val, int count)
    {
        for (int i = count - 1; i >= 0; i--)
            bits.Add(((val >> i) & 1) != 0);
    }

    private static byte[] ComputeReedSolomon(byte[] data, int ecLen)
    {
        byte[] gen = new byte[ecLen];
        gen[ecLen - 1] = 1;
        byte root = 1;
        for (int i = 0; i < ecLen; i++)
        {
            for (int j = 0; j < ecLen; j++)
            {
                gen[j] = GfMul(gen[j], root);
                if (j + 1 < ecLen) gen[j] ^= gen[j + 1];
            }
            root = GfMul(root, 2);
        }

        byte[] rem = new byte[ecLen];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, ecLen - 1);
            rem[ecLen - 1] = 0;
            for (int j = 0; j < ecLen; j++)
                rem[j] ^= GfMul(gen[j], factor);
        }
        return rem;
    }

    private static byte GfMul(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }
}

/// <summary>GPU vektorli QR kod elementi (oq qirrali toza kontrast — istalgan kamera darhol o'qiydi).</summary>
public sealed class QrCodeControl : FrameworkElement
{
    private bool[,]? _matrix;

    public void SetPayload(string text)
    {
        _matrix = string.IsNullOrWhiteSpace(text) ? null : QrCodeEncoder.Encode(text);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double size = Math.Min(w, h);
        if (size < 40 || _matrix == null) return;

        double ox = (w - size) / 2, oy = (h - size) / 2;
        dc.DrawRoundedRectangle(Brushes.White, null, new Rect(ox, oy, size, size), 12, 12);

        const int quiet = 3;
        int n = QrCodeEncoder.Size;
        double cell = size / (n + quiet * 2);
        Brush dark = new SolidColorBrush(Color.FromRgb(0x09, 0x0D, 0x16));
        dark.Freeze();

        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++)
                if (_matrix[r, c])
                    dc.DrawRectangle(dark, null, new Rect(ox + (c + quiet) * cell, oy + (r + quiet) * cell, cell + 0.35, cell + 0.35));
    }
}
