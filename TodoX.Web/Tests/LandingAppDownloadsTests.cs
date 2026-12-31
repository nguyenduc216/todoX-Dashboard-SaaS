using TodoX.Landing.Services;
using Xunit;

namespace TodoX.Web.Tests;

/// <summary>Landing "Tải app": only the build named by the app's manifest.json can be downloaded.</summary>
public sealed class LandingAppDownloadsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "landing-apps-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private void Release(string manifestJson, params string[] files) => ReleaseFor("reupvideo", manifestJson, files);

    private void ReleaseFor(string app, string manifestJson, params string[] files)
    {
        var folder = Path.Combine(_root, app);
        Directory.CreateDirectory(folder);
        foreach (var f in files)
        {
            File.WriteAllText(Path.Combine(folder, f), "exe");
        }

        File.WriteAllText(Path.Combine(folder, "manifest.json"), manifestJson);
    }

    [Fact]
    public void LatestReadsAppFileFromManifest()
    {
        Release("""{"version":"1.0.0","publishedAt":"2026-11-19T09:00:00Z","files":[{"name":"todoX-ReupVideo-1.0.0.exe","kind":"app","sha256":"ABC123"}]}""", "todoX-ReupVideo-1.0.0.exe", "other.exe");

        var release = AppDownloads.Latest(_root, "reupvideo");

        Assert.NotNull(release);
        Assert.Equal("1.0.0", release!.Version);
        Assert.Equal("todoX-ReupVideo-1.0.0.exe", release.FileName);
        Assert.Equal(3, release.Size);
        Assert.Equal("ABC123", release.Sha256); // the desktop app checks it before updating itself
    }

    [Fact]
    public void DownloaderInstallerIsServedFromItsOwnFolder()
    {
        // todoX Downloader (Electron app) updates itself from /api/landing/apps/downloader, like ReupVideo.
        ReleaseFor("downloader", """{"app":"downloader","version":"0.4.0","files":[{"name":"todoX-Downloader-Setup-0.4.0.exe","kind":"app","sha256":"BB9C"}]}""", "todoX-Downloader-Setup-0.4.0.exe");

        var release = AppDownloads.Latest(_root, "downloader");

        Assert.NotNull(release);
        Assert.Equal("downloader", release!.App);
        Assert.Equal("0.4.0", release.Version);
        Assert.Equal("todoX-Downloader-Setup-0.4.0.exe", release.FileName);
        Assert.Equal("BB9C", release.Sha256);
        Assert.Null(AppDownloads.Latest(_root, "reupvideo")); // apps never read each other's folder
    }

    [Fact]
    public void AutoPostIsServedFromItsOwnFolder()
    {
        ReleaseFor("autopost", """{"app":"autopost","version":"0.3.0","files":[{"name":"todoX-AutoPost-0.3.0.exe","kind":"app","sha256":"AA11"}]}""", "todoX-AutoPost-0.3.0.exe");

        var release = AppDownloads.Latest(_root, "autopost");

        Assert.Equal(("autopost", "0.3.0", "todoX-AutoPost-0.3.0.exe", "AA11"), (release!.App, release.Version, release.FileName, release.Sha256));
        Assert.Null(AppDownloads.Latest(_root, "reupvideo"));
    }

    [Fact]
    public void RulesAreServedOnlyWhenValidJsonObject()
    {
        // todoX Downloader polls /api/landing/apps/downloader/rules for new ways to find videos.
        Assert.Null(AppDownloads.Rules(_root, "downloader")); // no folder yet

        var folder = Path.Combine(_root, "downloader");
        Directory.CreateDirectory(folder);
        Assert.Null(AppDownloads.Rules(_root, "downloader")); // no rules.json

        const string valid = """{"schema":1,"version":2}""";
        File.WriteAllText(Path.Combine(folder, "rules.json"), valid);
        Assert.Equal(valid, AppDownloads.Rules(_root, "downloader"));

        File.WriteAllText(Path.Combine(folder, "rules.json"), "{ broken");
        Assert.Null(AppDownloads.Rules(_root, "downloader"));

        File.WriteAllText(Path.Combine(folder, "rules.json"), "[1,2]");
        Assert.Null(AppDownloads.Rules(_root, "downloader")); // must be an object

        File.WriteAllText(Path.Combine(folder, "rules.json"), "{\"x\":\"" + new string('a', (int)AppDownloads.MaxRulesBytes) + "\"}");
        Assert.Null(AppDownloads.Rules(_root, "downloader")); // too big

        File.WriteAllText(Path.Combine(folder, "rules.json"), valid);
        Assert.Null(AppDownloads.Rules(_root, "editvideo")); // only known apps
        Assert.Null(AppDownloads.Rules(_root, "../downloader"));
    }

    [Fact]
    public void NoFolderOrUnknownAppMeansNoDownload()
    {
        Assert.Null(AppDownloads.Latest(_root, "reupvideo"));
        Release("""{"version":"1.0.0","files":[{"name":"a.exe","kind":"app"}]}""", "a.exe");
        Assert.Null(AppDownloads.Latest(_root, "editvideo"));
        Assert.Null(AppDownloads.Latest(_root, "../reupvideo"));
    }

    [Fact]
    public void BrokenManifestOrMissingFileMeansNoDownload()
    {
        Release("{ not json", "a.exe");
        Assert.Null(AppDownloads.Latest(_root, "reupvideo"));

        Release("""{"version":"1.0.0","files":[{"name":"missing.exe","kind":"app"}]}""");
        Assert.Null(AppDownloads.Latest(_root, "reupvideo"));
    }

    [Theory]
    [InlineData("todoX-ReupVideo-1.0.0.exe", true)]
    [InlineData("../secret.exe", false)]
    [InlineData("..\\secret.exe", false)]
    [InlineData("C:secret.exe", false)]
    [InlineData("manifest.json", false)]
    [InlineData(".hidden.exe", false)]
    [InlineData("", false)]
    public void OnlyPlainExeNamesAreServed(string name, bool ok) => Assert.Equal(ok, AppDownloads.IsSafeFileName(name));

    [Fact]
    public void ManifestCannotPointOutsideTheAppFolder()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "secret.exe"), "x");
        Release("""{"version":"1.0.0","files":[{"name":"../secret.exe","kind":"app"}]}""");
        Assert.Null(AppDownloads.Latest(_root, "reupvideo"));
    }
}
