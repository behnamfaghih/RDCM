namespace RDCM;

public enum RedirectionPreference { Default, Allow, Block }

public enum RdpResource
{
    Clipboard, Drives, Printers, Microphone, SmartCards, RemoteAudio, Ports, Devices, PosDevices, Keyboard
}

/// <summary>Local preferences for new attempts. A default leaves the native setting alone.</summary>
public sealed record RdpLocalResources
{
    public RedirectionPreference Clipboard { get; init; }
    public RedirectionPreference Drives { get; init; }
    public RedirectionPreference Printers { get; init; }
    public RedirectionPreference Microphone { get; init; }

    internal static readonly RdpLocalResources Defaults = new();
    internal bool IsValid => Enum.IsDefined(Clipboard) && Enum.IsDefined(Drives) &&
        Enum.IsDefined(Printers) && Enum.IsDefined(Microphone);

    internal RedirectionPreference GetPreference(RdpResource resource) => resource switch
    {
        RdpResource.Clipboard => Clipboard,
        RdpResource.Drives => Drives,
        RdpResource.Printers => Printers,
        RdpResource.Microphone => Microphone,
        _ => RedirectionPreference.Default
    };

    internal RdpLocalResources TrackOverrides(RdpLocalResources current) => new()
    {
        Clipboard = current.Clipboard == RedirectionPreference.Default ? Clipboard : current.Clipboard,
        Drives = current.Drives == RedirectionPreference.Default ? Drives : current.Drives,
        Printers = current.Printers == RedirectionPreference.Default ? Printers : current.Printers,
        Microphone = current.Microphone == RedirectionPreference.Default ? Microphone : current.Microphone
    };
}

public sealed record RdpResourceObservation(RdpResource Resource, RedirectionPreference Requested, int? ControlValue,
    bool RequestAccepted)
{
    public string Name => RdpRedirection.Label(Resource);

    public string DescribeControl() => (Resource, ControlValue) switch
    {
        (_, null) => "Unknown",
        (RdpResource.RemoteAudio, 0) => "Play locally",
        (RdpResource.RemoteAudio, 1) => "Play on remote computer",
        (RdpResource.RemoteAudio, 2) => "Do not play",
        (RdpResource.Keyboard, 0) => "Windows shortcuts locally",
        (RdpResource.Keyboard, 1) => "Windows shortcuts remotely",
        (RdpResource.Keyboard, 2) => "Windows shortcuts remotely in full screen",
        (_, 0) => "Off",
        (_, 1) => "On",
        _ => "Unknown"
    };
}

public static class RdpRedirection
{
    private static readonly RdpResource[] Resources = Enum.GetValues<RdpResource>();

    internal static string Label(RdpResource resource) => resource switch
    {
        RdpResource.Drives => "Local drives",
        RdpResource.SmartCards => "Smart cards",
        RdpResource.RemoteAudio => "Remote audio playback",
        RdpResource.Ports => "COM and LPT ports",
        RdpResource.Devices => "Plug and Play devices",
        RdpResource.PosDevices => "Point-of-service devices",
        RdpResource.Keyboard => "Keyboard shortcuts",
        _ => resource.ToString()
    };

    public static IReadOnlyList<RdpResourceObservation> Apply(RdpLocalResources? options,
        Func<RdpResource, int?> read, Func<RdpResource, bool, bool> write,
        RdpLocalResources? previousOptions = null, IReadOnlyList<RdpResourceObservation>? initialSettings = null)
    {
        options ??= RdpLocalResources.Defaults;
        if (!options.IsValid)
        {
            throw new RdpClientException("This connection contains an unsupported local resource setting. Edit the connection before connecting.");
        }
        var rows = new List<RdpResourceObservation>(Resources.Length);
        foreach (var resource in Resources)
        {
            var preference = options.GetPreference(resource);
            var expected = preference switch
            {
                RedirectionPreference.Allow => 1,
                RedirectionPreference.Block => 0,
                _ when previousOptions?.GetPreference(resource) is RedirectionPreference.Allow or RedirectionPreference.Block =>
                    initialSettings?.FirstOrDefault(setting => setting.Resource == resource)?.ControlValue,
                _ => null
            };
            var accepted = expected is not int value || write(resource, value == 1);
            var readBack = read(resource);
            if (readBack is < 0 || readBack > (resource is RdpResource.Keyboard or RdpResource.RemoteAudio ? 2 : 1))
            {
                readBack = null;
            }
            accepted &= expected is null || readBack == expected;
            if (preference == RedirectionPreference.Block && !accepted)
            {
                throw new RdpClientException($"Could not confirm the requested block for {Label(resource).ToLowerInvariant()}. The connection was stopped.");
            }
            if (preference == RedirectionPreference.Default &&
                previousOptions?.GetPreference(resource) is RedirectionPreference.Allow or RedirectionPreference.Block &&
                (expected is null || !accepted))
            {
                throw new RdpClientException($"Could not restore the native default for {Label(resource).ToLowerInvariant()}. Close the tab and connect again.");
            }
            rows.Add(new(resource, preference, readBack, accepted));
        }
        return rows.AsReadOnly();
    }
}
