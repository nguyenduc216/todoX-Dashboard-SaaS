using System.Security.Cryptography;
using TodoX.ReupVideo;
using TodoX.ReupVideo.Core;

namespace TodoX.AutoPost.Tests;

public sealed class UpdateTests : IDisposable
{
    private static readonly UpdateChannel Source = new("autopost", "todoX-AutoPost");
    private static readonly byte[] Exe = [1, 2, 3, 4];
    private readonly TempDir _dir = new();
    private readonly List<string> _urls = [];

    public void Dispose() => _dir.Dispose();

    private AppUpdater Updater(string file = "todoX-AutoPost-0.4.0.exe", string? sha = null) => new(new AppPaths(_dir.Path), new HttpClient(new Site(url =>
    {
        _urls.Add(url);
        return url.Contains("/api/")
            ? new StringContent($$"""{"version":"0.4.0","fileName":"{{file}}","fileUrl":"/downloads/autopost/{{file}}","sha256":"{{sha ?? Convert.ToHexString(SHA256.HashData(Exe))}}"}""")
            : new ByteArrayContent(Exe);
    })), new Version(0, 3, 0), Source);

    [Fact]
    public async Task NewVersionIsFoundAndDownloaded()
    {
        var updater = Updater();
        var info = await updater.CheckAsync(CancellationToken.None);
        var file = await updater.DownloadAsync(info!, CancellationToken.None);

        Assert.Equal(["https://todox.vn/api/landing/apps/autopost", "https://todox.vn/downloads/autopost/todoX-AutoPost-0.4.0.exe"], _urls);
        Assert.Equal(Exe, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task ChangedFileIsRefused()
    {
        var updater = Updater(sha: new string('A', 64));
        var info = await updater.CheckAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAsync(info!, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(updater.UpdatesDir));
    }

    [Fact]
    public async Task AnotherAppsFileIsNotAnUpdate() => Assert.Null(await Updater("todoX-ReupVideo-9.0.0.exe").CheckAsync(CancellationToken.None));

    [Theory]
    [InlineData("todoX-ReupVideo-1.0.8.exe", true)]
    [InlineData("todoX-AutoPost-0.4.0.exe", false)]
    [InlineData("todoX-ReupVideo-1.0.8.exe\n", false)]
    [InlineData("../todoX-ReupVideo-1.0.8.exe", false)]
    public void ReupVideoStillOnlyTakesItsOwnFiles(string name, bool ok) => Assert.Equal(ok, UpdateChannel.ReupVideo.IsReleaseName(name));

    private sealed class Site(Func<string, HttpContent> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = answer(request.RequestUri!.ToString()) });
    }
}
