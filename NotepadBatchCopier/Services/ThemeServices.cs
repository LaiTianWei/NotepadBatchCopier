using System.ComponentModel;
using System.Windows;

namespace NotepadBatchCopier.Services;

public static class ThemeServices
{

    public static bool IsNotDesignMode(this DependencyObject element)
    {
        bool isDesignMode = DesignerProperties.GetIsInDesignMode(element);
        return !isDesignMode;
    }

    public static bool IsDesignMode(this DependencyObject element)
    {
        bool isDesignMode = DesignerProperties.GetIsInDesignMode(element);
        return isDesignMode;
    }
}