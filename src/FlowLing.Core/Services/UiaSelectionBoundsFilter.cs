using System.Windows;

namespace FlowLing.Core.Services;

public static class UiaSelectionBoundsFilter
{
    public static bool HasVisibleSelectionInWindow(IEnumerable<Rect> selectionBounds, Rect windowBounds)
    {
        if (!IsVisibleRect(windowBounds))
            return false;

        foreach (var selectionBound in selectionBounds)
        {
            if (!IsVisibleRect(selectionBound))
                continue;

            if (selectionBound.IntersectsWith(windowBounds))
                return true;
        }

        return false;
    }

    private static bool IsVisibleRect(Rect rect)
    {
        return !rect.IsEmpty &&
               !double.IsNaN(rect.X) &&
               !double.IsNaN(rect.Y) &&
               !double.IsNaN(rect.Width) &&
               !double.IsNaN(rect.Height) &&
               rect.Width > 0 &&
               rect.Height > 0;
    }
}
