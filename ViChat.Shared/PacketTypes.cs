namespace ViChat.Shared;

/// <summary>
/// Hằng số tên loại gói tin (Packet.Type). Luôn dùng các hằng số này
/// thay vì viết chuỗi "SEND_MSG" bằng tay để tránh gõ sai.
/// Mô tả chi tiết từng gói: xem docs/protocol.md.
/// </summary>
public static class PacketTypes
{
    // ---- Xác thực ----
    public const string Register = "REGISTER";
    public const string Login = "LOGIN";
    public const string LoginResult = "LOGIN_RESULT";
    public const string Logout = "LOGOUT";

    // ---- Người dùng online ----
    public const string OnlineList = "ONLINE_LIST";
    public const string UserStatus = "USER_STATUS";

    // ---- Phòng chat ----
    public const string CreateRoom = "CREATE_ROOM";
    public const string JoinRoom = "JOIN_ROOM";
    public const string LeaveRoom = "LEAVE_ROOM";
    public const string RoomList = "ROOM_LIST";
    public const string RoomMembers = "ROOM_MEMBERS";
    public const string KickMember = "KICK_MEMBER";

    // ---- Tin nhắn ----
    public const string SendMsg = "SEND_MSG";
    public const string NewMsg = "NEW_MSG";
    public const string PrivateMsg = "PRIVATE_MSG";
    public const string Typing = "TYPING";
    public const string Seen = "SEEN";
    public const string GetHistory = "GET_HISTORY";
    public const string History = "HISTORY";

    // ---- Truyền file / ảnh ----
    public const string FileStart = "FILE_START";
    public const string FileChunk = "FILE_CHUNK";
    public const string FileEnd = "FILE_END";
    public const string FileResult = "FILE_RESULT";

    // ---- Ảnh đại diện ----
    public const string SetAvatar = "SET_AVATAR";     // client -> server: { image = base64 PNG/JPEG }
    public const string GetAvatars = "GET_AVATARS";   // client -> server: xin ảnh đại diện của mọi người
    public const string Avatar = "AVATAR";            // server -> client: { username, image = base64 }

    // ---- Tính năng tin nhắn nâng cao (bản 1.3) ----
    public const string RecallMsg = "RECALL_MSG";           // C->S { msgId }: thu hồi tin của mình
    public const string MsgRecalled = "MSG_RECALLED";       // S->C { msgId }: tin đã bị thu hồi
    public const string React = "REACT";                    // C->S { msgId, emoji }: thả / bỏ cảm xúc
    public const string Reactions = "REACTIONS";            // S->C { msgId, reactions = JSON {emoji: [user]} }
    public const string SearchMsg = "SEARCH_MSG";           // C->S { query }: tìm theo nội dung tin
    public const string SearchResult = "SEARCH_RESULT";     // S->C { query, results = JSON }
    public const string GetRoomMembers = "GET_ROOM_MEMBERS";// C->S { room }
    public const string Kicked = "KICKED";                  // S->C { room, by }: mình bị mời khỏi phòng
    public const string LastSeenList = "LAST_SEEN_LIST";    // S->C { users = JSON {username: thời điểm} }

    // ---- Bản 1.4 ----
    public const string GetOffline = "GET_OFFLINE";         // C->S: vào app xong thì xin tin nhận được lúc offline
    public const string OfflineMsgs = "OFFLINE_MSGS";       // S->C { messages = JSON [{msgId, from, content, time, kind,...}] }
    public const string PeerList = "PEER_LIST";             // S->C { users = JSON [username] }: những người đã từng nhắn riêng
    public const string SearchUser = "SEARCH_USER";         // C->S { query }: tìm người dùng bằng @tên (kiểu Telegram)
    public const string UserResult = "USER_RESULT";         // S->C { query, users = JSON [{username, displayName, online}] }
    public const string PinMsg = "PIN_MSG";                 // C->S { msgId, pin = "true"/"false" }: ghim / bỏ ghim
    public const string Pinned = "PINNED";                  // S->C { room | userA,userB, msgId, from, content, by } (msgId rỗng = bỏ ghim)
    public const string SetRoomAvatar = "SET_ROOM_AVATAR";  // C->S { room, image = base64 }: đổi ảnh nhóm
    public const string RoomAvatar = "ROOM_AVATAR";         // S->C { room, image = base64 }
    public const string FileGet = "FILE_GET";               // C->S { msgId }: tải lại file / ảnh cũ đang lưu trên server
    public const string FileSaved = "FILE_SAVED";           // S->C { fileId, msgId }: file đã lưu vào CSDL, có msgId
    public const string Delivered = "DELIVERED";            // S->C { msgIds = JSON [..] }: tin offline của mình đã tới người nhận

