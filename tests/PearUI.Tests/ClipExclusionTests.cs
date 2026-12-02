using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

/// <summary>
/// Windows has two clipboard formats an app can use to keep what it copies out of clipboard history: the presence of
/// ExcludeClipboardContentFromMonitorProcessing, or CanIncludeInClipboardHistory holding a DWORD 0.
/// </summary>
public class ClipExclusionTests
{
    [Theory]
    [InlineData(true, null, true)]                        // the exclude format alone
    [InlineData(false, new byte[] { 0, 0, 0, 0 }, true)]  // CanIncludeInClipboardHistory = 0
    [InlineData(false, new byte[] { 1, 0, 0, 0 }, false)] // CanIncludeInClipboardHistory = 1 allows it
    [InlineData(false, null, false)]                      // neither format
    [InlineData(false, new byte[] { 0, 0 }, false)]       // too short to be a DWORD: not a valid opt-out
    [InlineData(true, new byte[] { 1, 0, 0, 0 }, true)]   // the exclude format wins over an allow
    public void ShouldSkip_follows_both_Windows_formats(bool hasExclude, byte[] canInclude, bool skip)
    {
        Assert.Equal(skip, ClipExclusion.ShouldSkip(hasExclude, canInclude));
    }

    [Fact]
    public void ShouldSkip_treats_any_non_zero_DWORD_as_allowed()
    {
        // Any non-zero byte in the DWORD allows history; only the first four bytes are the value.
        Assert.False(ClipExclusion.ShouldSkip(false, new byte[] { 0, 1, 0, 0 }));
        Assert.False(ClipExclusion.ShouldSkip(false, new byte[] { 0, 0, 0, 1 }));
        Assert.True(ClipExclusion.ShouldSkip(false, new byte[] { 0, 0, 0, 0, 9 })); // only the first four bytes count
    }
}
