using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PearUI.Core;

public sealed class ClipEntry
{
    private string _text = "";
    private ClipKind? _kind; // worked out the first time it is asked for

    public string Text { get => _text; set { _text = value ?? ""; _kind = null; } }
    public bool Pinned { get; set; }
    public DateTime Time { get; set; } = DateTime.Now;

    // An image entry has an empty Text and these set. They are left out of the file for text entries, so the file
    // keeps its old shape and older versions still read it.
    /// <summary>The image file in ClipImageStore.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string ImageId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Width { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Height { get; set; }
    /// <summary>SHA-256 of the image's PNG (hex), to spot the same image copied again.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string Hash { get; set; }

    [JsonIgnore] public bool IsImage => !string.IsNullOrEmpty(ImageId);

    /// <summary>Text, Link or Image, for the filters. Not saved: it is worked out from the entry when shown.</summary>
    [JsonIgnore]
    public ClipKind Kind
    {
        get
        {
            if (IsImage) return ClipKind.Image;
            _kind ??= ClipClassifier.Classify(_text);
            return _kind.Value;
        }
    }
}

/// <summary>
/// Remembers text copied to the clipboard (like Maccy) until the user clears it, and copied images too when that is
/// switched on (Settings: ClipboardImages). Entries can be pinned (kept through "Clear History") or deleted one by
/// one. History is saved to disk encrypted for the current Windows user (DPAPI), images as separate files (see
/// <see cref="ClipImageStore"/>), and anything an app (a password manager, say) marks as excluded from clipboard history,
/// by either of Windows' two formats, is never recorded (see <see cref="ClipExclusion"/>).
/// </summary>
public sealed class ClipboardHistory
{
    public static ClipboardHistory Instance { get; } = new();

    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int MaxUnpinned = 5000; // safety net only; history otherwise stays until the user clears it
    private const int MaxLength = 200_000;
    private const int MaxImages = 30;                      // unpinned images kept; each is a file of up to a few MB
    private const long MaxImagePixels = 8L * 1024 * 1024;  // 8 megapixels, so a 3840x2160 screenshot still fits
    private const int MaxPngBytes = 64 * 1024 * 1024;
    private const uint CF_DIB = 8;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern UIntPtr GlobalSize(IntPtr hMem);

    private readonly List<ClipEntry> _items = new(); // newest first
    private HwndSource _source;
    // Something we put on the clipboard ourselves (an entry being restored) is not recorded again. The clipboard's
    // sequence number identifies it, which works for images too: their bytes change on the way through the clipboard.
    private uint _ownSequence;
    private bool _restoring;
    private bool _loaded;
    private SavedFileState _fileState; // Unreadable: clipboard.dat is kept as it is for this session (see SavedFile)
    private DispatcherTimer _saveTimer;

    private static string FilePath => Path.Combine(SettingsStore.Folder, "clipboard.dat");

    /// <summary>Pinned entries first, then the rest, newest first.</summary>
    public IReadOnlyList<ClipEntry> Items
    {
        get
        {
            EnsureLoaded();
            return _items.Where(i => i.Pinned).Concat(_items.Where(i => !i.Pinned)).ToList();
        }
    }

    public event Action Changed;

