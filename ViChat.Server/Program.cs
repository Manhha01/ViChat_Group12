using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ViChat.Server;
using ViChat.Server.Data;
using ViChat.Shared;

Console.OutputEncoding = Encoding.UTF8;

// ===================== KHỞI TẠO CSDL =====================
// Chưa có CSDL thì tạo, thiếu bảng thì bổ sung (EF Core Migrations)
try
{
    DbInitializer.Initialize();
}
catch (Exception ex)
{
    Console.WriteLine("Không khởi tạo được CSDL: " + ex.Message);
    Console.WriteLine("Kiểm tra LocalDB bằng lệnh: sqllocaldb info");
    return;
}

const int Port = 5000;

// Danh sách client đang kết nối (an toàn khi nhiều luồng cùng thêm/xóa)
var clients = new ConcurrentDictionary<Guid, ClientSession>();

// Khóa dùng khi kiểm tra "tài khoản đang online ở máy khác"
var loginLock = new object();

// Quản lý các phòng chat (có sẵn phòng "General") – Khánh
var rooms = new RoomManager();

// Nạp lại các phòng đã lưu trong CSDL (để tắt server bật lại vẫn còn phòng)
foreach (string roomName in ChatRepository.GetAllRoomNames())
    rooms.Create(roomName, "system");   // General đã có sẵn thì Create trả null, không sao

// Định dạng JSON cho gói HISTORY: tên trường kiểu camelCase (msgId, from, content, time)
var historyJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);

// Truyền file (FILE_START / FILE_CHUNK / FILE_END) – Thùy.
// Bản thật: tên người gửi là tên đã đăng nhập; người nhận là thành viên phòng hoặc một người online.
var fileRelay = new FileRelay(
    "Uploads",
    sender => NameOf(sender),
    (sender, targetType, target) => FindFileRecipients(sender, targetType, target));

// File gửi xong và đúng SHA-256 -> lưu thông tin file vào bảng Messages
fileRelay.FileSaved += (sender, result, info) =>
{
    if (sender.UserId is not int senderId) return;
    _ = Task.Run(async () =>
    {
        try
        {
            long msgId = await ChatRepository.SaveFileMessageAsync(senderId, info);
            if (msgId > 0) await AfterFileSaved(sender, info, msgId);
        }
        catch (Exception ex) { Console.WriteLine("  Không lưu được thông tin file: " + ex.Message); }
    });
};

// ===================== NHẬN KẾT NỐI =====================
// IPAddress.Any: nhận kết nối từ MỌI máy trong mạng
var listener = new TcpListener(IPAddress.Any, Port);
listener.Start();
_ = Task.Run(ReminderLoopAsync);   // bản 1.6: luồng nền kiểm tra nhắc hẹn đến giờ
Console.WriteLine($"Server đang lắng nghe cổng {Port}...");

while (true)
{
    TcpClient tcp = await listener.AcceptTcpClientAsync();

    var session = new ClientSession(tcp);
    clients[session.Id] = session;

    // Chưa cho vào phòng nào: phải đăng nhập xong mới vào General (xem HandleLogin)
    Console.WriteLine($"+ Kết nối từ {tcp.Client.RemoteEndPoint}. Đang có {clients.Count} client.");

    // Mỗi client chạy trong một Task riêng, KHÔNG await để quay lại nhận client tiếp theo
    _ = HandleClientAsync(session);
}

