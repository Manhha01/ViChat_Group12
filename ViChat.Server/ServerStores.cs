using System.Collections.Concurrent;
using System.Text.Json;

namespace ViChat.Server;

// ======================================================================
// Hai "kho" nhỏ lưu dữ liệu phụ thành file JSON cạnh file chạy server.
// Không sửa cấu trúc CSDL (không cần migration), tắt server bật lại vẫn còn.
//   - MessageExtrasStore: cảm xúc, trả lời (reply), chuyển tiếp của từng tin  -> MessageExtras.json
//   - LastSeenStore:      lần cuối mỗi người online                           -> LastSeen.json
// ======================================================================

// Thông tin phụ của MỘT tin nhắn (khóa = Id tin trong bảng Messages)
public class MessageExtra
{
    // Cảm xúc: emoji -> danh sách username đã thả. Mỗi người chỉ thả 1 cảm xúc / tin.
    public Dictionary<string, List<string>> Reactions { get; set; } = new();

    // Tin này trả lời tin nào (Id), của ai, nội dung trích ngắn
    public long? ReplyTo { get; set; }
    public string? ReplyFrom { get; set; }
    public string? ReplyText { get; set; }

    // Tin được chuyển tiếp từ cuộc trò chuyện khác
    public bool Forwarded { get; set; }
}

public static class MessageExtrasStore
{
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "MessageExtras.json");
    private static readonly object Lock = new();
    private static readonly Dictionary<long, MessageExtra> Data = Load();

    // Lấy bản sao thông tin phụ của một tin (null nếu tin không có gì đặc biệt)
    public static MessageExtra? Get(long msgId)
    {
        lock (Lock)
        {
            if (!Data.TryGetValue(msgId, out var e)) return null;
            return new MessageExtra
            {
                Reactions = e.Reactions.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
                ReplyTo = e.ReplyTo,
                ReplyFrom = e.ReplyFrom,
                ReplyText = e.ReplyText,
                Forwarded = e.Forwarded
            };
        }
    }

    // Ghi thông tin trả lời / chuyển tiếp khi tin vừa được gửi
    public static void SetReplyAndForward(long msgId, long? replyTo, string? replyFrom, string? replyText, bool forwarded)
    {
        if (replyTo == null && !forwarded) return;
        lock (Lock)
        {
            var e = GetOrCreate(msgId);
            e.ReplyTo = replyTo;
            e.ReplyFrom = replyFrom;
            e.ReplyText = replyText;
            e.Forwarded = forwarded;
            Save();
        }
    }

    // Thả cảm xúc kiểu Messenger:
    //  - bấm lại đúng cảm xúc đang thả -> bỏ cảm xúc
    //  - bấm cảm xúc khác -> đổi sang cảm xúc mới
    // Trả về bảng cảm xúc mới của tin.
    public static Dictionary<string, List<string>> ToggleReaction(long msgId, string username, string emoji)
    {
        lock (Lock)
        {
            var e = GetOrCreate(msgId);
            bool hadSame = e.Reactions.TryGetValue(emoji, out var same) &&
                           same.Contains(username, StringComparer.OrdinalIgnoreCase);

            // Bỏ mọi cảm xúc cũ của người này
            foreach (var list in e.Reactions.Values)
                list.RemoveAll(u => u.Equals(username, StringComparison.OrdinalIgnoreCase));

            if (!hadSame && emoji.Length > 0)
            {
                if (!e.Reactions.TryGetValue(emoji, out var users))
                    e.Reactions[emoji] = users = new List<string>();
                users.Add(username);
            }

            // Xóa các emoji không còn ai thả
            foreach (string key in e.Reactions.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToList())
                e.Reactions.Remove(key);

            Save();
            return e.Reactions.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
        }
    }

    private static MessageExtra GetOrCreate(long msgId)
    {
        if (!Data.TryGetValue(msgId, out var e))
            Data[msgId] = e = new MessageExtra();
        return e;
    }

    private static Dictionary<long, MessageExtra> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<long, MessageExtra>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* file hỏng: bắt đầu lại từ đầu */ }
        return new();
    }

    private static void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(Data));
}

public static class LastSeenStore
{
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "LastSeen.json");
    private static readonly object Lock = new();
    private static readonly Dictionary<string, DateTime> Data = Load();

    // Gọi khi một người thoát: ghi lại thời điểm
    public static DateTime MarkOffline(string username)
    {
        var now = DateTime.Now;
        lock (Lock)
        {
            Data[username.ToLowerInvariant()] = now;
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Data));
        }
        return now;
    }

    // Toàn bộ: username -> thời điểm (dạng chuỗi "o" để client đọc lại chính xác)
    public static Dictionary<string, string> GetAll()
    {
        lock (Lock)
            return Data.ToDictionary(kv => kv.Key, kv => kv.Value.ToString("o"));
    }

    private static Dictionary<string, DateTime> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }
}

