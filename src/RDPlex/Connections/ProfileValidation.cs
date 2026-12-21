namespace RDCM;

public sealed record ProfileValidationIssue(string Field, string Message);

public static class ProfileValidation
{
    public static ProfileValidationIssue? Validate(
        ConnectionProfile profile,
        IEnumerable<ConnectionProfile> existingProfiles)
    {
        if (profile.Id == Guid.Empty)
        {
            return new("name", "This profile has an invalid identifier.");
        }
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            return new("name", "Enter a connection name.");
        }
        if (!ConnectionProfile.IsValidHost(profile.Host))
        {
            return new("host", "Enter a valid host name or IP address.");
        }
        if (profile.Port is < 1 or > 65535)
        {
            return new("port", "Enter a port between 1 and 65535.");
        }
        if (profile.Username is null || ConnectionProfile.ContainsLineBreak(profile.Username))
        {
            return new("username", "Username cannot contain line breaks.");
        }
        if (profile.Group is null || ConnectionProfile.ContainsLineBreak(profile.Group))
        {
            return new("group", "Group cannot contain line breaks.");
        }
        // A14: Notes may hold several lines; ConnectionProfile saves them in a form 1.5.3 still accepts.
        if (profile.Notes is null)
        {
            return new("notes", "Notes must be text.");
        }
        if (!profile.HasValidTags)
        {
            return new("tags", ProfileTags.Limits);
        }
        if (profile.LocalResources is { IsValid: false })
        {
            return new("resources", "This profile contains an unsupported local resource setting.");
        }
        if (!profile.HasValidEnvironment)
        {
            return new("environment", ProfileEnvironment.Limits);
        }
        if (profile.Gateway is { IsValid: false })
        {
            return new("gateway", ProfileGateway.Limits);
        }
        if (!profile.HasValidReconnectAttempts)
        {
            return new("reconnect", ConnectionProfile.ReconnectAttemptsLimits);
        }
        if (profile.WakeOnLan is { IsValid: false })
        {
            return new("wake", ProfileWakeOnLan.Limits);
        }
        if (existingProfiles.Any(existing => existing.Id != profile.Id &&
                string.Equals(existing.Name?.Trim(), profile.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return new("name", "A profile with this name already exists. Choose a distinct name.");
        }

        return null;
    }

    /// <summary>A distinct name for a copy: "Name (copy)", then "Name (copy 2)", and so on.</summary>
    public static string CopyName(string name, IEnumerable<ConnectionProfile> existingProfiles) =>
        CopyName(name, existingProfiles.Select(profile => profile.Name));

    internal static string CopyName(string name, IEnumerable<string> names)
    {
        var taken = names
            .Select(existing => existing?.Trim())
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baseName = name.Trim();
        var candidate = $"{baseName} (copy)";
        for (var number = 2; taken.Contains(candidate); number++)
        {
            candidate = $"{baseName} (copy {number})";
        }
        return candidate;
    }
}
