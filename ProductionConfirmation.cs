namespace RDCM;

/// <summary>
/// A15 (UI-UX W5): before RDCM starts a connection to a saved profile labelled Production, it asks, unless the user has
/// turned this off in Settings. It's the standard ChoiceDialog: Connect first, Cancel last and the default, so Enter or
/// Esc never connects by accident. Quick Connect has no saved label and is never asked about.
/// </summary>
public static class ProductionConfirmation
{
    public const string Title = "Connect to a production server?";
    public const int ConnectChoice = 0;

    public static bool IsRequired(string? environment, bool enabled) => enabled && ProfileEnvironment.IsProduction(environment);

    public static string Message(string name, string address) =>
        $"“{name}” ({address}) is labelled Production. Changes you make in this session affect a production server. " +
        "You can turn this confirmation off in Settings.";

    public static ChoiceDialog Create(string name, string address) => new(
        Title,
        Message(name, address),
        [
            new DialogChoice("Connect", $"Connect to the production server {name}"),
            new DialogChoice("Cancel", "Don't connect", IsDefault: true, IsCancel: true)
        ],
        ChoiceDialogKind.Warning);
}
