# Bàn giao: làm chức năng TLUBot (Trợ lý ảo) cho TLUChat

> File này dành cho người nhận việc **và** cho AI hỗ trợ code của người đó.
> Đọc hết file này trước, rồi mới mở code. Nhánh làm việc: tách từ `feature/ui-chat-main`.

---

## 1. Dự án là gì

**TLUChat** (tên code/namespace vẫn là `ViChat`) là ứng dụng nhắn tin **trong mạng LAN**, bài tập lớn môn Lập trình mạng, Nhóm 12, ĐH Thủy Lợi.

- Ngôn ngữ: **C# .NET 10**
- Client: **WPF + MVVM** (thư viện `CommunityToolkit.Mvvm`: `[ObservableProperty]`, `[RelayCommand]`), emoji màu bằng `Emoji.Wpf`
- Kết nối: **TCP** thuần (`TcpListener` / `TcpClient`), cổng **5000**
- CSDL: **SQL Server LocalDB + EF Core** (server tự tạo CSDL khi chạy lần đầu), mật khẩu băm **BCrypt**
- Đã có: đăng ký / đăng nhập, chat nhóm (phòng), chat riêng 1-1, online/offline, "Đang nhập...", "Đã xem", gửi file / ảnh (≤ 50 MB, kiểm tra SHA-256), lịch sử tin nhắn, ảnh đại diện, emoji.
- **Chưa có: TLUBot** ← việc của bạn.

### Cấu trúc thư mục

```
D:\Project_LTM\
├─ ViChat.Shared\      Thư viện dùng chung client + server
│   ├─ Packet.cs           Gói tin: { Type: string, Data: Dictionary<string,string> }
│   ├─ PacketIO.cs         Đọc/ghi gói: 4 byte độ dài (big-endian) + JSON
│   └─ PacketTypes.cs      Hằng số tên gói, mã lỗi, giới hạn
├─ ViChat.Server\      Console app
│   ├─ Program.cs          Nhận kết nối, switch theo p.Type -> gọi hàm xử lý
│   ├─ ClientSession.cs    Một client đang kết nối (Username, UserId, SendAsync)
│   ├─ PrivateChat.cs      Chat riêng 1-1, online list, typing, seen   ← SỬA Ở ĐÂY
│   ├─ RoomManager.cs, Room.cs, FileRelay.cs, AvatarService.cs
│   └─ Data\               EF Core: Entities.cs, ChatRepository.cs, AuthService.cs, DbInitializer.cs
├─ ViChat.Client\      WPF
│   ├─ Services\NetworkClient.cs   Kết nối, gửi gói, sự kiện PacketReceived (đã về luồng UI)
│   ├─ ViewModels\ChatViewModel.cs Toàn bộ logic màn chat                   ← SỬA Ở ĐÂY
│   ├─ Models\RoomItem.cs          Một dòng ở danh sách hội thoại (phòng hoặc người)
│   ├─ Models\ChatMessage.cs       Một tin nhắn (bong bóng)
│   └─ Views\ChatWindow.xaml       Giao diện màn chat                       ← SỬA Ở ĐÂY
└─ File.MD\protocol.md, database.md   Tài liệu giao thức và CSDL
```

---

## 2. Giao thức (phần liên quan)

Mọi gói đều là `Packet { Type, Data }`, `Data` **chỉ chứa chuỗi**. Danh sách lồng nhau thì đóng thành chuỗi JSON.

| Gói | Chiều | Data | Ý nghĩa |
|---|---|---|---|
| `PRIVATE_MSG` | C→S | `to`, `content` | Gửi tin riêng |
| `PRIVATE_MSG` | S→C | `from`, `to`, `content`, `msgId`, `time` (HH:mm) | Server gửi cho người nhận **và gửi bản sao cho người gửi** (client không tự thêm tin của mình) |
| `TYPING` | S→C | `from`, `isTyping` ("true"/"false") | Hiện "Đang nhập..." |
| `GET_PRIVATE_HISTORY` | C→S | `with` | Xin 50 tin gần nhất với một người |
| `PRIVATE_HISTORY` | S→C | `with`, `messages` (chuỗi JSON) | Lịch sử |
| `ONLINE_LIST` / `USER_STATUS` | S→C | `users` (cách nhau dấu phẩy) / `username`, `status` | Ai đang online |
| `ERROR` | S→C | `code`, `message` | Lỗi |

