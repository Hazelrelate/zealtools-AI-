namespace SelectionAssistant.Core.Selection;

public readonly record struct NativeWindowHandle(nint Value);

public readonly record struct ScreenPoint(int X, int Y);

public sealed record SelectionContext(
    string Text,
    NativeWindowHandle SourceWindow,
    string SourceProcessName,
    uint SourceProcessId,
    uint SourceThreadId,
    ScreenPoint MousePosition,
    DateTimeOffset CapturedAt)
{
    public const int MaxCharacters = 100_000;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);

    public bool IsOversized => Text.Length > MaxCharacters;
}
