using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace SelectionAssistant.Infrastructure.Selection;

internal readonly record struct DirectSelectionReadResult(bool IsSupported, string? Text)
{
    internal static DirectSelectionReadResult Unsupported() => new(false, null);
    internal static DirectSelectionReadResult Empty() => new(true, null);
    internal static DirectSelectionReadResult Selected(string text) => new(true, text);
}

internal interface ITextSelectionReader
{
    DirectSelectionReadResult Read(TriggerContext trigger);
}

internal sealed class NullTextSelectionReader : ITextSelectionReader
{
    public DirectSelectionReadResult Read(TriggerContext trigger) =>
        DirectSelectionReadResult.Unsupported();
}

public sealed class UiAutomationSelectionReader : ITextSelectionReader
{
    DirectSelectionReadResult ITextSelectionReader.Read(TriggerContext trigger) => ReadCore(trigger);

    internal static DirectSelectionReadResult ReadCore(TriggerContext trigger)
    {
        var supported = false;
        foreach (var element in GetCandidates(trigger.MousePosition))
        {
            var result = TryReadElement(element, trigger.ProcessId);
            if (!result.IsSupported)
            {
                continue;
            }

            supported = true;
            if (!string.IsNullOrWhiteSpace(result.Text))
            {
                return result;
            }
        }

        return supported
            ? DirectSelectionReadResult.Empty()
            : DirectSelectionReadResult.Unsupported();
    }

    private static IEnumerable<AutomationElement> GetCandidates(ScreenPoint point)
    {
        AutomationElement? focused = null;
        try
        {
            focused = AutomationElement.FocusedElement;
        }
        catch (ElementNotAvailableException)
        {
            // Try the pointer target below.
        }
        catch (InvalidOperationException)
        {
            // The active provider disappeared between activation and lookup.
        }

        if (focused is not null)
        {
            yield return focused;
        }

        AutomationElement? pointed = null;
        try
        {
            pointed = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
        }
        catch (ElementNotAvailableException)
        {
            yield break;
        }
        catch (InvalidOperationException)
        {
            yield break;
        }

        if (pointed is not null &&
            (focused is null || !Automation.Compare(focused, pointed)))
        {
            yield return pointed;
        }
    }

    private static DirectSelectionReadResult TryReadElement(
        AutomationElement start,
        uint expectedProcessId)
    {
        var current = start;
        for (var depth = 0; depth < 12 && current is not null; depth++)
        {
            try
            {
                if (current.Current.ProcessId != expectedProcessId)
                {
                    return DirectSelectionReadResult.Unsupported();
                }

                if (current.TryGetCurrentPattern(TextPattern.Pattern, out var patternObject) &&
                    patternObject is TextPattern pattern)
                {
                    return ReadTextPattern(pattern);
                }

                current = TreeWalker.ControlViewWalker.GetParent(current);
            }
            catch (ElementNotAvailableException)
            {
                return DirectSelectionReadResult.Unsupported();
            }
            catch (InvalidOperationException)
            {
                return DirectSelectionReadResult.Unsupported();
            }
            catch (UnauthorizedAccessException)
            {
                return DirectSelectionReadResult.Unsupported();
            }
        }

        return DirectSelectionReadResult.Unsupported();
    }

    private static DirectSelectionReadResult ReadTextPattern(TextPattern pattern)
    {
        TextPatternRange[] ranges;
        try
        {
            ranges = pattern.GetSelection();
        }
        catch (InvalidOperationException)
        {
            return DirectSelectionReadResult.Unsupported();
        }

        if (ranges.Length == 0)
        {
            return DirectSelectionReadResult.Empty();
        }

        var remaining = SelectionContext.MaxCharacters + 1;
        var text = new StringBuilder(Math.Min(remaining, 4096));
        foreach (var range in ranges)
        {
            if (remaining <= 0)
            {
                break;
            }

            var part = range.GetText(remaining);
            if (string.IsNullOrEmpty(part))
            {
                continue;
            }

            if (text.Length > 0)
            {
                text.AppendLine();
                remaining--;
            }

            text.Append(part);
            remaining -= part.Length;
        }

        return string.IsNullOrWhiteSpace(text.ToString())
            ? DirectSelectionReadResult.Empty()
            : DirectSelectionReadResult.Selected(text.ToString());
    }
}
