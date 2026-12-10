using Zapret.Core.Rules;
using Xunit;

namespace Zapret.Tests;

public class PathPolicyTests
{
    private static readonly PathPolicy P = new(
        @"C:\Windows",
        @"C:\Program Files\Zapretoinator",
        new[]
        {
            @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\anna", @"C:\Users\anna\Desktop",
            @"C:\Users\anna\Downloads", @"C:\Users\anna\AppData\Local", @"C:\Users\anna\AppData\Roaming",
            @"C:\Users\anna\AppData\Local\Programs", @"C:\Users",
        });

    [Theory]
    [InlineData(@"C:\Windows\System32\curl.exe", ProtectionReason.PartOfWindows)]
    [InlineData(@"c:\windows\explorer.exe", ProtectionReason.PartOfWindows)]
    [InlineData(@"C:\Program Files\Zapretoinator\Zapret.App.exe", ProtectionReason.Zapretoinator)]
    [InlineData(@"C:\Users\anna\Desktop\notes.txt", ProtectionReason.NotAnExe)]
    [InlineData(@"C:\Program Files\Game\game.exe", ProtectionReason.None)]
    [InlineData(@"""C:\Program Files\Game\game.exe""", ProtectionReason.None)]
    [InlineData(@"C:\WindowsApps2\x.exe", ProtectionReason.None)]
    public void Check_classifies_paths(string path, ProtectionReason expected) =>
        Assert.Equal(expected, P.Check(path));

    [Theory]
    [InlineData(@"C:\Program Files\Game\game.exe", @"C:\Program Files\Game")]
    [InlineData(@"C:\Program Files\Game\bin\x64\game.exe", @"C:\Program Files\Game\bin\x64")]
    [InlineData(@"C:\Users\anna\AppData\Local\Discord\app-1.0.9163\Discord.exe", @"C:\Users\anna\AppData\Local\Discord")]
    [InlineData(@"C:\Users\anna\AppData\Local\Programs\Thing\1.2.3\thing.exe", @"C:\Users\anna\AppData\Local\Programs\Thing")]
    [InlineData(@"C:\Users\anna\Downloads\setup.exe", null)]
    [InlineData(@"C:\Users\anna\Desktop\tool.exe", null)]
    [InlineData(@"C:\Program Files\tool.exe", null)]
    [InlineData(@"D:\tool.exe", null)]
    public void ScopeFolder_never_widens_to_shared_places(string exe, string? expected) =>
        Assert.Equal(expected, P.ScopeFolderFor(exe));

    [Fact]
    public void IsUnder_requires_a_path_boundary()
    {
        Assert.True(PathPolicy.IsUnder(@"C:\Games\A\a.exe", @"C:\Games\A"));
        Assert.True(PathPolicy.IsUnder(@"C:\Games\A\a.exe", @"c:\games\a\"));
        Assert.False(PathPolicy.IsUnder(@"C:\Games\AB\a.exe", @"C:\Games\A"));
    }

    [Fact]
    public void Every_reason_has_a_friendly_message()
    {
        foreach (var r in Enum.GetValues<ProtectionReason>())
            if (r != ProtectionReason.None) Assert.False(string.IsNullOrWhiteSpace(PathPolicy.HumanMessage(r)));
    }
}
