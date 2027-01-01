using System.Collections.Concurrent;
using System.Text;
using ViChat.Server.Data;
using ViChat.Shared;

namespace ViChat.Server
{
    public static class PrivateChat
    {
        // Danh sách người đang online: key = username (không phân biệt hoa/thường)
        public static readonly ConcurrentDictionary<string, ClientSession> OnlineUsers =
            new(StringComparer.OrdinalIgnoreCase);

        // Hàm tiện ích tạo packet nhanh
        public static Packet MakePacket(string type, params (string key, string value)[] fields)
        {
            var p = new Packet { Type = type, Data = new Dictionary<string, string>() };
            foreach (var (k, v) in fields) p.Data[k] = v;
            return p;
        }

        // Gửi packet an toàn (có try-catch đề phòng client ngắt kết nối đột ngột)
        public static async Task<bool> TrySendAsync(ClientSession s, Packet p)
        {
            try { await s.SendAsync(p); return true; }
            catch (Exception) { return false; }
        }

        // Gửi thông báo lỗi về client
        public static Task SendErrorAsync(ClientSession s, string code, string message) =>
            TrySendAsync(s, MakePacket("ERROR", ("code", code), ("message", message)));

        // Phát sóng (broadcast) cho tất cả user online trừ một người ngoại lệ
        public static async Task BroadcastAsync(Packet p, ClientSession? except = null)
        {
            var tasks = OnlineUsers.Values
                .Where(s => s != except)
                .Select(s => TrySendAsync(s, p))
                .ToList();
            await Task.WhenAll(tasks);
        }

        // --- 1. XỬ LÝ ONLINE / OFFLINE & ONLINE_LIST, USER_STATUS ---

        public static async Task<bool> TryGoOnlineAsync(ClientSession session)
        {
            var name = session.Username!;
            if (!OnlineUsers.TryAdd(name, session)) return false;

            await TrySendAsync(session, MakePacket("ONLINE_LIST",
                ("users", string.Join(",", OnlineUsers.Keys))));

            // Bản 1.3: gửi kèm thời điểm offline gần nhất của mọi người (để hiện "Hoạt động 5 phút trước")
            await TrySendAsync(session, MakePacket(PacketTypes.LastSeenList,
                ("users", System.Text.Json.JsonSerializer.Serialize(LastSeenStore.GetAll()))));

            await BroadcastAsync(MakePacket("USER_STATUS",
                ("username", name), ("status", "online")), except: session);
            return true;
        }

        public static async Task GoOfflineAsync(ClientSession session)
        {
            if (session.Username == null) return;

            if (OnlineUsers.TryRemove(new KeyValuePair<string, ClientSession>(session.Username, session)))
            {
                // Ghi lại lúc thoát để người khác thấy "Hoạt động X phút trước"
                DateTime lastSeen = LastSeenStore.MarkOffline(session.Username);
                await BroadcastAsync(MakePacket("USER_STATUS",
                    ("username", session.Username), ("status", "offline"),
                    ("lastSeen", lastSeen.ToString("o"))), except: session);
            }
        }

        public static Task HandleOnlineListAsync(ClientSession session) =>
            TrySendAsync(session, MakePacket("ONLINE_LIST",
                ("users", string.Join(",", OnlineUsers.Keys))));


        // --- 2. XỬ LÝ NHẮN TIN RIÊNG 1-1 (PRIVATE_MSG) ---

        public static async Task HandlePrivateMsgAsync(ClientSession from, Packet p)
        {
            if (!p.Data.TryGetValue("to", out var to) ||
                !p.Data.TryGetValue("content", out var content) ||
                string.IsNullOrWhiteSpace(content))
            {
                await SendErrorAsync(from, "BAD_REQUEST", "Thiếu 'to' hoặc 'content'.");
                return;
            }

            if (content.Length > 4000)
            {
                await SendErrorAsync(from, "MSG_TOO_LONG", "Tin nhắn quá dài (tối đa 4000 ký tự).");
                return;
            }

            // Bản 1.6: nhắn cho chính mình = "Cloud của tôi" (ghi chú riêng, lưu trên server như tin thường)
            if (string.Equals(to, from.Username, StringComparison.OrdinalIgnoreCase))
            {
                await HandleCloudMsgAsync(from, content, p);
                return;
            }

            // TLUBot: tin gửi cho Trợ lý ảo -> bot tự trả lời, không cần "online", không lưu CSDL
            if (TluBot.IsBot(to))
            {
                await TluBot.HandleAsync(from, content);
                return;
            }

            if (!OnlineUsers.TryGetValue(to, out var target))
            {
                // Bản 1.4: người nhận OFFLINE -> server lưu tin và giữ hộ, khi họ đăng nhập thì gửi bù
                await HandleOfflineMsgAsync(from, to, content, p);
                return;
            }

            // Bản 1.3: tin này có trả lời tin nào không
            var reply = await MessageFeatures.ResolveReplyAsync(p);

            // Lưu vào CSDL trước, lấy Id của tin làm msgId
            long messageId = await ChatRepository.SavePrivateMessageAsync(
                from.UserId!.Value, target.UserId!.Value, content);

            var msg = MakePacket("PRIVATE_MSG",
                ("from", from.Username!),
                ("to", target.Username!),
                ("content", content),
                ("msgId", messageId.ToString()),
                ("time", DateTime.Now.ToString("HH:mm")));

            // Gắn replyTo / replyFrom / replyText / forwarded (nếu có) và lưu lại
            MessageFeatures.Apply(messageId, p, reply, msg);

            if (!await TrySendAsync(target, msg))
            {
                await SendErrorAsync(from, "USER_OFFLINE", $"{to} vừa ngắt kết nối.");
                return;
            }

            await TrySendAsync(from, msg);
        }


