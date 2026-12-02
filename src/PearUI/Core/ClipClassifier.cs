namespace PearUI.Core;

/// <summary>What a clipboard history entry holds, for the Text / Links / Images filters.</summary>
public enum ClipKind { Text, Link, Image }

/// <summary>
/// Tells a link from plain text. Worked out each time the list is shown and never saved, so history files from
/// older versions load unchanged. Pure: this file must not use WPF, WinForms, P/Invoke or SettingsStore (the test
/// project compiles it on its own).
/// </summary>
public static class ClipClassifier
{
    // Only schemes that are safe and useful to open. javascript:, data:, vbscript: and the rest stay plain text.
    private static readonly string[] LinkSchemes = { "http", "https", "mailto", "file" };

    /// <summary>
    /// Link when the text, without the whitespace around it, is one absolute URI with an http, https, mailto or file
    /// scheme written out in full. Several lines or words, a bare path (C:\..., \\server\...) and anything else is Text.
    /// </summary>
    public static ClipKind Classify(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ClipKind.Text;
        string s = text.Trim();
        foreach (char c in s)
            if (char.IsWhiteSpace(c)) return ClipKind.Text; // a second line, or a link with words around it

        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return ClipKind.Text;
        if (Array.IndexOf(LinkSchemes, uri.Scheme) < 0) return ClipKind.Text;
        // Uri turns a bare Windows or UNC path into a file: URI; only count it when the scheme is actually typed.
        if (!s.StartsWith(uri.Scheme + ":", StringComparison.OrdinalIgnoreCase)) return ClipKind.Text;
        return ClipKind.Link;
    }
}
