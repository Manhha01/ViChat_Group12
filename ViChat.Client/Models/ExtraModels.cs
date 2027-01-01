namespace ViChat.Client.Models;

// Một "viên" cảm xúc dưới bong bóng tin nhắn, ví dụ "❤️ 2"
public class ReactionChip
{
    public ReactionChip(string emoji, List<string> users, string me)
    {
        Emoji = emoji;
        Count = users.Count;
        Users = string.Join(", ", users);
        IsMine = users.Contains(me, StringComparer.OrdinalIgnoreCase);
    }

    public string Emoji { get; }
    public int Count { get; }
    public string Users { get; }   // hiện khi rê chuột: ai đã thả
    public bool IsMine { get; }    // mình đã thả -> viền xanh
    public string Text => Count > 1 ? $"{Emoji} {Count}" : Emoji;
}

// Một thành viên trong bảng "Thành viên phòng"
public class MemberItem
{
    public string Username { get; init; } = "";
    public bool IsAdmin { get; init; }
    public bool IsOnline { get; init; }
    public bool CanKick { get; init; }   // mình là quản trị và người này không phải quản trị

    public string Initials => AvatarHelper.Initials(Username);
    public string AvatarColor => AvatarHelper.ColorFor(Username);
    public AvatarEntry Avatar => AvatarStore.For(Username);
    public string RoleText => IsAdmin ? "Quản trị viên" : IsOnline ? "Đang hoạt động" : "Thành viên";
}

// Một kết quả tìm kiếm theo nội dung tin nhắn
public class SearchResultItem
{
    public string MsgId { get; init; } = "";
    public string From { get; init; } = "";
    public string Content { get; init; } = "";
    public string Time { get; init; } = "";
    public string Room { get; init; } = "";   // tin trong phòng
    public string Peer { get; init; } = "";   // tin riêng với người này

    public string Where => Room.Length > 0 ? $"# {Room}" : $"@ {Peer}";
    public string Preview => $"{From}: {Content}";
    public string Initials => AvatarHelper.Initials(From);
    public string AvatarColor => AvatarHelper.ColorFor(From);
}

// Bản 1.4: một người tìm được khi gõ "@tên" ở ô tìm kiếm (giống Telegram)
public class UserResultItem
{
    public string Username { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public bool IsOnline { get; init; }

    public string Title => DisplayName.Length > 0 ? DisplayName : Username;
    public string Subtitle => "@" + Username + (IsOnline ? " · Đang hoạt động" : " · Ngoại tuyến");
    public string Initials => AvatarHelper.Initials(Username);
    public string AvatarColor => AvatarHelper.ColorFor(Username);
    public AvatarEntry Avatar => AvatarStore.For(Username);
}