**Đã chốt trong `protocol.md` mục 2.7:** bot là **người dùng ảo trên server**, không cần gói mới:
- Client nhắn bot bằng `PRIVATE_MSG` với `to = "TLUBot"`.
- Bot trả lời bằng `PRIVATE_MSG` (`from = "TLUBot"`) **kèm thêm khóa `suggestions`** = chuỗi JSON mảng gợi ý, ví dụ `"[\"Hướng dẫn gửi file\",\"Tạo nhóm chat\"]"`.
- Bấm nút gợi ý = gửi lại `PRIVATE_MSG` với `content` là chữ trên nút.
- Bot luôn "online", gửi cho bot không bao giờ bị lỗi `USER_OFFLINE`.

---

## 3. Luồng chat riêng hiện tại (bot sẽ chen vào đây)

### Server: `PrivateChat.HandlePrivateMsgAsync(ClientSession from, Packet p)`
1. Kiểm tra có `to`, `content`; nội dung ≤ 4000 ký tự; không nhắn cho chính mình.
2. `OnlineUsers.TryGetValue(to, out var target)` → **không online thì trả lỗi `USER_OFFLINE`** ← bot sẽ bị chặn ở đây nếu không xử lý trước.
3. `ChatRepository.SavePrivateMessageAsync(from.UserId, target.UserId, content)` → trả về `msgId`.
4. Gửi `PRIVATE_MSG` cho `target`, rồi gửi bản sao cho `from`.

### CSDL
- Bảng `Messages`: tin riêng có `SenderId` + `ReceiverId` (đều là `Users.Id`). **Vì vậy bot phải có một dòng trong bảng `Users`** thì mới lưu được tin và xem lại lịch sử bằng `GET_PRIVATE_HISTORY` (code lịch sử dùng `FindUserIdAsync(username)`).
- `AuthService.RegisterAsync` / `CheckLoginAsync`: đăng ký, đăng nhập.

### Client: `ChatViewModel`
- `OnPacket(Packet p)`: `switch (p.Type)`, case `"PRIVATE_MSG"` → `AddPrivateMessage(p)` tạo `ChatMessage` rồi `AddToRoom(chat, msg)`.
- `GetOrAddUser(username)`: lấy/tạo dòng `RoomItem(isPrivate: true)` ở tab Danh bạ.
- `UpdateOnlineList(list)`: đặt `IsOnline` theo `ONLINE_LIST` (**sẽ đặt bot thành offline vì server không gửi tên bot**, cần bỏ qua bot).
- `SendMessageAsync()`: chat riêng thì gửi `PRIVATE_MSG { to, content }`.
- `OnSelectedRoomChanged`: mở chat riêng thì gọi `RequestPrivateHistory(name)`.
- `RoomItem.Subtitle`: dòng phụ "Đang hoạt động" / "Ngoại tuyến" / "Đang nhập...".
- Ảnh đại diện: `AvatarStore.For(name)` (có `Image`, `HasImage`), XAML đã phủ ảnh lên vòng tròn chữ cái.

---

## 4. Yêu cầu chức năng (theo đặc tả UC18)

1. Danh sách hội thoại có mục **"Trợ lý ảo TLUBot"** luôn **ghim trên cùng**, có nhãn nhỏ **"AI"**, trạng thái **"Luôn sẵn sàng"**.
2. Mở khung chat với bot: header hiện "Trợ lý ảo TLUBot" + "Luôn sẵn sàng". Nếu chưa có tin nào, hiện lời chào:
   "Xin chào! Mình là TLUBot. Mình có thể hướng dẫn gửi file, tạo nhóm chat hoặc kiểm tra kết nối." kèm 3 nút gợi ý: **"Hướng dẫn gửi file"**, **"Tạo nhóm chat"**, **"Kiểm tra kết nối"**.
