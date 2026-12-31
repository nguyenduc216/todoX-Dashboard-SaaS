using System.Globalization;
using ClosedXML.Excel;

namespace TodoX.AutoPost;

public sealed class ExcelRow
{
    public int RowNumber { get; init; }
    public string Video { get; init; } = "";
    public string Content { get; init; } = "";
    public string Hashtags { get; init; } = "";
    public string? Link { get; init; }
    public string Comment { get; init; } = "";
    /// <summary>Page / account names from the "Đăng lên" column, or keys chosen in the app; empty = the ones ticked in the app.</summary>
    public List<string> Channels { get; set; } = [];
    public DateTime? DueAt { get; init; }
    public string? Error { get; init; }
}

/// <summary>Reads the product list. Column order is free; columns are found by their title.</summary>
public static class ExcelList
{
    private static readonly string[] TimeFormats =
        ["d/M/yyyy H:mm", "d/M/yyyy H:mm:ss", "H:mm d/M/yyyy", "yyyy-M-d H:mm", "yyyy-M-d H:mm:ss"];

    // Titles compared without accents, spaces and case; the first match wins.
    private static readonly (string Field, string[] Titles)[] Columns =
    [
        ("video", ["tenvideo", "tenfilevideo", "filevideo", "tenfile", "video", "file"]),
        ("comment", ["noidungbinhluan", "binhluan", "comment"]),
        ("content", ["noidung", "noidungbaiviet", "tieude", "caption", "mota"]),
        ("hashtag", ["hashtag", "hashtags", "hastag", "hastags", "tag"]),
        ("link", ["linksanpham", "linksp", "linkaffiliate", "link", "sanpham"]),
        ("channels", ["danglen", "fanpage", "page", "trang", "kenh"]),
        ("time", ["giodang", "ngaygiodang", "thoigiandang", "lichdang", "thoigian", "gio"]),
        ("date", ["ngaydang", "ngay"])
    ];

    public static List<ExcelRow> Read(string file)
    {
        // Shared read: the list is usually still open in Excel.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var workbook = new XLWorkbook(stream);
        foreach (var sheet in workbook.Worksheets)
        {
            foreach (var header in sheet.RowsUsed().Take(10))
            {
                var map = MapColumns(header);
                if (map.ContainsKey("video"))
                {
                    return sheet.RowsUsed().Where(r => r.RowNumber() > header.RowNumber())
                        .Select(r => ReadRow(r, map)).OfType<ExcelRow>().ToList();
                }
            }
        }

        throw new InvalidDataException("Không thấy cột \"Tên video\" trong file Excel. Bấm \"Tạo file Excel mẫu\" để xem đúng tên cột.");
    }

    private static Dictionary<string, int> MapColumns(IXLRow header)
    {
        var map = new Dictionary<string, int>();
        var titles = header.CellsUsed().Select(c => (Title: Names.LooseKey(Text(c)), c.Address.ColumnNumber)).ToList();
        foreach (var (field, names) in Columns)
        {
            foreach (var name in names)
            {
                var hit = titles.FirstOrDefault(t => t.Title == name && !map.ContainsValue(t.ColumnNumber));
                if (hit.Title is not null)
                {
                    map[field] = hit.ColumnNumber;
                    break;
                }
            }
        }

        return map;
    }

    private static ExcelRow? ReadRow(IXLRow row, Dictionary<string, int> map)
    {
        IXLCell? Cell(string field) => map.TryGetValue(field, out var column) ? row.Cell(column) : null;
        string Value(string field) => Cell(field) is { } cell ? Text(cell) : "";

        var video = Value("video");
        var linkText = Value("link");
        if (video.Length == 0 && linkText.Length == 0)
        {
            return null;
        }

        string? error = video.Length == 0 ? "Thiếu tên video" : null;
        var link = Names.Link(linkText);
        if (link is null && Cell("link") is { HasHyperlink: true } linked)
        {
            link = Names.Link(linked.GetHyperlink().ExternalAddress?.ToString());
        }

        if (link is null && linkText.Length > 0)
        {
            error ??= $"Link sản phẩm không đúng: {linkText}";
        }

        DateTime? due = null;
        var when = (Value("date") + " " + Value("time")).Trim();
        if (when.Length > 0)
        {
            due = ReadDue(Cell("date"), Cell("time"));
            if (due is null)
            {
                error ??= $"Giờ đăng không đúng: {when} (ghi đủ ngày và giờ, dạng 31/12/2026 20:00)";
            }
        }

        return new ExcelRow
        {
            RowNumber = row.RowNumber(),
            Video = video,
            Content = Value("content"),
            Hashtags = Value("hashtag"),
            Link = link,
            Comment = Value("comment"),
            Channels = Value("channels").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            DueAt = due,
            Error = error
        };
    }

