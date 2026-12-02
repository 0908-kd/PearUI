using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace PearUI.Core;

/// <summary>A copied image made ready to keep: its PNG bytes, their SHA-256 (hex, for spotting the same image again) and its size in pixels.</summary>
public sealed record ClipImage(byte[] Png, string Hash, int Width, int Height);

/// <summary>
/// The files behind images in the clipboard history. Each image is a PNG, encrypted for the current Windows user (DPAPI,
/// the same as clipboard.dat) and kept in the settings folder as clips\&lt;id&gt;.bin. Encoding and decoding run off the UI thread
/// (callers use Task.Run or the async methods); every method here swallows its own errors and returns null or false.
/// </summary>
internal static class ClipImageStore
{
    private static string Dir => Path.Combine(SettingsStore.Folder, "clips");

    /// <summary>Ids are what <see cref="NewId"/> makes (32 hex digits). Anything else is refused, so an id read from a
    /// file can never point outside the clips folder.</summary>
    public static bool IsValidId(string id)
    {
        if (id == null || id.Length != 32) return false;
        foreach (char c in id) if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    public static string NewId() => Guid.NewGuid().ToString("N");

    private static string PathFor(string id) => Path.Combine(Dir, id + ".bin");

    // ---------- encoding (any thread) ----------
    /// <summary>Encodes a frozen bitmap to PNG off the UI thread. Null when it fails or has more than <paramref name="maxPixels"/>.</summary>
    public static Task<ClipImage> EncodeAsync(BitmapSource frozen, long maxPixels) => Task.Run(() => Encode(frozen, maxPixels));

    /// <summary>Like <see cref="EncodeAsync(BitmapSource, long)"/> for PNG bytes another app put on the clipboard: the size is
    /// read from the header first, so an oversized image is refused before its pixels are decoded.</summary>
    public static Task<ClipImage> EncodeAsync(byte[] png, long maxPixels) => Task.Run(() =>
    {
        var source = DecodeChecked(png, maxPixels);
        return source == null ? null : Encode(source, maxPixels);
    });

    private static ClipImage Encode(BitmapSource source, long maxPixels)
    {
        try
        {
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0) return null;
            if ((long)source.PixelWidth * source.PixelHeight > maxPixels) return null;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            byte[] png = ms.ToArray();
            return new ClipImage(png, Convert.ToHexString(SHA256.HashData(png)), source.PixelWidth, source.PixelHeight);
        }
        catch { return null; }
    }

    private static BitmapSource DecodeChecked(byte[] png, long maxPixels)
    {
        try
        {
            if (png == null || png.Length == 0) return null;
            // PNG only (no other codec gets to parse clipboard data), header first.
            using (var probe = new MemoryStream(png, false))
            {
                var header = new PngBitmapDecoder(probe, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                var f = header.Frames[0];
                if (f.PixelWidth <= 0 || f.PixelHeight <= 0 || (long)f.PixelWidth * f.PixelHeight > maxPixels) return null;
            }
            using var ms = new MemoryStream(png, false);
            var frame = new PngBitmapDecoder(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            frame.Freeze();
            return frame;
        }
        catch { return null; }
    }

    // ---------- files ----------
    /// <summary>Encrypts and writes the PNG off the UI thread. False if the id is bad or the write fails.</summary>
    public static Task<bool> SaveAsync(string id, byte[] png) => Task.Run(() =>
    {
        if (!IsValidId(id) || png == null) return false;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(PathFor(id), ProtectedData.Protect(png, null, DataProtectionScope.CurrentUser));
            return true;
        }
        catch { return false; }
    });

    /// <summary>The decrypted PNG bytes, or null.</summary>
    public static byte[] LoadPng(string id)
    {
        if (!IsValidId(id)) return null;
        try { return ProtectedData.Unprotect(File.ReadAllBytes(PathFor(id)), null, DataProtectionScope.CurrentUser); }
        catch { return null; }
    }

    /// <summary>A small frozen copy for the list, decoded straight to <paramref name="decodeWidth"/> pixels wide so a big
    /// screenshot never sits in memory at full size. Null when the file is missing or can't be read.</summary>
    public static BitmapSource LoadThumbnail(string id, int decodeWidth) => Decode(LoadPng(id), Math.Max(1, decodeWidth));

    /// <summary>The full-size frozen image, or null.</summary>
    public static BitmapSource LoadFull(string id) => Decode(LoadPng(id), 0);

    /// <summary>Decodes PNG bytes this store wrote (0 = full size). Frozen, so it can cross threads. Null on failure.</summary>
    public static BitmapSource Decode(byte[] png, int decodeWidth)
    {
        if (png == null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // read it all now, so the stream can go
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = new MemoryStream(png, false);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    public static bool Delete(string id)
    {
        if (!IsValidId(id)) return false;
        try { File.Delete(PathFor(id)); return true; }
        catch { return false; }
    }

    /// <summary>Deletes image files that no history entry points to (left behind by a crash, or by an older clipboard.dat).
    /// Returns how many were deleted.</summary>
    public static int SweepOrphans(IEnumerable<string> liveIds)
    {
        int deleted = 0;
        try
        {
            if (!Directory.Exists(Dir)) return 0;
            var live = new HashSet<string>(liveIds ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(Dir, "*.bin"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (live.Contains(id)) continue;
                try { File.Delete(file); deleted++; } catch { }
            }
        }
        catch { }
        return deleted;
    }
}