3. Người dùng gõ câu hỏi hoặc bấm nút gợi ý → gửi `PRIVATE_MSG` tới `TLUBot`.
4. Server: **chuẩn hóa** câu hỏi (chữ thường, **bỏ dấu tiếng Việt**, bỏ khoảng trắng thừa), so khớp bảng từ khóa: chào hỏi, gửi file, gửi ảnh, tạo phòng/nhóm, nhắn riêng, đăng xuất, giờ hiện tại, thời tiết, kiểm tra kết nối, trợ giúp.
   - Khớp → câu trả lời tương ứng + gợi ý phù hợp.
   - Không khớp → "Xin lỗi, mình chưa hiểu ý bạn. Bạn có thể chọn một trong các gợi ý dưới đây." + gợi ý mặc định.
   - Thời tiết: trả lời nội dung có sẵn (mạng LAN, không gọi API ngoài).
   - Giờ hiện tại: lấy `DateTime.Now`.
5. Trước khi trả lời, bot gửi `TYPING isTyping=true` (client hiện "Đang nhập..."), chờ ~0,7 giây, gửi câu trả lời, rồi `TYPING isTyping=false`.
6. Tin giữa người dùng và bot **lưu vào bảng Messages** như tin riêng (xem lại được qua lịch sử).
7. Câu trả lời của bot hiện bên trái, **ngay dưới bong bóng có các nút gợi ý** dạng viên thuốc (viền xanh `#004B8D`).

---

## 5. Thiết kế đề xuất (làm theo để khỏi đụng code người khác)

### Shared — `PacketTypes.cs`
```csharp
public static class BotInfo
{
    public const string Username = "TLUBot";
    public const string DisplayName = "Trợ lý ảo TLUBot";
}
```

### Server
1. **File mới `ViChat.Server/TluBot.cs`** (`namespace ViChat.Server; public static class TluBot`):
   - `bool IsBot(string name)` (so sánh không phân biệt hoa thường).
   - `Task HandleAsync(ClientSession from, string content)`: lưu tin người dùng → gửi lại bản sao `PRIVATE_MSG` cho người gửi → `TYPING true` → `Task.Delay(700)` → tính câu trả lời → lưu tin bot → gửi `PRIVATE_MSG` (from = TLUBot, kèm `suggestions`) → `TYPING false`.
   - `(string reply, string[] suggestions) Answer(string question)`: bảng từ khóa.
   - `string Normalize(string s)`: `ToLowerInvariant`, bỏ dấu bằng `string.Normalize(NormalizationForm.FormD)` + bỏ ký tự `UnicodeCategory.NonSpacingMark`, đổi `đ` → `d`, gộp khoảng trắng.
   - Dùng lại `PrivateChat.MakePacket` / `PrivateChat.TrySendAsync`.
2. **Tạo tài khoản bot trong CSDL** khi server khởi động (sau `DbInitializer.Initialize()` trong `Program.cs`): nếu chưa có user `TLUBot` thì thêm (PasswordHash = BCrypt của một chuỗi ngẫu nhiên → không ai đăng nhập được). Viết hàm trong `ChatRepository` hoặc `AuthService`, ví dụ `EnsureBotUserAsync()` trả về `Id` của bot.
3. **Cấm đăng ký tên `TLUBot`** trong `AuthService.RegisterAsync`.
4. Trong `PrivateChat.HandlePrivateMsgAsync`: **ngay sau các bước kiểm tra nội dung, trước `OnlineUsers.TryGetValue(to, ...)`**:
   ```csharp
   if (TluBot.IsBot(to)) { await TluBot.HandleAsync(from, content); return; }
   ```
5. `HandleTypingAsync` / `HandleSeenAsync` khi `to` là bot: không làm gì (đã tự return vì bot không ở `OnlineUsers`).
6. File gửi cho bot: `FileRelay` tự trả lỗi "không có người nhận" vì bot không online; client nên ẩn nút gửi file/ảnh khi đang chat với bot.