    // ---- Bản 1.5: bạn bè, cài đặt hội thoại, báo xấu ----
    public const string GetFriends = "GET_FRIENDS";         // C->S: xin danh sách bạn bè + lời mời
    public const string FriendRequest = "FRIEND_REQUEST";   // C->S { to }: gửi lời mời kết bạn
    public const string FriendRespond = "FRIEND_RESPOND";   // C->S { from, accept = "true"/"false" }: đồng ý / từ chối
    public const string FriendCancel = "FRIEND_CANCEL";     // C->S { to }: thu hồi lời mời đã gửi
    public const string FriendRemove = "FRIEND_REMOVE";     // C->S { user }: hủy kết bạn
    public const string FriendState = "FRIEND_STATE";       // S->C { friends, incoming, outgoing = JSON [{username, displayName, online}], event?, who? }
    public const string GetPrefs = "GET_PREFS";             // C->S: xin cài đặt hội thoại đã lưu (ghim / tắt thông báo / ẩn / xóa)
    public const string SavePrefs = "SAVE_PREFS";           // C->S { data = JSON }: lưu cài đặt hội thoại lên server
    public const string Prefs = "PREFS";                    // S->C { data = JSON }
    public const string Report = "REPORT";                  // C->S { target, kind = "user"/"room", reason, note }: báo xấu
    public const string ReportOk = "REPORT_OK";             // S->C { target }

    // ---- Bản 1.6: nhắc hẹn (giống "Tạo nhắc hẹn" của Zalo) ----
    public const string ReminderCreate = "REMINDER_CREATE";   // C->S { room | to, content, at (ISO), repeat = none/daily/weekly/monthly, scope = all/me }
    public const string ReminderCreated = "REMINDER_CREATED"; // S->C { id, room | userA,userB, content, at, repeat, scope, by }
    public const string ReminderFire = "REMINDER_FIRE";       // S->C { id, room | userA,userB, content, at, repeat, scope, by }: đến giờ nhắc

    // ---- Hệ thống ----
    public const string Error = "ERROR";
    public const string Ping = "PING";
    public const string Pong = "PONG";

    /// <summary>Các gói client chưa đăng nhập vẫn được gửi.</summary>
    public static bool AllowedBeforeLogin(string type) =>
        type == Register || type == Login || type == Ping;
}

/// <summary>Mã lỗi đặt trong Data["code"] của gói ERROR.</summary>
public static class ErrorCodes
{
    public const string NotLoggedIn = "NOT_LOGGED_IN";
    public const string BadCredentials = "BAD_CREDENTIALS";
    public const string UserExists = "USER_EXISTS";
    public const string AlreadyLoggedIn = "ALREADY_LOGGED_IN";
    public const string RoomNotFound = "ROOM_NOT_FOUND";
    public const string RoomExists = "ROOM_EXISTS";
    public const string NotInRoom = "NOT_IN_ROOM";
    public const string NotAdmin = "NOT_ADMIN";
    public const string UserNotFound = "USER_NOT_FOUND";
    public const string BadRequest = "BAD_REQUEST";
    public const string UnknownType = "UNKNOWN_TYPE";
    public const string FileTooLarge = "FILE_TOO_LARGE";
    public const string FileCorrupt = "FILE_CORRUPT";
    public const string FileUnknown = "FILE_UNKNOWN";
    public const string ServerError = "SERVER_ERROR";
}

/// <summary>Các giới hạn dùng chung của giao thức.</summary>
public static class ProtocolLimits
{
    /// <summary>Kích thước tối đa của phần JSON một gói (byte). PacketIO nên chặn vượt mức này.</summary>
    public const int MaxPacketBytes = 1 * 1024 * 1024; // 1 MB

    /// <summary>Kích thước một chunk file (byte, trước khi Base64).</summary>
    public const int FileChunkBytes = 64 * 1024; // 64 KB

    /// <summary>Kích thước file tối đa cho phép gửi.</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024; // 50 MB

    /// <summary>Kích thước tối đa của một ảnh đại diện (byte, trước khi Base64).</summary>
    public const int MaxAvatarBytes = 200 * 1024; // 200 KB
}

/// <summary>Giá trị cho Data["kind"] và Data["targetType"] của FILE_START.</summary>
public static class FileKinds
{
    public const string Image = "image";
    public const string File = "file";
    public const string TargetRoom = "room";
    public const string TargetUser = "user";
    public const string TargetDownload = "download";   // bản 1.4: server gửi lại file cũ cho người xin (FILE_GET)
}

/// <summary>
/// Thông tin Trợ lý ảo TLUChat (người dùng ảo trên server) - code TLUBot của nhóm (nhánh feature-vibot).
/// </summary>
public static class BotInfo
{
    public const string Username = "TLUBot";
    public const string DisplayName = "Trợ lý ảo TLUBot";

    /// <summary>
    /// Bộ câu hỏi gợi ý: client hiện thành nút, server trả lời theo từng câu.
    /// Thứ tự ở đây KHÔNG được đổi nếu chưa sửa TluBot.cs (luật dùng chỉ số 0..9).
    /// </summary>
    public static readonly string[] Questions =
    {
        /* 0 */ "Cách đăng ký và đăng nhập TLUChat?",
        /* 1 */ "Tại sao tôi không đăng nhập được hoặc bị báo đang đăng nhập ở máy khác?",
        /* 2 */ "Cách tạo phòng, vào phòng và rời phòng?",
        /* 3 */ "Cách nhắn riêng và xem ai đang online?",
        /* 4 */ "\"Đang nhập...\" và \"Đã xem\" hoạt động thế nào?",
        /* 5 */ "Cách gửi file, ảnh và giới hạn dung lượng?",
        /* 6 */ "Làm sao biết file nhận được còn nguyên vẹn?",
        /* 7 */ "Làm sao xem lại tin nhắn cũ?",
        /* 8 */ "Emoji, ảnh đại diện, tìm kiếm và số tin chưa đọc dùng thế nào?",
        /* 9 */ "TLUChat bản 1.3 có những tính năng mới nào?"
    };
}
