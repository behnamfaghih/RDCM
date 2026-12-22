namespace RDCM;

public sealed record ProfileValidationIssue(string Field, string Message);

public static class ProfileValidation
{
    /// <summary>The first problem with a profile, or null when it can be saved.</summary>
    public static ProfileValidationIssue? Validate(
        ConnectionProfile profile,
        IEnumerable<ConnectionProfile> existingProfiles) => Issues(profile, existingProfiles).FirstOrDefault();

    /// <summary>Every problem with a profile, at most one for each field, in the order of the editor's fields.</summary>
    public static IEnumerable<ProfileValidationIssue> Issues(
        ConnectionProfile profile,
        IEnumerable<ConnectionProfile> existingProfiles)
    {
        if (!ConnectionProfile.IsValidHost(profile.Host))
        {
            yield return new("host", "Enter a valid computer name or IP address.");
        }
        if (profile.Port is < 1 or > 65535)
        {
            yield return new("port", "Enter a port between 1 and 65535.");
        }
        if (profile.Id == Guid.Empty)
        {
            yield return new("name", "This connection has an invalid identifier.");
        }
        else if (string.IsNullOrWhiteSpace(profile.Name))
        {
            yield return new("name", "Enter a connection name.");
        }
        if (profile.Username is null || ConnectionProfile.ContainsLineBreak(profile.Username))
        {
            yield return new("username", "Username cannot contain line breaks.");
        }
        if (profile.Group is null || ConnectionProfile.ContainsLineBreak(profile.Group))
        {
            yield return new("group", "Group cannot contain line breaks.");
        }
        // A14: Notes may hold several lines; ConnectionProfile saves them in a form 1.5.3 still accepts.
        if (profile.Notes is null)
        {
            yield return new("notes", "Notes must be text.");
        }
        if (!profile.HasValidTags)
        {
            yield return new("tags", ProfileTags.Limits);
        }
        if (profile.LocalResources is { IsValid: false })
        {
            yield return new("resources", "This connection contains an unsupported local resource setting.");
        }
        if (!profile.HasValidEnvironment)
        {
            yield return new("environment", ProfileEnvironment.Limits);
        }
        if (profile.Gateway is { IsValid: false })
        {
            yield return new("gateway", ProfileGateway.Limits);
        }
        if (!profile.HasValidReconnectAttempts)
        {
            yield return new("reconnect", ConnectionProfile.ReconnectAttemptsLimits);
        }
        if (profile.WakeOnLan is { IsValid: false })
        {
            yield return new("wake", ProfileWakeOnLan.Limits);
        }
        if (profile.Id != Guid.Empty && !string.IsNullOrWhiteSpace(profile.Name) && existingProfiles.Any(existing => existing.Id != profile.Id &&
                string.Equals(existing.Name?.Trim(), profile.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            yield return new("name", "A connection with this name already exists. Choose a distinct name.");
        }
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