// ===================== XỬ LÝ MỘT CLIENT =====================
async Task HandleClientAsync(ClientSession session)
{
    try
    {
        while (true)
        {
            Packet? packet = await PacketIO.ReadAsync(session.Stream);
            if (packet == null) break;   // client đã đóng kết nối

            // Không in log cho FILE_CHUNK vì một file lớn có hàng trăm chunk
            if (packet.Type != PacketTypes.FileChunk)
                Console.WriteLine($"  Nhận {packet.Type} từ {session.Tcp.Client.RemoteEndPoint}");

            await ProcessPacketAsync(session, packet);
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  Lỗi với client: {ex.Message}");
    }
    finally
    {
        // Dù thoát kiểu gì cũng phải dọn dẹp:
        await fileRelay.OnDisconnectedAsync(session);                          // 1) hủy file đang nhận dở (Thùy)
        rooms.LeaveAll(session);                                               // 2) rời mọi phòng (Khánh)
        if (session.IsLoggedIn) await PrivateChat.GoOfflineAsync(session);     // 3) báo offline cho mọi người (Đạt)
        clients.TryRemove(session.Id, out _);                                  // 4) xóa khỏi danh sách, đóng kết nối
        session.Tcp.Close();
        Console.WriteLine($"- Một client đã thoát. Còn {clients.Count} client.");
    }
}

// ===================== PHÂN LOẠI GÓI TIN =====================
async Task ProcessPacketAsync(ClientSession s, Packet p)
{
    // Hai gói được phép gửi khi chưa đăng nhập
    if (p.Type == "REGISTER") { await HandleRegister(s, p); return; }
    if (p.Type == "LOGIN") { await HandleLogin(s, p); return; }

    // Mọi gói khác: phải đăng nhập rồi mới được dùng
    if (!s.IsLoggedIn)
    {
        await SendError(s, "NOT_LOGGED_IN", "Bạn cần đăng nhập trước");
        return;
    }

    switch (p.Type)
    {
        // --- Phòng chat (Khánh) ---
        case "CREATE_ROOM": await HandleCreateRoom(s, p); break;
        case "JOIN_ROOM": await HandleJoinRoom(s, p); break;
        case "LEAVE_ROOM": await HandleLeaveRoom(s, p); break;
        case "ROOM_LIST": await HandleRoomList(s); break;
        case PacketTypes.SendMsg: await HandleSendMsg(s, p); break;
        case "GET_HISTORY": await HandleGetHistory(s, p); break;
        case "GET_PRIVATE_HISTORY": await HandleGetPrivateHistory(s, p); break;

        // --- Nhắn riêng 1-1, online, đang nhập, đã xem (Đạt) ---
        case "PRIVATE_MSG": await PrivateChat.HandlePrivateMsgAsync(s, p); break;
        case "ONLINE_LIST": await PrivateChat.HandleOnlineListAsync(s); break;
        case "TYPING": await PrivateChat.HandleTypingAsync(s, p); break;
        case "SEEN": await PrivateChat.HandleSeenAsync(s, p); break;

        // --- Bản 1.3: thu hồi, cảm xúc, tìm kiếm, thành viên phòng ---
        case PacketTypes.RecallMsg: await HandleRecallMsg(s, p); break;
        case PacketTypes.React: await HandleReact(s, p); break;
        case PacketTypes.SearchMsg: await HandleSearchMsg(s, p); break;
        case PacketTypes.GetRoomMembers: await HandleGetRoomMembers(s, p); break;
        case PacketTypes.KickMember: await HandleKickMember(s, p); break;

        // --- Ảnh đại diện ---
        case PacketTypes.SetAvatar: await HandleSetAvatar(s, p); break;
        case PacketTypes.GetAvatars: await HandleGetAvatars(s); break;

        // --- Bản 1.4: tin offline, tìm @tên, ghim tin, ảnh nhóm, tải lại file cũ ---
        case PacketTypes.GetOffline: await HandleGetOffline(s); break;
        case PacketTypes.SearchUser: await HandleSearchUser(s, p); break;
        case PacketTypes.PinMsg: await HandlePinMsg(s, p); break;
        case PacketTypes.SetRoomAvatar: await HandleSetRoomAvatar(s, p); break;
        case PacketTypes.FileGet: await HandleFileGet(s, p); break;

        // --- Bản 1.5: bạn bè, cài đặt hội thoại, báo xấu ---
        case PacketTypes.GetFriends: await SendFriendState(s); break;
        case PacketTypes.FriendRequest: await HandleFriendRequest(s, p); break;
        case PacketTypes.FriendRespond: await HandleFriendRespond(s, p); break;
        case PacketTypes.FriendCancel: await HandleFriendCancel(s, p); break;
        case PacketTypes.FriendRemove: await HandleFriendRemove(s, p); break;
        case PacketTypes.GetPrefs: await HandleGetPrefs(s); break;
        case PacketTypes.SavePrefs: await HandleSavePrefs(s, p); break;
        case PacketTypes.Report: await HandleReport(s, p); break;

        // --- Bản 1.6: nhắc hẹn ---
        case PacketTypes.ReminderCreate: await HandleReminderCreate(s, p); break;
      
        // --- Truyền file: chat riêng -> PrivateFileRelay, phòng -> FileRelay (Thùy) ---
        case PacketTypes.FileStart:
        case PacketTypes.FileChunk:
        case PacketTypes.FileEnd:
                await fileRelay.HandleAsync(s, p);
            break;

        default:
            await SendError(s, "UNKNOWN_TYPE", $"Không hỗ trợ gói {p.Type}");
            break;
    }
}

// ===================== ĐĂNG KÝ, ĐĂNG NHẬP (CSDL) =====================
async Task HandleRegister(ClientSession s, Packet p)
{
    var (ok, message) = await AuthService.RegisterAsync(
        p.Data.GetValueOrDefault("username", ""),
        p.Data.GetValueOrDefault("password", ""),
        p.Data.GetValueOrDefault("displayName", ""));

    await s.SendAsync(new Packet
    {
        Type = "REGISTER_RESULT",
        Data = new() { ["success"] = ok ? "true" : "false", ["message"] = message }
    });
}

async Task HandleLogin(ClientSession s, Packet p)
{
    if (s.IsLoggedIn)
    {
        await SendLoginResult(s, false, "Bạn đã đăng nhập rồi");
        return;
    }

    // 1) Kiểm tra tên và mật khẩu trong CSDL
    var user = await AuthService.CheckLoginAsync(
        p.Data.GetValueOrDefault("username", ""),
        p.Data.GetValueOrDefault("password", ""));

    if (user == null)
    {
        await SendLoginResult(s, false, "Sai tên đăng nhập hoặc mật khẩu");
        return;
    }

    // 2) Chặn đăng nhập trùng. Kiểm tra và ghi nhận trong cùng một khóa:
    //    nhiều luồng cùng đăng nhập một tài khoản thì chỉ một luồng thắng
    bool alreadyOnline;
    lock (loginLock)
    {
        alreadyOnline = clients.Values.Any(c => c.UserId == user.Id);
        if (!alreadyOnline)
        {
            s.UserId = user.Id;
            s.Username = user.Username;
        }
    }

    if (alreadyOnline)
    {
        await SendLoginResult(s, false, "Tài khoản đang đăng nhập ở nơi khác");
        return;
    }

    // 3) Đưa vào danh sách online và báo cho mọi người (Đạt)
    if (!await PrivateChat.TryGoOnlineAsync(s))
    {
        // Không vào được danh sách online -> hủy đăng nhập vừa ghi nhận
        s.UserId = null;
        s.Username = "";
        await SendLoginResult(s, false, "Tài khoản đang đăng nhập ở nơi khác");
        return;
    }

    // 4) Vào phòng General (ghi cả vào CSDL) và báo thành công
    rooms.Join("General", s);
    await ChatRepository.AddMemberAsync("General", user.Id);
    await s.SendAsync(new Packet
    {
        Type = "LOGIN_RESULT",
        Data = new()
        {
            ["success"] = "true",
            ["username"] = user.Username,
            ["displayName"] = user.DisplayName
        }
    });
    Console.WriteLine($"  {user.Username} đã đăng nhập. Đang có {PrivateChat.OnlineUsers.Count} người online.");
}

Task SendLoginResult(ClientSession s, bool ok, string message) =>
    s.SendAsync(new Packet
    {
        Type = "LOGIN_RESULT",
        Data = new() { ["success"] = ok ? "true" : "false", ["message"] = message }
    });

// ===================== PHÒNG CHAT (Khánh) =====================
async Task HandleCreateRoom(ClientSession s, Packet p)
{
    string name = p.Data.GetValueOrDefault("room", "").Trim();
    // Cấm dấu , và : vì ROOM_LIST dùng chúng để ngăn cách
    if (name.Length == 0 || name.Contains(',') || name.Contains(':'))
    {
        await SendError(s, "BAD_ROOM_NAME", "Tên phòng không hợp lệ");
        return;
    }

    if (rooms.Create(name, NameOf(s)) == null)
    {
        await SendError(s, "ROOM_EXISTS", "Phòng đã tồn tại");
        return;
    }

    await ChatRepository.SaveRoomAsync(name, s.UserId!.Value);   // lưu phòng, người tạo là quản trị phòng
    rooms.Join(name, s);   // người tạo tự vào phòng
    await s.SendAsync(new Packet { Type = "CREATE_ROOM", Data = new() { ["room"] = name, ["ok"] = "true" } });
}

async Task HandleJoinRoom(ClientSession s, Packet p)
{
    string name = p.Data.GetValueOrDefault("room", "").Trim();
    if (!rooms.Join(name, s))
    {
        await SendError(s, "ROOM_NOT_FOUND", "Phòng không tồn tại");
        return;
    }

    var room = rooms.Get(name)!;
    await ChatRepository.AddMemberAsync(room.Name, s.UserId!.Value);
    await s.SendAsync(new Packet { Type = "JOIN_ROOM", Data = new() { ["room"] = room.Name, ["ok"] = "true" } });
    await room.BroadcastAsync(SystemMsg(room.Name, $"{NameOf(s)} đã vào phòng"), exceptId: s.Id);
}

async Task HandleLeaveRoom(ClientSession s, Packet p)
{
    string name = p.Data.GetValueOrDefault("room", "").Trim();
    var room = rooms.Get(name);
    if (room == null || !room.Members.ContainsKey(s.Id))
    {
        await SendError(s, "NOT_IN_ROOM", "Bạn không ở trong phòng này");
        return;
    }

    rooms.Leave(name, s);
    await ChatRepository.RemoveMemberAsync(room.Name, s.UserId!.Value);
    await s.SendAsync(new Packet { Type = "LEAVE_ROOM", Data = new() { ["room"] = room.Name, ["ok"] = "true" } });
    await room.BroadcastAsync(SystemMsg(room.Name, $"{NameOf(s)} đã rời phòng"));
}

Task HandleRoomList(ClientSession s) =>
    s.SendAsync(new Packet { Type = "ROOM_LIST", Data = new() { ["rooms"] = rooms.ListAsString() } });

async Task HandleSendMsg(ClientSession s, Packet p)
{
    string roomName = p.Data.GetValueOrDefault("room", "General");
    var room = rooms.Get(roomName);

    if (room == null)
    {
        await SendError(s, "ROOM_NOT_FOUND", "Phòng không tồn tại");
        return;
    }
    if (!room.Members.ContainsKey(s.Id))
    {
        await SendError(s, "NOT_IN_ROOM", "Bạn chưa vào phòng này");
        return;
    }

    // Bản 1.3: tin này có trả lời tin nào không
    var reply = await MessageFeatures.ResolveReplyAsync(p);

    // Lưu vào CSDL trước, lấy Id của tin làm msgId
    string content = p.Data.GetValueOrDefault("content", "");
    long messageId = await ChatRepository.SaveRoomMessageAsync(room.Name, s.UserId!.Value, content);

    var outPacket = new Packet
    {
        Type = PacketTypes.NewMsg,
        Data = new()
        {
            ["room"] = room.Name,
            ["msgId"] = messageId.ToString(),
            ["from"] = NameOf(s),   // tên do server xác nhận lúc đăng nhập, không lấy từ client
            ["content"] = content,
            ["time"] = DateTime.Now.ToString("HH:mm")
        }
    };
    MessageFeatures.Apply(messageId, p, reply, outPacket);   // gắn replyTo / forwarded (nếu có)
    await room.BroadcastAsync(outPacket);   // chỉ gửi cho người trong phòng
}

// GET_HISTORY { room } -> HISTORY { room, messages = "[{msgId, from, content, time}, ...]" }
async Task HandleGetHistory(ClientSession s, Packet p)
{
    string roomName = p.Data.GetValueOrDefault("room", "").Trim();
    var room = rooms.Get(roomName);

    if (room == null)
    {
        await SendError(s, "ROOM_NOT_FOUND", "Phòng không tồn tại");
        return;
    }
    if (!room.Members.ContainsKey(s.Id))
    {
        await SendError(s, "NOT_IN_ROOM", "Bạn chưa vào phòng này");
        return;
    }

    var history = await ChatRepository.GetRoomHistoryAsync(room.Name);

    // Data chỉ chứa chuỗi, nên danh sách tin được đóng thành một chuỗi JSON
    await s.SendAsync(new Packet
    {
        Type = "HISTORY",
        Data = new()
        {
            ["room"] = room.Name,
            ["messages"] = JsonSerializer.Serialize(history, historyJson),
            ["pinned"] = PinJson(PinStore.RoomKey(room.Name))   // bản 1.4: tin đang ghim ("" = không có)
        }
    });
}

// GET_PRIVATE_HISTORY { with } -> PRIVATE_HISTORY { with, messages = "[...]" }
async Task HandleGetPrivateHistory(ClientSession s, Packet p)
{
    string with = p.Data.GetValueOrDefault("with", "").Trim();
    if (with.Length == 0)
    {
        await SendError(s, "BAD_REQUEST", "Thiếu 'with'");
        return;
    }

    var history = await ChatRepository.GetPrivateHistoryAsync(s.UserId!.Value, with);
    await s.SendAsync(new Packet
    {
        Type = "PRIVATE_HISTORY",
        Data = new()
        {
            ["with"] = with,
            ["messages"] = JsonSerializer.Serialize(history, historyJson),
            ["pinned"] = PinJson(PinStore.PrivateKey(s.Username, with))   // bản 1.4
        }
    });
}

// ===================== ẢNH ĐẠI DIỆN =====================
// SET_AVATAR { image } -> lưu file Avatars\<username>.img, rồi gửi AVATAR cho mọi người đang online
async Task HandleSetAvatar(ClientSession s, Packet p)
{
    var (ok, message) = AvatarService.Save(s.Username, p.Data.GetValueOrDefault("image", ""));
    if (!ok)
    {
        await SendError(s, "BAD_AVATAR", message);
        return;
    }

    var packet = new Packet
    {
        Type = PacketTypes.Avatar,
        Data = new() { ["username"] = s.Username, ["image"] = p.Data["image"] }
    };
    foreach (var c in clients.Values.Where(c => c.IsLoggedIn))
    {
        try { await c.SendAsync(packet); } catch { /* client vừa thoát: bỏ qua */ }
    }
    Console.WriteLine($"  {s.Username} đã đổi ảnh đại diện.");
}

// GET_AVATARS -> gửi lần lượt AVATAR của từng người đã có ảnh
async Task HandleGetAvatars(ClientSession s)
{
    foreach (var (username, base64) in AvatarService.GetAll())
        await s.SendAsync(new Packet
        {
            Type = PacketTypes.Avatar,
            Data = new() { ["username"] = username, ["image"] = base64 }
        });

    // Bản 1.4: kèm ảnh nhóm của các phòng
    foreach (var (roomName, base64) in AvatarService.GetAllRooms())
        await s.SendAsync(new Packet
        {
            Type = PacketTypes.RoomAvatar,
            Data = new() { ["room"] = rooms.Get(roomName)?.Name ?? roomName, ["image"] = base64 }
        });
}

// ===================== BẢN 1.3: THU HỒI, CẢM XÚC, TÌM KIẾM =====================

// RECALL_MSG { msgId } -> chỉ người gửi được thu hồi. Gửi MSG_RECALLED cho cả cuộc trò chuyện.
async Task HandleRecallMsg(ClientSession s, Packet p)
{
    if (!long.TryParse(p.Data.GetValueOrDefault("msgId", ""), out long id))
    {
        await SendError(s, "BAD_REQUEST", "Thiếu msgId");
        return;
    }

    var info = await ChatRepository.GetMessageInfoAsync(id);
    if (info == null)
    {
        await SendError(s, "BAD_REQUEST", "Không tìm thấy tin nhắn");
        return;
    }
    if (info.SenderId != s.UserId)
    {
        await SendError(s, "NOT_ALLOWED", "Chỉ thu hồi được tin nhắn của chính mình");
        return;
    }
    if (info.Kind == "recalled") return;

    await ChatRepository.RecallAsync(id);   // đổi nội dung trong CSDL thành "Tin nhắn đã được thu hồi"
    await SendToConversation(info, new Packet
    {
        Type = PacketTypes.MsgRecalled,
        Data = new() { ["msgId"] = id.ToString() }
    });

    // Bản 1.4: tin đang được ghim mà bị thu hồi -> bỏ ghim luôn
    if (PinStore.Remove(ConversationKey(info), id.ToString()))
        await SendToConversation(info, PinnedPacket(info, null, NameOf(s)));
}

// REACT { msgId, emoji } -> bật/tắt cảm xúc, gửi bảng cảm xúc mới (REACTIONS) cho cả cuộc trò chuyện
async Task HandleReact(ClientSession s, Packet p)
{
    if (!long.TryParse(p.Data.GetValueOrDefault("msgId", ""), out long id))
    {
        await SendError(s, "BAD_REQUEST", "Thiếu msgId");
        return;
    }

    string emoji = p.Data.GetValueOrDefault("emoji", "");
    var info = await ChatRepository.GetMessageInfoAsync(id);
    if (info == null || emoji.Length > 16)
    {
        await SendError(s, "BAD_REQUEST", "Tin nhắn hoặc cảm xúc không hợp lệ");
        return;
    }
    if (!CanAccess(s, info))
    {
        await SendError(s, "NOT_IN_ROOM", "Bạn không ở trong cuộc trò chuyện này");
        return;
    }
    if (info.Kind == "recalled") return;

    var reactions = MessageExtrasStore.ToggleReaction(id, s.Username, emoji);
    await SendToConversation(info, new Packet
    {
        Type = PacketTypes.Reactions,
        Data = new() { ["msgId"] = id.ToString(), ["reactions"] = JsonSerializer.Serialize(reactions) }
    });
}

// SEARCH_MSG { query } -> SEARCH_RESULT { query, results = JSON } (tối đa 30 tin mới nhất)
async Task HandleSearchMsg(ClientSession s, Packet p)
{
    string query = p.Data.GetValueOrDefault("query", "").Trim();
    var results = query.Length < 2
        ? new List<ChatRepository.SearchItem>()
        : await ChatRepository.SearchAsync(s.UserId!.Value, query);

    await s.SendAsync(new Packet
    {
        Type = PacketTypes.SearchResult,
        Data = new() { ["query"] = query, ["results"] = JsonSerializer.Serialize(results, historyJson) }
    });
}

// Người gửi gói có quyền với tin này không: tin phòng -> đang ở trong phòng; tin riêng -> là 1 trong 2 người
bool CanAccess(ClientSession s, ChatRepository.MessageInfo info) =>
    info.RoomName != null
        ? rooms.Get(info.RoomName)?.Members.ContainsKey(s.Id) == true
        : info.SenderId == s.UserId || info.ReceiverId == s.UserId;

// Gửi một gói cho "cuộc trò chuyện" chứa tin: cả phòng, hoặc 2 người của chat riêng
async Task SendToConversation(ChatRepository.MessageInfo info, Packet packet)
{
    if (info.RoomName != null)
    {
        var room = rooms.Get(info.RoomName);
        if (room != null) await room.BroadcastAsync(packet);
        return;
    }
    foreach (string? name in new[] { info.SenderName, info.ReceiverName })
        if (name != null && PrivateChat.OnlineUsers.TryGetValue(name, out var c))
            await PrivateChat.TrySendAsync(c, packet);
}

// ===================== BẢN 1.3: THÀNH VIÊN PHÒNG, XÓA THÀNH VIÊN =====================

// GET_ROOM_MEMBERS { room } -> ROOM_MEMBERS { room, members = JSON, isAdmin }
async Task HandleGetRoomMembers(ClientSession s, Packet p)
{
    var room = rooms.Get(p.Data.GetValueOrDefault("room", "").Trim());
    if (room == null)
    {
        await SendError(s, "ROOM_NOT_FOUND", "Phòng không tồn tại");
        return;
    }
    if (!room.Members.ContainsKey(s.Id))
    {
        await SendError(s, "NOT_IN_ROOM", "Bạn chưa vào phòng này");
        return;
    }
    await SendRoomMembers(room, s, await ChatRepository.GetRoomMembersAsync(room.Name));
}

// KICK_MEMBER { room, username } -> chỉ quản trị phòng. Người bị xóa nhận KICKED.
async Task HandleKickMember(ClientSession s, Packet p)
{
    var room = rooms.Get(p.Data.GetValueOrDefault("room", "").Trim());
    string target = p.Data.GetValueOrDefault("username", "").Trim();

    if (room == null)
    {
        await SendError(s, "ROOM_NOT_FOUND", "Phòng không tồn tại");
        return;
    }
    if (!await ChatRepository.IsRoomAdminAsync(room.Name, s.UserId!.Value))
    {
        await SendError(s, "NOT_ADMIN", "Chỉ quản trị phòng mới được xóa thành viên");
        return;
    }
    if (target.Equals(s.Username, StringComparison.OrdinalIgnoreCase))
    {
        await SendError(s, "BAD_REQUEST", "Không thể tự xóa chính mình");
        return;
    }

    int? targetId = await ChatRepository.GetUserIdAsync(target);
    if (targetId == null)
    {
        await SendError(s, "USER_NOT_FOUND", "Không tìm thấy người dùng");
        return;
    }

    // 1) Xóa khỏi bảng RoomMembers
    await ChatRepository.RemoveMemberAsync(room.Name, targetId.Value);

    // 2) Nếu người đó đang online: cho rời phòng trong bộ nhớ và báo KICKED
    if (PrivateChat.OnlineUsers.TryGetValue(target, out var kicked))
    {
        rooms.Leave(room.Name, kicked);
        await PrivateChat.TrySendAsync(kicked, new Packet
        {
            Type = PacketTypes.Kicked,
            Data = new() { ["room"] = room.Name, ["by"] = NameOf(s) }
        });
    }

    // 3) Báo cả phòng và gửi lại danh sách thành viên mới
    await room.BroadcastAsync(SystemMsg(room.Name, $"{target} đã bị {NameOf(s)} mời khỏi phòng"));
    var members = await ChatRepository.GetRoomMembersAsync(room.Name);
    foreach (var m in room.Members.Values)
        await SendRoomMembers(room, m, members);
    Console.WriteLine($"  {NameOf(s)} đã xóa {target} khỏi phòng {room.Name}.");
}

// Gửi danh sách thành viên cho MỘT người (kèm "isAdmin" = người nhận có phải quản trị không)
async Task SendRoomMembers(Room room, ClientSession to, List<(string Username, bool IsAdmin)> members)
{
    string json = JsonSerializer.Serialize(members.Select(m => new
    {
        username = m.Username,
        isAdmin = m.IsAdmin,
        online = PrivateChat.OnlineUsers.ContainsKey(m.Username)
    }));
    bool meAdmin = members.Any(m => m.IsAdmin && m.Username.Equals(to.Username, StringComparison.OrdinalIgnoreCase));

    await PrivateChat.TrySendAsync(to, new Packet
    {
        Type = PacketTypes.RoomMembers,
        Data = new() { ["room"] = room.Name, ["members"] = json, ["isAdmin"] = meAdmin ? "true" : "false" }
    });
}

// Ai nhận file: cả phòng (trừ người gửi) hoặc đúng một người đang online
// Sửa lỗi "FILE_END của file chưa FILE_START": trước đây phòng chỉ có mình mình -> trả về rỗng -> server từ chối file.
// Giờ: null = không hợp lệ; mảng rỗng = phòng hợp lệ nhưng chưa có ai khác (vẫn nhận và lưu file).
ClientSession[]? FindFileRecipients(ClientSession sender, string targetType, string target)
{
    if (targetType == FileKinds.TargetRoom)
    {
        var room = rooms.Get(target);
        if (room == null || !room.Members.ContainsKey(sender.Id)) return null;
        return room.Members.Values.Where(m => m.Id != sender.Id).ToArray();
    }

    if (PrivateChat.OnlineUsers.TryGetValue(target, out var user) && user.Id != sender.Id)
        return new[] { user };

    // Bản 1.6: gửi file cho chính mình ("Cloud của tôi") -> chỉ lưu trên server
    if (targetType == FileKinds.TargetUser && target.Equals(sender.Username, StringComparison.OrdinalIgnoreCase))
        return Array.Empty<ClientSession>();

    // Bản 1.4: người nhận OFFLINE nhưng có tài khoản -> vẫn nhận file, lưu trên server,
    // khi họ đăng nhập sẽ thấy trong hộp thư chờ (xem AfterFileSaved)
    if (targetType == FileKinds.TargetUser && !TluBot.IsBot(target) &&
        !target.Equals(sender.Username, StringComparison.OrdinalIgnoreCase) &&
        ChatRepository.UserExists(target))
        return Array.Empty<ClientSession>();

    return null;
}

// ===================== BẢN 1.4 =====================

// GET_OFFLINE -> PEER_LIST (những người đã từng nhắn riêng) + OFFLINE_MSGS (tin nhận được lúc offline)
// Client gửi gói này ngay khi mở cửa sổ chat, nên không lo client chưa sẵn sàng mà gói tới trước.
async Task HandleGetOffline(ClientSession s)
{
    var peers = await ChatRepository.GetPrivatePeersAsync(s.UserId!.Value);
    await s.SendAsync(new Packet
    {
        Type = PacketTypes.PeerList,
        Data = new() { ["users"] = JsonSerializer.Serialize(peers) }
    });

    var ids = OfflineQueueStore.TakeAll(s.Username);
    if (ids.Count == 0) return;

    var messages = await ChatRepository.GetMessagesByIdsAsync(ids);
    await s.SendAsync(new Packet
    {
        Type = PacketTypes.OfflineMsgs,
        Data = new() { ["messages"] = JsonSerializer.Serialize(messages, historyJson) }
    });
    Console.WriteLine($"  Đã giao {messages.Count} tin chờ cho {s.Username}.");

    // Báo cho người gửi (nếu đang online): tin của bạn đã tới nơi -> bỏ chữ "chờ người nhận online"
    foreach (var group in messages.GroupBy(m => m.From, StringComparer.OrdinalIgnoreCase))
        if (PrivateChat.OnlineUsers.TryGetValue(group.Key, out var senderSession))
            await PrivateChat.TrySendAsync(senderSession, new Packet
            {
                Type = PacketTypes.Delivered,
                Data = new() { ["msgIds"] = JsonSerializer.Serialize(group.Select(m => m.MsgId)) }
            });
}

// SEARCH_USER { query } -> USER_RESULT { query, users = JSON }: tìm người bằng @tên giống Telegram
async Task HandleSearchUser(ClientSession s, Packet p)
{
    string query = p.Data.GetValueOrDefault("query", "").Trim().TrimStart('@');
    var users = query.Length == 0
        ? new List<(string Username, string DisplayName)>()
        : await ChatRepository.SearchUsersAsync(query, s.UserId!.Value);

    string json = JsonSerializer.Serialize(users.Select(u => new
    {
        username = u.Username,
        displayName = u.DisplayName,
        online = PrivateChat.OnlineUsers.ContainsKey(u.Username)
    }));
    await s.SendAsync(new Packet
    {
        Type = PacketTypes.UserResult,
        Data = new() { ["query"] = p.Data.GetValueOrDefault("query", ""), ["users"] = json }
    });
}

// PIN_MSG { msgId, pin } -> mọi người trong cuộc trò chuyện nhận PINNED
async Task HandlePinMsg(ClientSession s, Packet p)
{
    if (!long.TryParse(p.Data.GetValueOrDefault("msgId", ""), out long id))
    {
        await SendError(s, "BAD_REQUEST", "Thiếu msgId");
        return;
    }
    var info = await ChatRepository.GetMessageInfoAsync(id);
    if (info == null || info.Kind == "recalled")
    {
        await SendError(s, "BAD_REQUEST", "Không ghim được tin này");
        return;
    }
    if (!CanAccess(s, info))
    {
        await SendError(s, "NOT_IN_ROOM", "Bạn không ở trong cuộc trò chuyện này");
        return;
    }

    string key = ConversationKey(info);
    bool pin = p.Data.GetValueOrDefault("pin", "true") != "false";
    PinInfo? pinInfo = null;

    if (pin)
    {
        string text = info.Content.Length > 80 ? info.Content[..80] + "…" : info.Content;
        pinInfo = new PinInfo { MsgId = id.ToString(), From = info.SenderName, Content = text, By = NameOf(s) };
        PinStore.Set(key, pinInfo);
    }
    else if (!PinStore.Remove(key))
        return;   // không có gì để bỏ ghim

    await SendToConversation(info, PinnedPacket(info, pinInfo, NameOf(s)));

    if (info.RoomName != null && rooms.Get(info.RoomName) is { } room)
        await room.BroadcastAsync(SystemMsg(room.Name, pin
            ? $"{NameOf(s)} đã ghim một tin nhắn"
            : $"{NameOf(s)} đã bỏ ghim tin nhắn"));
}

// SET_ROOM_AVATAR { room, image } -> thành viên trong phòng được đổi ảnh nhóm; mọi người nhận ROOM_AVATAR
async Task HandleSetRoomAvatar(ClientSession s, Packet p)
{
    var room = rooms.Get(p.Data.GetValueOrDefault("room", "").Trim());
    if (room == null)
    {
        await SendError(s, "ROOM_NOT_FOUND", "Phòng không tồn tại");
        return;
    }
    if (!room.Members.ContainsKey(s.Id))
    {
        await SendError(s, "NOT_IN_ROOM", "Bạn chưa vào phòng này");
        return;
    }

    string image = p.Data.GetValueOrDefault("image", "");
    var (ok, message) = AvatarService.SaveRoom(room.Name, image);
    if (!ok)
    {
        await SendError(s, "BAD_AVATAR", message);
        return;
    }

    var packet = new Packet
    {
        Type = PacketTypes.RoomAvatar,
        Data = new() { ["room"] = room.Name, ["image"] = image }
    };
    foreach (var c in clients.Values.Where(c => c.IsLoggedIn))
        await PrivateChat.TrySendAsync(c, packet);

    await room.BroadcastAsync(SystemMsg(room.Name, $"{NameOf(s)} đã đổi ảnh nhóm"));
    Console.WriteLine($"  {NameOf(s)} đã đổi ảnh nhóm của phòng {room.Name}.");
}

// FILE_GET { msgId } -> server gửi lại file đã lưu (Uploads) cho đúng người xin, bằng chính FileSender
// (FILE_START có targetType = "download" và msgId; người nhận vẫn kiểm tra SHA-256 như file mới)
async Task HandleFileGet(ClientSession s, Packet p)
{
    if (!long.TryParse(p.Data.GetValueOrDefault("msgId", ""), out long id))
    {
        await SendError(s, "BAD_REQUEST", "Thiếu msgId");
        return;
    }
    var info = await ChatRepository.GetMessageInfoAsync(id);
    if (info == null || (info.Kind != FileKinds.File && info.Kind != FileKinds.Image) || !CanAccess(s, info))
    {
        await SendError(s, "FILE_UNKNOWN", "Không tìm thấy file này");
        return;
    }

    var (path, fileName) = await ChatRepository.GetStoredFileAsync(id);
    if (string.IsNullOrEmpty(path) || !File.Exists(path))
    {
        await SendError(s, "FILE_UNKNOWN", "File không còn trên server");
        return;
    }

    // Gửi ở luồng riêng: file lớn không làm nghẽn việc đọc gói khác của client này
    _ = Task.Run(async () =>
    {
        try
        {
            await FileSender.SendFileAsync(path, FileKinds.TargetDownload, id.ToString(), pk =>
            {
                if (pk.Type == PacketTypes.FileStart)
                {
                    pk.Data["name"] = fileName ?? Path.GetFileName(path);   // tên gốc (file trên server có tiền tố fileId)
                    pk.Data["kind"] = info.Kind;
                    pk.Data["from"] = info.SenderName;
                    pk.Data["msgId"] = id.ToString();
                }
                return s.SendAsync(pk);
            });
        }
        catch (Exception ex) { Console.WriteLine("  Không gửi lại được file: " + ex.Message); }
    });
}

// Sau khi lưu file vào CSDL: báo msgId cho người gửi + người nhận (để thả cảm xúc, ghim, trả lời được),
// người nhận offline thì xếp tin file vào hộp thư chờ
async Task AfterFileSaved(ClientSession sender, IReadOnlyDictionary<string, string> info, long msgId)
{
    var packet = new Packet
    {
        Type = PacketTypes.FileSaved,
        Data = new() { ["fileId"] = info.GetValueOrDefault("fileId", ""), ["msgId"] = msgId.ToString() }
    };
    await PrivateChat.TrySendAsync(sender, packet);

    string target = info.GetValueOrDefault("target", "");
    if (info.GetValueOrDefault("targetType", "") == FileKinds.TargetRoom)
    {
        if (rooms.Get(target) is { } room) await room.BroadcastAsync(packet, exceptId: sender.Id);
    }
    else if (target.Equals(sender.Username, StringComparison.OrdinalIgnoreCase))
        return;   // bản 1.6: file gửi vào "Cloud của tôi"
    else if (PrivateChat.OnlineUsers.TryGetValue(target, out var user))
        await PrivateChat.TrySendAsync(user, packet);
    else
        OfflineQueueStore.Add(target, msgId);
}

// Khóa cuộc trò chuyện chứa tin (dùng cho PinStore)
string ConversationKey(ChatRepository.MessageInfo info) =>
    info.RoomName != null
        ? PinStore.RoomKey(info.RoomName)
        : PinStore.PrivateKey(info.SenderName, info.ReceiverName ?? "");

// Gói PINNED: pin == null nghĩa là bỏ ghim
Packet PinnedPacket(ChatRepository.MessageInfo info, PinInfo? pin, string by)
{
    var packet = new Packet
    {
        Type = PacketTypes.Pinned,
        Data = new()
        {
            ["msgId"] = pin?.MsgId ?? "",
            ["from"] = pin?.From ?? "",
            ["content"] = pin?.Content ?? "",
            ["by"] = by
        }
    };
    if (info.RoomName != null) packet.Data["room"] = info.RoomName;
    else
    {
        packet.Data["userA"] = info.SenderName;
        packet.Data["userB"] = info.ReceiverName ?? "";
    }
    return packet;
}

string PinJson(string key) =>
    PinStore.Get(key) is { } pin ? JsonSerializer.Serialize(pin, historyJson) : "";

// ===================== BẢN 1.5: BẠN BÈ =====================
// Luồng giống Zalo: A gửi lời mời -> B thấy ở "Lời mời kết bạn" -> B đồng ý -> hai người thành bạn bè.
// Mỗi lần có thay đổi, server gửi FRIEND_STATE (danh sách mới) cho cả hai người nếu họ đang online.

// Gửi danh sách bạn bè + lời mời của người "s"; ev/who: chuyện vừa xảy ra để client báo một dòng
async Task SendFriendState(ClientSession s, string ev = "", string who = "")
{
    if (s.Username is not string me) return;
    var friends = FriendStore.FriendsOf(me);
    var incoming = FriendStore.IncomingOf(me);
    var outgoing = FriendStore.OutgoingOf(me);
    var names = await ChatRepository.GetDisplayNamesAsync(friends.Concat(incoming).Concat(outgoing));

    string ToJson(List<string> list) => JsonSerializer.Serialize(list.Select(u => new
    {
        username = u,
        displayName = names.GetValueOrDefault(u, u),
        online = PrivateChat.OnlineUsers.ContainsKey(u)
    }));

    var packet = new Packet
    {
        Type = PacketTypes.FriendState,
        Data = new()
        {
            ["friends"] = ToJson(friends),
            ["incoming"] = ToJson(incoming),
            ["outgoing"] = ToJson(outgoing)
        }
    };
    if (ev.Length > 0)
    {
        packet.Data["event"] = ev;
        packet.Data["who"] = who;
    }
    await PrivateChat.TrySendAsync(s, packet);
}

// Gửi FRIEND_STATE cho người "username" nếu đang online
async Task PushFriendState(string username, string ev = "", string who = "")
{
    if (PrivateChat.OnlineUsers.TryGetValue(username, out var other))
        await SendFriendState(other, ev, who);
}

// FRIEND_REQUEST { to }
async Task HandleFriendRequest(ClientSession s, Packet p)
{
    string me = s.Username!;
    string? to = await ChatRepository.GetUsernameAsync(p.Data.GetValueOrDefault("to", ""));
    if (to == null || TluBot.IsBot(to))
    {
        await SendError(s, "USER_NOT_FOUND", "Không tìm thấy người dùng này");
        return;
    }
    if (to.Equals(me, StringComparison.OrdinalIgnoreCase) || FriendStore.AreFriends(me, to))
    {
        await SendFriendState(s);
        return;
    }

    // Người kia cũng đã gửi lời mời cho mình -> thành bạn luôn
    if (FriendStore.HasRequest(to, me))
    {
        FriendStore.MakeFriends(me, to);
        await SendFriendState(s, "accepted", to);
        await PushFriendState(to, "accepted", me);
        return;
    }

    FriendStore.AddRequest(me, to);
    await SendFriendState(s, "sent", to);
    await PushFriendState(to, "request", me);
    Console.WriteLine($"  {me} gửi lời mời kết bạn cho {to}.");
}

// FRIEND_RESPOND { from, accept }
async Task HandleFriendRespond(ClientSession s, Packet p)
{
    string me = s.Username!;
    string from = p.Data.GetValueOrDefault("from", "").Trim().ToLowerInvariant();
    if (!FriendStore.HasRequest(from, me))
    {
        await SendFriendState(s);
        return;
    }

    if (p.Data.GetValueOrDefault("accept", "true") == "true")
    {
        FriendStore.MakeFriends(me, from);
        await SendFriendState(s, "accepted", from);
        await PushFriendState(from, "accepted", me);
        Console.WriteLine($"  {me} và {from} đã là bạn bè.");
    }
    else
    {
        FriendStore.RemoveRequest(from, me);
        await SendFriendState(s);
        await PushFriendState(from);
    }
}

// FRIEND_CANCEL { to }: thu hồi lời mời mình đã gửi
async Task HandleFriendCancel(ClientSession s, Packet p)
{
    string to = p.Data.GetValueOrDefault("to", "").Trim().ToLowerInvariant();
    FriendStore.RemoveRequest(s.Username!, to);
    await SendFriendState(s);
    await PushFriendState(to);
}

// FRIEND_REMOVE { user }: hủy kết bạn (cả hai phía)
async Task HandleFriendRemove(ClientSession s, Packet p)
{
    string user = p.Data.GetValueOrDefault("user", "").Trim().ToLowerInvariant();
    FriendStore.Unfriend(s.Username!, user);
    await SendFriendState(s);
    await PushFriendState(user);
}

// ===================== BẢN 1.5: CÀI ĐẶT HỘI THOẠI + BÁO XẤU =====================

async Task HandleGetPrefs(ClientSession s) =>
    await s.SendAsync(new Packet
    {
        Type = PacketTypes.Prefs,
        Data = new() { ["data"] = ConvPrefsStore.Get(s.Username!) }
    });

// SAVE_PREFS { data }: server chỉ kiểm tra đúng là JSON và không quá 32 KB rồi giữ hộ
async Task HandleSavePrefs(ClientSession s, Packet p)
{
    string data = p.Data.GetValueOrDefault("data", "");
    if (data.Length > ConvPrefsStore.MaxBytes)
    {
        await SendError(s, "BAD_REQUEST", "Cài đặt quá lớn");
        return;
    }
    try { using var _ = JsonDocument.Parse(data.Length == 0 ? "{}" : data); }
    catch (JsonException)
    {
        await SendError(s, "BAD_REQUEST", "Cài đặt không hợp lệ");
        return;
    }
    ConvPrefsStore.Set(s.Username!, data);
}

// REPORT { target, kind, reason, note }
async Task HandleReport(ClientSession s, Packet p)
{
    string target = p.Data.GetValueOrDefault("target", "").Trim();
    string reason = p.Data.GetValueOrDefault("reason", "").Trim();
    if (target.Length == 0 || reason.Length == 0)
    {
        await SendError(s, "BAD_REQUEST", "Thiếu nội dung báo xấu");
        return;
    }
    string note = p.Data.GetValueOrDefault("note", "");
    if (note.Length > 500) note = note[..500];

    ReportStore.Add(new ReportStore.ReportItem(
        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), s.Username!,
        p.Data.GetValueOrDefault("kind", "user"), target, reason, note));
    Console.WriteLine($"  [BÁO XẤU] {s.Username} báo xấu {target}: {reason}");

    await s.SendAsync(new Packet { Type = PacketTypes.ReportOk, Data = new() { ["target"] = target } });
}

