namespace yopet.Sdk;

public sealed class DialogViewOptions
{
    public bool ShowClose { get; init; } = true;

    public Func<double>? BottomInset { get; init; }
}
