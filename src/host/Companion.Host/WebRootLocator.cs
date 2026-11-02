using System.Reflection;

namespace Companion.Host;

internal static class WebRootLocator
{
    /// <summary>Published layout: wwwroot next to the executable. Debug builds: the project's wwwroot (Vite's output).</summary>
    public static string? Locate()
    {
        var published = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (File.Exists(Path.Combine(published, "index.html")))
        {
            return published;
        }

        return typeof(WebRootLocator).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "Companion.DevWebRoot")?.Value;
    }
}