// ===================== BẢN 1.6: NHẮC HẸN =====================
// Người dùng tạo nhắc hẹn trong một cuộc trò chuyện -> server lưu vào Reminders.json.
// Một luồng nền (ReminderLoopAsync) cứ 10 giây kiểm tra một lần, đến giờ thì gửi REMINDER_FIRE:
//   - scope = "all": cho mọi người trong phòng / cả hai người chat riêng (đang online)
//   - scope = "me" : chỉ người tạo
// Có lặp lại (hằng ngày / tuần / tháng) thì dời sang lần sau, không thì xóa.

async Task HandleReminderCreate(ClientSession s, Packet p)
{
    string content = p.Data.GetValueOrDefault("content", "").Trim();
    if (content.Length == 0 || content.Length > 500)
    {
        await SendError(s, "BAD_REQUEST", "Nội dung nhắc hẹn phải từ 1 đến 500 ký tự");
        return;
    }
    if (!DateTimeOffset.TryParse(p.Data.GetValueOrDefault("at", ""), out var at) || at <= DateTimeOffset.Now)
    {
        await SendError(s, "BAD_REQUEST", "Thời gian nhắc hẹn phải ở tương lai");
        return;
    }

    string room = p.Data.GetValueOrDefault("room", "").Trim();
    string to = p.Data.GetValueOrDefault("to", "").Trim();
    if (room.Length > 0)
    {
        var r = rooms.Get(room);
        if (r == null || !r.Members.ContainsKey(s.Id))
        {
            await SendError(s, "NOT_IN_ROOM", "Bạn chưa vào phòng này");
            return;
        }
        room = r.Name;
    }
    else if (to.Length == 0 || await ChatRepository.GetUsernameAsync(to) is not string toName)
    {
        await SendError(s, "USER_NOT_FOUND", "Không tìm thấy người nhận");
        return;
    }
    else to = toName;

    string repeat = p.Data.GetValueOrDefault("repeat", "none");
    if (repeat is not ("daily" or "weekly" or "monthly")) repeat = "none";

    var item = new ReminderStore.Reminder
    {
        Id = Guid.NewGuid().ToString("N")[..12],
        By = s.Username!,
        Room = room,
        To = room.Length > 0 ? "" : to,
        Content = content,
        At = at.UtcDateTime,
        Repeat = repeat,
        Scope = p.Data.GetValueOrDefault("scope", "all") == "me" ? "me" : "all"
    };
    ReminderStore.Add(item);
    Console.WriteLine($"  {item.By} tạo nhắc hẹn lúc {at.LocalDateTime:dd/MM HH:mm}: {content}");

    await SendReminder(item, PacketTypes.ReminderCreated);
}

