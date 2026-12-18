using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace BorsaTahmin.App.Services;

/// <summary>
/// Harici NuGet bağımlılığı olmadan ISO/IEC 18004 standardında QR kod (Byte modu, Hata Düzeltme M, Sürüm 1–10) üreten kodlayıcı.
/// </summary>
public static class QrCodeGenerator
{
    private const int EcLevelMFormatBits = 0b00; // ISO 18004: Level M = 00

    // (Version, TotalDataCodewords, EcCodewordsPerBlock, Group1Blocks, Group1DataLen, Group2Blocks, Group2DataLen)
    private static readonly VersionSpec[] VersionSpecs =
    [
        new(1, 16, 10, 1, 16, 0, 0),
        new(2, 28, 16, 1, 28, 0, 0),
        new(3, 44, 26, 1, 44, 0, 0),
        new(4, 64, 18, 2, 32, 0, 0),
        new(5, 86, 24, 2, 43, 0, 0),
        new(6, 108, 16, 4, 27, 0, 0),
        new(7, 124, 18, 4, 31, 0, 0),
        new(8, 154, 22, 2, 38, 2, 39),
        new(9, 182, 22, 3, 36, 2, 37),
        new(10, 216, 26, 4, 43, 1, 44),
    ];

    private static readonly int[][] AlignmentCoords =
    [
        [],             // V1
        [6, 18],        // V2
        [6, 22],        // V3
        [6, 26],        // V4
        [6, 30],        // V5
        [6, 34],        // V6
        [6, 22, 38],    // V7
        [6, 24, 42],    // V8
        [6, 26, 46],    // V9
        [6, 28, 50],    // V10
    ];

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGenerator()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfExp[i + 255] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
            {
                x ^= 0x11D;
            }
        }
    }

    /// <summary>Verilen metni QR modül matrisine (true = siyah modül) kodlar.</summary>
    public static bool[,] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var payload = Encoding.UTF8.GetBytes(text);
        var spec = SelectVersion(payload.Length);
        var dataCodewords = BuildDataCodewords(payload, spec);
        var finalBits = InterleaveAndEncodeEcc(dataCodewords, spec);

        var size = 17 + 4 * spec.Version;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        PlaceFunctionPatterns(modules, isFunction, spec.Version, size);
        PlaceCodewords(modules, isFunction, finalBits, size);

        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        var candidate = new bool[size, size];

        for (var mask = 0; mask < 8; mask++)
        {
            Array.Copy(modules, candidate, modules.Length);
            ApplyMask(candidate, isFunction, mask, size);
            PlaceFormatInfo(candidate, mask, size);

            var penalty = ComputePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
        }

        ApplyMask(modules, isFunction, bestMask, size);
        PlaceFormatInfo(modules, bestMask, size);
        return modules;
    }

    /// <summary>Verilen metinden yüksek kontrastlı (beyaz zemin + siyah modüller) Avalonia WriteableBitmap üretir; render platformu yoksa null döner.</summary>
    public static WriteableBitmap? TryRenderToBitmap(string text, int pixelsPerModule = 6, int quietZoneModules = 4)
    {
        if (Application.Current is null)
        {
            return null;
        }

        try
        {
            return RenderToBitmap(text, pixelsPerModule, quietZoneModules);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Verilen metinden yüksek kontrastlı (beyaz zemin + siyah modüller) Avalonia WriteableBitmap üretir.</summary>
    public static WriteableBitmap RenderToBitmap(string text, int pixelsPerModule = 6, int quietZoneModules = 4)
    {
        var matrix = Encode(text);
        var moduleCount = matrix.GetLength(0);
        var totalModules = moduleCount + quietZoneModules * 2;
        var pixelSize = totalModules * pixelsPerModule;

        var bitmap = new WriteableBitmap(
            new PixelSize(pixelSize, pixelSize),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using var fb = bitmap.Lock();
        unsafe
        {
            var basePtr = (uint*)fb.Address;
            var strideInts = fb.RowBytes / 4;
            const uint white = 0xFFFFFFFF;
            const uint black = 0xFF000000;

            for (var py = 0; py < pixelSize; py++)
            {
                var modY = py / pixelsPerModule - quietZoneModules;
                var rowPtr = basePtr + py * strideInts;
                var rowInBounds = modY >= 0 && modY < moduleCount;

                for (var px = 0; px < pixelSize; px++)
                {
                    var modX = px / pixelsPerModule - quietZoneModules;
                    var isDark = rowInBounds && modX >= 0 && modX < moduleCount && matrix[modY, modX];
                    rowPtr[px] = isDark ? black : white;
                }
            }
        }

        return bitmap;
    }

    private static VersionSpec SelectVersion(int byteCount)
    {
        foreach (var spec in VersionSpecs)
        {
            var countBits = spec.Version <= 9 ? 8 : 16;
            var requiredBits = 4 + countBits + byteCount * 8;
            if (requiredBits <= spec.TotalDataCodewords * 8)
            {
                return spec;
            }
        }

        throw new ArgumentException($"QR kod içeriği çok uzun ({byteCount} bayt); en fazla 213 bayt desteklenir.", nameof(byteCount));
    }

    private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec)
    {
        var capacityBits = spec.TotalDataCodewords * 8;
        var bits = new List<bool>(capacityBits);

        // Byte modu göstergesi (0100)
        AppendBits(bits, 0b0100, 4);

        // Karakter uzunluğu
        var countBits = spec.Version <= 9 ? 8 : 16;
        AppendBits(bits, payload.Length, countBits);

        foreach (var b in payload)
        {
            AppendBits(bits, b, 8);
        }

        // Sonlandırıcı (en fazla 4 sıfır)
        var terminatorLen = Math.Min(4, capacityBits - bits.Count);
        for (var i = 0; i < terminatorLen; i++)
        {
            bits.Add(false);
        }

        // Bayt sınırına hizalama
        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        var codewords = new byte[spec.TotalDataCodewords];
        var byteCount = bits.Count / 8;
        for (var i = 0; i < byteCount; i++)
        {
            byte val = 0;
            for (var b = 0; b < 8; b++)
            {
                val = (byte)((val << 1) | (bits[i * 8 + b] ? 1 : 0));
            }

            codewords[i] = val;
        }

        // Kalan kapasiteyi 0xEC ve 0x11 dolgu baytlarıyla doldur
        var padIndex = byteCount;
        var useEc = true;
        while (padIndex < codewords.Length)
        {
            codewords[padIndex++] = useEc ? (byte)0xEC : (byte)0x11;
            useEc = !useEc;
        }

        return codewords;
    }

    private static List<bool> InterleaveAndEncodeEcc(byte[] dataCodewords, VersionSpec spec)
    {
        var totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var ecBlocks = new byte[totalBlocks][];
        var generator = BuildReedSolomonGenerator(spec.EcCodewordsPerBlock);

        var offset = 0;
        for (var i = 0; i < totalBlocks; i++)
        {
            var len = i < spec.Group1Blocks ? spec.Group1DataLen : spec.Group2DataLen;
            var block = new byte[len];
            Array.Copy(dataCodewords, offset, block, 0, len);
            offset += len;

            dataBlocks[i] = block;
            ecBlocks[i] = ComputeReedSolomonRemainder(block, generator);
        }

        var maxDataLen = Math.Max(spec.Group1DataLen, spec.Group2DataLen);
        var stream = new List<bool>((spec.TotalDataCodewords + totalBlocks * spec.EcCodewordsPerBlock) * 8 + 8);

        for (var col = 0; col < maxDataLen; col++)
        {
            for (var b = 0; b < totalBlocks; b++)
            {
                if (col < dataBlocks[b].Length)
                {
                    AppendBits(stream, dataBlocks[b][col], 8);
                }
            }
        }

        for (var col = 0; col < spec.EcCodewordsPerBlock; col++)
        {
            for (var b = 0; b < totalBlocks; b++)
            {
                AppendBits(stream, ecBlocks[b][col], 8);
            }
        }

        return stream;
    }

    private static byte[] BuildReedSolomonGenerator(int degree)
    {
        var poly = new byte[degree];
        poly[^1] = 1;
        var root = 1;

        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                poly[j] = GfMultiply(poly[j], (byte)root);
                if (j + 1 < degree)
                {
                    poly[j] ^= poly[j + 1];
                }
            }

            root = GfMultiply((byte)root, 0x02);
        }

        return poly;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] generator)
    {
        var result = new byte[generator.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;

            for (var i = 0; i < generator.Length; i++)
            {
                result[i] ^= GfMultiply(generator[i], factor);
            }
        }

        return result;
    }

    private static byte GfMultiply(byte x, byte y) =>
        x == 0 || y == 0 ? (byte)0 : GfExp[GfLog[x] + GfLog[y]];

    private static void PlaceFunctionPatterns(bool[,] modules, bool[,] isFunction, int version, int size)
    {
        // Zamanlama çizgileri
        for (var i = 0; i < size; i++)
        {
            var dark = i % 2 == 0;
            SetFunction(modules, isFunction, 6, i, dark);
            SetFunction(modules, isFunction, i, 6, dark);
        }

        // 3 adet bulucu deseni + ayırıcı boşlukları
        PlaceFinderPattern(modules, isFunction, 0, 0, size);
        PlaceFinderPattern(modules, isFunction, 0, size - 7, size);
        PlaceFinderPattern(modules, isFunction, size - 7, 0, size);

        // Hizalama desenleri (Sürüm 2+): yalnızca 3 bulucu köşesiyle çakışan merkezler atlanır.
        var coords = AlignmentCoords[version - 1];
        for (var i = 0; i < coords.Length; i++)
        {
            for (var j = 0; j < coords.Length; j++)
            {
                if ((i == 0 && j == 0)
                    || (i == 0 && j == coords.Length - 1)
                    || (i == coords.Length - 1 && j == 0))
                {
                    continue;
                }

                PlaceAlignmentPattern(modules, isFunction, coords[i], coords[j]);
            }
        }

        // Format bilgisi alanlarını rezerve et
        for (var i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                isFunction[8, i] = true;
                isFunction[i, 8] = true;
            }
        }

        for (var i = 0; i < 8; i++)
        {
            isFunction[8, size - 1 - i] = true;
            if (i < 7)
            {
                isFunction[size - 1 - i, 8] = true;
            }
        }

        // Sabit koyu modül
        SetFunction(modules, isFunction, 4 * version + 9, 8, true);

        // Sürüm bilgisi (Sürüm 7+)
        if (version >= 7)
        {
            PlaceVersionInfo(modules, isFunction, version, size);
        }
    }

    private static void PlaceFinderPattern(bool[,] modules, bool[,] isFunction, int top, int left, int size)
    {
        for (var dy = -1; dy <= 7; dy++)
        {
            for (var dx = -1; dx <= 7; dx++)
            {
                var r = top + dy;
                var c = left + dx;
                if (r < 0 || r >= size || c < 0 || c >= size)
                {
                    continue;
                }

                var inBorder = dy is >= 0 and <= 6 && dx is >= 0 and <= 6;
                var dist = Math.Max(Math.Abs(dy - 3), Math.Abs(dx - 3));
                var dark = inBorder && dist != 2;
                SetFunction(modules, isFunction, r, c, dark);
            }
        }
    }

    private static void PlaceAlignmentPattern(bool[,] modules, bool[,] isFunction, int centerRow, int centerCol)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var dist = Math.Max(Math.Abs(dy), Math.Abs(dx));
                SetFunction(modules, isFunction, centerRow + dy, centerCol + dx, dist != 1);
            }
        }
    }

    private static void PlaceVersionInfo(bool[,] modules, bool[,] isFunction, int version, int size)
    {
        var rem = version;
        for (var i = 0; i < 12; i++)
        {
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        }

        var bits = (version << 12) | rem;
        for (var i = 0; i < 18; i++)
        {
            var dark = ((bits >> i) & 1) != 0;
            var a = size - 11 + i % 3;
            var b = i / 3;
            SetFunction(modules, isFunction, a, b, dark);
            SetFunction(modules, isFunction, b, a, dark);
        }
    }

    private static void PlaceFormatInfo(bool[,] modules, int mask, int size)
    {
        var data = (EcLevelMFormatBits << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }

        var bits = ((data << 10) | rem) ^ 0x5412;

        // Kopya 1 (sol üst) ve Kopya 2 (sağ üst / sol alt): ISO 18004 format bit yerleşimi
        for (var i = 0; i <= 5; i++)
        {
            modules[8, i] = GetBit(bits, 14 - i);
        }

        modules[8, 7] = GetBit(bits, 8);
        modules[8, 8] = GetBit(bits, 7);
        modules[7, 8] = GetBit(bits, 6);
        for (var i = 9; i < 15; i++)
        {
            modules[14 - i, 8] = GetBit(bits, 14 - i);
        }

        for (var i = 0; i < 8; i++)
        {
            modules[8, size - 8 + i] = GetBit(bits, 7 - i);
        }

        for (var i = 0; i < 7; i++)
        {
            modules[size - 1 - i, 8] = GetBit(bits, 14 - i);
        }
    }

    private static void PlaceCodewords(bool[,] modules, bool[,] isFunction, List<bool> bits, int size)
    {
        var bitIndex = 0;
        var upward = true;

        for (var rightCol = size - 1; rightCol >= 1; rightCol -= 2)
        {
            if (rightCol == 6)
            {
                rightCol--;
            }

            for (var step = 0; step < size; step++)
            {
                var row = upward ? size - 1 - step : step;
                for (var dx = 0; dx < 2; dx++)
                {
                    var col = rightCol - dx;
                    if (!isFunction[row, col])
                    {
                        modules[row, col] = bitIndex < bits.Count && bits[bitIndex];
                        bitIndex++;
                    }
                }
            }

            upward = !upward;
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask, int size)
    {
        for (var r = 0; r < size; r++)
        {
            for (var c = 0; c < size; c++)
            {
                if (isFunction[r, c])
                {
                    continue;
                }

                var invert = mask switch
                {
                    0 => (r + c) % 2 == 0,
                    1 => r % 2 == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => (r / 2 + c / 3) % 2 == 0,
                    5 => r * c % 2 + r * c % 3 == 0,
                    6 => (r * c % 2 + r * c % 3) % 2 == 0,
                    7 => ((r + c) % 2 + r * c % 3) % 2 == 0,
                    _ => false,
                };

                if (invert)
                {
                    modules[r, c] = !modules[r, c];
                }
            }
        }
    }

    private static int ComputePenalty(bool[,] m, int size)
    {
        var penalty = 0;

        // Kural 1: Aynı renkten 5+ ardışık modül
        for (var r = 0; r < size; r++)
        {
            penalty += ScoreRuns(r, isRow: true);
            penalty += ScoreRuns(r, isRow: false);
        }

        // Kural 2: 2x2 aynı renk bloklar
        for (var r = 0; r < size - 1; r++)
        {
            for (var c = 0; c < size - 1; c++)
            {
                var color = m[r, c];
                if (m[r, c + 1] == color && m[r + 1, c] == color && m[r + 1, c + 1] == color)
                {
                    penalty += 3;
                }
            }
        }

        // Kural 3: 1:1:3:1:1 bulucu benzeri desenler
        for (var r = 0; r < size; r++)
        {
            for (var c = 0; c <= size - 11; c++)
            {
                if (MatchesFinderLikeHorizontal(r, c))
                {
                    penalty += 40;
                }

                if (MatchesFinderLikeVertical(c, r))
                {
                    penalty += 40;
                }
            }
        }

        // Kural 4: Koyu modül oranı %50'den sapması
        var darkCount = 0;
        for (var r = 0; r < size; r++)
        {
            for (var c = 0; c < size; c++)
            {
                if (m[r, c])
                {
                    darkCount++;
                }
            }
        }

        var total = size * size;
        var k = Math.Abs(darkCount * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;

        int ScoreRuns(int index, bool isRow)
        {
            var runScore = 0;
            var prev = false;
            var count = 0;
            for (var i = 0; i < size; i++)
            {
                var val = isRow ? m[index, i] : m[i, index];
                if (i == 0 || val != prev)
                {
                    if (count >= 5)
                    {
                        runScore += 3 + (count - 5);
                    }

                    prev = val;
                    count = 1;
                }
                else
                {
                    count++;
                }
            }

            if (count >= 5)
            {
                runScore += 3 + (count - 5);
            }

            return runScore;
        }

        bool MatchesFinderLikeHorizontal(int r, int c) =>
            (m[r, c] && !m[r, c + 1] && m[r, c + 2] && m[r, c + 3] && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6]
             && !m[r, c + 7] && !m[r, c + 8] && !m[r, c + 9] && !m[r, c + 10])
            || (!m[r, c] && !m[r, c + 1] && !m[r, c + 2] && !m[r, c + 3]
                && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] && m[r, c + 7] && m[r, c + 8] && !m[r, c + 9] && m[r, c + 10]);

        bool MatchesFinderLikeVertical(int r, int c) =>
            (m[r, c] && !m[r + 1, c] && m[r + 2, c] && m[r + 3, c] && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c]
             && !m[r + 7, c] && !m[r + 8, c] && !m[r + 9, c] && !m[r + 10, c])
            || (!m[r, c] && !m[r + 1, c] && !m[r + 2, c] && !m[r + 3, c]
                && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] && m[r + 7, c] && m[r + 8, c] && !m[r + 9, c] && m[r + 10, c]);
    }

    private static void SetFunction(bool[,] modules, bool[,] isFunction, int r, int c, bool dark)
    {
        modules[r, c] = dark;
        isFunction[r, c] = true;
    }

    private static bool GetBit(int value, int bitIndex) => ((value >> bitIndex) & 1) != 0;

    private static void AppendBits(List<bool> bits, int value, int bitLength)
    {
        for (var i = bitLength - 1; i >= 0; i--)
        {
            bits.Add(((value >> i) & 1) != 0);
        }
    }

    private readonly record struct VersionSpec(
        int Version,
        int TotalDataCodewords,
        int EcCodewordsPerBlock,
        int Group1Blocks,
        int Group1DataLen,
        int Group2Blocks,
        int Group2DataLen);
}
