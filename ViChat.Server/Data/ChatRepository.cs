using Microsoft.EntityFrameworkCore;
using ViChat.Shared;

namespace ViChat.Server.Data;

// Mọi việc đọc/ghi phòng chat và tin nhắn vào CSDL nằm ở đây.
// Mỗi hàm tự tạo một ViChatDbContext mới rồi bỏ đi (an toàn khi nhiều client cùng gọi).
public static class ChatRepository
{
    // Một tin trong lịch sử, gửi về client dạng JSON.
    // Kind: "text" | "file" | "image". FileName/FileSize chỉ có ý nghĩa với file và ảnh.
    public record HistoryItem(string MsgId, string From, string Content, string Time,
                              string Kind, string FileName, long FileSize)
    {
        // Thông tin phụ (bản 1.3) lấy từ MessageExtrasStore: trả lời, chuyển tiếp, cảm xúc
        public string? ReplyTo { get; init; }
        public string? ReplyFrom { get; init; }
        public string? ReplyText { get; init; }
        public bool Forwarded { get; init; }
        public Dictionary<string, List<string>>? Reactions { get; init; }
        public string? At { get; init; }   // bản 1.6: thời điểm gửi đầy đủ (ISO) -> client hiện "Hôm qua", "3 ngày"...
    }

    // Thông tin cơ bản của một tin: dùng để kiểm tra quyền thu hồi / thả cảm xúc / trả lời
    public record MessageInfo(long Id, int SenderId, string SenderName, string? RoomName,
                              int? ReceiverId, string? ReceiverName, string Content, string Kind);

    // Một kết quả tìm kiếm: tin nằm ở phòng nào (Room) hoặc chat riêng với ai (Peer)
    public record SearchItem(string MsgId, string From, string Content, string Time, string Room, string Peer);

    // ===================== PHÒNG =====================

    // Tên tất cả phòng đã lưu. Gọi lúc server khởi động để nạp lại vào RoomManager.
    public static List<string> GetAllRoomNames()
    {
        using var db = new ViChatDbContext();
        return db.Rooms.Select(r => r.Name).ToList();
    }

    // Lưu phòng mới, người tạo là thành viên và là quản trị phòng
    public static async Task SaveRoomAsync(string roomName, int creatorId)
    {
        await using var db = new ViChatDbContext();
        if (await db.Rooms.AnyAsync(r => r.Name == roomName)) return;

        var room = new RoomEntity { Name = roomName, CreatedById = creatorId };
        room.Members.Add(new RoomMemberEntity { UserId = creatorId, IsAdmin = true });

        db.Rooms.Add(room);
        await db.SaveChangesAsync();
    }

    // Ghi nhận một người là thành viên của phòng (nếu chưa có)
    public static async Task AddMemberAsync(string roomName, int userId)
    {
        await using var db = new ViChatDbContext();
        int? roomId = await FindRoomIdAsync(db, roomName);
        if (roomId == null) return;

        bool exists = await db.RoomMembers.AnyAsync(m => m.RoomId == roomId && m.UserId == userId);
        if (exists) return;

        db.RoomMembers.Add(new RoomMemberEntity { RoomId = roomId.Value, UserId = userId });
        await db.SaveChangesAsync();
    }

    // Xóa một người khỏi danh sách thành viên của phòng
    public static async Task RemoveMemberAsync(string roomName, int userId)
    {
        await using var db = new ViChatDbContext();
        int? roomId = await FindRoomIdAsync(db, roomName);
        if (roomId == null) return;

        var member = await db.RoomMembers.FirstOrDefaultAsync(m => m.RoomId == roomId && m.UserId == userId);
        if (member == null) return;

        db.RoomMembers.Remove(member);
        await db.SaveChangesAsync();
    }

    // ===================== LƯU TIN NHẮN =====================

    // Tin chữ trong phòng. Trả về Id của tin trong CSDL (0 nếu phòng không tồn tại).
    public static async Task<long> SaveRoomMessageAsync(string roomName, int senderId, string content)
    {
        await using var db = new ViChatDbContext();
        int? roomId = await FindRoomIdAsync(db, roomName);
        if (roomId == null) return 0;

        var message = new MessageEntity { RoomId = roomId, SenderId = senderId, Content = content };
        db.Messages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;   // EF Core tự điền Id sau khi lưu
    }