### Client
1. `RoomItem`: thêm `public bool IsBot => IsPrivate && Name.Equals(BotInfo.Username, ...)`. `Subtitle` của bot luôn là "Luôn sẵn sàng"; tên hiển thị "Trợ lý ảo TLUBot".
2. `ChatViewModel` constructor: `var bot = GetOrAddUser(BotInfo.Username); bot.IsOnline = true;`. Ghim bot lên đầu: thêm `SortDescription` cho `RoomsView` (IsBot giảm dần) hoặc `Rooms.Move(...)` về vị trí 0.
3. `UpdateOnlineList` và case `USER_STATUS`: **bỏ qua bot** (không đặt bot offline).
4. `ChatMessage`: thêm `string[] Suggestions` + `bool HasSuggestions`. Trong `AddPrivateMessage`, đọc `p.Data["suggestions"]` (nếu có) bằng `JsonSerializer.Deserialize<string[]>`.
5. Lời chào: khi mở chat bot mà lịch sử rỗng, thêm một `ChatMessage` **chỉ trên máy** (không gửi server) với `From = TLUBot`, có 3 gợi ý.
6. Lệnh mới `[RelayCommand] Task SendSuggestionAsync(string text)` → gửi `PRIVATE_MSG { to = TLUBot, content = text }`.
7. `ChatWindow.xaml`:
   - Trong `DataTemplate` của tin nhắn: dưới bong bóng thêm `ItemsControl ItemsSource="{Binding Suggestions}"` (WrapPanel), mỗi nút gọi `DataContext.SendSuggestionCommand` của cửa sổ (`RelativeSource AncestorType=Window`), `CommandParameter="{Binding}"`, chỉ hiện khi `HasSuggestions`.
   - Danh sách hội thoại: nhãn "AI" nhỏ cạnh tên khi `IsBot`.
   - Ảnh đại diện bot: có thể thêm `Assets/tlubot.png` (Resource) và gọi `AvatarStore.Set("TLUBot", bytes)` lúc khởi động, hoặc giữ vòng tròn chữ "TL".

---

## 6. Quy ước khi code

- Không đổi tên/khóa của các gói đã có. Chỉ **thêm** khóa `suggestions`.
- Comment tiếng Việt, dễ hiểu cho người mới (giống code hiện tại).
- Client: chỉ sửa giao diện trong luồng UI; `NetworkClient.PacketReceived` đã chạy trên luồng UI.
- Server: mỗi client một `Task`; gửi gói bằng `TrySendAsync` để client thoát đột ngột không làm sập server.
- Dùng màu có sẵn trong `ChatWindow.xaml`: `DsPrimary` (#004B8D), `DsAccent` (#A6192E), `DsBorder`, `DsSub`...
- **Đóng tab file trong Visual Studio trước khi để công cụ khác sửa file**, nếu không VS sẽ ghi đè bản cũ khi build.
- Cập nhật `File.MD/protocol.md` mục 2.7 nếu thay đổi thiết kế.

## 7. Kiểm thử cần chạy

| # | Thao tác | Kết quả mong đợi |
|---|---|---|
| 1 | Đăng nhập | "Trợ lý ảo TLUBot" ghim đầu danh sách, nhãn AI, "Luôn sẵn sàng" |
| 2 | Mở chat bot lần đầu | Lời chào + 3 nút gợi ý |
| 3 | Bấm "Hướng dẫn gửi file" | Thấy tin của mình, "Đang nhập..." rồi câu trả lời + gợi ý mới |
| 4 | Gõ "chao ban" / "Chào bạn" | Bot chào lại (bỏ dấu vẫn khớp) |
| 5 | Gõ "mấy giờ rồi" | Trả đúng giờ hiện tại |
| 6 | Gõ "abcxyz" | Câu trả lời mặc định + gợi ý mặc định |
| 7 | Đăng xuất, đăng nhập lại, mở chat bot | Lịch sử tin với bot còn nguyên |
| 8 | Hai người cùng hỏi bot | Mỗi người chỉ nhận câu trả lời của mình |
| 9 | Đăng ký tài khoản tên "TLUBot" | Bị từ chối |
| 10 | Chat nhóm, chat riêng giữa người thật | Vẫn hoạt động như cũ |

## 8. File cần đưa cho AI đọc kèm

`File.MD/protocol.md`, `ViChat.Shared/PacketTypes.cs`, `ViChat.Server/Program.cs`, `ViChat.Server/PrivateChat.cs`, `ViChat.Server/Data/ChatRepository.cs`, `ViChat.Server/Data/AuthService.cs`, `ViChat.Server/Data/Entities.cs`, `ViChat.Client/ViewModels/ChatViewModel.cs`, `ViChat.Client/Models/RoomItem.cs`, `ViChat.Client/Models/ChatMessage.cs`, `ViChat.Client/Views/ChatWindow.xaml`.
