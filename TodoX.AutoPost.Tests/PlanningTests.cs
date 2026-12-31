using System.Buffers.Binary;
using System.Text;
using ClosedXML.Excel;

namespace TodoX.AutoPost.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("autopost-").FullName;

    public string File(string relative, byte[]? content = null)
    {
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, content ?? [1]);
        return full;
    }

    public void Dispose() => Directory.Delete(Path, true);
}

public class PlanningTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 9, 0, 0);
    private static readonly Channel PageA = new(ChannelKind.Fanpage, "111", "Đồ gia dụng");
    private static readonly Channel PageB = new(ChannelKind.Fanpage, "222", "Mẹ và bé");
    private static readonly Channel Shop = new(ChannelKind.Shopee, "s1", "Shopee chính");

    [Theory]
    [InlineData("#review #sale", "#review #sale")]
    [InlineData("review, đồ gia dụng", "#review #đồgiadụng")]
    [InlineData("review sale Review", "#review #sale")]
    [InlineData("", "")]
    public void HashtagsAreNormalised(string input, string expected) => Assert.Equal(expected, Names.Hashtags(input));

    [Theory]
    [InlineData("https://s.shopee.vn/abc", "https://s.shopee.vn/abc")]
    [InlineData("shopee.vn/abc", "https://shopee.vn/abc")]
    [InlineData("chưa có", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("abc", null)]
    public void OnlyWebLinksAreAccepted(string input, string? expected) => Assert.Equal(expected, Names.Link(input));

    [Fact]
    public void VideosAreFoundAcrossFoldersAndSameNamesAreNotGuessed()
    {
        using var dir = new TempDir();
        var blender = dir.File("a/Máy xay 2 trong 1.mp4".Normalize(NormalizationForm.FormD));
        dir.File("a/ao.mp4");
        var second = dir.File("b/ao.MP4");
        dir.File("b/ghi chu.txt");
        var folders = VideoFolders.Scan([Path.Combine(dir.Path, "a"), Path.Combine(dir.Path, "b"), Path.Combine(dir.Path, "mat")], true);

        Assert.Equal(3, folders.Files.Count);
        Assert.Single(folders.Problems);
        Assert.Equal(blender, folders.Find("máy xay 2 trong 1").Path);
        Assert.Equal(blender, folders.Find("May xay: 2 trong 1.mp4").Path);
        Assert.Contains("trùng tên", folders.Find("ao").Error);
        Assert.Equal(second, folders.Find(@"b\ao.mp4").Path);
        Assert.Contains("Không tìm thấy", folders.Find("khac").Error);
    }

    [Fact]
    public void ExcelColumnsAreFoundByTitleInAnyOrder()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "ds.xlsx");
        using (var book = new XLWorkbook())
        {
            var s = book.AddWorksheet();
            s.Cell(1, 1).Value = "DANH SÁCH THÁNG 1";
            string[] titles = ["Link sản phẩm", "Tên video", "Hastag", "Giờ đăng", "Đăng lên", "Nội dung bình luận", "Nội dung"];
            for (var i = 0; i < titles.Length; i++) s.Cell(3, i + 1).Value = titles[i];
            s.Cell(4, 1).Value = "https://s.shopee.vn/1";
            s.Cell(4, 2).Value = 15;
            s.Cell(4, 3).Value = "review";
            s.Cell(4, 4).Value = new DateTime(2026, 12, 31, 20, 0, 0);
            s.Cell(4, 5).Value = "Đồ gia dụng, Shopee chính";
            s.Cell(4, 6).Value = "Mua ở đây";
            s.Cell(4, 7).Value = "Hay lắm";
            s.Cell(5, 1).Value = "xem tại đây";
            s.Cell(5, 1).SetHyperlink(new XLHyperlink("https://s.shopee.vn/2"));
            s.Cell(5, 2).Value = "b";
            s.Cell(5, 4).Value = "1/1/2027 8:30";
            s.Cell(6, 1).Value = "sai link";
            s.Cell(6, 2).Value = "c";
            s.Cell(7, 2).Value = "d";
            s.Cell(7, 4).Value = "tối mai";
            s.Cell(8, 2).Value = "e";
            s.Cell(8, 4).Value = new DateTime(2027, 1, 2);
            s.Cell(8, 4).Style.DateFormat.Format = "dd/MM/yyyy";
            book.SaveAs(file);
        }

        using var open = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var rows = ExcelList.Read(file);

        Assert.Equal(5, rows.Count);
        Assert.Equal("15", rows[0].Video);
        Assert.Equal(new DateTime(2026, 12, 31, 20, 0, 0), rows[0].DueAt);
        Assert.Equal(["Đồ gia dụng", "Shopee chính"], rows[0].Channels);
        Assert.Equal(("Mua ở đây", "Hay lắm"), (rows[0].Comment, rows[0].Content));
        Assert.Equal("https://s.shopee.vn/2", rows[1].Link);
        Assert.Equal(new DateTime(2027, 1, 1, 8, 30, 0), rows[1].DueAt);
        Assert.Null(rows[1].Error);
        Assert.Contains("Link", rows[2].Error);
        Assert.Contains("Giờ đăng", rows[3].Error);
        Assert.Contains("Giờ đăng", rows[4].Error);
    }

    [Fact]
    public void TemplateCanBeReadBack()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "mau.xlsx");
        ExcelList.WriteTemplate(file, ["001", "ao thun"]);
        Assert.Equal(["001", "ao thun"], ExcelList.Read(file).Select(r => r.Video));
    }

    [Fact]
    public void DateAndTimeMayBeSeparateColumnsAndPagesAreADropDown()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "m.xlsx");
        ExcelList.WriteTemplate(file, ["a"], ["Trang 1", "Trang 2"]);
        using (var book = new XLWorkbook(file))
        {
            Assert.Single(book.Worksheet(1).DataValidations);
            book.Worksheet(1).Cell(2, 5).Value = "20:00";
            book.Save();
        }

        Assert.Contains("ngày và giờ", Assert.Single(ExcelList.Read(file)).Error);

        using (var book = new XLWorkbook())
        {
            var s = book.AddWorksheet();
            string[] titles = ["Video", "Ngày đăng", "Giờ đăng", "Page"];
            for (var i = 0; i < titles.Length; i++) s.Cell(1, i + 1).Value = titles[i];
            for (var r = 2; r <= 4; r++)
            {
                s.Cell(r, 1).Value = "v" + r;
                s.Cell(r, 2).Value = new DateTime(2027, 1, 5);
            }

            s.Cell(2, 3).Value = new TimeSpan(20, 30, 0);
            s.Cell(3, 3).Value = "8h15";
            s.Cell(4, 2).Value = "6/1/2027";
            s.Cell(4, 3).Value = 0.75;
            book.SaveAs(file);
        }

        Assert.Equal([new DateTime(2027, 1, 5, 20, 30, 0), new DateTime(2027, 1, 5, 8, 15, 0), new DateTime(2027, 1, 6, 18, 0, 0)],
            ExcelList.Read(file).Select(r => r.DueAt!.Value));
    }

    [Fact]
    public void FileMustNamePageAndTimeAndEachVideoGoesToAPageOnce()
    {
        using var dir = new TempDir();
        var a = dir.File("a.mp4");
        var folders = VideoFolders.Scan([dir.Path], true);
        ExcelRow Row(string? page, DateTime? due) => new() { Video = "a", Link = "https://x.vn/1", Channels = page is null ? [] : [page], DueAt = due };
        ExcelRow[] rows = [Row(null, Now.AddHours(1)), Row("111", null), Row("111", Now.AddHours(1)), Row("111", Now.AddHours(2)), Row("222", Now.AddHours(1)), Row("s1", Now.AddHours(1))];

        var plan = PostPlanner.Check(rows, folders, [PageA, PageB, Shop], null, Now, [(a.ToLowerInvariant(), "222")]);

        Assert.Equal("Thiếu page", plan[0].Error);
        Assert.Equal("Thiếu giờ đăng", plan[1].Error);
        Assert.Null(plan[2].Error);
        Assert.Contains("lặp trong file", plan[3].Error);
        Assert.Contains("đã đăng", plan[4].Error);
        Assert.Null(plan[5].Error);
    }

    [Fact]
    public void SetupSaysWhatStopsPostingAndWhatOnlyStopsComments()
    {
        var settings = new AutoPostSettings();
        Assert.Contains(SetupCheck.All(settings, true), i => i.State == SetupState.Blocked);

        settings.Facebook.FacebookPages = [new() { PageId = "111", Name = "A", ProtectedToken = "t" }];
        Assert.Contains("chưa kiểm tra", SetupCheck.Page(settings, "111").Warning);
        settings.MissingPermissions["111"] = [SetupCheck.CommentPermission];
        Assert.Null(SetupCheck.Page(settings, "111").Error);
        Assert.Contains("không bình luận", SetupCheck.Page(settings, "111").Warning);
        settings.MissingPermissions["111"] = ["pages_manage_posts"];
        Assert.NotNull(SetupCheck.Page(settings, "111").Error);
        settings.MissingPermissions["111"] = [];
        Assert.Equal((null, null), SetupCheck.Page(settings, "111"));
        Assert.DoesNotContain(SetupCheck.All(settings, true), i => i.State == SetupState.Blocked);
        settings.Facebook.FacebookPages[0].TokenExpired = true;
        Assert.Contains(SetupCheck.All(settings, true), i => i.State == SetupState.Blocked);
    }

    [Fact]
    public void RowsGetTheirChannelsAndProblems()
    {
        using var dir = new TempDir();
        foreach (var n in new[] { "a", "b", "c", "d" }) dir.File(n + ".mp4");
        var folders = VideoFolders.Scan([dir.Path], true);
        ExcelRow[] rows =
        [
            new() { Video = "a", Link = "https://x.vn/1" },
            new() { Video = "b", Link = "https://x.vn/1", Channels = ["mẹ và BÉ", "Shopee chính"] },
            new() { Video = "c", Channels = ["Trang lạ"] },
            new() { Video = "d", DueAt = Now.AddHours(-1) }
        ];

        var plan = PostPlanner.Check(rows, folders, [PageA, PageB, Shop], [PageA], Now);

        Assert.Equal([PageA], plan[0].Channels);
        Assert.Null(plan[0].Error);
        Assert.Equal([PageB, Shop], plan[1].Channels);
        Assert.Contains("Trang lạ", plan[2].Error);
        Assert.Contains("đã qua", plan[3].Error);
        Assert.Contains("Chưa chọn", PostPlanner.Check(rows[..1], folders, [PageA], [], Now)[0].Error);
    }

    [Fact]
    public void TimesAreSpreadAndOwnTimesKept()
    {
        PlannedPost P(DateTime? own = null, string? error = null) => new() { Row = new ExcelRow { DueAt = own }, DueAt = own, Error = error };
        var own = Now.AddDays(3);
        PlannedPost[] posts = [P(), P(own), P(error: "x"), P(), P()];

        PostPlanner.AssignTimes(posts, Now, 45, null);
        Assert.Equal([Now, own, null, Now.AddMinutes(45), Now.AddMinutes(90)], posts.Select(p => p.DueAt));

        PostPlanner.AssignTimes(posts, Now, 0, [new(20, 0, 0), new(8, 0, 0)]);
        Assert.Equal([Now.Date.AddHours(20), own, null, Now.Date.AddHours(32), Now.Date.AddHours(44)], posts.Select(p => p.DueAt));
    }

    [Fact]
    public void JobTextComesFromTheTemplates()
    {
        var settings = new AutoPostSettings { ExtraHashtags = "todox" };
        var post = new PlannedPost
        {
            Row = new ExcelRow { Hashtags = "review", Link = "https://x.vn/1", Comment = "Mua ngay" },
            VideoPath = Path.Combine("v", "Áo thun.mp4"), Channels = [PageA], DueAt = Now
        };
        var job = PostPlanner.ToJob(post, settings);
        Assert.Equal("Áo thun\n\n#review #todox", job.Caption);
        Assert.Equal("Mua ngay\nhttps://x.vn/1", job.CommentText);

        var plain = PostPlanner.ToJob(new PlannedPost { Row = new ExcelRow(), VideoPath = "b.mp4", DueAt = Now }, settings);
        Assert.Equal("", plain.CommentText);
    }

    [Theory]
    [InlineData(30, 1080, 1920, false, true)]
    [InlineData(30, 1920, 1080, true, true)]
    [InlineData(30, 1920, 1080, false, false)]
    [InlineData(120, 1080, 1920, false, false)]
    public void Mp4HeaderDecidesReels(int seconds, int width, int height, bool turned, bool reels)
    {
        using var dir = new TempDir();
        var info = Mp4Info.Read(dir.File("v.mp4", Mp4(seconds, width, height, turned)));
        Assert.Equal(seconds, info!.Seconds);
        Assert.Equal(reels, info.FitsReels);
        Assert.Null(Mp4Info.Read(dir.File("x.mp4", [0, 0, 0, 200, 1, 2, 3, 4, 5])));
    }

    internal static byte[] Mp4(int seconds, int width, int height, bool turned = false)
    {
        var mvhd = new byte[100];
        BinaryPrimitives.WriteInt32BigEndian(mvhd.AsSpan(12), 1000);
        BinaryPrimitives.WriteInt32BigEndian(mvhd.AsSpan(16), seconds * 1000);
        var tkhd = new byte[84];
        BinaryPrimitives.WriteInt32BigEndian(tkhd.AsSpan(turned ? 44 : 40), 0x10000);
        BinaryPrimitives.WriteInt32BigEndian(tkhd.AsSpan(76), width << 16);
        BinaryPrimitives.WriteInt32BigEndian(tkhd.AsSpan(80), height << 16);
        return [.. Box("ftyp", new byte[8]), .. Box("mdat", new byte[50]), .. Box("moov", [.. Box("mvhd", mvhd), .. Box("trak", Box("tkhd", tkhd))])];
    }

    private static byte[] Box(string type, byte[] body)
    {
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }
}
