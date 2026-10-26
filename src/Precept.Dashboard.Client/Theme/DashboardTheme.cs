using MudBlazor;

namespace Precept.Dashboard.Client.Theme;

/// <summary>
/// The page's one MudBlazor theme. Its colours are the tokens at the top of <c>app.css</c>, so a Mud
/// component and a hand-written row beside it are the same grey, the same accent and the same green.
/// </summary>
/// <remarks>
/// Written twice, here and in the stylesheet, because the stylesheet has to paint before .NET has
/// loaded and MudBlazor's palette is a .NET object. A colour changed in one is changed in the other.
/// </remarks>
internal static class DashboardTheme
{
    // The stack app.css calls --font. No web font: nothing is downloaded, and the page's policy
    // would refuse one from anywhere else.
    private static readonly string[] Font = ["-apple-system", "BlinkMacSystemFont", "Segoe UI", "Inter", "system-ui", "sans-serif"];

    public static MudTheme Value { get; } = new()
    {
        PaletteDark = new PaletteDark
        {
            Black = "#0b0c10",
            Background = "#101115",
            BackgroundGray = "#1b1d24",
            Surface = "#14151a",
            AppbarBackground = "#101115",
            AppbarText = "#e7e8ee",
            DrawerBackground = "#14151a",
            DrawerText = "#e7e8ee",
            Primary = "#7c8cff",
            PrimaryContrastText = "#0b0c10",
            TextPrimary = "#e7e8ee",
            TextSecondary = "#8b8e9c",
            ActionDefault = "#8b8e9c",
            LinesDefault = "#22242c",
            LinesInputs = "#2a2d36",
            Divider = "#22242c",
            TableLines = "#22242c",
            Success = "#4ade80",
            Error = "#f87171",
            Warning = "#f0c878",
        },
        PaletteLight = new PaletteLight
        {
            Background = "#f7f7f9",
            BackgroundGray = "#eef0f4",
            Surface = "#ffffff",
            AppbarBackground = "#f7f7f9",
            AppbarText = "#1c1d22",
            DrawerBackground = "#ffffff",
            DrawerText = "#1c1d22",
            Primary = "#4f5bd5",
            PrimaryContrastText = "#ffffff",
            TextPrimary = "#1c1d22",
            TextSecondary = "#5d6070",
            ActionDefault = "#5d6070",
            LinesDefault = "#e2e3e8",
            LinesInputs = "#d4d6de",
            Divider = "#e2e3e8",
            TableLines = "#e2e3e8",
            Success = "#15803d",
            Error = "#b91c1c",
            Warning = "#a16207",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = Font },

            // The library's buttons shout in capitals by default; the page's labels are sentences.
            Button = new ButtonTypography { FontFamily = Font, TextTransform = "none" },
        },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "7px" },
    };
}