// ======================================================================
// Bản 1.4: hai kho mới, cùng kiểu với hai kho trên (file JSON cạnh server, không cần migration)
//   - OfflineQueueStore: tin nhắn riêng gửi lúc người nhận OFFLINE, chờ người đó đăng nhập -> OfflineQueue.json
//   - PinStore:          tin được ghim của từng cuộc trò chuyện                           -> Pins.json
// ======================================================================

// "Hộp thư chờ" của server: username -> danh sách Id tin (bảng Messages) chưa giao được.
// Đây chính là cơ chế store-and-forward: server giữ hộ tin, người nhận vào lại thì gửi bù.
public static class OfflineQueueStore
{
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "OfflineQueue.json");
    private static readonly object Lock = new();
    private static readonly Dictionary<string, List<long>> Data = Load();

    // Thêm một tin vào hộp thư chờ của người nhận
    public static void Add(string username, long msgId)
    {
        lock (Lock)
        {
            string key = username.ToLowerInvariant();
            if (!Data.TryGetValue(key, out var list)) Data[key] = list = new List<long>();
            if (!list.Contains(msgId)) list.Add(msgId);
            Save();
        }
    }

    // Lấy hết tin đang chờ của một người và XÓA khỏi hộp thư (đã giao thì thôi giữ)
    public static List<long> TakeAll(string username)
    {
        lock (Lock)
        {
            if (!Data.Remove(username.ToLowerInvariant(), out var list)) return new List<long>();
            Save();
            return list;
        }
    }

    private static Dictionary<string, List<long>> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, List<long>>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }

    private static void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(Data));
}

// Một tin đang được ghim
public class PinInfo
{
    public string MsgId { get; set; } = "";
    public string From { get; set; } = "";      // người viết tin
    public string Content { get; set; } = "";   // nội dung trích ngắn
    public string By { get; set; } = "";        // người bấm ghim
}

// Mỗi cuộc trò chuyện ghim được 1 tin (ghim tin mới thì thay tin cũ, giống thanh ghim của Zalo)
// Khóa: "#tên phòng" hoặc "@a|b" (2 username xếp theo thứ tự chữ cái) cho chat riêng
public static class PinStore
{
    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "Pins.json");
    private static readonly object Lock = new();
    private static readonly Dictionary<string, PinInfo> Data = Load();

    public static string RoomKey(string room) => "#" + room.ToLowerInvariant();

    public static string PrivateKey(string a, string b)
    {
        var names = new[] { a.ToLowerInvariant(), b.ToLowerInvariant() };
        Array.Sort(names, StringComparer.Ordinal);
        return "@" + names[0] + "|" + names[1];
    }

    public static PinInfo? Get(string key)
    {
        lock (Lock) return Data.TryGetValue(key, out var p) ? p : null;
    }

    public static void Set(string key, PinInfo pin)
    {
        lock (Lock) { Data[key] = pin; Save(); }
    }

    // Bỏ ghim. Có msgId thì chỉ bỏ khi đúng tin đó đang được ghim. Trả về true nếu có bỏ.
    public static bool Remove(string key, string? msgId = null)
    {
        lock (Lock)
        {
            if (!Data.TryGetValue(key, out var p)) return false;
            if (msgId != null && p.MsgId != msgId) return false;
            Data.Remove(key);
            Save();
            return true;
        }
    }

    private static Dictionary<string, PinInfo> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, PinInfo>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }

    private static void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(Data));
}

// ======================================================================
// Bản 1.5: bạn bè (Friends.json), cài đặt hội thoại của từng người (ConvPrefs.json), báo xấu (Reports.json)
// ======================================================================

// Bạn bè + lời mời kết bạn. Tất cả tên đăng nhập lưu chữ thường.
public static class FriendStore
{
    private class Data
    {
        public Dictionary<string, HashSet<string>> Friends { get; set; } = new();    // a -> {bạn của a}
        public Dictionary<string, HashSet<string>> Requests { get; set; } = new();   // người nhận -> {người gửi lời mời}
    }

    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "Friends.json");
    private static readonly object Lock = new();
    private static readonly Data Store = Load();

    private static string K(string name) => name.Trim().ToLowerInvariant();

    public static bool AreFriends(string a, string b)
    {
        lock (Lock) return Store.Friends.TryGetValue(K(a), out var s) && s.Contains(K(b));
    }

    public static bool HasRequest(string from, string to)
    {
        lock (Lock) return Store.Requests.TryGetValue(K(to), out var s) && s.Contains(K(from));
    }

    public static void AddRequest(string from, string to)
    {
        lock (Lock) { Get(Store.Requests, K(to)).Add(K(from)); Save(); }
    }

    // Xóa lời mời from -> to; trả về true nếu có lời mời đó
    public static bool RemoveRequest(string from, string to)
    {
        lock (Lock)
        {
            bool removed = Store.Requests.TryGetValue(K(to), out var s) && s.Remove(K(from));
            if (removed) Save();
            return removed;
        }
    }

    public static void MakeFriends(string a, string b)
    {
        lock (Lock)
        {
            Get(Store.Friends, K(a)).Add(K(b));
            Get(Store.Friends, K(b)).Add(K(a));
            if (Store.Requests.TryGetValue(K(a), out var ra)) ra.Remove(K(b));
            if (Store.Requests.TryGetValue(K(b), out var rb)) rb.Remove(K(a));
            Save();
        }
    }

    public static bool Unfriend(string a, string b)
    {
        lock (Lock)
        {
            bool x = Store.Friends.TryGetValue(K(a), out var fa) && fa.Remove(K(b));
            bool y = Store.Friends.TryGetValue(K(b), out var fb) && fb.Remove(K(a));
            if (x || y) Save();
            return x || y;
        }
    }

    public static List<string> FriendsOf(string user)
    {
        lock (Lock) return Store.Friends.TryGetValue(K(user), out var s) ? s.ToList() : new();
    }

    public static List<string> IncomingOf(string user)   // lời mời người khác gửi cho mình
    {
        lock (Lock) return Store.Requests.TryGetValue(K(user), out var s) ? s.ToList() : new();
    }

    public static List<string> OutgoingOf(string user)   // lời mời mình đã gửi
    {
        lock (Lock) return Store.Requests.Where(kv => kv.Value.Contains(K(user))).Select(kv => kv.Key).ToList();
    }

    private static HashSet<string> Get(Dictionary<string, HashSet<string>> d, string key)
    {
        if (!d.TryGetValue(key, out var s)) d[key] = s = new HashSet<string>();
        return s;
    }

    private static Data Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }

    private static void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(Store));
}

