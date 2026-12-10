namespace Zapret.Core.Rules;

/// <summary>One program the user put on the list.</summary>
public sealed class AppRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";

    /// <summary>Install folder whose every exe is blocked together with the main exe; null = only the exe itself.</summary>
    public string? Folder { get; set; }

    public bool Blocked { get; set; } = true;

    /// <summary>When set and in the future, the block is temporarily lifted.</summary>
    public DateTime? AllowUntilUtc { get; set; }

    /// <summary>Executables outside the folder that were seen as children of the program.</summary>
    public List<string> Helpers { get; set; } = new();

    /// <summary>System helpers (cmd, powershell…) that the program launched; we can't block them globally.</summary>
    public List<string> SystemHelpersSeen { get; set; } = new();

    /// <summary>Helpers the user released ("this is a separate program"); never blocked again for this rule.</summary>
    public List<string> IgnoredHelpers { get; set; } = new();

    /// <summary>Separate installed programs (own Start menu shortcut) that this program opened; not blocked.</summary>
    public List<string> IndependentSeen { get; set; } = new();

    public long BlockedAttempts { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;

    public bool IsEffectivelyBlocked(DateTime nowUtc) =>
        Blocked && (AllowUntilUtc is null || AllowUntilUtc <= nowUtc);
}

public sealed class RuleFile
{
    public int Version { get; set; } = 1;
    public List<AppRule> Rules { get; set; } = new();
}

public sealed class AppliedFile
{
    public List<Wfp.AppliedFilter> Filters { get; set; } = new();
}
