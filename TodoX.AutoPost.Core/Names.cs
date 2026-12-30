using System.Globalization;
using System.Text;

namespace TodoX.AutoPost;

/// <summary>Text clean-up shared by the Excel reader, the file matching and the post text.</summary>
public static class Names
{
    public static readonly string[] VideoExtensions = [".mp4", ".mov", ".m4v"];

    public static string StripVideoExtension(string name)
    {
        var ext = Path.GetExtension(name);
        return VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ? name[..^ext.Length] : name;
    }

    /// <summary>Same letters with accents: lower case, one Unicode form, single spaces.</summary>
    public static string Key(string text) =>
        string.Join(' ', text.Normalize(NormalizationForm.FormC).ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Letters and digits only, no accents: "Máy xay: 2 trong 1" = "may_xay 2 trong 1".</summary>
    public static string LooseKey(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>"review, đồ gia dụng" / "#review #sale" / "review sale" → "#review #đồgiadụng" ...; duplicates removed.</summary>
    public static string Hashtags(params string?[] parts)
    {
        var tags = new List<string>();
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            var pieces = part.IndexOfAny(['#', ',', ';', '\n']) >= 0
                ? part.Split(['#', ',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
                : part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (var piece in pieces)
            {
                var tag = string.Concat(piece.Normalize(NormalizationForm.FormC).Where(c => char.IsLetterOrDigit(c) || c == '_'));
                if (tag.Length > 0 && !tags.Contains("#" + tag, StringComparer.OrdinalIgnoreCase))
                {
                    tags.Add("#" + tag);
                }
            }
        }

        return string.Join(' ', tags);
    }

    /// <summary>Full http(s) link, or null when the text is not one. "shopee.vn/abc" gets https://.</summary>
    public static string? Link(string? text)
    {
        var value = text?.Trim() ?? "";
        if (value.Length == 0 || value.Any(char.IsWhiteSpace))
        {
            return null;
        }

        if (!value.Contains("://"))
        {
            value = "https://" + value;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri!.Host.Contains('.') ? value : null;
    }
}