// Cài đặt hội thoại của từng người (ghim, tắt thông báo, ẩn, xóa...). Server chỉ GIỮ HỘ chuỗi JSON do client gửi,
// nhờ vậy đăng nhập ở máy / trình duyệt khác vẫn thấy đúng các hội thoại đã ghim, đã ẩn...
public static class ConvPrefsStore
{
    public const int MaxBytes = 32 * 1024;

    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "ConvPrefs.json");
    private static readonly object Lock = new();
    private static readonly Dictionary<string, string> Data = Load();

    public static string Get(string user)
    {
        lock (Lock) return Data.TryGetValue(user.ToLowerInvariant(), out var s) ? s : "";
    }

    public static void Set(string user, string json)
    {
        lock (Lock) { Data[user.ToLowerInvariant()] = json; File.WriteAllText(FilePath, JsonSerializer.Serialize(Data)); }
    }

    private static Dictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }
}

// Báo xấu: ghi thêm vào Reports.json để quản trị viên (nhóm) xem lại
public static class ReportStore
{
    public record ReportItem(string Time, string From, string Kind, string Target, string Reason, string Note);

    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "Reports.json");
    private static readonly object Lock = new();

    public static void Add(ReportItem item)
    {
        lock (Lock)
        {
            List<ReportItem> list = new();
            try
            {
                if (File.Exists(FilePath))
                    list = JsonSerializer.Deserialize<List<ReportItem>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch { }
            list.Add(item);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}

// ======================================================================
// Bản 1.6: nhắc hẹn (Reminders.json)
// ======================================================================
public static class ReminderStore
{
    public class Reminder
    {
        public string Id { get; set; } = "";
        public string By { get; set; } = "";        // người tạo
        public string Room { get; set; } = "";      // nhắc trong phòng ("" nếu là chat riêng)
        public string To { get; set; } = "";        // người kia của chat riêng
        public string Content { get; set; } = "";
        public DateTime At { get; set; }            // giờ nhắc (UTC)
        public string Repeat { get; set; } = "none"; // none / daily / weekly / monthly
        public string Scope { get; set; } = "all";   // all = mọi người, me = chỉ mình tôi
    }

    private static readonly string FilePath = Path.Combine(AppContext.BaseDirectory, "Reminders.json");
    private static readonly object Lock = new();
    private static readonly List<Reminder> Items = Load();

    public static void Add(Reminder r)
    {
        lock (Lock) { Items.Add(r); Save(); }
    }

    // Lấy các nhắc hẹn đã đến giờ. Cái lặp lại -> dời sang lần sau (bản sao gửi đi giữ giờ cũ); không lặp -> xóa.
    public static List<Reminder> TakeDue(DateTime nowUtc)
    {
        lock (Lock)
        {
            var due = Items.Where(r => r.At <= nowUtc).ToList();
            if (due.Count == 0) return due;

            var fired = new List<Reminder>();
            foreach (var r in due)
            {
                fired.Add(new Reminder
                {
                    Id = r.Id, By = r.By, Room = r.Room, To = r.To, Content = r.Content,
                    At = r.At, Repeat = r.Repeat, Scope = r.Scope
                });
                if (r.Repeat == "none") { Items.Remove(r); continue; }
                while (r.At <= nowUtc)
                    r.At = r.Repeat switch
                    {
                        "daily" => r.At.AddDays(1),
                        "weekly" => r.At.AddDays(7),
                        _ => r.At.AddMonths(1)
                    };
            }
            Save();
            return fired;
        }
    }

    private static List<Reminder> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<Reminder>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new();
    }

    private static void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(Items));
}
