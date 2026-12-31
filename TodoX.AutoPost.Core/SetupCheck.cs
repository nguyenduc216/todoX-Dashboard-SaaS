using TodoX.ReupVideo.Storage;

namespace TodoX.AutoPost;

public enum SetupState { Ok, Todo, Blocked }

/// <summary><see cref="SetupState.Blocked"/> = nothing can be posted until it is done.</summary>
public sealed record SetupItem(string Name, SetupState State, string Text);

/// <summary>What is still missing before posts go out by themselves.</summary>
public static class SetupCheck
{
    public const string CommentPermission = "pages_manage_engagement";

    /// <summary>Why a page cannot post (Error), or can post but not comment (Warning).</summary>
    public static (string? Error, string? Warning) Page(AutoPostSettings settings, string pageId)
    {
        if (settings.Facebook.FacebookPages.FirstOrDefault(p => p.PageId == pageId) is not { } page)
        {
            return (null, null);
        }

        if (page.ProtectedToken.Length == 0 || page.TokenExpired)
        {
            return ($"{page.Name}: {(page.TokenExpired ? "token hết hạn" : "chưa có token")}", null);
        }

        if (!settings.MissingPermissions.TryGetValue(pageId, out var missing))
        {
            return (null, $"{page.Name}: chưa kiểm tra quyền của token");
        }

        var posting = missing.Where(m => m != CommentPermission).ToList();
        return posting.Count > 0 ? ($"{page.Name}: token thiếu quyền {string.Join(", ", posting)}", null)
            : missing.Count > 0 ? (null, $"{page.Name}: thiếu quyền {CommentPermission}, không bình luận được link")
            : (null, null);
    }

    public static List<SetupItem> All(AutoPostSettings settings, bool startsWithWindows)
    {
        var fb = settings.Facebook;
        var items = new List<SetupItem>();
        if (fb.FacebookPages.Count == 0)
        {
            items.Add(new("Fanpage", SetupState.Blocked, "Chưa có fanpage. Vào tab Fanpage để thêm."));
        }
        else
        {
            var states = fb.FacebookPages.Select(p => Page(settings, p.PageId)).ToList();
            var errors = states.Select(s => s.Error).OfType<string>().ToList();
            var warnings = states.Select(s => s.Warning).OfType<string>().ToList();
            items.Add(errors.Count == 0
                ? new("Đăng bài lên fanpage", SetupState.Ok, $"{fb.FacebookPages.Count} fanpage có token dùng được.")
                : new("Đăng bài lên fanpage", errors.Count == states.Count ? SetupState.Blocked : SetupState.Todo, string.Join("; ", errors)));
            if (errors.Count < states.Count)
            {
                items.Add(warnings.Count == 0
                    ? new("Bình luận link sản phẩm", SetupState.Ok, "Token có quyền bình luận.")
                    : new("Bình luận link sản phẩm", SetupState.Todo, string.Join("; ", warnings)));
            }
        }

        items.Add(settings.FacebookAppIsLive
            ? new("Ứng dụng Facebook ở chế độ Live", SetupState.Ok, "Bạn đã xác nhận.")
            : new("Ứng dụng Facebook ở chế độ Live", SetupState.Todo, "Ở chế độ Development, chỉ người có vai trò trong ứng dụng thấy bài. Chuyển sang Live rồi tick ô bên dưới."));
        items.Add(fb.FacebookApp.HasCredentials && fb.FacebookApp.ProtectedUserToken.Length > 0
            ? new("Token tự gia hạn", SetupState.Ok, "Đã lưu App ID, App Secret và token tài khoản.")
            : new("Token tự gia hạn", SetupState.Todo, "Lưu App ID và App Secret ở tab Fanpage, rồi dán lại token."));
        items.Add(startsWithWindows
            ? new("Khởi động cùng Windows", SetupState.Ok, "App tự mở lại khi bật máy.")
            : new("Khởi động cùng Windows", SetupState.Todo, "Chưa bật: sau khi khởi động lại máy, bạn phải tự mở app."));
        items.Add(settings.KeepAwake
            ? new("Giữ máy không ngủ", SetupState.Ok, "Máy không tự ngủ khi còn bài chờ. Gập máy hoặc tắt máy thì app vẫn dừng.")
            : new("Giữ máy không ngủ", SetupState.Todo, "Đang tắt: máy ngủ thì bài không được đăng."));
        return items;
    }
}
