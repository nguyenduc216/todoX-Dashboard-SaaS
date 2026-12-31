using System.Reflection;

namespace TodoX.AutoPost.App;

/// <summary>The step-by-step guide shipped inside the exe, so it always matches the version and works offline.</summary>
internal static class Guide
{
    public const string Facebook = "huong-dan-facebook.html", App = "huong-dan-app.html";
    private const string Prefix = "guide/";

    /// <summary>Writes the guide to <paramref name="folder"/> and returns the page to open.</summary>
    public static string Extract(string folder, string page)
    {
        Directory.CreateDirectory(folder);
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            using var source = assembly.GetManifestResourceStream(name)!;
            using var target = File.Create(Path.Combine(folder, name[Prefix.Length..]));
            source.CopyTo(target);
        }

        return Path.Combine(folder, page);
    }
}
