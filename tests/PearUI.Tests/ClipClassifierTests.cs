using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class ClipClassifierTests
{
    [Theory]
    [InlineData("https://example.com")]
    [InlineData("http://example.com/path?q=1&r=2#top")]
    [InlineData("HTTPS://EXAMPLE.COM/Upper")]
    [InlineData("https://localhost:8080/")]
    [InlineData("https://[::1]/")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("mailto:someone@example.com?subject=Hi")]
    [InlineData("file:///C:/Users/Public/notes.txt")]
    [InlineData("file://server/share/report.pdf")]
    public void Web_mail_and_file_uris_are_links(string text) => Assert.Equal(ClipKind.Link, ClipClassifier.Classify(text));

    [Theory]
    [InlineData("  https://example.com  ")]
    [InlineData("https://example.com\r\n")]
    [InlineData("\thttps://example.com\n")]
    public void Surrounding_whitespace_is_ignored(string text) => Assert.Equal(ClipKind.Link, ClipClassifier.Classify(text));

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(document.cookie)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("data:image/png;base64,iVBORw0KGgo=")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("ftp://example.com/file")]
    [InlineData("ms-settings:display")]
    [InlineData("tel:+15551234567")]
    public void Other_schemes_are_text(string text) => Assert.Equal(ClipKind.Text, ClipClassifier.Classify(text));

    [Theory]
    [InlineData("https://example.com\nhttps://example.org")]
    [InlineData("https://example.com\r\nsecond line")]
    [InlineData("first line\nhttps://example.com")]
    [InlineData("https://example.com and some words")]
    [InlineData("see https://example.com")]
    [InlineData("https://example.com/page and more words")]
    [InlineData("https://example.com/first\nhttps://example.com/second")]
    [InlineData("https://example.com/a\tb")]
    public void Several_lines_or_words_are_text(string text) => Assert.Equal(ClipKind.Text, ClipClassifier.Classify(text));

    [Theory]
    [InlineData("example.com")]
    [InlineData("www.example.com")]
    [InlineData("http://")]
    [InlineData("https://")]
    [InlineData("hello world")]
    [InlineData("C:\\Windows\\notepad.exe")]
    [InlineData("\\\\server\\share\\file.txt")]
    [InlineData("/usr/bin/env")]
    public void Not_an_absolute_uri_with_its_scheme_written_out_is_text(string text) => Assert.Equal(ClipKind.Text, ClipClassifier.Classify(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void Empty_or_missing_text_is_text(string text) => Assert.Equal(ClipKind.Text, ClipClassifier.Classify(text));
}
