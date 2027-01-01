using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ViChat.Client.Models;
using ViChat.Client.Services;
using ViChat.Shared;

namespace ViChat.Client.ViewModels;

public partial class ChatViewModel : ObservableObject
{
    // Tin nhắn lưu theo khóa: tên phòng, hoặc "@username" cho chat riêng
    private readonly Dictionary<string, ObservableCollection<ChatMessage>> _messages =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly DispatcherTimer _refreshTimer;   // hỏi lại danh sách phòng mỗi 5 giây
    private readonly DispatcherTimer _noticeTimer;    // tự ẩn thông báo lỗi sau 4 giây
    private readonly DispatcherTimer _typingTimer;    // 3 giây không gõ -> báo "ngừng nhập"

    // ===== Truyền file =====
    private readonly FileReceiver _receiver;          // nhận file (code của Thùy)
    // fileId -> bong bóng tương ứng. Concurrent vì luồng gửi file (Task.Run) cũng ghi vào đây.
    private readonly ConcurrentDictionary<string, ChatMessage> _fileMessages = new();

    private static readonly HashSet<string> ImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    // ===== Lịch sử tin nhắn (CSDL) =====
    // Phòng / chat riêng đã tải lịch sử rồi thì không tải lại
    private readonly HashSet<string> _historyLoaded = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions HistoryJson = new(JsonSerializerDefaults.Web);

    // Một tin trong gói HISTORY / PRIVATE_HISTORY (khớp với ChatRepository.HistoryItem của server)
    // Bản 1.3: thêm thông tin trả lời, chuyển tiếp, cảm xúc (không có thì nhận giá trị mặc định)
    private record HistoryDto(string MsgId, string From, string Content, string Time,
                              string Kind, string? FileName, long FileSize,
                              string? ReplyTo = null, string? ReplyFrom = null, string? ReplyText = null,
                              bool Forwarded = false, Dictionary<string, List<string>>? Reactions = null);

    // Một kết quả trong gói SEARCH_RESULT (khớp ChatRepository.SearchItem của server)
    private record SearchDto(string MsgId, string From, string Content, string Time, string Room, string Peer);

    // Một thành viên trong gói ROOM_MEMBERS
    private record MemberDto(string Username, bool IsAdmin, bool Online);

    // Bản 1.4: một người trong USER_RESULT, tin đang ghim (khóa "pinned" của HISTORY và gói PINNED)
    private record UserDto(string Username, string DisplayName, bool Online);
    private record PinDto(string MsgId, string From, string Content, string By);

    // Bản 1.4: những file đang tải lại từ server (FILE_GET) -> kể cả file của chính mình cũng phải nhận
    private readonly HashSet<string> _downloadIds = new();
    private readonly HashSet<string> _requestedFiles = new();   // msgId đã xin tải, tránh xin 2 lần
    private const long AutoDownloadImageBytes = 5L * 1024 * 1024;   // ảnh cũ dưới 5 MB thì tự tải để hiện luôn

    // ===== Đang nhập (chat riêng) =====
    private bool _typingSent;        // đã báo "đang nhập" cho người kia chưa
    private string _typingTo = "";   // đang báo cho ai

    // ===== Bản 1.3 =====
    private readonly DispatcherTimer _lastSeenTimer;   // mỗi 30 giây cập nhật chữ "Hoạt động x phút trước"
    private readonly DispatcherTimer _toastTimer;      // tự ẩn thông báo tin mới sau 5 giây
    private readonly DispatcherTimer _searchTimer;     // gõ xong 0,4 giây mới gửi tìm kiếm (đỡ gửi mỗi phím)
    private readonly Dictionary<string, DateTime> _lastSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _roomMemberNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HiddenMessageStore _hidden;       // tin đã "xóa ở phía tôi"
    private RoomItem? _toastRoom;                      // bấm vào thông báo -> mở cuộc trò chuyện này
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    // "@abc" ở cuối ô nhập -> đang gõ tên để nhắc
    private static readonly Regex MentionTail = new(@"(?:^|\s)@([\p{L}\p{N}_.\-]*)$");

    // Cột trái: chứa CẢ phòng chat lẫn chat riêng; RoomsView lọc theo tab đang chọn
    public ObservableCollection<RoomItem> Rooms { get; } = new();
    public ICollectionView RoomsView { get; }

    public string UserName => App.Network.UserName;
    public string UserInitials => AvatarHelper.Initials(UserName);
    public string UserColor => AvatarHelper.ColorFor(UserName);
    public AvatarEntry UserAvatar => AvatarStore.For(UserName);

    [ObservableProperty] private RoomItem? selectedRoom;
    [ObservableProperty] private ObservableCollection<ChatMessage> currentMessages = new();
    [ObservableProperty] private string messageText = "";
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private bool isCreatingRoom;
    [ObservableProperty] private string newRoomName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string notice = "";
    public bool HasNotice => Notice.Length > 0;

