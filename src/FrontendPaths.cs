namespace Lemonkuma.Prober;

/// <summary>The browser page segments the bundled frontend owns; everything else stays with the API.</summary>
public static class FrontendPaths
{
    private static readonly string[] Pages = ["/authorize", "/device", "/console", "/bind"];

    /// <summary>Whether <paramref name="path"/> is (under) one of the frontend page routes.</summary>
    public static bool IsPage(PathString path) => Pages.Any(page => path.StartsWithSegments(page));
}
