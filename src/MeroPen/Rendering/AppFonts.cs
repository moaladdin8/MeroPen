using Avalonia;
using Avalonia.Media;

namespace MeroPen.Rendering;

public static class AppFonts
{
    public const string FamilyUri = "avares://MeroPen/Assets/Fonts#IBM Plex Sans Arabic";
    public static readonly FontFamily Family = new(FamilyUri);
}
