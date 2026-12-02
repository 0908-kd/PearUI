using System.Buffers.Binary;

namespace PearUI.Core;

/// <summary>
/// Whether copied content asked to be left out of clipboard history. Windows defines two ways for an app (a password
/// manager, say) to ask: putting the "ExcludeClipboardContentFromMonitorProcessing" format on the clipboard, or putting
/// "CanIncludeInClipboardHistory" there holding a DWORD 0 (1 allows it). "CanUploadToCloudClipboard" only affects
/// syncing to other devices, so it is not checked.
/// See https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats (Cloud Clipboard and Clipboard History Formats).
/// Plain C# so the tests can link it.
/// </summary>
public static class ClipExclusion
{
    public const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";
    public const string CanIncludeFormat = "CanIncludeInClipboardHistory";

    /// <param name="hasExcludeFormat">True when <see cref="ExcludeFormat"/> is on the clipboard.</param>
    /// <param name="canIncludeInHistory">The bytes of <see cref="CanIncludeFormat"/>, or null when it isn't there.</param>
    public static bool ShouldSkip(bool hasExcludeFormat, byte[] canIncludeInHistory)
    {
        if (hasExcludeFormat) return true;
        return canIncludeInHistory != null && canIncludeInHistory.Length >= 4
               && BinaryPrimitives.ReadUInt32LittleEndian(canIncludeInHistory) == 0;
    }
}
