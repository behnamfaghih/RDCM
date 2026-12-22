namespace RDCM;

/// <summary>One line in a details card: what it is, and its value. Shown by the DetailRows style.</summary>
internal sealed record DetailRow(string Label, string Value, string? Environment = null)
{
    /// <summary>What a list of rows announces for this one.</summary>
    public override string ToString() => $"{Label}: {Value}";
}
