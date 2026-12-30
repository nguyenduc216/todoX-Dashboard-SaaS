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
        ("time", ["giodang", "ngaygiodang", "thoigiandang", "lichdang", "ngaydang", "thoigian"])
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
        if (Cell("time") is { } time && Text(time).Length > 0)
        {
            due = ReadTime(time);
            if (due is null)
            {
                error ??= $"Giờ đăng không đúng: {Text(time)} (ghi dạng 31/12/2026 20:00)";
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

    private static DateTime? ReadTime(IXLCell cell)
    {
        if (cell.Value.IsDateTime)
        {
            // Excel stores fractions of a day: round away 19:59:59.9999.
            var value = cell.Value.GetDateTime().AddSeconds(30);
            // A date without a time would silently mean midnight.
            var minute = new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0);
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

    /// <summary>Template with every video of the chosen folders already listed.</summary>
    public static void WriteTemplate(string file, IEnumerable<string> videoNames)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Danh sách");
        string[] titles = ["Tên video", "Nội dung", "Hashtag", "Link sản phẩm", "Đăng lên", "Giờ đăng"];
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

        sheet.Column(6).Style.DateFormat.Format = "dd/mm/yyyy hh:mm";
        double[] widths = [36, 44, 34, 44, 28, 20];
        for (var i = 0; i < widths.Length; i++)
        {
            sheet.Column(i + 1).Width = widths[i];
        }

        sheet.SheetView.FreezeRows(1);
        var help = workbook.AddWorksheet("Hướng dẫn");
        string[] lines =
        [
            "Tên video: đúng tên file trong thư mục đã chọn, có hoặc không có .mp4. Hai thư mục có file trùng tên thì ghi: thư mục/tên file.",
            "Nội dung: chữ của bài viết. Để trống thì dùng tên video.",
            "Hashtag: cách nhau bằng dấu phẩy hoặc dấu cách, có hoặc không có #.",
            "Link sản phẩm: được đăng ở bình luận đầu tiên của bài trên fanpage.",
            "Đăng lên: tên fanpage hoặc tài khoản Shopee, cách nhau bằng dấu phẩy. Để trống thì dùng nơi đăng bạn tick trong app.",
            "Giờ đăng: dạng 31/12/2026 20:00. Để trống thì app tự xếp theo lịch bạn chọn."
        ];
        for (var i = 0; i < lines.Length; i++)
        {
            help.Cell(i + 1, 1).Value = lines[i];
        }

        help.Column(1).Width = 120;
        workbook.SaveAs(file);
    }
}