    /// <summary>Date and time in one cell, or in two columns ("Ngày đăng" + "Giờ đăng").</summary>
    private static DateTime? ReadDue(IXLCell? date, IXLCell? time)
    {
        if (time is not null && ReadTime(time) is { } full)
        {
            return full;
        }

        if (date is null || Text(date).Length == 0)
        {
            return null;
        }

        if (time is null || Text(time).Length == 0)
        {
            return ReadTime(date);
        }

        DateTime? day = date.Value.IsDateTime ? date.Value.GetDateTime().Date
            : DateTime.TryParseExact(Text(date), ["d/M/yyyy", "yyyy-M-d"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d) ? d : null;
        TimeSpan? clock = time.Value.IsTimeSpan ? time.Value.GetTimeSpan()
            : time.Value.IsDateTime ? time.Value.GetDateTime().TimeOfDay
            : time.Value.IsNumber && time.Value.GetNumber() is >= 0 and < 1 ? TimeSpan.FromDays(time.Value.GetNumber())
            : TimeSpan.TryParseExact(Text(time).ToLowerInvariant(), ["h\\:mm", "h\\:mm\\:ss", "h\\hmm", "h\\h"], CultureInfo.InvariantCulture, out var t) ? t : null;
        return clock is { } c && c >= TimeSpan.Zero && c < TimeSpan.FromDays(1) ? day + TimeSpan.FromMinutes(Math.Round(c.TotalMinutes)) : null;
    }

    private static DateTime? ReadTime(IXLCell cell)
    {
        if (cell.Value.IsDateTime)
        {
            // Excel stores fractions of a day: round away 19:59:59.9999.
            var value = cell.Value.GetDateTime().AddSeconds(30);
            // A date without a time would silently mean midnight.
            var minute = new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0);
            if (minute.Year < 2000)
            {
                return null; // a clock time only: Excel gives it the date 1899/1900
            }

            return minute.TimeOfDay == TimeSpan.Zero && !cell.Style.DateFormat.Format.Contains('h', StringComparison.OrdinalIgnoreCase) ? null : minute;
        }

        return DateTime.TryParseExact(Text(cell), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed) ? parsed : null;
    }

    private static string Text(IXLCell cell)
    {
        try
        {
            return cell.GetFormattedString(CultureInfo.InvariantCulture).Trim();
        }
        catch (Exception)
        {
            // A formula ClosedXML cannot calculate: use the value Excel saved.
            return cell.CachedValue.ToString(CultureInfo.InvariantCulture).Trim();
        }
    }

    /// <summary>Template with every video of the chosen folders already listed and the pages as a drop-down.</summary>
    public static void WriteTemplate(string file, IEnumerable<string> videoNames, IReadOnlyList<string>? pages = null)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Danh sách");
        string[] titles = ["Tên video", "Nội dung", "Hashtag", "Page", "Giờ đăng", "Link sản phẩm", "Nội dung bình luận"];
        for (var i = 0; i < titles.Length; i++)
        {
            sheet.Cell(1, i + 1).Value = titles[i];
        }

        var header = sheet.Range(1, 1, 1, titles.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#FFBE2E");
        var row = 2;
        foreach (var name in videoNames)
        {
            sheet.Cell(row, 1).Style.NumberFormat.Format = "@";
            sheet.Cell(row++, 1).Value = name;
        }

        sheet.Column(5).Style.DateFormat.Format = "dd/mm/yyyy hh:mm";
        double[] widths = [36, 50, 30, 30, 20, 44, 36];
        for (var i = 0; i < widths.Length; i++)
        {
            sheet.Column(i + 1).Width = widths[i];
        }

        sheet.SheetView.FreezeRows(1);
        if (pages is { Count: > 0 })
        {
            var list = workbook.AddWorksheet("Page");
            for (var i = 0; i < pages.Count; i++)
            {
                list.Cell(i + 1, 1).Value = pages[i];
            }

            list.Column(1).Width = 40;
            var choice = sheet.Range(2, 4, 2000, 4).CreateDataValidation();
            choice.List(list.Range(1, 1, pages.Count, 1), true);
            choice.ShowErrorMessage = false; // several pages in one cell are typed by hand
        }

        var help = workbook.AddWorksheet("Hướng dẫn");
        string[] lines =
        [
            "Mỗi dòng là một bài đăng.",
            "Tên video: đúng tên file trong thư mục đã chọn, có hoặc không có .mp4. Hai thư mục có file trùng tên thì ghi: thư mục/tên file.",
            "Nội dung: chữ của bài viết. Để trống thì dùng tên video.",
            "Hashtag: cách nhau bằng dấu phẩy hoặc dấu cách, có hoặc không có #.",
            "Page: chọn trong danh sách. Đăng lên nhiều page thì ghi các tên cách nhau bằng dấu phẩy.",
            "Giờ đăng: đủ ngày và giờ, dạng 31/12/2026 20:00.",
            "Link sản phẩm: app bình luận link này ngay sau khi video lên page.",
            "Nội dung bình luận: chữ đi kèm link. Để trống thì dùng mẫu trong Cài đặt."
        ];
        for (var i = 0; i < lines.Length; i++)
        {
            help.Cell(i + 1, 1).Value = lines[i];
        }

        help.Column(1).Width = 120;
        workbook.SaveAs(file);
    }
}
