namespace FlowLing.Core.Localization;

public sealed record SupportedUiCulture(string Name, string DisplayName)
{
    public override string ToString() => DisplayName;
}