// Gửi gói nhắc hẹn tới đúng người: "me" -> người tạo; "all" -> cả phòng / cả hai người
async Task SendReminder(ReminderStore.Reminder item, string type)
{
    var packet = new Packet
    {
        Type = type,
        Data = new()
        {
            ["id"] = item.Id,
            ["content"] = item.Content,
            ["at"] = new DateTimeOffset(item.At, TimeSpan.Zero).ToString("o"),
            ["repeat"] = item.Repeat,
            ["scope"] = item.Scope,
            ["by"] = item.By
        }
    };
    if (item.Room.Length > 0) packet.Data["room"] = item.Room;
    else
    {
        packet.Data["userA"] = item.By;
        packet.Data["userB"] = item.To;
    }

    var targets = new List<ClientSession>();
    if (item.Scope == "me" || (item.Room.Length == 0 && item.To.Equals(item.By, StringComparison.OrdinalIgnoreCase)))
    {
        if (PrivateChat.OnlineUsers.TryGetValue(item.By, out var me)) targets.Add(me);
    }
    else if (item.Room.Length > 0)
    {
        if (rooms.Get(item.Room) is { } r) targets.AddRange(r.Members.Values);
    }
    else
    {
        if (PrivateChat.OnlineUsers.TryGetValue(item.By, out var a)) targets.Add(a);
        if (PrivateChat.OnlineUsers.TryGetValue(item.To, out var b)) targets.Add(b);
    }

    foreach (var c in targets) await PrivateChat.TrySendAsync(c, packet);
}

async Task ReminderLoopAsync()
{
    while (true)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            foreach (var item in ReminderStore.TakeDue(DateTime.UtcNow))
            {
                Console.WriteLine($"  [NHẮC HẸN] {item.Content}");
                await SendReminder(item, PacketTypes.ReminderFire);
            }
        }
        catch (Exception ex) { Console.WriteLine("  Lỗi nhắc hẹn: " + ex.Message); }
    }
}

// ===================== HÀM TIỆN ÍCH =====================
string NameOf(ClientSession s) => string.IsNullOrEmpty(s.Username) ? "Ẩn danh" : s.Username;

Task SendError(ClientSession s, string code, string message) =>
    s.SendAsync(new Packet { Type = "ERROR", Data = new() { ["code"] = code, ["message"] = message } });

// Thông báo hệ thống dùng chính gói NEW_MSG nên client hiển thị được ngay
Packet SystemMsg(string room, string text) => new()
{
    Type = PacketTypes.NewMsg,
    Data = new()
    {
        ["room"] = room,
        ["msgId"] = Guid.NewGuid().ToString(),
        ["from"] = "Hệ thống",
        ["content"] = text,
        ["time"] = DateTime.Now.ToString("HH:mm")
    }
};