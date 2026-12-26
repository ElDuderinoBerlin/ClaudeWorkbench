using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using ClaudeWorkbench;
using Newtonsoft.Json.Linq;

namespace ClaudeVsix.Services;

internal static class ClaudeAttachmentImage
{
    private const int MaxImageBytes = 20 * 1024 * 1024;
    private const long MaxPixels = 25_000_000;

    internal static JObject Read(string path)
    {
        var (mime, payload) = ValidateImage(ClaudeFilePicker.ReadFile(path, MaxImageBytes));
        return BuildImage(mime, payload);
    }

    private static JObject BuildImage(string mime, byte[] bytes)
        => new() { ["type"] = "image", ["url"] = "data:" + mime + ";base64," + Convert.ToBase64String(bytes) };

    private static (string Mime, byte[] Payload) ValidateImage(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
            throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
        var mime = DetectMimeType(bytes);
        if (mime == "image/webp") ValidateWebP(bytes);
        else
        {
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
                var frame = decoder.Frames[0];
                ValidateDimensions(frame.PixelWidth, frame.PixelHeight);
                // Decode in bounded strips, rather than allocating a full uncompressed image.
                var stride = checked((frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8);
                var rows = Math.Min(frame.PixelHeight, Math.Max(1, 1024 * 1024 / Math.Max(1, stride)));
                var buffer = new byte[checked(rows * stride)];
                for (var y = 0; y < frame.PixelHeight; y += rows)
                    frame.CopyPixels(new Int32Rect(0, y, frame.PixelWidth, Math.Min(rows, frame.PixelHeight - y)), buffer, stride, 0);
                if (mime == "image/bmp")
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(frame);
                    using var png = new MemoryStream();
                    encoder.Save(png);
                    if (png.Length > MaxImageBytes) throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
                    bytes = png.ToArray();
                    mime = "image/png";
                }
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is ArgumentException
                || ex is System.Runtime.InteropServices.COMException || ex is FileFormatException)
            {
                throw new InvalidDataException(ClaudeLanguage.T("invalidImage"), ex);
            }
        }
        return (mime, bytes);
    }

    private static string DetectMimeType(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 137 && Encoding.ASCII.GetString(b, 1, 3) == "PNG" && b[4] == 13 && b[5] == 10 && b[6] == 26 && b[7] == 10) return "image/png";
        if (b.Length >= 3 && b[0] == 255 && b[1] == 216 && b[2] == 255) return "image/jpeg";
        if (b.Length >= 6 && (Encoding.ASCII.GetString(b, 0, 6) == "GIF87a" || Encoding.ASCII.GetString(b, 0, 6) == "GIF89a")) return "image/gif";
        if (b.Length >= 2 && b[0] == 66 && b[1] == 77) return "image/bmp";
        if (b.Length >= 12 && Encoding.ASCII.GetString(b, 0, 4) == "RIFF" && Encoding.ASCII.GetString(b, 8, 4) == "WEBP") return "image/webp";
        throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
            throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
    }

    // WebP is decoded by the renderer/runtime. WIC has no guaranteed WebP codec on
    // supported Windows installations; validate its container and canvas bounds here.
    private static void ValidateWebP(byte[] bytes)
    {
        if ((long)BitConverter.ToUInt32(bytes, 4) + 8 != bytes.Length)
            throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
        var foundImage = false;
        for (long offset = 12; offset < bytes.Length;)
        {
            if (offset + 8 > bytes.Length) throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
            var i = (int)offset;
            var size = BitConverter.ToUInt32(bytes, i + 4);
            var next = offset + 8 + size + (size % 2);
            if (next > bytes.Length) throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
            var kind = Encoding.ASCII.GetString(bytes, i, 4);
            if (kind == "VP8X" && size >= 10)
                ValidateDimensions(1 + ReadUInt24(bytes, i + 12), 1 + ReadUInt24(bytes, i + 15));
            else if (kind == "VP8L" && size >= 5 && bytes[i + 8] == 0x2f)
            {
                var bits = BitConverter.ToUInt32(bytes, i + 9);
                ValidateDimensions((int)(bits & 0x3fff) + 1, (int)((bits >> 14) & 0x3fff) + 1);
                foundImage = true;
            }
            else if (kind == "VP8 " && size >= 10 && bytes[i + 11] == 0x9d && bytes[i + 12] == 1 && bytes[i + 13] == 0x2a)
            {
                ValidateDimensions(BitConverter.ToUInt16(bytes, i + 14) & 0x3fff, BitConverter.ToUInt16(bytes, i + 16) & 0x3fff);
                foundImage = true;
            }
            else if (kind == "ANMF") throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
            offset = next;
        }
        if (!foundImage) throw new InvalidDataException(ClaudeLanguage.T("invalidImage"));
    }
    private static int ReadUInt24(byte[] b, int i) => b[i] | b[i + 1] << 8 | b[i + 2] << 16;
}
