using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;

namespace PatChes.Controls.PdfPreview;

public static class DisplayDpiHelper
{
    public static double GetDpiScale(Visual? visual)
    {
        if (visual == null) return 1.0;
        try
        {
            var topLevel = TopLevel.GetTopLevel(visual);
            if (topLevel != null) return topLevel.RenderScaling;
            return 1.0;
        }
        catch { return 1.0; }
    }
}