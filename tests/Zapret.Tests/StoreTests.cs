using Zapret.Core.Ipc;
using Zapret.Core.Rules;
using System.Text.Json;
using Xunit;

namespace Zapret.Tests;

public class StoreTests
{
    [Fact]
    public void Rules_roundtrip_through_disk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "zt-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(dir, "rules.json");
        var rf = new RuleFile();
        rf.Rules.Add(new AppRule { Name = "Мессенджер", ExePath = @"C:\Apps\m.exe", Helpers = { @"C:\Other\h.exe" }, BlockedAttempts = 7 });
        JsonStore.Save(file, rf);
        JsonStore.Save(file, rf); // replace path
        var back = JsonStore.Load<RuleFile>(file);
        Assert.Single(back.Rules);
        Assert.Equal("Мессенджер", back.Rules[0].Name);
        Assert.Equal(7, back.Rules[0].BlockedAttempts);
        Assert.Equal(@"C:\Other\h.exe", back.Rules[0].Helpers[0]);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Broken_file_does_not_crash()
    {
        var dir = Path.Combine(Path.GetTempPath(), "zt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "rules.json");
        File.WriteAllText(file, "{ not json");
        var back = JsonStore.Load<RuleFile>(file);
        Assert.Empty(back.Rules);
        Assert.True(File.Exists(file + ".broken"));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Temporary_allow_lifts_block_only_until_deadline()
    {
        var now = DateTime.UtcNow;
        var r = new AppRule { Blocked = true, AllowUntilUtc = now.AddMinutes(10) };
        Assert.False(r.IsEffectivelyBlocked(now));
        Assert.True(r.IsEffectivelyBlocked(now.AddMinutes(11)));
        r.Blocked = false;
        Assert.False(r.IsEffectivelyBlocked(now.AddMinutes(11)));
    }

    [Fact]
    public void Wire_format_is_camel_case()
    {
        var json = JsonSerializer.Serialize(new Request { Cmd = "add", Path = "x" }, Wire.Json);
        Assert.Contains("\"cmd\":\"add\"", json);
        Assert.DoesNotContain("seconds", json);
    }
}