    public void Start()
    {
        EnsureLoaded();
        if (_source != null) return;
        _source = new HwndSource(new HwndSourceParameters("PearUIClipboard") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */, Width = 0, Height = 0 });
        _source.AddHook(WndProc);
        AddClipboardFormatListener(_source.Handle);
    }

    public void Stop()
    {
        SaveNow();
        if (_source == null) return;
        RemoveClipboardFormatListener(_source.Handle);
        _source.Dispose();
        _source = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            handled = true;
            if (SettingsStore.Current.ClipboardHistory)
                Application.Current?.Dispatcher.BeginInvoke(() => _ = CaptureAsync());
        }
        return IntPtr.Zero;
    }

    private async Task CaptureAsync()
    {
        if (!SettingsStore.Current.ClipboardHistory) return;
        for (int attempt = 0; attempt < 5; attempt++) // the clipboard is often locked by the app that just copied
        {
            byte[] png;
            BitmapSource bitmap;
            try
            {
                // The opt-out formats and the content must come from the same copy. If the clipboard changes while
                // they are read, this capture is dropped: the newer copy sends its own update and is checked then.
                uint sequence = GetClipboardSequenceNumber();
                if (IsOwnCopy()) return;
                if (ClipExclusion.ShouldSkip(Clipboard.ContainsData(ClipExclusion.ExcludeFormat), ReadFormatBytes(ClipExclusion.CanIncludeFormat))) return;
                if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText();
                    if (GetClipboardSequenceNumber() != sequence) return;
                    if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength) return;
                    Add(text);
                    return;
                }
                // An image only when there is no text, so cells copied from a spreadsheet (text plus a picture of
                // them) stay text.
                if (!SettingsStore.Current.ClipboardImages || !ReadImage(out png, out bitmap)) return;
                if (GetClipboardSequenceNumber() != sequence) return;
            }
            catch { await Task.Delay(60); continue; }
            await AddImageAsync(png, bitmap); // outside the try: never retried, so never added twice
            return;
        }
    }

    private bool IsOwnCopy() => _restoring || (_ownSequence != 0 && GetClipboardSequenceNumber() == _ownSequence);

    /// <summary>
    /// The first bytes of a clipboard format (enough for a DWORD), or null when it isn't on the clipboard. WPF hands
    /// registered formats back as a MemoryStream, sometimes as a byte array. Throws while the clipboard is busy (the
    /// caller tries again, and records nothing if it never succeeds).
    /// </summary>
    private static byte[] ReadFormatBytes(string format)
    {
        if (!Clipboard.ContainsData(format)) return null;
        switch (Clipboard.GetData(format))
        {
            case byte[] bytes:
                return bytes;
            case Stream stream when stream.CanRead:
                if (stream.CanSeek) stream.Position = 0;
                var buffer = new byte[16];
                int total = 0, read;
                while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0) total += read;
                return buffer[..total];
            default:
                return null;
        }
    }

    /// <summary>
    /// The image on the clipboard: the "PNG" format when the app offers it (it keeps transparency), else the bitmap.
    /// False when there is none or it is bigger than <see cref="MaxImagePixels"/>; throws while the clipboard is busy
    /// (the caller tries again).
    /// </summary>
    private bool ReadImage(out byte[] png, out BitmapSource bitmap)
    {
        png = null;
        bitmap = null;
        if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is Stream s && s.CanSeek && s.Length > 0 && s.Length <= MaxPngBytes)
        {
            using var ms = new MemoryStream((int)s.Length);
            s.Position = 0;
            s.CopyTo(ms);
            png = ms.ToArray();
            return true;
        }
        if (!Clipboard.ContainsImage() || !DibSize(out long w, out long h) || w * h > MaxImagePixels) return false;
        bitmap = Clipboard.GetImage();
        if (bitmap == null) return false;
        if (!bitmap.CanFreeze) bitmap = new WriteableBitmap(bitmap); // a copy that can cross to the encoding thread
        bitmap.Freeze();
        return true;
    }

    /// <summary>
    /// The size in the header of the clipboard's DIB, read where it lies, so an oversized bitmap is refused before WPF
    /// decodes it. Throws when the clipboard can't be opened (busy).
    /// </summary>
    private bool DibSize(out long width, out long height)
    {
        width = height = 0;
        if (!OpenClipboard(_source?.Handle ?? IntPtr.Zero)) throw new IOException("The clipboard is busy.");
        try
        {
            IntPtr handle = GetClipboardData(CF_DIB);
            if (handle == IntPtr.Zero) return false;
            IntPtr p = GlobalLock(handle);
            if (p == IntPtr.Zero) return false;
            try
            {
                if (GlobalSize(handle).ToUInt64() < 12) return false;
                int headerSize = Marshal.ReadInt32(p);
                if (headerSize == 12) // BITMAPCOREHEADER: 16-bit sizes
                {
                    width = (ushort)Marshal.ReadInt16(p, 4);
                    height = (ushort)Marshal.ReadInt16(p, 6);
                }
                else if (headerSize >= 40) // BITMAPINFOHEADER and later; a negative height means top-down rows
                {
                    width = Marshal.ReadInt32(p, 4);
                    height = Math.Abs((long)Marshal.ReadInt32(p, 8));
                }
            }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
        return width > 0 && height > 0;
    }

    private async Task AddImageAsync(byte[] png, BitmapSource bitmap)
    {
        var image = png != null ? await ClipImageStore.EncodeAsync(png, MaxImagePixels) : await ClipImageStore.EncodeAsync(bitmap, MaxImagePixels);
        if (image == null || MoveImageToTop(image.Hash)) return;
        string id = ClipImageStore.NewId();
        if (!await ClipImageStore.SaveAsync(id, image.Png)) return;
        // The same image may have been added while this one was written, or keeping images switched off.
        if (MoveImageToTop(image.Hash) || !SettingsStore.Current.ClipboardImages || !SettingsStore.Current.ClipboardHistory)
        {
            ClipImageStore.Delete(id);
            return;
        }
        _items.Insert(0, new ClipEntry { ImageId = id, Width = image.Width, Height = image.Height, Hash = image.Hash, Time = DateTime.Now });
        TrimAndSave();
    }

    /// <summary>When an image with this hash is already in the history, moves it to the top (keeping its pin) and returns true.</summary>
    private bool MoveImageToTop(string hash)
    {
        EnsureLoaded();
        var existing = _items.FirstOrDefault(i => i.IsImage && i.Hash == hash);
        if (existing == null) return false;
        _items.Remove(existing);
        existing.Time = DateTime.Now;
        _items.Insert(0, existing);
        TrimAndSave();
        return true;
    }

    private void Add(string text)
    {
        EnsureLoaded();
        bool pinned = false;
        var existing = _items.FirstOrDefault(i => i.Text == text);
        if (existing != null) { pinned = existing.Pinned; _items.Remove(existing); }
        _items.Insert(0, new ClipEntry { Text = text, Pinned = pinned, Time = DateTime.Now });
        TrimAndSave();
    }

    /// <summary>Puts an entry back on the clipboard and moves it to the top of the list.</summary>
    public bool Restore(ClipEntry entry)
    {
        object data = entry.Text;
        if (entry.IsImage)
        {
            var png = ClipImageStore.LoadPng(entry.ImageId);
            var bitmap = ClipImageStore.Decode(png, 0);
            if (bitmap == null) return false; // the file is gone or can't be decrypted
            var image = new DataObject();
            image.SetImage(bitmap);
            image.SetData("PNG", new MemoryStream(png, false)); // keeps transparency for apps that read it
            data = image;
        }
        _restoring = true;
        try
        {
            for (int i = 0; i < 5; i++)
            {
                try { Clipboard.SetDataObject(data, true); break; }
                catch { System.Threading.Thread.Sleep(30); if (i == 4) return false; }
            }
            _ownSequence = GetClipboardSequenceNumber();
        }
        finally { _restoring = false; }
        if (_items.Remove(entry)) _items.Insert(0, entry);
        entry.Time = DateTime.Now;
        TrimAndSave();
        return true;
    }

    public void TogglePin(ClipEntry entry)
    {
        entry.Pinned = !entry.Pinned;
        TrimAndSave();
    }

    public void Remove(ClipEntry entry)
    {
        if (!_items.Remove(entry)) return;
        DeleteImage(entry);
        TrimAndSave();
    }

    /// <summary>Clears everything except pinned entries.</summary>
    public void Clear()
    {
        EnsureLoaded();
        foreach (var entry in _items.Where(i => !i.Pinned)) DeleteImage(entry);
        _items.RemoveAll(i => !i.Pinned);
        TrimAndSave();
    }

    private static void DeleteImage(ClipEntry entry)
    {
        if (entry.IsImage) ClipImageStore.Delete(entry.ImageId);
    }

    private void TrimAndSave()
    {
        int unpinned = 0, images = 0;
        for (int i = 0; i < _items.Count; i++)
        {
            var entry = _items[i];
            if (entry.Pinned) continue;
            if (++unpinned <= MaxUnpinned && (!entry.IsImage || ++images <= MaxImages)) continue;
            _items.RemoveAt(i--); // the oldest past either limit
            unpinned--;
            DeleteImage(entry);
        }
        Changed?.Invoke();
        ScheduleSave();
    }

    // ---------- persistence (encrypted for this Windows user) ----------
    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        _fileState = SavedFile.Load(FilePath, File.Exists, path =>
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            var list = JsonSerializer.Deserialize<List<ClipEntry>>(Encoding.UTF8.GetString(plain));
            foreach (var e in list ?? new())
            {
                if (e == null) continue;
                if (e.ImageId != null && !ClipImageStore.IsValidId(e.ImageId)) e.ImageId = null;
                if (e.IsImage || !string.IsNullOrEmpty(e.Text)) _items.Add(e);
            }
            return true;
        });
        if (!SavedFile.MayOverwrite(_fileState))
        {
            // clipboard.dat is there but couldn't be read (locked, damaged, or encrypted for another profile). It is
            // never overwritten this session, and no image is swept, so nothing in it is lost; the next start tries again.
            _items.Clear();
            return;
        }
        // Image files no entry points to (PearUI closed between writing an image and saving the list).
        ClipImageStore.SweepOrphans(_items.Where(i => i.IsImage).Select(i => i.ImageId));
    }

    private void ScheduleSave()
    {
        _saveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _saveTimer.Tick -= OnSaveTick;
        _saveTimer.Tick += OnSaveTick;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnSaveTick(object sender, EventArgs e)
    {
        _saveTimer.Stop();
        SaveNow();
    }

    public void SaveNow()
    {
        if (!_loaded || !SavedFile.MayOverwrite(_fileState)) return;
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            var json = JsonSerializer.Serialize(_items);
            File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser));
        }
        catch { }
    }
}