    // ===== Bản 1.3: trả lời, chuyển tiếp =====
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReplying))]
    private ChatMessage? replyingTo;                   // đang trả lời tin này (hiện thanh nhỏ trên ô nhập)
    public bool IsReplying => ReplyingTo != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsForwarding))]
    private ChatMessage? forwardingMessage;            // đang chọn nơi để chuyển tiếp tin này
    public bool IsForwarding => ForwardingMessage != null;
    public ObservableCollection<RoomItem> ForwardTargets { get; } = new();

    // ===== Nhắc tên (@) =====
    public ObservableCollection<string> MentionSuggestions { get; } = new();
    [ObservableProperty] private bool isMentionOpen;

    // ===== Tìm theo nội dung tin =====
    public ObservableCollection<SearchResultItem> SearchResults { get; } = new();
    [ObservableProperty] private bool hasSearchResults;

    // ===== Bản 1.4: tìm người bằng "@tên" (giống Telegram) =====
    public ObservableCollection<UserResultItem> UserResults { get; } = new();
    [ObservableProperty] private bool hasUserResults;

    public event Action<ChatMessage>? ScrollToMessageRequested;   // bấm thanh ghim -> cuộn tới tin đó

    // ===== Thành viên phòng =====
    public ObservableCollection<MemberItem> RoomMembers { get; } = new();
    [ObservableProperty] private bool isMembersOpen;
    [ObservableProperty] private bool isRoomAdmin;

    // ===== Thông báo tin mới (khung nhỏ góc dưới phải) =====
    [ObservableProperty] private string toastTitle = "";
    [ObservableProperty] private string toastText = "";
    [ObservableProperty] private bool isToastVisible;
    public bool IsWindowActive { get; set; } = true;   // cửa sổ đang được chọn không (ChatWindow cập nhật)

    // ===== Giao diện sáng / tối, bật tắt thông báo (lưu vào settings.json) =====
    [ObservableProperty] private bool isDarkMode;
    [ObservableProperty] private bool notificationsEnabled = true;

    // ===== Xem ảnh đại diện phóng to =====
    [ObservableProperty] private bool isAvatarZoomOpen;
    [ObservableProperty] private string zoomName = "";
    [ObservableProperty] private AvatarEntry? zoomAvatar;
    [ObservableProperty] private double zoomScale = 1;
    public string ZoomInitials => AvatarHelper.Initials(ZoomName);
    public string ZoomColor => AvatarHelper.ColorFor(ZoomName.Length > 0 ? ZoomName : "?");

    public event Action? NotificationRequested;   // báo cửa sổ: nháy thanh taskbar + phát tiếng
    public event Action? FocusInputRequested;     // báo cửa sổ: đưa con trỏ về cuối ô nhập

    // ===== Tab cột trái: "Phòng" / "Mọi người" =====
    private bool _showPeople;
    public bool ShowPeople
    {
        get => _showPeople;
        set
        {
            if (!SetProperty(ref _showPeople, value)) return;
            OnPropertyChanged(nameof(ShowRooms));
            RoomsView.Refresh();

            // Đổi tab -> chọn mục đầu tiên của tab mới (nếu mục đang chọn không thuộc tab này)
            // Bản 1.4: TLUBot nằm ở tab "Phòng" -> về tab Phòng thì ưu tiên chọn phòng thật (General) trước
            if (SelectedRoom == null || SelectedRoom.IsInPeopleTab != value)
                SelectedRoom = Rooms.FirstOrDefault(r => r.IsInPeopleTab == value && r.IsJoined && !r.IsBot)
                               ?? Rooms.FirstOrDefault(r => r.IsInPeopleTab == value && r.IsJoined);
        }
    }
    public bool ShowRooms
    {
        get => !_showPeople;
        set => ShowPeople = !value;
    }

    // Tổng tin riêng chưa đọc -> hiện chấm số trên tab "Mọi người"
    public int PrivateUnreadTotal => Rooms.Where(r => r.IsInPeopleTab).Sum(r => r.UnreadCount);
    public bool HasPrivateUnread => PrivateUnreadTotal > 0;

    public event Action? MessagesChanged;   // báo cửa sổ cuộn xuống tin mới nhất
    public event Action? LogoutRequested;

    public ChatViewModel()
    {
        // Bản 1.3: đọc cài đặt giao diện, kho tin đã ẩn, đăng ký nghe thao tác trên tin nhắn
        var settings = SettingsService.Load();
        isDarkMode = settings.DarkMode;                 // gán thẳng field: không lưu lại file khi khởi động
        notificationsEnabled = settings.Notifications;
        _hidden = new HiddenMessageStore(App.Network.UserName);
        ChatMessage.ActionRequested += OnMessageAction;

        _lastSeenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _lastSeenTimer.Tick += (_, _) => { foreach (var r in Rooms.Where(r => r.IsPrivate)) r.RefreshTime(); };
        _lastSeenTimer.Start();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => { IsToastVisible = false; _toastTimer.Stop(); };

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            // Bản 1.4: bắt đầu bằng "@" -> tìm NGƯỜI DÙNG trên server, còn lại -> tìm NỘI DUNG tin nhắn
            if (IsUserSearch)
                _ = SafeSendAsync(PacketTypes.SearchUser, new() { ["query"] = SearchText.Trim() });
            else
                _ = SafeSendAsync(PacketTypes.SearchMsg, new() { ["query"] = SearchText.Trim() });
        };

        RoomsView = CollectionViewSource.GetDefaultView(Rooms);
        RoomsView.Filter = o => o is RoomItem r &&
            r.IsInPeopleTab == ShowPeople &&                     // chỉ hiện mục của tab đang chọn (TLUBot ở tab Phòng)
            (SearchName.Length == 0 ||
             r.Name.Contains(SearchName, StringComparison.OrdinalIgnoreCase) ||
             r.DisplayName.Contains(SearchName, StringComparison.OrdinalIgnoreCase));

        App.Network.PacketReceived += OnPacket;

        // File nhận về lưu ở: Downloads\ViChat\<tên mình>
        string safeName = string.Concat(UserName.Split(Path.GetInvalidFileNameChars()));
        if (safeName.Length == 0) safeName = "User";
        string saveDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "ViChat", safeName);
        _receiver = new FileReceiver(saveDir);
        _receiver.Progress += OnReceiveProgress;
        _receiver.Completed += OnReceiveCompleted;

        // Tạo timer "đang nhập" TRƯỚC khi chọn phòng (OnSelectedRoomChanged có dùng tới nó)
        _typingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _typingTimer.Tick += (_, _) => StopTyping();

        // Server tự cho client mới vào phòng General
        var general = GetOrAddRoom("General");
        general.IsJoined = true;
        SelectedRoom = general;

        // TLUBot: Trợ lý ảo luôn có sẵn, luôn online. Bản 1.4: ghim đầu tab "Phòng" (không còn ở tab "Mọi người")
        var bot = GetOrAddUser(BotInfo.Username);
        bot.IsOnline = true;
        Rooms.Move(Rooms.IndexOf(bot), 0);

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _refreshTimer.Tick += (_, _) => _ = SafeSendAsync("ROOM_LIST");
        _refreshTimer.Start();

        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _noticeTimer.Tick += (_, _) => { Notice = ""; _noticeTimer.Stop(); };

        // Đã đăng nhập xong: hỏi danh sách phòng, danh sách người online và lịch sử phòng General
        _ = SafeSendAsync("ROOM_LIST");
        _ = SafeSendAsync("ONLINE_LIST");
        RequestRoomHistory("General");
        _ = SafeSendAsync(PacketTypes.GetAvatars);   // xin ảnh đại diện của mọi người (+ ảnh nhóm)
        _ = SafeSendAsync(PacketTypes.GetOffline);   // bản 1.4: xin tin nhận được lúc offline + danh sách người đã nhắn
    }

    // Gọi khi đóng cửa sổ: hủy đăng ký sự kiện, dừng timer, xóa file nhận dở
    public void Cleanup()
    {
        App.Network.PacketReceived -= OnPacket;
        _receiver.Progress -= OnReceiveProgress;
        _receiver.Completed -= OnReceiveCompleted;
        _receiver.AbortAll();
        _refreshTimer.Stop();
        _noticeTimer.Stop();
        _typingTimer.Stop();
        _lastSeenTimer.Stop();
        _toastTimer.Stop();
        _searchTimer.Stop();
        ChatMessage.ActionRequested -= OnMessageAction;
    }

    // ================== NHẬN GÓI TỪ SERVER ==================
    // NetworkClient đã chuyển về luồng giao diện nên ở đây sửa dữ liệu thoải mái
    private void OnPacket(Packet p)
    {
        string room = p.Data.GetValueOrDefault("room", "");

        switch (p.Type)
        {
            case "ROOM_LIST":
                UpdateRoomList(p.Data.GetValueOrDefault("rooms", ""));
                break;

            case "CREATE_ROOM":
            case "JOIN_ROOM":
                var joined = GetOrAddRoom(room);
                joined.IsJoined = true;
                ShowPeople = false;               // chuyển về tab "Phòng"
                SelectedRoom = joined;
                _ = SafeSendAsync("ROOM_LIST");   // cập nhật lại số người
                RequestRoomHistory(joined.Name);  // tải tin cũ của phòng
                break;

            case "LEAVE_ROOM":
                var left = GetOrAddRoom(room);
                left.IsJoined = false;
                left.UnreadCount = 0;
                left.LastMessage = "";
                left.LastTime = "";
                GetMessages(left.Key).Clear();
                _historyLoaded.Remove(left.Key);  // vào lại phòng thì tải lại lịch sử
                if (SelectedRoom == left)
                    SelectedRoom = Rooms.FirstOrDefault(r => !r.IsPrivate && r.IsJoined);
                _ = SafeSendAsync("ROOM_LIST");
                break;

            case "NEW_MSG":
                AddMessage(p);
                break;

            // ----- Lịch sử tin nhắn từ CSDL -----
            case "HISTORY":
                var histRoom = GetOrAddRoom(room);
                AddHistory(histRoom, p.Data.GetValueOrDefault("messages", "[]"));
                SetPin(histRoom, ParsePin(p.Data.GetValueOrDefault("pinned", "")));   // bản 1.4
                break;

            case "PRIVATE_HISTORY":
                string with = p.Data.GetValueOrDefault("with", "");
                if (with.Length > 0)
                {
                    var histChat = GetOrAddUser(with);
                    AddHistory(histChat, p.Data.GetValueOrDefault("messages", "[]"));
                    SetPin(histChat, ParsePin(p.Data.GetValueOrDefault("pinned", "")));
                }
                break;

            // ----- Chat riêng, online, đang nhập (phần server của Đạt) -----
            case "ONLINE_LIST":
                UpdateOnlineList(p.Data.GetValueOrDefault("users", ""));
                break;

            case "USER_STATUS":
                string who = p.Data.GetValueOrDefault("username", "");
                if (who.Length > 0 && !IsMe(who) && !IsBotName(who))
                {
                    var u = GetOrAddUser(who);
                    u.IsOnline = p.Data.GetValueOrDefault("status") == "online";
                    if (!u.IsOnline) u.IsTyping = false;
                    // Bản 1.3: offline kèm thời điểm -> "Hoạt động x phút trước"
                    if (DateTime.TryParse(p.Data.GetValueOrDefault("lastSeen", ""), null,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var seen))
                    {
                        _lastSeen[who] = seen;
                        u.LastSeen = seen;
                    }
                }
                break;

            case "PRIVATE_MSG":
                AddPrivateMessage(p);
                break;

            case "TYPING":
                string typer = p.Data.GetValueOrDefault("from", "");
                if (typer.Length > 0 && !IsMe(typer))
                    GetOrAddUser(typer).IsTyping = p.Data.GetValueOrDefault("isTyping") == "true";
                break;

            // ----- Nhận file -----
            case PacketTypes.FileStart:
                OnFileStart(p);
                break;
            case PacketTypes.FileChunk:
                _receiver.HandleChunk(p);   // tiến trình báo qua sự kiện Progress
                break;
            case PacketTypes.FileEnd:
                _receiver.HandleEnd(p);     // kiểm tra SHA-256, kết quả báo qua sự kiện Completed
                break;
            case PacketTypes.FileResult:
                OnFileResult(p);
                break;

            // ----- Ảnh đại diện -----
            case PacketTypes.Avatar:
                string owner = p.Data.GetValueOrDefault("username", "");
                try
                {
                    if (owner.Length > 0)
                        AvatarStore.Set(owner, Convert.FromBase64String(p.Data.GetValueOrDefault("image", "")));
                }
                catch (FormatException) { /* ảnh hỏng: giữ avatar chữ cái */ }
                break;

            // ----- Bản 1.3 -----
            case PacketTypes.MsgRecalled:
                OnMessageRecalled(p.Data.GetValueOrDefault("msgId", ""));
                break;
            case PacketTypes.Reactions:
                OnReactions(p.Data.GetValueOrDefault("msgId", ""), p.Data.GetValueOrDefault("reactions", "{}"));
                break;
            case PacketTypes.SearchResult:
                OnSearchResult(p.Data.GetValueOrDefault("query", ""), p.Data.GetValueOrDefault("results", "[]"));
                break;
            case PacketTypes.RoomMembers:
                OnRoomMembers(room, p.Data.GetValueOrDefault("members", "[]"), p.Data.GetValueOrDefault("isAdmin") == "true");
                break;
            case PacketTypes.Kicked:
                OnKicked(room, p.Data.GetValueOrDefault("by", "quản trị"));
                break;
            case PacketTypes.LastSeenList:
                OnLastSeenList(p.Data.GetValueOrDefault("users", "{}"));
                break;

            // ----- Bản 1.4 -----
            case PacketTypes.PeerList:
                OnPeerList(p.Data.GetValueOrDefault("users", "[]"));
                break;
            case PacketTypes.OfflineMsgs:
                OnOfflineMessages(p.Data.GetValueOrDefault("messages", "[]"));
                break;
            case PacketTypes.Delivered:
                OnDelivered(p.Data.GetValueOrDefault("msgIds", "[]"));
                break;
            case PacketTypes.UserResult:
                OnUserResult(p.Data.GetValueOrDefault("query", ""), p.Data.GetValueOrDefault("users", "[]"));
                break;
            case PacketTypes.Pinned:
                OnPinned(p);
                break;
            case PacketTypes.RoomAvatar:
                try
                {
                    if (room.Length > 0)
                        AvatarStore.Set("#" + room, Convert.FromBase64String(p.Data.GetValueOrDefault("image", "")));
                }
                catch (FormatException) { }
                break;
            case PacketTypes.FileSaved:
                if (_fileMessages.TryGetValue(p.Data.GetValueOrDefault("fileId", ""), out var savedMsg))
                    savedMsg.MsgId = p.Data.GetValueOrDefault("msgId", "");
                break;

            case "ERROR":
                ShowNotice(p.Data.GetValueOrDefault("message", "Có lỗi xảy ra"));
                break;
        }
    }

    // "General:3,Nhom12:2" -> cập nhật từng phòng
    private void UpdateRoomList(string list)
    {
        foreach (string part in list.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = part.LastIndexOf(':');
            if (colon <= 0) continue;
            string name = part[..colon];
            int.TryParse(part[(colon + 1)..], out int count);
            GetOrAddRoom(name).MemberCount = count;
        }
    }

    // "An,Binh,Chi" -> ai có trong danh sách là online, còn lại là offline
    private void UpdateOnlineList(string list)
    {
        var names = new HashSet<string>(
            list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

        // TLUBot luôn online (server không đưa bot vào danh sách)
        foreach (var r in Rooms.Where(r => r.IsPrivate).ToList())
            r.IsOnline = IsBotName(r.Name) || names.Contains(r.Name);

        foreach (string n in names)
            if (!IsMe(n)) GetOrAddUser(n).IsOnline = true;
    }

    private void AddMessage(Packet p)
    {
        string from = p.Data.GetValueOrDefault("from", "");
        string roomName = p.Data.GetValueOrDefault("room", "General");
        var msg = new ChatMessage
        {
            Room = roomName,
            MsgId = p.Data.GetValueOrDefault("msgId", ""),
            From = from,
            Content = p.Data.GetValueOrDefault("content", ""),
            Time = p.Data.GetValueOrDefault("time", ""),
            IsSystem = from == "Hệ thống",
            IsMine = IsMe(from),
            // Bản 1.3: trả lời, chuyển tiếp, nhắc tên
            ReplyTo = p.Data.GetValueOrDefault("replyTo", ""),
            ReplyFrom = p.Data.GetValueOrDefault("replyFrom", ""),
            ReplyText = p.Data.GetValueOrDefault("replyText", ""),
            IsForwarded = p.Data.GetValueOrDefault("forwarded") == "true",
            MentionsMe = !IsMe(from) && from != "Hệ thống" && IsMentioningMe(p.Data.GetValueOrDefault("content", ""))
        };
        AddToRoom(GetOrAddRoom(roomName), msg);
    }

    // PRIVATE_MSG: server gửi cho người nhận VÀ bản sao cho người gửi
    private void AddPrivateMessage(Packet p)
    {
        string from = p.Data.GetValueOrDefault("from", "");
        string to = p.Data.GetValueOrDefault("to", "");
        bool mine = IsMe(from);
        string peer = mine ? to : from;          // người kia trong cuộc trò chuyện
        if (peer.Length == 0) return;

        var chat = GetOrAddUser(peer);
        if (!mine) chat.IsTyping = false;        // đã gửi tin -> hết "đang nhập"

        // TLUBot gửi kèm nút câu hỏi gợi ý: xóa nút ở các tin cũ, chỉ tin mới nhất có nút
        var suggestions = ParseSuggestions(p);
        if (suggestions.Length > 0)
            foreach (var old in GetMessages(chat.Key).Where(m => m.HasSuggestions).ToList())
                old.Suggestions = Array.Empty<string>();

        var msg = new ChatMessage
        {
            Room = chat.Key,
            MsgId = p.Data.GetValueOrDefault("msgId", ""),
            From = from,
            Content = p.Data.GetValueOrDefault("content", ""),
            Time = p.Data.GetValueOrDefault("time", ""),
            IsMine = mine,
            Suggestions = suggestions,
            ReplyTo = p.Data.GetValueOrDefault("replyTo", ""),
            ReplyFrom = p.Data.GetValueOrDefault("replyFrom", ""),
            ReplyText = p.Data.GetValueOrDefault("replyText", ""),
            IsForwarded = p.Data.GetValueOrDefault("forwarded") == "true",
            // Bản 1.4: người nhận đang offline -> server giữ hộ tin, chưa tới nơi
            Status = mine && p.Data.GetValueOrDefault("pending") == "true" ? PendingText : ""
        };
        AddToRoom(chat, msg);
    }

    private const string PendingText = "Đã gửi · chờ người nhận online";

    // Thêm một bong bóng vào phòng/chat riêng + cập nhật dòng tin cuối, số chưa đọc
    private void AddToRoom(RoomItem room, ChatMessage msg)
    {
        GetMessages(room.Key).Add(msg);

        room.LastMessage = msg.IsSystem ? msg.Content
            : msg.IsMine ? $"Bạn: {msg.Content}"
            : room.IsPrivate ? msg.Content                 // chat riêng: không cần ghi tên người kia
            : $"{msg.From}: {msg.Content}";
        room.LastTime = msg.Time;

        if (room == SelectedRoom) MessagesChanged?.Invoke();  // đang xem -> cuộn xuống
        else room.UnreadCount++;                            // không xem -> tăng số chưa đọc

        OnPropertyChanged(nameof(PrivateUnreadTotal));
        OnPropertyChanged(nameof(HasPrivateUnread));

        Notify(room, msg);   // bản 1.3: thông báo tin mới
    }

    // ================== NHẬN FILE ==================
    private void OnFileStart(Packet p)
    {
        // Bản 1.4: server gửi lại file cũ mình đã xin (FILE_GET) -> gắn vào ĐÚNG bong bóng có sẵn, không tạo bong bóng mới
        if (p.Data.GetValueOrDefault("targetType") == FileKinds.TargetDownload)
        {
            OnDownloadStart(p);
            return;
        }

        string fileId = p.Data.GetValueOrDefault("fileId", "");
        string name = p.Data.GetValueOrDefault("name", "file");
        string kind = p.Data.GetValueOrDefault("kind", FileKinds.File);
        long.TryParse(p.Data.GetValueOrDefault("size", "0"), out long size);
        string from = p.Data.GetValueOrDefault("from", "?");

        // Chat riêng: hiện trong cuộc trò chuyện với NGƯỜI GỬI. Phòng: hiện trong phòng "target".
        RoomItem chat = p.Data.GetValueOrDefault("targetType") == "user"
            ? GetOrAddUser(from)
            : GetOrAddRoom(p.Data.GetValueOrDefault("target", "General"));

        var msg = new ChatMessage
        {
            Room = chat.Key,
            From = from,
            Kind = kind == FileKinds.Image ? FileKinds.Image : FileKinds.File,
            FileId = fileId,
            FileName = name,
            FileSize = size,
            Content = kind == FileKinds.Image ? "🖼 Ảnh" : $"📎 {name}",
            Time = DateTime.Now.ToString("HH:mm"),
            IsTransferring = true,
            Status = "Đang nhận..."
        };

        // Ghi vào từ điển TRƯỚC khi gọi HandleStart, vì nếu lỗi thì Completed được gọi ngay
        _fileMessages[fileId] = msg;
        AddToRoom(chat, msg);
        _receiver.HandleStart(p);
    }

    private void OnReceiveProgress(FileProgressInfo i)
    {
        if (_fileMessages.TryGetValue(i.FileId, out var msg))
            msg.Progress = i.Percent;
    }

    private void OnReceiveCompleted(FileResultInfo r)
    {
        if (!_fileMessages.TryGetValue(r.FileId, out var msg)) return;
        if (msg.IsMine && !_downloadIds.Contains(r.FileId)) return;   // file mình gửi: chờ FILE_RESULT của server
        _downloadIds.Remove(r.FileId);

        msg.IsTransferring = false;
        if (r.Ok)
        {
            msg.Progress = 100;
            msg.Status = "";
            msg.IsVerified = true;          // FileReceiver đã so SHA-256 khớp
            msg.SavedPath = r.SavedPath;   // là ảnh thì tự hiện ảnh; bấm vào để mở
        }
        else
        {
            msg.Status = "Lỗi: " + r.Message;
        }
    }

    private void OnFileResult(Packet p)
    {
        string fileId = p.Data.GetValueOrDefault("fileId", "");
        bool ok = p.Data.GetValueOrDefault("ok") == "true";
        string message = p.Data.GetValueOrDefault("message", "");

        if (!_fileMessages.TryGetValue(fileId, out var msg))
        {
            if (!ok) _receiver.Abort(fileId);
            return;
        }

        // Đã báo lỗi rồi thì giữ câu lỗi ĐẦU TIÊN (lỗi sau thường chỉ là hệ quả, vd. "FILE_END của file chưa FILE_START")
        if (!msg.IsTransferring && msg.Status.StartsWith("Lỗi")) return;

        msg.IsTransferring = false;
        if (msg.IsMine)
        {
            msg.Progress = ok ? 100 : msg.Progress;
            // Bản 1.4: gửi xong thì bỏ chữ "Đã gửi" (ảnh / thẻ file hiện gọn như Zalo, huy hiệu SHA-256 đã đủ báo thành công)
            msg.Status = ok ? "" : "Lỗi: " + message;
            msg.IsVerified = ok;            // server đã so SHA-256 khớp mới trả ok
        }
        else if (!ok)
        {
            _receiver.Abort(fileId);
            msg.Status = "Đã bị hủy: " + message;
        }
    }

    // ================== GỬI FILE / ẢNH ==================
    [RelayCommand]
    private Task AttachFileAsync() =>
        PickAndSendAsync("Chọn file để gửi",
            "Tất cả file|*.*|Ảnh|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp");

    [RelayCommand]
    private Task AttachImageAsync() =>
        PickAndSendAsync("Chọn ảnh để gửi",
            "Ảnh|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp");

    private async Task PickAndSendAsync(string title, string filter)
    {
        if (SelectedRoom is not { IsJoined: true } room) return;
        if (room.IsBot)
        {
            ShowNotice("Trợ lý ảo TLUBot không nhận file.");
            return;
        }

        var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter };
        if (dlg.ShowDialog() != true) return;

        await SendFileAsync(dlg.FileName, room);
    }

    private async Task SendFileAsync(string path, RoomItem room)
    {
        var info = new FileInfo(path);
        if (info.Length > ProtocolLimits.MaxFileBytes)
        {
            ShowNotice($"File lớn hơn {ProtocolLimits.MaxFileBytes / (1024 * 1024)} MB, không gửi được.");
            return;
        }

        bool isImage = ImageExtensions.Contains(info.Extension);

        // Server không gửi lại file cho người gửi, nên tự tạo bong bóng của mình ngay
        var msg = new ChatMessage
        {
            Room = room.Key,
            From = UserName,
            IsMine = true,
            Kind = isImage ? FileKinds.Image : FileKinds.File,
            FileName = info.Name,
            FileSize = info.Length,
            Content = isImage ? "🖼 Ảnh" : $"📎 {info.Name}",
            Time = DateTime.Now.ToString("HH:mm"),
            IsTransferring = true,
            Status = "Đang gửi..."
        };
        msg.SavedPath = path;   // ảnh: xem trước ngay; file: bấm để mở, và để chuyển tiếp được
        AddToRoom(room, msg);

        var progress = new Progress<int>(pct => msg.Progress = pct);

        try
        {
            await Task.Run(() => FileSender.SendFileAsync(
                path, room.IsPrivate ? "user" : FileKinds.TargetRoom,   // chat riêng: target = username người nhận,
                room.Name,
                async pk =>
                {
                    if (pk.Type == PacketTypes.FileStart)
                    {
                        msg.FileId = pk.Data["fileId"];
                        _fileMessages[msg.FileId] = msg;
                    }
                    await App.Network.SendAsync(pk.Type, pk.Data);
                },
                progress));

            if (msg.Status == "Đang gửi...")
                msg.Status = "Đang chờ server kiểm tra...";
        }
        catch (Exception ex)
        {
            msg.IsTransferring = false;
            msg.Status = "Lỗi: " + ex.Message;
        }
    }

    // ================== CÀI ĐẶT, ẢNH ĐẠI DIỆN ==================
    [ObservableProperty] private bool isSettingsOpen;

    [RelayCommand]
    private void OpenSettings() => IsSettingsOpen = true;

    [RelayCommand]
    private async Task ChangeAvatarAsync()
    {
        IsSettingsOpen = false;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Chọn ảnh đại diện",
            Filter = "Ảnh|*.png;*.jpg;*.jpeg;*.bmp;*.gif"
        };
        if (dlg.ShowDialog() != true) return;

        byte[] bytes;
        try
        {
            bytes = AvatarStore.MakeAvatarJpeg(dlg.FileName);  // cắt vuông, thu về 512x512 JPEG
        }
        catch
        {
            ShowNotice("Không đọc được ảnh này, hãy chọn ảnh khác.");
            return;
        }

        AvatarStore.Set(UserName, bytes);   // hiện ngay trên máy mình
        await SafeSendAsync(PacketTypes.SetAvatar,
            new Dictionary<string, string> { ["image"] = Convert.ToBase64String(bytes) });
    }

    // ================== EMOJI ==================
    public string[] Emojis { get; } =
    {
        "😀", "😂", "🤣", "😅", "😉", "😊", "😍", "🥰",
        "😘", "😎", "🤔", "😴", "😢", "😭", "😡", "😱",
        "🤗", "👍", "👎", "👏", "🙏", "💪", "👋", "🙌",
        "❤️", "🔥", "🎉", "💯", "✅", "❌", "⭐", "☕"
    };

    private bool _isEmojiOpen;
    public bool IsEmojiOpen
    {
        get => _isEmojiOpen;
        set => SetProperty(ref _isEmojiOpen, value);
    }

    [RelayCommand]
    private void OpenEmoji() => IsEmojiOpen = true;

    [RelayCommand]
    private void InsertEmoji(string emoji) => MessageText += emoji;

    // ================== ĐANG NHẬP (CHAT RIÊNG) == ================
    // Thư viện tự gọi khi MessageText đổi
    partial void OnMessageTextChanged(string value)
    {
        UpdateMentionSuggestions(value);   // bản 1.3: gõ "@" trong phòng -> gợi ý tên

        // Chat với TLUBot: không cần báo "đang nhập"
        if (SelectedRoom is not { IsPrivate: true } chat || chat.IsBot) return;

        if (value.Length == 0)
        {
            StopTyping();
            return;
        }

        // Chỉ gửi "đang nhập" MỘT lần khi bắt đầu gõ, không gửi mỗi phím
        if (!_typingSent)
        {
            _typingSent = true;
            _typingTo = chat.Name;
            _ = SafeSendAsync("TYPING", new() { ["to"] = chat.Name, ["isTyping"] = "true" });
        }
        _typingTimer.Stop();   // gõ tiếp -> đếm lại 3 giây
        _typingTimer.Start();
    }

    private void StopTyping()
    {
        _typingTimer.Stop();
        if (!_typingSent) return;
        _typingSent = false;
        _ = SafeSendAsync("TYPING", new() { ["to"] = _typingTo, ["isTyping"] = "false" });
    }

    // ================== KHI CHỌN PHÒNG / TÌM KIẾM ==================
    partial void OnSelectedRoomChanged(RoomItem? value)
    {
        StopTyping();   // đổi cuộc trò chuyện -> báo ngừng nhập với người cũ

        if (value == null)
        {
            CurrentMessages = new();
            return;
        }
        CurrentMessages = GetMessages(value.Key);
        if (IsChatSearchOpen) RunChatSearch();   // bản 1.4: đang mở ô tìm thì tìm lại trong cuộc trò chuyện mới
        value.UnreadCount = 0;
        OnPropertyChanged(nameof(PrivateUnreadTotal));
        OnPropertyChanged(nameof(HasPrivateUnread));
        MessagesChanged?.Invoke();

        // Bấm vào phòng chưa tham gia -> tự vào phòng
        if (!value.IsPrivate && !value.IsJoined)
            _ = SafeSendAsync("JOIN_ROOM", new() { ["room"] = value.Name });

        // Mở cuộc trò chuyện riêng: TLUBot hiện lời chào + câu hỏi gợi ý, người thật thì tải tin cũ
        if (value.IsPrivate)
        {
            if (value.IsBot) ShowBotGreeting(value);
            else RequestPrivateHistory(value.Name);
        }

        // Bản 1.3: phòng đã vào -> xin danh sách thành viên (để gợi ý @ và biết mình có phải quản trị)
        ReplyingTo = null;
        IsMembersOpen = false;
        IsMentionOpen = false;
        RoomMembers.Clear();
        IsRoomAdmin = false;
        if (!value.IsPrivate && value.IsJoined)
            _ = SafeSendAsync(PacketTypes.GetRoomMembers, new() { ["room"] = value.Name });
    }

    partial void OnSearchTextChanged(string value)
    {
        RoomsView.Refresh();   // lọc danh sách theo tên như cũ

        // Bản 1.3: từ 2 ký tự trở lên thì tìm thêm theo NỘI DUNG tin nhắn trên server
        // Bản 1.4: gõ "@" + tên -> tìm NGƯỜI DÙNG (kể cả người đang offline) để nhắn riêng
        _searchTimer.Stop();
        if (IsUserSearch)
        {
            SearchResults.Clear();
            HasSearchResults = false;
        }
        else
        {
            UserResults.Clear();
            HasUserResults = false;
        }

        if (value.Trim().Length >= 2) _searchTimer.Start();
        else
        {
            SearchResults.Clear();
            HasSearchResults = false;
            UserResults.Clear();
            HasUserResults = false;
        }
    }

    // Ô tìm kiếm bắt đầu bằng "@" -> đang tìm người
    private bool IsUserSearch => SearchText.TrimStart().StartsWith('@');

    // Phần chữ dùng để lọc danh sách bên trái (bỏ dấu @ ở đầu)
    private string SearchName => SearchText.Trim().TrimStart('@');

    // ================== CÁC NÚT BẤM ==================
    [RelayCommand]
    private async Task SendMessageAsync()
    {
        string text = MessageText.Trim();
        if (text.Length == 0 || SelectedRoom is not { IsJoined: true } room) return;

        MessageText = "";   // cũng tự báo "ngừng nhập" (OnMessageTextChanged)
        IsMentionOpen = false;

        // Bản 1.3: đang trả lời một tin -> gửi kèm "replyTo"
        var data = new Dictionary<string, string> { ["content"] = text };
        if (ReplyingTo is { HasServerId: true } reply) data["replyTo"] = reply.MsgId;
        ReplyingTo = null;

        // Không tự thêm tin vào khung chat: server gửi lại cho cả người gửi
        if (room.IsPrivate)
        {
            data["to"] = room.Name;
            await SafeSendAsync("PRIVATE_MSG", data);
        }
        else
        {
            data["room"] = room.Name;
            await SafeSendAsync("SEND_MSG", data);
        }
    }

    [RelayCommand]
    private void ToggleCreateRoom()
    {
        IsCreatingRoom = !IsCreatingRoom;
        NewRoomName = "";
    }

    [RelayCommand]
    private async Task CreateRoomAsync()
    {
        string name = NewRoomName.Trim();
        if (name.Length == 0)
        {
            ShowNotice("Nhập tên phòng.");
            return;
        }
        if (name.Contains(',') || name.Contains(':'))
        {
            ShowNotice("Tên phòng không được chứa dấu , hoặc :");
            return;
        }
        IsCreatingRoom = false;
        NewRoomName = "";
        await SafeSendAsync("CREATE_ROOM", new() { ["room"] = name });
    }

    [RelayCommand]
    private async Task LeaveRoomAsync()
    {
        if (SelectedRoom is not { CanLeave: true } room) return;
        await SafeSendAsync("LEAVE_ROOM", new() { ["room"] = room.Name });
    }

    [RelayCommand]
    private void Logout() => LogoutRequested?.Invoke();

    // ================== LỊCH SỬ TIN NHẮN ==================
    private void RequestRoomHistory(string roomName)
    {
        var room = GetOrAddRoom(roomName);
        if (!_historyLoaded.Add(room.Key)) return;   // đã tải rồi
        _ = SafeSendAsync("GET_HISTORY", new() { ["room"] = room.Name });
    }

    private void RequestPrivateHistory(string username)
    {
        var chat = GetOrAddUser(username);
        if (!_historyLoaded.Add(chat.Key)) return;
        _ = SafeSendAsync("GET_PRIVATE_HISTORY", new() { ["with"] = chat.Name });
    }

    // Chèn tin cũ lên ĐẦU khung chat (trước các tin mới vừa nhận), bỏ qua tin đã có
    private void AddHistory(RoomItem room, string json)
    {
        List<HistoryDto>? items;
        try
        {
            items = JsonSerializer.Deserialize<List<HistoryDto>>(json, HistoryJson);
        }
        catch (JsonException)
        {
            return;
        }
        if (items == null || items.Count == 0) return;

        var list = GetMessages(room.Key);
        var existing = new HashSet<string>(list.Select(m => m.MsgId).Where(id => id.Length > 0));

        int index = 0;
        foreach (var h in items)
        {
            if (existing.Contains(h.MsgId)) continue;   // tin này đã nhận trực tiếp rồi
            if (_hidden.IsHidden(h.MsgId)) continue;    // bản 1.3: tin đã "xóa ở phía tôi"
            list.Insert(index++, ToChatMessage(room, h));
        }

        // Phòng chưa có "tin cuối" -> lấy tin cuối trong lịch sử
        if (room.LastMessage.Length == 0)
        {
            var last = items[^1];
            room.LastMessage = IsMe(last.From) ? $"Bạn: {last.Content}"
                : room.IsPrivate ? last.Content
                : $"{last.From}: {last.Content}";
            room.LastTime = last.Time;
        }

        if (room == SelectedRoom) MessagesChanged?.Invoke();
    }

    private ChatMessage ToChatMessage(RoomItem room, HistoryDto h)
    {
        bool isFile = h.Kind == FileKinds.File || h.Kind == FileKinds.Image;
        var msg = new ChatMessage
        {
            Room = room.Key,
            MsgId = h.MsgId,
            From = h.From,
            Content = h.Content,
            Time = h.Time,
            IsMine = IsMe(h.From),
            Kind = isFile ? h.Kind : "text",
            FileName = h.FileName ?? "",
            FileSize = h.FileSize,
            // File cũ nằm trên server, máy này chưa có bản sao: bấm vào để tải về (bản 1.4)
            Status = isFile ? "Bấm để tải về từ server" : "",
            // Bản 1.3
            IsRecalled = h.Kind == "recalled",
            ReplyTo = h.ReplyTo ?? "",
            ReplyFrom = h.ReplyFrom ?? "",
            ReplyText = h.ReplyText ?? "",
            IsForwarded = h.Forwarded,
            MentionsMe = !IsMe(h.From) && !room.IsPrivate && IsMentioningMe(h.Content)
        };
        msg.SetReactions(h.Reactions, UserName);

        // Bản 1.4: ảnh nhỏ thì tự tải từ server để hiện luôn (giống Zalo), file thì chờ người dùng bấm
        if (h.Kind == FileKinds.Image && h.FileSize <= AutoDownloadImageBytes)
            RequestFile(msg);
        return msg;
    }

    // ================== BẢN 1.3: XỬ LÝ GÓI MỚI ==================

    // Tìm mọi bong bóng có msgId này (trong tất cả phòng / chat riêng đã tải)
    private IEnumerable<(string Key, ChatMessage Msg)> FindMessages(string msgId) =>
        _messages.SelectMany(kv => kv.Value.Where(m => m.MsgId == msgId).Select(m => (kv.Key, m))).ToList();

    private void OnMessageRecalled(string msgId)
    {
        foreach (var (key, msg) in FindMessages(msgId))
        {
            msg.IsRecalled = true;
            msg.Content = "Tin nhắn đã được thu hồi";
            msg.SetReactions(null, UserName);

            // Tin vừa thu hồi là tin cuối -> sửa dòng phụ ở cột trái
            var list = GetMessages(key);
            var room = Rooms.FirstOrDefault(r => r.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (room != null && list.Count > 0 && list[^1] == msg)
                room.LastMessage = "Tin nhắn đã được thu hồi";
        }
        if (ReplyingTo?.MsgId == msgId) ReplyingTo = null;
    }

    private void OnReactions(string msgId, string json)
    {
        Dictionary<string, List<string>>? map;
        try { map = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json); }
        catch (JsonException) { return; }

        foreach (var (_, msg) in FindMessages(msgId))
            msg.SetReactions(map, UserName);
    }

    private void OnSearchResult(string query, string json)
    {
        if (!query.Equals(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)) return;   // kết quả cũ, bỏ qua

        List<SearchDto>? items;
        try { items = JsonSerializer.Deserialize<List<SearchDto>>(json, WebJson); }
        catch (JsonException) { return; }

        SearchResults.Clear();
        foreach (var r in items ?? new())
            if (!_hidden.IsHidden(r.MsgId))
                SearchResults.Add(new SearchResultItem
                {
                    MsgId = r.MsgId, From = r.From, Content = r.Content, Time = r.Time, Room = r.Room, Peer = r.Peer
                });
        HasSearchResults = SearchResults.Count > 0;
    }

    private void OnRoomMembers(string roomName, string json, bool meAdmin)
    {
        List<MemberDto>? items;
        try { items = JsonSerializer.Deserialize<List<MemberDto>>(json, WebJson); }
        catch (JsonException) { return; }
        items ??= new();

        _roomMemberNames[roomName] = items.Select(m => m.Username).ToList();   // để gợi ý @

        if (SelectedRoom is not { IsPrivate: false } room ||
            !room.Name.Equals(roomName, StringComparison.OrdinalIgnoreCase)) return;

        IsRoomAdmin = meAdmin;
        RoomMembers.Clear();
        foreach (var m in items)
            RoomMembers.Add(new MemberItem
            {
                Username = m.Username,
                IsAdmin = m.IsAdmin,
                IsOnline = m.Online,
                CanKick = meAdmin && !m.IsAdmin && !IsMe(m.Username)
            });
    }

    // Bị quản trị mời khỏi phòng: xử lý giống như tự rời phòng
    private void OnKicked(string roomName, string by)
    {
        var room = GetOrAddRoom(roomName);
        room.IsJoined = false;
        room.UnreadCount = 0;
        room.LastMessage = "";
        room.LastTime = "";
        GetMessages(room.Key).Clear();
        _historyLoaded.Remove(room.Key);
        IsMembersOpen = false;
        if (SelectedRoom == room)
            SelectedRoom = Rooms.FirstOrDefault(r => !r.IsPrivate && r.IsJoined);
        ShowNotice($"Bạn đã bị {by} mời khỏi phòng {room.Name}.");
        _ = SafeSendAsync("ROOM_LIST");
    }

    private void OnLastSeenList(string json)
    {
        Dictionary<string, string>? map;
        try { map = JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (JsonException) { return; }

        foreach (var (name, value) in map ?? new())
        {
            if (!DateTime.TryParse(value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)) continue;
            _lastSeen[name] = t;
            var chat = Rooms.FirstOrDefault(r => r.IsPrivate && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (chat != null) chat.LastSeen = t;
        }
    }

    // ================== BẢN 1.3: NHẮC TÊN (@) ==================

    // Tin có "@tên của mình" không (không phân biệt hoa thường, "@ha" không khớp "@hanguyen")
    private bool IsMentioningMe(string content) =>
        Regex.IsMatch(content, "@" + Regex.Escape(UserName) + @"(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase);

    // Gõ "@ab" ở cuối ô nhập (trong phòng) -> hiện danh sách thành viên có tên bắt đầu bằng "ab"
    private void UpdateMentionSuggestions(string text)
    {
        var match = MentionTail.Match(text);
        if (SelectedRoom is not { IsPrivate: false } room || !match.Success)
        {
            IsMentionOpen = false;
            return;
        }

        string query = match.Groups[1].Value;
        IEnumerable<string> names = _roomMemberNames.TryGetValue(room.Name, out var members)
            ? members
            : Rooms.Where(r => r.IsPrivate).Select(r => r.Name);   // chưa có danh sách thành viên thì gợi ý danh bạ

        MentionSuggestions.Clear();
        foreach (string n in names.Where(n => !IsMe(n) && n.StartsWith(query, StringComparison.OrdinalIgnoreCase)).Take(8))
            MentionSuggestions.Add(n);
        IsMentionOpen = MentionSuggestions.Count > 0;
    }

    // Chọn một tên trong gợi ý: thay "@ab" thành "@tên " rồi đưa con trỏ về cuối
    [RelayCommand]
    private void PickMention(string name)
    {
        var match = MentionTail.Match(MessageText);
        if (!match.Success) return;
        MessageText = MessageText[..match.Groups[1].Index] + name + " ";
        IsMentionOpen = false;
        FocusInputRequested?.Invoke();
    }

    // ================== BẢN 1.3: THAO TÁC TRÊN TIN NHẮN ==================
    // ChatMessage báo lên qua sự kiện ActionRequested (menu chuột phải, thanh cảm xúc)
    private void OnMessageAction(ChatMessage msg, string action, string? arg)
    {
        switch (action)
        {
            case "reply":
                ReplyingTo = msg;
                FocusInputRequested?.Invoke();
                break;

            case "react":
                if (msg.HasServerId && !string.IsNullOrEmpty(arg))
                    _ = SafeSendAsync(PacketTypes.React, new() { ["msgId"] = msg.MsgId, ["emoji"] = arg });
                break;

            case "forward":
                ForwardTargets.Clear();
                foreach (var r in Rooms.Where(r => r.IsJoined && !r.IsBot)) ForwardTargets.Add(r);
                ForwardingMessage = msg;
                break;

            case "copy":
                try { Clipboard.SetText(msg.Kind == "text" ? msg.Content : msg.FileName); }
                catch { ShowNotice("Không sao chép được."); }
                break;

            case "recall":
                if (MessageBox.Show("Thu hồi tin nhắn này với mọi người?", "TLUChat",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    _ = SafeSendAsync(PacketTypes.RecallMsg, new() { ["msgId"] = msg.MsgId });
                break;

            case "pin":
                if (msg.HasServerId)
                    _ = SafeSendAsync(PacketTypes.PinMsg, new() { ["msgId"] = msg.MsgId, ["pin"] = "true" });
                break;

            case "download":
                RequestFile(msg);
                break;

            case "delete":
                if (MessageBox.Show("Xóa tin nhắn này ở phía bạn? Người khác vẫn thấy tin.", "TLUChat",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) break;
                _hidden.Hide(msg.MsgId);
                GetMessages(msg.Room).Remove(msg);
                if (ReplyingTo == msg) ReplyingTo = null;
                break;
        }
    }

    [RelayCommand]
    private void CancelReply() => ReplyingTo = null;

    [RelayCommand]
    private void CancelForward() => ForwardingMessage = null;

    // Chuyển tiếp: tin chữ -> gửi lại nội dung kèm "forwarded"; file/ảnh -> gửi lại file trên máy
    [RelayCommand]
    private async Task ForwardToAsync(RoomItem? target)
    {
        var msg = ForwardingMessage;
        ForwardingMessage = null;
        if (msg == null || target == null) return;

        if (msg.Kind == FileKinds.File || msg.Kind == FileKinds.Image)
        {
            if (!string.IsNullOrEmpty(msg.SavedPath) && File.Exists(msg.SavedPath))
                await SendFileAsync(msg.SavedPath, target);
            else
                ShowNotice("File này chưa có trên máy bạn nên không chuyển tiếp được.");
            return;
        }

        var data = new Dictionary<string, string> { ["content"] = msg.Content, ["forwarded"] = "true" };
        if (target.IsPrivate)
        {
            data["to"] = target.Name;
            await SafeSendAsync("PRIVATE_MSG", data);
        }
        else
        {
            data["room"] = target.Name;
            await SafeSendAsync("SEND_MSG", data);
        }
        ShowNotice($"Đã chuyển tiếp tới {target.Name}.");
    }

    // ================== BẢN 1.3: TÌM KIẾM, THÀNH VIÊN ==================

    // Bấm một kết quả tìm kiếm -> mở đúng phòng / chat riêng chứa tin đó
    [RelayCommand]
    private void OpenSearchResult(SearchResultItem? r)
    {
        if (r == null) return;
        if (r.Room.Length > 0)
        {
            ShowPeople = false;
            SelectedRoom = GetOrAddRoom(r.Room);
        }
        else
        {
            ShowPeople = true;
            SelectedRoom = GetOrAddUser(r.Peer);
        }
        SearchText = "";
    }

    [RelayCommand]
    private void OpenMembers()
    {
        if (SelectedRoom is not { IsPrivate: false, IsJoined: true } room) return;
        _ = SafeSendAsync(PacketTypes.GetRoomMembers, new() { ["room"] = room.Name });
        IsMembersOpen = true;
    }

    [RelayCommand]
    private async Task KickMemberAsync(MemberItem? m)
    {
        if (m == null || SelectedRoom is not { IsPrivate: false } room) return;
        if (MessageBox.Show($"Xóa {m.Username} khỏi phòng {room.Name}?", "TLUChat",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await SafeSendAsync(PacketTypes.KickMember, new() { ["room"] = room.Name, ["username"] = m.Username });
    }

    // ================== BẢN 1.3: THÔNG BÁO TIN MỚI ==================
    private void Notify(RoomItem room, ChatMessage msg)
    {
        if (msg.IsMine || msg.IsSystem) return;
        if (!NotificationsEnabled && !msg.MentionsMe) return;   // tắt thông báo: vẫn báo khi bị @nhắc tên
        if (room == SelectedRoom && IsWindowActive) return;   // đang đọc đúng cuộc trò chuyện này rồi

        ToastTitle = msg.MentionsMe ? $"{msg.From} đã nhắc đến bạn trong {room.Name}"
                   : room.IsPrivate ? msg.From
                   : $"{msg.From} · {room.Name}";
        ToastText = msg.Content;
        _toastRoom = room;
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();

        NotificationRequested?.Invoke();   // cửa sổ đang ẩn/thu nhỏ -> nháy taskbar + phát tiếng
    }

    [RelayCommand]
    private void OpenToast()
    {
        IsToastVisible = false;
        if (_toastRoom == null) return;
        ShowPeople = _toastRoom.IsInPeopleTab;
        SelectedRoom = _toastRoom;
    }

    // ================== BẢN 1.3: SÁNG / TỐI, ẢNH ĐẠI DIỆN PHÓNG TO ==================
    partial void OnIsDarkModeChanged(bool value) => SaveUiSettings();
    partial void OnNotificationsEnabledChanged(bool value) => SaveUiSettings();

    private void SaveUiSettings()
    {
        var s = SettingsService.Load();
        s.DarkMode = IsDarkMode;
        s.Notifications = NotificationsEnabled;
        try { SettingsService.Save(s); } catch { /* không lưu được thì thôi */ }
    }

    [RelayCommand]
    private void ToggleDarkMode() => IsDarkMode = !IsDarkMode;

    // Bấm vào ảnh đại diện -> mở lớp phủ xem ảnh to, lăn chuột để phóng to / thu nhỏ
    [RelayCommand]
    private void ShowAvatar(string? name)
    {
        if (string.IsNullOrEmpty(name)) return;
        IsSettingsOpen = false;
        ZoomName = name;
        // Bản 1.4: đang ở phòng và bấm ảnh ở header -> xem ảnh nhóm (khóa "#tên phòng")
        ZoomAvatar = SelectedRoom is { IsPrivate: false } r && r.Name == name
            ? AvatarStore.For(r.AvatarKey)
            : AvatarStore.For(name);
        ZoomScale = 1;
        OnPropertyChanged(nameof(ZoomInitials));
        OnPropertyChanged(nameof(ZoomColor));
        IsAvatarZoomOpen = true;
    }

    [RelayCommand]
    private void CloseAvatarZoom() => IsAvatarZoomOpen = false;

    [RelayCommand]
    private void ZoomIn() => ZoomScale = Math.Min(4, ZoomScale + 0.25);

    [RelayCommand]
    private void ZoomOut() => ZoomScale = Math.Max(0.5, ZoomScale - 0.25);

    // Phím Esc: đóng các lớp phủ đang mở
    public void CloseOverlays()
    {
        IsAvatarZoomOpen = false;
        ForwardingMessage = null;
        IsMembersOpen = false;
        IsMentionOpen = false;
        ReplyingTo = null;
        SupportPage = "";                         // bản 1.4
        if (IsChatSearchOpen) CloseChatSearch();
    }

    // ================== BẢN 1.4: TIN OFFLINE, TÌM @TÊN, GHIM, ẢNH NHÓM, TẢI FILE CŨ ==================

    // PEER_LIST: những người đã từng nhắn riêng -> hiện lại ở tab "Mọi người" dù họ đang offline
    private void OnPeerList(string json)
    {
        List<string>? names;
        try { names = JsonSerializer.Deserialize<List<string>>(json); }
        catch (JsonException) { return; }
        foreach (string n in names ?? new())
            if (!IsMe(n) && !IsBotName(n)) GetOrAddUser(n);
    }

    // OFFLINE_MSGS: tin người khác gửi lúc mình offline, server giữ hộ và gửi bù khi mình vào lại
    private void OnOfflineMessages(string json)
    {
        List<HistoryDto>? items;
        try { items = JsonSerializer.Deserialize<List<HistoryDto>>(json, HistoryJson); }
        catch (JsonException) { return; }
        if (items == null || items.Count == 0) return;

        int added = 0;
        foreach (var h in items)
        {
            if (IsMe(h.From) || _hidden.IsHidden(h.MsgId)) continue;
            var chat = GetOrAddUser(h.From);
            if (GetMessages(chat.Key).Any(m => m.MsgId == h.MsgId)) continue;
            AddToRoom(chat, ToChatMessage(chat, h));
            added++;
        }
        if (added > 0) ShowNotice($"Bạn có {added} tin nhắn mới nhận được trong lúc offline.");
    }

    // DELIVERED: tin mình gửi lúc người kia offline giờ đã tới nơi -> bỏ dòng "chờ người nhận online"
    private void OnDelivered(string json)
    {
        List<string>? ids;
        try { ids = JsonSerializer.Deserialize<List<string>>(json); }
        catch (JsonException) { return; }
        foreach (string id in ids ?? new())
            foreach (var (_, msg) in FindMessages(id))
                if (msg.Status == PendingText) msg.Status = "";
    }

    private void OnUserResult(string query, string json)
    {
        if (!query.Equals(SearchText.Trim(), StringComparison.OrdinalIgnoreCase)) return;   // kết quả cũ

        List<UserDto>? items;
        try { items = JsonSerializer.Deserialize<List<UserDto>>(json, WebJson); }
        catch (JsonException) { return; }

        UserResults.Clear();
        foreach (var u in items ?? new())
            UserResults.Add(new UserResultItem { Username = u.Username, DisplayName = u.DisplayName, IsOnline = u.Online });
        HasUserResults = UserResults.Count > 0;
    }

    // Bấm một người tìm được -> mở chat riêng với người đó (offline vẫn nhắn được, server giữ hộ)
    [RelayCommand]
    private void OpenUserResult(UserResultItem? u)
    {
        if (u == null) return;
        var chat = GetOrAddUser(u.Username);
        if (u.IsOnline) chat.IsOnline = true;
        SearchText = "";
        ShowPeople = true;
        SelectedRoom = chat;
    }

    // PINNED: có tin mới được ghim / bỏ ghim trong một cuộc trò chuyện
    private void OnPinned(Packet p)
    {
        RoomItem target;
        string roomName = p.Data.GetValueOrDefault("room", "");
        if (roomName.Length > 0) target = GetOrAddRoom(roomName);
        else
        {
            string a = p.Data.GetValueOrDefault("userA", ""), b = p.Data.GetValueOrDefault("userB", "");
            string peer = IsMe(a) ? b : a;
            if (peer.Length == 0) return;
            target = GetOrAddUser(peer);
        }

        string msgId = p.Data.GetValueOrDefault("msgId", "");
        SetPin(target, msgId.Length == 0 ? null
            : new PinDto(msgId, p.Data.GetValueOrDefault("from", ""), p.Data.GetValueOrDefault("content", ""),
                         p.Data.GetValueOrDefault("by", "")));
    }

    private static PinDto? ParsePin(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PinDto>(json, WebJson); }
        catch (JsonException) { return null; }
    }

    private static void SetPin(RoomItem room, PinDto? pin)
    {
        room.PinnedText = pin == null ? "" : $"{pin.From}: {pin.Content}";
        room.PinnedMsgId = pin?.MsgId ?? "";
    }

    [RelayCommand]
    private async Task UnpinAsync()
    {
        if (SelectedRoom is not { HasPin: true } room) return;
        await SafeSendAsync(PacketTypes.PinMsg, new() { ["msgId"] = room.PinnedMsgId, ["pin"] = "false" });
    }

    // Bấm thanh ghim -> cuộn tới tin đó (nếu tin nằm trong 50 tin đã tải)
    [RelayCommand]
    private void GoToPinned()
    {
        if (SelectedRoom is not { HasPin: true } room) return;
        var msg = GetMessages(room.Key).FirstOrDefault(m => m.MsgId == room.PinnedMsgId);
        if (msg != null) ScrollToMessageRequested?.Invoke(msg);
        else ShowNotice("Tin đã ghim nằm trong lịch sử cũ, chưa tải lên khung chat.");
    }

    // Đổi ảnh nhóm: giống đổi ảnh đại diện, nhưng gửi SET_ROOM_AVATAR kèm tên phòng
    [RelayCommand]
    private async Task ChangeRoomAvatarAsync()
    {
        if (SelectedRoom is not { IsPrivate: false, IsJoined: true } room) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Chọn ảnh nhóm cho phòng {room.Name}",
            Filter = "Ảnh|*.png;*.jpg;*.jpeg;*.bmp;*.gif"
        };
        if (dlg.ShowDialog() != true) return;

        byte[] bytes;
        try { bytes = AvatarStore.MakeAvatarJpeg(dlg.FileName); }
        catch
        {
            ShowNotice("Không đọc được ảnh này, hãy chọn ảnh khác.");
            return;
        }
        if (bytes.Length > ProtocolLimits.MaxAvatarBytes)
        {
            ShowNotice("Ảnh nhóm quá lớn, hãy chọn ảnh khác.");
            return;
        }

        AvatarStore.Set(room.AvatarKey, bytes);   // hiện ngay trên máy mình
        await SafeSendAsync(PacketTypes.SetRoomAvatar, new()
        {
            ["room"] = room.Name,
            ["image"] = Convert.ToBase64String(bytes)
        });
    }

    // Xin server gửi lại file / ảnh cũ (FILE_GET). Server trả về bằng chuỗi FILE_START/CHUNK/END như file mới.
    private void RequestFile(ChatMessage msg)
    {
        if (!msg.CanDownload || !_requestedFiles.Add(msg.MsgId)) return;
        msg.Status = msg.Kind == FileKinds.Image ? "Đang tải ảnh..." : "Đang tải về...";
        _ = SafeSendAsync(PacketTypes.FileGet, new() { ["msgId"] = msg.MsgId });
    }

    private void OnDownloadStart(Packet p)
    {
        string fileId = p.Data.GetValueOrDefault("fileId", "");
        string msgId = p.Data.GetValueOrDefault("msgId", "");
        var msg = FindMessages(msgId).Select(x => x.Msg).FirstOrDefault();
        _requestedFiles.Remove(msgId);   // lỗi giữa chừng thì bấm lại được
        if (msg == null || fileId.Length == 0) return;   // bong bóng đã bị xóa: bỏ qua (các chunk sau tự bị bỏ)

        msg.FileId = fileId;
        msg.Progress = 0;
        msg.IsTransferring = true;
        msg.Status = "Đang tải từ server...";
        _fileMessages[fileId] = msg;
        _downloadIds.Add(fileId);
        _receiver.HandleStart(p);   // nhận + kiểm tra SHA-256 y như file mới
    }

    // ================== BẢN 1.4 (đợt 3): NGÔN NGỮ, HỖ TRỢ, TÌM TIN TRONG CUỘC TRÒ CHUYỆN ==================

    // ----- Ngôn ngữ: Tiếng Việt / English (lưu vào settings.json, lần sau mở app vẫn giữ) -----
    public bool IsVietnamese => LanguageService.Current == "vi";
    public bool IsEnglish => LanguageService.Current == "en";

    [RelayCommand]
    private void SetLanguage(string? code)
    {
        LanguageService.Apply(code);
        var s = SettingsService.Load();
        s.Language = LanguageService.Current;
        try { SettingsService.Save(s); } catch { /* không lưu được thì thôi */ }

        OnPropertyChanged(nameof(IsVietnamese));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(SupportTitle));
        OnPropertyChanged(nameof(SupportBody));
        foreach (var r in Rooms) r.RefreshTime();   // vẽ lại "Đang hoạt động", "5 phút"... bằng ngôn ngữ mới
        UpdateChatSearchStatus();
    }

    // ----- Hỗ trợ: Thông tin phiên bản / Liên hệ / Phím tắt (giống menu Hỗ trợ của Zalo) -----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSupportOpen), nameof(SupportTitle), nameof(SupportBody))]
    private string supportPage = "";   // "" = đóng, "about", "contact", "shortcuts"

    public bool IsSupportOpen => SupportPage.Length > 0;

    public string SupportTitle => SupportPage switch
    {
        "about" => LanguageService.T("About", "Thông tin phiên bản"),
        "contact" => LanguageService.T("Contact", "Liên hệ"),
        "shortcuts" => LanguageService.T("Shortcuts", "Phím tắt"),
        _ => ""
    };

    public string SupportBody => SupportPage switch
    {
        "about" => LanguageService.T("AboutBody"),
        "contact" => LanguageService.T("ContactBody"),
        "shortcuts" => LanguageService.T("ShortcutsBody"),
        _ => ""
    };

    [RelayCommand]
    private void OpenSupport(string? page)
    {
        IsSettingsOpen = false;
        SupportPage = page ?? "";
    }

    [RelayCommand]
    private void CloseSupport() => SupportPage = "";

    // Thoát hẳn ứng dụng (App.OnExit tự ngắt kết nối với server)
    [RelayCommand]
    private void ExitApp() => System.Windows.Application.Current.Shutdown();

    // ----- Tìm tin trong cuộc trò chuyện đang mở (Ctrl+F, giống Zalo) -----
    // Tìm trên các tin ĐÃ TẢI của cuộc trò chuyện (50 tin gần nhất + tin mới). Muốn tìm toàn bộ lịch sử
    // thì dùng ô tìm kiếm bên trái (gói SEARCH_MSG tìm trên server).
    [ObservableProperty] private bool isChatSearchOpen;
    [ObservableProperty] private string chatSearchText = "";
    [ObservableProperty] private string chatSearchStatus = "";   // "2/5" hoặc "Không có kết quả"

    private List<ChatMessage> _chatHits = new();
    private int _chatHitIndex = -1;

    public event Action? ChatSearchFocusRequested;   // cửa sổ đặt con trỏ vào ô tìm

    [RelayCommand]
    private void OpenChatSearch()
    {
        if (SelectedRoom == null) return;
        IsChatSearchOpen = true;
        ChatSearchFocusRequested?.Invoke();
        if (ChatSearchText.Length > 0) RunChatSearch();
    }

    [RelayCommand]
    private void CloseChatSearch()
    {
        IsChatSearchOpen = false;
        ClearChatHits();
        ChatSearchText = "";
        ChatSearchStatus = "";
    }

    partial void OnChatSearchTextChanged(string value) => RunChatSearch();

    private void RunChatSearch()
    {
        ClearChatHits();
        string q = ChatSearchText.Trim();
        if (q.Length > 0 && SelectedRoom != null)
        {
            _chatHits = CurrentMessages
                .Where(m => !m.IsSystem && !m.IsRecalled &&
                            (m.Content.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                             m.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (var m in _chatHits) m.IsSearchHit = true;
            _chatHitIndex = _chatHits.Count - 1;   // bắt đầu từ tin MỚI NHẤT, Enter để lùi về tin cũ hơn
        }
        ShowCurrentHit();
    }

    [RelayCommand]
    private void ChatSearchPrev()   // tin cũ hơn (đi lên)
    {
        if (_chatHits.Count == 0) return;
        _chatHitIndex = (_chatHitIndex - 1 + _chatHits.Count) % _chatHits.Count;
        ShowCurrentHit();
    }

    [RelayCommand]
    private void ChatSearchNext()   // tin mới hơn (đi xuống)
    {
        if (_chatHits.Count == 0) return;
        _chatHitIndex = (_chatHitIndex + 1) % _chatHits.Count;
        ShowCurrentHit();
    }

    private void ShowCurrentHit()
    {
        foreach (var m in _chatHits) m.IsCurrentHit = false;
        if (_chatHitIndex >= 0 && _chatHitIndex < _chatHits.Count)
        {
            var hit = _chatHits[_chatHitIndex];
            hit.IsCurrentHit = true;
            ScrollToMessageRequested?.Invoke(hit);
        }
        UpdateChatSearchStatus();
    }

    private void UpdateChatSearchStatus() =>
        ChatSearchStatus = _chatHits.Count > 0
            ? $"{_chatHitIndex + 1}/{_chatHits.Count}"
            : ChatSearchText.Trim().Length > 0 ? LanguageService.T("NoResult", "Không có kết quả") : "";

    private void ClearChatHits()
    {
        foreach (var m in _chatHits)
        {
            m.IsSearchHit = false;
            m.IsCurrentHit = false;
        }
        _chatHits = new();
        _chatHitIndex = -1;
    }

    // ================== HÀM PHỤ ==================
    private bool IsMe(string name) => name.Equals(UserName, StringComparison.OrdinalIgnoreCase);

    // ================== TRỢ LÝ ẢO TLUCHAT (TLUBot) ==================
    private static bool IsBotName(string name) =>
        name.Equals(BotInfo.Username, StringComparison.OrdinalIgnoreCase);

    // Lời chào chỉ hiện trên máy này (không gửi server), chỉ khi chưa có tin nào
    private void ShowBotGreeting(RoomItem chat)
    {
        var list = GetMessages(chat.Key);
        if (list.Count > 0) return;

        list.Add(new ChatMessage
        {
            Room = chat.Key,
            From = BotInfo.Username,
            Content = "Xin chào! Tôi là Trợ lý ảo TLUBot. Bạn hãy chọn một câu hỏi bên dưới hoặc tự gõ câu hỏi nhé.",
            Time = DateTime.Now.ToString("HH:mm"),
            Suggestions = BotInfo.Questions
        });
        MessagesChanged?.Invoke();
    }

    // Đọc khóa "suggestions" (chuỗi JSON mảng) trong PRIVATE_MSG của bot
    private static string[] ParseSuggestions(Packet p)
    {
        if (!p.Data.TryGetValue("suggestions", out var json) || string.IsNullOrWhiteSpace(json))
            return Array.Empty<string>();
        try { return JsonSerializer.Deserialize<string[]>(json) ?? Array.Empty<string>(); }
        catch (JsonException) { return Array.Empty<string>(); }
    }

    // Bấm một nút câu hỏi gợi ý = gửi câu đó cho bot như một tin riêng
    [RelayCommand]
    private async Task SendSuggestionAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        await SafeSendAsync("PRIVATE_MSG", new() { ["to"] = BotInfo.Username, ["content"] = text });
    }

    // Tìm hoặc tạo PHÒNG theo tên
    private RoomItem GetOrAddRoom(string name)
    {
        var room = Rooms.FirstOrDefault(r => !r.IsPrivate &&
            r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (room == null)
        {
            room = new RoomItem(name);
            Rooms.Add(room);
        }
        return room;
    }

    // Tìm hoặc tạo CUỘC TRÒ CHUYỆN RIÊNG với một người
    private RoomItem GetOrAddUser(string username)
    {
        var chat = Rooms.FirstOrDefault(r => r.IsPrivate &&
            r.Name.Equals(username, StringComparison.OrdinalIgnoreCase));
        if (chat == null)
        {
            chat = new RoomItem(username, isPrivate: true);
            if (_lastSeen.TryGetValue(username, out var seen)) chat.LastSeen = seen;   // bản 1.3
            Rooms.Add(chat);
        }
        return chat;
    }

    private ObservableCollection<ChatMessage> GetMessages(string key)
    {
        if (!_messages.TryGetValue(key, out var list))
        {
            list = new ObservableCollection<ChatMessage>();
            _messages[key] = list;
        }
        return list;
    }

    private async Task SafeSendAsync(string type, Dictionary<string, string>? data = null)
    {
        try
        {
            await App.Network.SendAsync(type, data);
        }
        catch (Exception ex)
        {
            ShowNotice("Không gửi được: " + ex.Message);
        }
    }

    private void ShowNotice(string text)
    {
        Notice = text;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }
}
