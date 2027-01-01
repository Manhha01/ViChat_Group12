using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows.Documents;
using ViChat.Client.Services;
using ViChat.Shared;

namespace ViChat.Client.Models;

// Một dòng ở cột trái: có thể là PHÒNG CHAT hoặc CUỘC TRÒ CHUYỆN RIÊNG với một người
public partial class RoomItem : ObservableObject
{
    public RoomItem(string name, bool isPrivate = false)
    {
        Name = name;
        IsPrivate = isPrivate;
        if (isPrivate) IsJoined = true;   // chat riêng thì luôn "đã tham gia" -> ô nhập tin dùng được
    }

    public string Name { get; }            // tên phòng, hoặc username người kia
    public bool IsPrivate { get; }         // true = chat riêng 1-1

    // Khóa để lưu tin nhắn: thêm "@" cho chat riêng, tránh trùng với phòng cùng tên
    public string Key => IsPrivate ? "@" + Name : Name;

    // TLUBot: Trợ lý ảo (người dùng ảo trên server, luôn online)
    public bool IsBot => IsPrivate && Name.Equals(BotInfo.Username, StringComparison.OrdinalIgnoreCase);

    // Tên hiển thị: bot hiện "Trợ lý ảo TLUBot", còn lại giữ nguyên Name
    public string DisplayName => IsBot ? BotInfo.DisplayName : Name;

    public string Initials => AvatarHelper.Initials(Name);
    public string AvatarColor => AvatarHelper.ColorFor(Name);
    // Ảnh đại diện: chat riêng dùng ảnh của người đó; phòng dùng ảnh nhóm (khóa "#tên phòng" để không trùng tên người)
    public AvatarEntry Avatar => AvatarStore.For(AvatarKey);
    public string AvatarKey => IsPrivate ? Name : "#" + Name;

    // Bản 1.4: TLUBot nằm ở tab "Phòng" (ghim đầu danh sách), chỉ chat riêng với người thật mới ở tab "Mọi người"
    public bool IsInPeopleTab => IsPrivate && !IsBot;

    // ===== Bản 1.4: tin đang ghim của cuộc trò chuyện =====
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPin))]
    private string pinnedMsgId = "";

    [ObservableProperty] private string pinnedText = "";   // "an: nội dung tin"
    public bool HasPin => PinnedMsgId.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(HeaderSubtitle))]
    private int memberCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(CanLeave))]
    private bool isJoined;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    private int unreadCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string lastMessage = "";

    [ObservableProperty] private string lastTime = "";

    // Chỉ dùng cho chat riêng
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(HeaderSubtitle), nameof(LastSeenShort), nameof(HasLastSeenShort))]
    private bool isOnline;

    // Bản 1.3: lần cuối người này online (server gửi qua USER_STATUS / LAST_SEEN_LIST)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(HeaderSubtitle), nameof(LastSeenShort), nameof(HasLastSeenShort))]
    private DateTime? lastSeen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle), nameof(HeaderSubtitle))]
    private bool isTyping;

    public bool HasUnread => UnreadCount > 0;
    public bool CanLeave => IsJoined && !IsPrivate;   // chat riêng không có nút "Rời phòng"

    // Dòng chữ nhỏ dưới tên ở cột trái
    public string Subtitle
    {
        get
        {
            if (IsPrivate)
            {
                if (IsTyping) return LanguageService.T("Typing", "Đang nhập...");
                if (IsBot) return LanguageService.T("BotReady", "Luôn sẵn sàng");   // bot: không hiện tin cuối (câu trả lời dài)
                if (LastMessage.Length > 0) return LastMessage;
                return IsOnline ? LanguageService.T("Online", "Đang hoạt động") : OfflineText;
            }
            if (LastMessage.Length > 0) return LastMessage;
            return IsJoined
                ? LanguageService.F("Members", "{0} thành viên", MemberCount)
                : LanguageService.F("MembersJoin", "{0} thành viên · Bấm để vào", MemberCount);
        }
    }

    // Dòng chữ nhỏ dưới tên ở header khung chat
    public string HeaderSubtitle =>
        IsPrivate
            ? (IsTyping ? LanguageService.T("Typing", "Đang nhập...")
               : IsBot ? LanguageService.T("BotReady", "Luôn sẵn sàng")
               : IsOnline ? LanguageService.T("Online", "Đang hoạt động") : OfflineText)
            : LanguageService.F("PeopleInRoom", "{0} người trong phòng", MemberCount);

    // ===== Bản 1.3: "Hoạt động 5 phút trước" thay cho "Ngoại tuyến" (giống Messenger) =====
    public string OfflineText => LastSeen is DateTime t
        ? LanguageService.F("ActiveAgo", "Hoạt động {0} trước", Ago(t))
        : LanguageService.T("Offline", "Ngoại tuyến");

    // Nhãn nhỏ trên ảnh đại diện ở danh sách: "5 phút", "2 giờ" (quá 1 ngày thì thôi không hiện)
    public string LastSeenShort =>
        !IsPrivate || IsOnline || LastSeen is not DateTime t || DateTime.Now - t > TimeSpan.FromDays(1)
            ? "" : Ago(t);
    public bool HasLastSeenShort => LastSeenShort.Length > 0;

    // Gọi mỗi phút để chữ "x phút trước" tự tăng
    public void RefreshTime()
    {
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(LastSeenShort));
        OnPropertyChanged(nameof(HasLastSeenShort));
    }

    // 30 giây -> "vài giây"; 5 phút -> "5 phút"; 3 giờ -> "3 giờ"; 2 ngày -> "2 ngày"
    public static string Ago(DateTime time)
    {
        var d = DateTime.Now - time;
        if (d.TotalMinutes < 1) return LanguageService.T("FewSec", "vài giây");
        if (d.TotalHours < 1) return LanguageService.F("Min", "{0} phút", (int)d.TotalMinutes);
        if (d.TotalDays < 1) return LanguageService.F("Hour", "{0} giờ", (int)d.TotalHours);
        return LanguageService.F("Day", "{0} ngày", (int)d.TotalDays);
    }
}