        // --- 2a. BẢN 1.6: CLOUD CỦA TÔI ---
        // Tin lưu vào CSDL với người gửi = người nhận = chính mình, chỉ gửi lại cho chính người đó.
        private static async Task HandleCloudMsgAsync(ClientSession from, string content, Packet p)
        {
            var reply = await MessageFeatures.ResolveReplyAsync(p);
            long messageId = await ChatRepository.SavePrivateMessageAsync(from.UserId!.Value, from.UserId!.Value, content);
            var msg = MakePacket("PRIVATE_MSG",
                ("from", from.Username!),
                ("to", from.Username!),
                ("content", content),
                ("msgId", messageId.ToString()),
                ("time", DateTime.Now.ToString("HH:mm")));
            MessageFeatures.Apply(messageId, p, reply, msg);
            await TrySendAsync(from, msg);
        }

        // --- 2b. BẢN 1.4: NHẮN CHO NGƯỜI ĐANG OFFLINE (store-and-forward) ---
        // Server làm "bưu điện": lưu tin vào CSDL + ghi Id vào hộp thư chờ (OfflineQueueStore).
        // Người gửi vẫn thấy tin của mình ngay (kèm "pending" = chưa giao). Người nhận đăng nhập lại
        // -> client gửi GET_OFFLINE -> server gửi OFFLINE_MSGS chứa mọi tin đang chờ (Program.HandleGetOffline).
        private static async Task HandleOfflineMsgAsync(ClientSession from, string to, string content, Packet p)
        {
            string? username = await ChatRepository.GetUsernameAsync(to);
            int? receiverId = username == null ? null : await ChatRepository.GetUserIdAsync(username);
            if (username == null || receiverId == null)
            {
                await SendErrorAsync(from, "USER_NOT_FOUND", $"Không có tài khoản {to}.");
                return;
            }

            var reply = await MessageFeatures.ResolveReplyAsync(p);
            long messageId = await ChatRepository.SavePrivateMessageAsync(from.UserId!.Value, receiverId.Value, content);

            var msg = MakePacket("PRIVATE_MSG",
                ("from", from.Username!),
                ("to", username),
                ("content", content),
                ("msgId", messageId.ToString()),
                ("time", DateTime.Now.ToString("HH:mm")),
                ("pending", "true"));   // người nhận chưa nhận được: client người gửi hiện "Đã gửi · chờ nhận"
            MessageFeatures.Apply(messageId, p, reply, msg);

            // Người nhận có thể vừa đăng nhập trong lúc lưu: online rồi thì gửi luôn, không thì xếp vào hộp thư chờ
            if (OnlineUsers.TryGetValue(username, out var target) && await TrySendAsync(target, msg))
                msg.Data.Remove("pending");
            else
            {
                OfflineQueueStore.Add(username, messageId);
                Console.WriteLine($"  {from.Username} nhắn cho {username} (offline): đã lưu vào hộp thư chờ.");
            }

            await TrySendAsync(from, msg);
        }


        // --- 3. TRẠNG THÁI ĐANG SOẠN TIN (TYPING) ---

        public static async Task HandleTypingAsync(ClientSession from, Packet p)
        {
            if (!p.Data.TryGetValue("to", out var to)) return;
            if (!OnlineUsers.TryGetValue(to, out var target)) return;

            p.Data.TryGetValue("isTyping", out var typing);
            await TrySendAsync(target, MakePacket("TYPING",
                ("from", from.Username!),
                ("isTyping", typing == "false" ? "false" : "true")));
        }


        // --- 4. TRẠNG THÁI ĐÃ XEM (SEEN) ---

        public static async Task HandleSeenAsync(ClientSession from, Packet p)
        {
            if (!p.Data.TryGetValue("to", out var to)) return;
            if (!OnlineUsers.TryGetValue(to, out var target)) return;

            p.Data.TryGetValue("msgId", out var msgId);
            await TrySendAsync(target, MakePacket("SEEN",
                ("from", from.Username!),
                ("msgId", msgId ?? "")));
        }


        // --- 5. XỬ LÝ TRUYỀN FILE / ẢNH / VIDEO (FILE_START, FILE_CHUNK, FILE_END) ---

        public static async Task HandleFilePacketAsync(ClientSession from, Packet p)
        {
            if (!p.Data.TryGetValue("to", out var to))
            {
                await SendErrorAsync(from, "BAD_REQUEST", "Thiếu thông tin người nhận ('to').");
                return;
            }

            if (!OnlineUsers.TryGetValue(to, out var target))
            {
                await SendErrorAsync(from, "USER_OFFLINE", $"{to} không online.");
                return;
            }

            if (string.Equals(to, from.Username, StringComparison.OrdinalIgnoreCase))
            {
                await SendErrorAsync(from, "BAD_REQUEST", "Không thể gửi file cho chính mình.");
                return;
            }

            // Gắn thông tin 'from' từ server để chống giả mạo danh tính
            p.Data["from"] = from.Username!;

            // Chuyển tiếp gói tin file sang người nhận
            if (!await TrySendAsync(target, p))
            {
                await SendErrorAsync(from, "USER_OFFLINE", $"{to} vừa ngắt kết nối.");
                return;
            }
        }
    }
}