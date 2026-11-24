namespace FactionLens.Presentation
{
    internal static class LabelSelection
    {
        internal static bool CanSelect(int button, bool settingsClick) =>
            button == 0 && !settingsClick;
    }
}
