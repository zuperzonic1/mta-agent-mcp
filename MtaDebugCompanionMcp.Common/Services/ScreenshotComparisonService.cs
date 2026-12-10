using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace MtaDebugCompanionMcp.Common.Services;

/// <summary>
/// Compares two non-interlaced 8-bit PNG screenshots. This deliberately has no
/// dependency on a native imaging library so it works on a normal Windows MTA
/// host and on CI without extra runtime packages.
/// </summary>
public sealed class ScreenshotComparisonService
{
    private const int MaxBytes = 50 * 1024 * 1024;

    public string Compare(string beforePath, string afterPath, int threshold)
    {
        var before = Load(beforePath);
        var after = Load(afterPath);
        threshold = Math.Clamp(threshold, 0, 255);

        if (before.Width != after.Width || before.Height != after.Height)
        {
            return JsonToolOutput.Serialize(new
            {
                equal = false,
                dimensionsMatch = false,
                before = new { before.Width, before.Height },
                after = new { after.Width, after.Height },
                message = "Screenshots have different dimensions."
            });
        }

        long differing = 0;
        long sumAbs = 0;
        long maxAbs = 0;
        var minX = before.Width;
        var minY = before.Height;
        var maxX = -1;
        var maxY = -1;
        var bpp = before.BytesPerPixel;

        for (var y = 0; y < before.Height; y++)
        {
            for (var x = 0; x < before.Width; x++)
            {
                var offset = (y * before.Width + x) * bpp;
                var pixelDiff = 0;
                for (var c = 0; c < 3; c++)
                {
                    var diff = Math.Abs(before.Pixels[offset + c] - after.Pixels[offset + c]);
                    pixelDiff = Math.Max(pixelDiff, diff);
                    sumAbs += diff;
                    maxAbs = Math.Max(maxAbs, diff);
                }

                if (pixelDiff > threshold)
                {
                    differing++;
                    minX = Math.Min(minX, x);
                    minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        var totalPixels = (long)before.Width * before.Height;
        var totalChannels = Math.Max(1, totalPixels * 3);
        return JsonToolOutput.Serialize(new
        {
            equal = differing == 0,
            dimensionsMatch = true,
            width = before.Width,
            height = before.Height,
            threshold,
            differingPixels = differing,
            totalPixels,
            differingPercent = Math.Round(differing * 100.0 / totalPixels, 4),
            meanAbsoluteDifference = Math.Round((double)sumAbs / totalChannels, 3),
            maxChannelDifference = maxAbs,
            changedArea = maxX < 0 ? null : new { x = minX, y = minY, width = maxX - minX + 1, height = maxY - minY + 1 }
        });
    }

    private static PngImage Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A PNG path is required.");
        }

        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Screenshot not found.", fullPath);
        }

        var info = new FileInfo(fullPath);
        if (info.Length > MaxBytes)
        {
            throw new InvalidOperationException("Screenshot is larger than 50 MiB.");
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".png", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only PNG screenshots are supported.");
        }

        var data = File.ReadAllBytes(fullPath);
        if (data.Length < 33 || data[0] != 137 || data[1] != 80 || data[2] != 78 || data[3] != 71)
        {
            throw new InvalidOperationException("Not a PNG file.");
        }

        var width = 0;
        var height = 0;
        var colorType = 0;
        var bitDepth = 0;
        var interlace = 0;
        using var idat = new MemoryStream();
        var pos = 8;
        while (pos + 12 <= data.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
            if (length < 0 || pos + 12 + length > data.Length)
            {
                throw new InvalidOperationException("Malformed PNG chunk.");
            }

            var type = Encoding.ASCII.GetString(data, pos + 4, 4);
            var chunk = data.AsSpan(pos + 8, length);
            if (type == "IHDR")
            {
                if (length < 13)
                {
                    throw new InvalidOperationException("Malformed PNG header.");
                }

                width = (int)BinaryPrimitives.ReadUInt32BigEndian(chunk[..4]);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(chunk.Slice(4, 4));
                bitDepth = chunk[8];
                colorType = chunk[9];
                interlace = chunk[12];
            }
            else if (type == "IDAT")
            {
                idat.Write(chunk);
            }
            else if (type == "IEND")
            {
                break;
            }

            pos += 12 + length;
        }

        if (width <= 0 || height <= 0 || (long)width * height > 50_000_000)
        {
            throw new InvalidOperationException("Unsupported PNG dimensions.");
        }

        if (bitDepth != 8 || (colorType != 2 && colorType != 6) || interlace != 0)
        {
            throw new InvalidOperationException("Only non-interlaced 8-bit RGB/RGBA PNGs are supported.");
        }

        var bpp = colorType == 6 ? 4 : 3;
        var stride = width * bpp;
        var expected = (long)height * (stride + 1);
        if (idat.Length == 0 || expected > MaxBytes * 4 || (long)width * height > 20_000_000)
        {
            throw new InvalidOperationException("PNG has no image data or is too large.");
        }

        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        var raw = new byte[checked((int)expected)];
        var read = 0;
        while (read < raw.Length)
        {
            var n = zlib.Read(raw, read, raw.Length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        if (read != raw.Length)
        {
            throw new InvalidOperationException("PNG image data is truncated.");
        }

        var pixels = new byte[checked((int)((long)height * stride))];
        var previous = new byte[stride];
        var current = new byte[stride];
        var rawPos = 0;
        for (var y = 0; y < height; y++)
        {
            var filter = raw[rawPos++];
            Buffer.BlockCopy(raw, rawPos, current, 0, stride);
            rawPos += stride;
            Unfilter(filter, current, previous, bpp, stride);
            Buffer.BlockCopy(current, 0, pixels, y * stride, stride);
            (previous, current) = (current, previous);
        }

        return new PngImage(width, height, bpp, pixels);
    }

    private static void Unfilter(byte filter, byte[] current, byte[] previous, int bpp, int stride)
    {
        for (var i = 0; i < stride; i++)
        {
            var left = i >= bpp ? current[i - bpp] : 0;
            var up = previous[i];
            var upLeft = i >= bpp ? previous[i - bpp] : 0;
            current[i] = filter switch
            {
                0 => current[i],
                1 => (byte)(current[i] + left),
                2 => (byte)(current[i] + up),
                3 => (byte)(current[i] + ((left + up) >> 1)),
                4 => (byte)(current[i] + Paeth(left, up, upLeft)),
                _ => throw new InvalidOperationException($"Unsupported PNG filter {filter}.")
            };
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private sealed record PngImage(int Width, int Height, int BytesPerPixel, byte[] Pixels);
}