    // Tin chữ riêng 1-1. Trả về Id của tin trong CSDL.
    public static async Task<long> SavePrivateMessageAsync(int senderId, int receiverId, string content)
    {
        await using var db = new ViChatDbContext();
        var message = new MessageEntity { ReceiverId = receiverId, SenderId = senderId, Content = content };
        db.Messages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    // File hoặc ảnh đã gửi xong và kiểm tra SHA-256 thành công (thông tin lấy từ FileRelay).
    // Chỉ lưu THÔNG TIN file; nội dung file nằm trong thư mục Uploads của server.
    // Bản 1.4: trả về Id của tin (0 = không lưu được) để báo FILE_SAVED và xếp vào hộp thư chờ nếu người nhận offline
    public static async Task<long> SaveFileMessageAsync(int senderId, IReadOnlyDictionary<string, string> info)
    {
        string targetType = info.GetValueOrDefault("targetType", "");
        string target = info.GetValueOrDefault("target", "");
        string name = info.GetValueOrDefault("name", "file");
        string kind = info.GetValueOrDefault("kind", "") == FileKinds.Image ? FileKinds.Image : FileKinds.File;
        long.TryParse(info.GetValueOrDefault("size", "0"), out long size);
        string sha = info.GetValueOrDefault("sha256", "");

        await using var db = new ViChatDbContext();

        var message = new MessageEntity
        {
            SenderId = senderId,
            MessageType = kind,
            Content = kind == FileKinds.Image ? "🖼 Ảnh" : $"📎 {name}",
            FileName = name,
            FileSize = size,
            FileSha256 = sha.Length > 0 ? sha : null,
            StoredPath = info.GetValueOrDefault("path", "")
        };

        if (targetType == FileKinds.TargetRoom)
        {
            message.RoomId = await FindRoomIdAsync(db, target);
            if (message.RoomId == null) return 0;
        }
        else
        {
            message.ReceiverId = await FindUserIdAsync(db, target);
            if (message.ReceiverId == null) return 0;
        }

        db.Messages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    // ===================== LỊCH SỬ =====================

    // "count" tin gần nhất của một phòng, từ cũ đến mới
    public static async Task<List<HistoryItem>> GetRoomHistoryAsync(string roomName, int count = 50)
    {
        await using var db = new ViChatDbContext();
        int? roomId = await FindRoomIdAsync(db, roomName);
        if (roomId == null) return new List<HistoryItem>();

        var query = db.Messages.Where(m => m.RoomId == roomId);
        return await ToHistoryAsync(query, count);
    }

    // "count" tin gần nhất giữa mình và một người khác, từ cũ đến mới
    public static async Task<List<HistoryItem>> GetPrivateHistoryAsync(int myId, string otherUsername, int count = 50)
    {
        await using var db = new ViChatDbContext();
        int? otherId = await FindUserIdAsync(db, otherUsername);
        if (otherId == null) return new List<HistoryItem>();

        // Tin mình gửi cho người đó HOẶC người đó gửi cho mình
        var query = db.Messages.Where(m =>
            (m.SenderId == myId && m.ReceiverId == otherId) ||
            (m.SenderId == otherId && m.ReceiverId == myId));
        return await ToHistoryAsync(query, count);
    }

    // ===================== TÍNH NĂNG BẢN 1.3 =====================

    // Đọc thông tin một tin theo Id (null nếu không có)
    public static async Task<MessageInfo?> GetMessageInfoAsync(long id)
    {
        await using var db = new ViChatDbContext();
        return await db.Messages
            .Where(m => m.Id == id)
            .Select(m => new MessageInfo(
                m.Id, m.SenderId, m.Sender.Username,
                m.Room != null ? m.Room.Name : null,
                m.ReceiverId, m.Receiver != null ? m.Receiver.Username : null,
                m.Content, m.MessageType))
            .FirstOrDefaultAsync();
    }

    // Thu hồi: giữ dòng trong CSDL nhưng thay nội dung, đánh dấu loại "recalled"
    public static async Task RecallAsync(long id)
    {
        await using var db = new ViChatDbContext();
        var msg = await db.Messages.FirstOrDefaultAsync(m => m.Id == id);
        if (msg == null) return;
        msg.Content = "Tin nhắn đã được thu hồi";
        msg.MessageType = "recalled";
        await db.SaveChangesAsync();
    }

    // Danh sách thành viên của phòng (theo bảng RoomMembers): tên + có phải quản trị không
    public static async Task<List<(string Username, bool IsAdmin)>> GetRoomMembersAsync(string roomName)
    {
        await using var db = new ViChatDbContext();
        var rows = await db.RoomMembers
            .Where(m => m.Room.Name == roomName)
            .OrderByDescending(m => m.IsAdmin).ThenBy(m => m.User.Username)
            .Select(m => new { m.User.Username, m.IsAdmin })
            .ToListAsync();
        return rows.Select(r => (r.Username, r.IsAdmin)).ToList();
    }

    // Người dùng có phải quản trị của phòng không
    public static async Task<bool> IsRoomAdminAsync(string roomName, int userId)
    {
        await using var db = new ViChatDbContext();
        return await db.RoomMembers.AnyAsync(m => m.Room.Name == roomName && m.UserId == userId && m.IsAdmin);
    }

    // Id người dùng theo tên (null nếu không có)
    public static async Task<int?> GetUserIdAsync(string username)
    {
        await using var db = new ViChatDbContext();
        return await FindUserIdAsync(db, username);
    }

    // Tìm tin có chứa "query" trong các phòng mình là thành viên và các chat riêng của mình
    public static async Task<List<SearchItem>> SearchAsync(int userId, string query, int count = 30)
    {
        await using var db = new ViChatDbContext();
        var rows = await db.Messages
            .Where(m => m.MessageType != "recalled" && m.Content.Contains(query))
            .Where(m =>
                (m.RoomId != null && db.RoomMembers.Any(rm => rm.RoomId == m.RoomId && rm.UserId == userId)) ||
                (m.ReceiverId != null && (m.SenderId == userId || m.ReceiverId == userId)))
            .OrderByDescending(m => m.Id)
            .Take(count)
            .Select(m => new
            {
                m.Id,
                Sender = m.Sender.Username,
                m.SenderId,
                m.Content,
                m.SentAt,
                Room = m.Room != null ? m.Room.Name : "",
                Receiver = m.Receiver != null ? m.Receiver.Username : ""
            })
            .ToListAsync();

        // Chat riêng: "Peer" là người kia (không phải mình)
        return rows.Select(m => new SearchItem(
            m.Id.ToString(), m.Sender, m.Content, FormatTime(m.SentAt), m.Room,
            m.Room.Length > 0 ? "" : (m.SenderId == userId ? m.Receiver : m.Sender))).ToList();
    }

    // ===================== TÍNH NĂNG BẢN 1.4 =====================

    // Tài khoản có tồn tại không (gọi đồng bộ trong FindFileRecipients khi người nhận đang offline)
    public static bool UserExists(string username)
    {
        string name = username.Trim().ToLowerInvariant();
        using var db = new ViChatDbContext();
        return db.Users.Any(u => u.Username == name);
    }

    // Tên đăng nhập chuẩn (chữ thường, đúng như trong CSDL); null nếu không có tài khoản
    public static async Task<string?> GetUsernameAsync(string username)
    {
        string name = username.Trim().ToLowerInvariant();
        await using var db = new ViChatDbContext();
        return await db.Users.Where(u => u.Username == name).Select(u => u.Username).FirstOrDefaultAsync();
    }

    // Lấy các tin theo danh sách Id (dùng cho hộp thư chờ: tin nhận được lúc offline), cũ -> mới
    public static async Task<List<HistoryItem>> GetMessagesByIdsAsync(List<long> ids)
    {
        if (ids.Count == 0) return new List<HistoryItem>();
        await using var db = new ViChatDbContext();
        return await ToHistoryAsync(db.Messages.Where(m => ids.Contains(m.Id)), ids.Count);
    }

    // Những người mình đã từng nhắn riêng (để vào app là thấy lại các cuộc trò chuyện cũ, kể cả người đang offline)
    public static async Task<List<string>> GetPrivatePeersAsync(int myId)
    {
        await using var db = new ViChatDbContext();
        var sentTo = db.Messages.Where(m => m.SenderId == myId && m.ReceiverId != null).Select(m => m.Receiver!.Username);
        var gotFrom = db.Messages.Where(m => m.ReceiverId == myId).Select(m => m.Sender.Username);
        return await sentTo.Union(gotFrom).ToListAsync();
    }

    // Tìm người dùng theo tên đăng nhập hoặc tên hiển thị (gõ "@ten" ở ô tìm kiếm), tối đa "count" người
    public static async Task<List<(string Username, string DisplayName)>> SearchUsersAsync(string query, int myId, int count = 10)
    {
        string q = query.Trim().ToLowerInvariant();
        await using var db = new ViChatDbContext();
        var rows = await db.Users
            .Where(u => u.Id != myId && (u.Username.Contains(q) || u.DisplayName.Contains(q)))
            .OrderBy(u => u.Username.StartsWith(q) ? 0 : 1)   // ai có tên bắt đầu bằng từ khóa thì lên trước
            .ThenBy(u => u.Username)
            .Take(count)
            .Select(u => new { u.Username, u.DisplayName })
            .ToListAsync();
        return rows.Select(r => (r.Username, r.DisplayName)).ToList();
    }

    // Nơi lưu file của một tin file/ảnh (để gửi lại cho người xin bằng FILE_GET)
    public static async Task<(string? StoredPath, string? FileName)> GetStoredFileAsync(long id)
    {
        await using var db = new ViChatDbContext();
        var row = await db.Messages.Where(m => m.Id == id)
            .Select(m => new { m.StoredPath, m.FileName })
            .FirstOrDefaultAsync();
        return (row?.StoredPath, row?.FileName);
    }

    // Bản 1.5: tên hiển thị của nhiều người một lúc (danh sách bạn bè, lời mời kết bạn)
    public static async Task<Dictionary<string, string>> GetDisplayNamesAsync(IEnumerable<string> usernames)
    {
        var names = usernames.Select(n => n.ToLowerInvariant()).Distinct().ToList();
        if (names.Count == 0) return new();
        await using var db = new ViChatDbContext();
        var rows = await db.Users.Where(u => names.Contains(u.Username))
            .Select(u => new { u.Username, u.DisplayName }).ToListAsync();
        return rows.ToDictionary(r => r.Username, r => r.DisplayName, StringComparer.OrdinalIgnoreCase);
    }

    // ===================== HÀM PHỤ =====================

    // Lấy "count" tin mới nhất của một truy vấn, đổi sang HistoryItem, sắp xếp cũ -> mới
    private static async Task<List<HistoryItem>> ToHistoryAsync(IQueryable<MessageEntity> query, int count)
    {
        var rows = await query
            .OrderByDescending(m => m.Id)          // mới nhất trước...
            .Take(count)                           // ...lấy đủ "count" tin
            .Select(m => new
            {
                m.Id,
                Sender = m.Sender.Username,
                m.Content,
                m.SentAt,
                m.MessageType,
                m.FileName,
                m.FileSize
            })
            .ToListAsync();

        rows.Reverse();                            // đảo lại: cũ -> mới, đúng thứ tự hiển thị

        return rows.Select(m =>
        {
            var extra = ViChat.Server.MessageExtrasStore.Get(m.Id);   // trả lời, chuyển tiếp, cảm xúc
            return new HistoryItem(
                m.Id.ToString(), m.Sender, m.Content, FormatTime(m.SentAt),
                m.MessageType, m.FileName ?? "", m.FileSize ?? 0)
            {
                ReplyTo = extra?.ReplyTo?.ToString(),
                ReplyFrom = extra?.ReplyFrom,
                ReplyText = extra?.ReplyText,
                Forwarded = extra?.Forwarded ?? false,
                Reactions = extra != null && extra.Reactions.Count > 0 ? extra.Reactions : null,
                At = new DateTimeOffset(m.SentAt).ToString("o")
            };
        }).ToList();
    }

    private static async Task<int?> FindRoomIdAsync(ViChatDbContext db, string roomName) =>
        await db.Rooms.Where(r => r.Name == roomName).Select(r => (int?)r.Id).FirstOrDefaultAsync();

    private static async Task<int?> FindUserIdAsync(ViChatDbContext db, string username)
    {
        string name = username.Trim().ToLowerInvariant();
        return await db.Users.Where(u => u.Username == name).Select(u => (int?)u.Id).FirstOrDefaultAsync();
    }

    // Tin hôm nay chỉ hiện giờ, tin ngày khác hiện cả ngày tháng
    private static string FormatTime(DateTime time) =>
        time.Date == DateTime.Today ? time.ToString("HH:mm") : time.ToString("dd/MM HH:mm");
}