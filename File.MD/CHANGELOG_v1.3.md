# TLUChat – Bản 1.3: Giải thích các tính năng mới

Ngày: 30/11/2026 · Người làm: Hà · Nhánh: `feature/ui-chat-main`
Chi tiết gói tin: xem `protocol.md` mục 2.9.

---

## 0. Nguyên tắc chung (đọc phần này trước)

1. **Client ↔ Server vẫn chỉ trao đổi `Packet{Type, Data}`** như cũ. Mỗi tính năng mới = thêm vài hằng số `Type` vào `ViChat.Shared/PacketTypes.cs` + một `case` trong `switch` của `ViChat.Server/Program.cs` + một `case` trong `OnPacket` của `ChatViewModel.cs`.
2. **Không sửa cấu trúc database.** Thông tin thêm (cảm xúc, trả lời, chuyển tiếp, giờ offline) lưu vào 2 file JSON cạnh server (`MessageExtras.json`, `LastSeen.json`) → không phải chạy migration, máy bạn nào pull về cũng chạy được ngay.
   - Lý do: thêm cột vào bảng `Messages` thì phải tạo migration mới; nếu máy nào quên cập nhật, `Migrate()` sẽ báo lỗi.
3. **Thu hồi** thì có sửa dữ liệu DB nhưng chỉ sửa giá trị (không đổi cấu trúc): `Content` = "Tin nhắn đã được thu hồi", `MessageType` = "recalled".
4. Mọi thao tác trên một tin (trả lời, thả cảm xúc, chuyển tiếp, sao chép, thu hồi, xóa) đều đi qua **một sự kiện chung** `ChatMessage.ActionRequested` → `ChatViewModel.OnMessageAction(...)` xử lý. Nhờ vậy nút trong giao diện chỉ cần gọi lệnh của chính tin nhắn đó.

---

## 1. Nhắc tên người dùng trong phòng (@mention)

- **Dùng:** trong phòng gõ `@` → hiện danh sách thành viên → bấm chọn → chèn `@ten `. Người bị nhắc thấy tin có **viền đỏ** và được thông báo kể cả khi đã tắt thông báo thường.
- **Cách làm:**
  - `ChatViewModel.UpdateMentionSuggestions()` dùng Regex `(?:^|\s)@([\p{L}\p{N}_.\-]*)$` để bắt đoạn `@...` ở cuối ô nhập, lọc theo danh sách thành viên `_roomMemberNames` (lấy từ gói `ROOM_MEMBERS`).
  - `PickMention` thay đoạn đang gõ bằng tên đầy đủ.
  - `IsMentioningMe(content)` kiểm tra tin có chứa `@<tên mình>` → `ChatMessage.MentionsMe = true` → trigger XAML tô viền.
- **Không cần gói mới:** @tên chỉ là chữ trong nội dung, client tự nhận ra.
- **File:** `ChatViewModel.cs`, `ChatMessage.cs`, `ChatWindow.xaml` (Popup gợi ý dưới ô nhập).

## 2. Thu hồi / xóa tin nhắn

| | Thu hồi | Xóa ở phía tôi |
|---|---|---|
| Ai làm được | Chỉ người gửi | Ai cũng được |
| Ảnh hưởng | Mọi người đều thấy "Tin nhắn đã được thu hồi" | Chỉ máy mình ẩn tin |
| Lưu ở đâu | Database (server) | `%AppData%\ViChat\hidden_<tên>.json` (client) |
| Gói tin | `RECALL_MSG` → `MSG_RECALLED` | Không có |

- **Luồng thu hồi:** chuột phải tin → "Thu hồi" → hỏi xác nhận → gửi `RECALL_MSG{msgId}` → server `HandleRecallMsg` kiểm tra đúng người gửi → `ChatRepository.RecallAsync` sửa DB → gửi `MSG_RECALLED{msgId}` cho cả phòng (hoặc 2 người chat riêng) → client `OnMessageRecalled` đổi tin thành chữ nghiêng xám.
- **File:** Server `Program.cs` (HandleRecallMsg, SendToConversation), `ChatRepository.cs` (RecallAsync, GetMessageInfoAsync); Client `ChatViewModel.cs`, `ChatMessage.cs` (IsRecalled), `HiddenMessageStore.cs` (mới).

## 3 & 7. Thả biểu tượng cảm xúc (reaction)

> Yêu cầu số 3 và số 7 là **cùng một tính năng**, nên làm một lần.

- **Dùng:** rê chuột vào tin → thanh 👍 ❤️ 😆 😮 😢 😡 hiện ra → bấm. Dưới tin hiện "viên" `👍 2`; rê vào xem ai đã thả; bấm lại đúng cảm xúc đó để bỏ.
- **Quy tắc:** mỗi người 1 cảm xúc / tin (giống Messenger). Chọn cảm xúc khác thì thay cái cũ.
- **Luồng:** `REACT{msgId, emoji}` → server `HandleReact` kiểm tra người gửi có quyền xem tin (`CanAccess`) → `MessageExtrasStore.ToggleReaction` → gửi `REACTIONS{msgId, reactions}` (JSON `{"👍":["an","binh"]}`) cho cả cuộc trò chuyện → client `OnReactions` → `ChatMessage.SetReactions` tạo các `ReactionChip`.
- **File:** Server `ServerStores.cs` (mới), `Program.cs`; Client `ExtraModels.cs` (ReactionChip), `ChatMessage.cs`, `ChatWindow.xaml` (ActionLeft/ActionRight, ReactionsBar).

## 4. Chế độ sáng / tối

- **Dùng:** Cài đặt → tích "Chế độ tối". Lần sau mở app vẫn nhớ.
- **Cách làm:** các màu trong `ChatWindow.xaml` đổi từ `StaticResource` sang **`DynamicResource`** (Static = lấy màu 1 lần lúc mở; Dynamic = tự cập nhật khi màu đổi). `ChatWindow.xaml.cs → ApplyTheme(dark)` thay 12 màu `Ds*` theo bảng `Palette`.
- **Lưu:** `AppSettings.DarkMode` trong `SettingsService.cs`. Sửa `LoginViewModel` để khi lưu IP/tên đăng nhập không xóa mất cài đặt này.
- **File:** `ChatWindow.xaml`, `ChatWindow.xaml.cs`, `SettingsService.cs`, `LoginViewModel.cs`, `ChatViewModel.cs` (IsDarkMode).

## 5. Thông báo khi có tin nhắn mới

- **Khi nào báo:** tin của người khác, đến cuộc trò chuyện **không đang mở**, hoặc cửa sổ app đang bị ẩn / thu nhỏ.
- **Báo thế nào:**
  1. Khung nhỏ góc dưới phải (tên + nội dung), tự ẩn sau 5 giây, bấm vào thì mở đúng cuộc trò chuyện.
  2. Nếu cửa sổ không được chọn: **nháy nút trên thanh taskbar** (gọi hàm Windows `FlashWindowEx` trong `user32.dll`) + phát tiếng "ting".
- **Tắt / bật:** Cài đặt → "Thông báo khi có tin nhắn mới" (tin @nhắc tên mình vẫn báo).
- **File:** `ChatViewModel.cs` (Notify, `_toastTimer`), `ChatWindow.xaml.cs` (OnNotificationRequested, FLASHWINFO), `ChatWindow.xaml` (khung toast).

## 6. Tìm kiếm theo nội dung tin nhắn

- **Dùng:** gõ vào ô "Tìm kiếm" ở cột giữa. Từ 2 ký tự trở lên → hiện bảng "Tin nhắn có chứa từ khóa" (ai nói, ở phòng / chat riêng nào, lúc nào). Bấm vào kết quả → mở cuộc trò chuyện đó.
- **Luồng:** chờ người dùng ngừng gõ 0,4 giây (`_searchTimer`, tránh gửi mỗi phím) → `SEARCH_MSG{query}` → server `ChatRepository.SearchAsync` dùng `Contains` trên DB, **chỉ tìm trong phòng mình là thành viên và chat riêng của mình** (bảo mật), bỏ tin đã thu hồi, tối đa 30 kết quả → `SEARCH_RESULT`.
- **File:** Server `ChatRepository.cs`, `Program.cs`; Client `ChatViewModel.cs` (OnSearchTextChanged, OnSearchResult, OpenSearchResult), `ExtraModels.cs` (SearchResultItem).

## 8. Chuyển tiếp tin nhắn

- **Dùng:** rê chuột → ↪ (hoặc chuột phải → Chuyển tiếp) → bảng chọn phòng / người → "Gửi". Tin đến nơi có nhãn "↪ Đã chuyển tiếp".
- **Cách làm:** client gửi lại nội dung như tin thường (`SEND_MSG` / `PRIVATE_MSG`) kèm `forwarded=true`; ảnh / file thì gửi lại file đã lưu trên máy. Server lưu cờ vào `MessageExtras.json`.
- **File:** `ChatViewModel.cs` (ForwardToAsync, ForwardTargets), `MessageFeatures.cs` (mới), `ChatWindow.xaml` (lớp phủ chọn nơi gửi).

## 9. Phản hồi (trả lời) tin nhắn

- **Dùng:** rê chuột → ↩ → trên ô nhập hiện "↩ Đang trả lời X" (✕ để hủy) → gửi. Tin mới có khối trích dẫn tin gốc phía trên.
- **Luồng:** client gửi thêm `replyTo=<msgId>` → server `MessageFeatures.ResolveReplyAsync` tra tin gốc trong DB (lấy người gửi + 80 ký tự đầu) → `MessageFeatures.Apply` lưu lại và gắn `replyFrom`, `replyText` vào gói gửi đi. Server tự tra nên client không giả mạo được nội dung trích dẫn.
- **File:** `MessageFeatures.cs`, `Program.cs` (HandleSendMsg), `PrivateChat.cs`, `ChatRepository.cs` (HistoryItem có thêm trường), `ChatMessage.cs` (HasReply, ReplyHeader).

---

## Sửa chức năng

### A. Xóa thành viên khỏi phòng

- **Dùng:** trong phòng → nút "👥 Thành viên" trên header → danh sách (ảnh, tên, Quản trị viên / Thành viên, chấm online). Quản trị viên thấy nút **"Xóa"** cạnh từng người.
- **Luồng:** `KICK_MEMBER{room, username}` → server `HandleKickMember`: kiểm tra người gửi là admin **trong DB** (`IsRoomAdminAsync`), không tự xóa mình → `RemoveMemberAsync` → nếu người bị xóa đang online: rút khỏi phòng + gửi `KICKED` (bên đó hiện thông báo, chuyển ra khỏi phòng) → gửi tin hệ thống "X đã bị Y mời khỏi phòng" → gửi lại `ROOM_MEMBERS` mới cho cả phòng.
- **Lưu ý:** phòng đang là phòng công khai, người bị xóa vẫn có thể tự vào lại.

### B. "Hoạt động x phút trước" thay cho "Ngoại tuyến"

- **Hiển thị:** danh sách và header chat riêng ghi "Hoạt động 5 phút trước" / "2 giờ" / "3 ngày". Ảnh đại diện người vừa offline (dưới 1 ngày) có nhãn xanh nhỏ "5 phút" giống Messenger.
- **Cách làm:**
  - Server ghi giờ thoát vào `LastSeen.json` (`LastSeenStore.MarkOffline`) khi người dùng thoát, gửi kèm `lastSeen` trong `USER_STATUS`.
  - Lúc đăng nhập, server gửi `LAST_SEEN_LIST` (giờ thoát của mọi người).
  - Client `RoomItem.Ago()` đổi khoảng thời gian thành chữ; `_lastSeenTimer` cứ 30 giây làm mới chữ một lần.
- **File:** `ServerStores.cs`, `PrivateChat.cs`, `RoomItem.cs`, `ChatViewModel.cs`.

### C. Bấm ảnh đại diện để xem to, phóng to được

- **Dùng:** bấm ảnh đại diện ở tin nhắn, header, hoặc trong Cài đặt → nền tối, ảnh to giữa màn hình. **Lăn chuột** hoặc nút +/− để phóng 0,5×–4×; bấm nền / ✕ / **Esc** để đóng.
- **Cách làm:** `ScaleTransform` gắn với `ZoomScale` trong ViewModel. Đổi ảnh đại diện giờ lưu **JPEG 512×512** (trước là 128×128 PNG, phóng to sẽ vỡ) → `AvatarStore.MakeAvatarJpeg`. Ảnh cũ vẫn hiển thị được; nên đổi lại ảnh để nét hơn.
- **File:** `ChatWindow.xaml` (lớp AvatarZoomLayer), `ChatWindow.xaml.cs` (AvatarZoom_MouseWheel), `ChatViewModel.cs` (ShowAvatar, ZoomIn/Out), `AvatarStore.cs`.

---

## Danh sách file thay đổi

| Project | File | Mới / Sửa |
|---|---|---|
| Shared | `PacketTypes.cs` | Sửa – thêm 9 hằng số gói tin (dùng thêm 2 gói có sẵn `ROOM_MEMBERS`, `KICK_MEMBER`) |
| Server | `ServerStores.cs` | **Mới** – MessageExtrasStore, LastSeenStore |
| Server | `MessageFeatures.cs` | **Mới** – xử lý trả lời / chuyển tiếp |
| Server | `Program.cs` | Sửa – 5 case mới + các hàm Handle... |
| Server | `PrivateChat.cs` | Sửa – lastSeen, trả lời trong chat riêng |
| Server | `Data/ChatRepository.cs` | Sửa – thu hồi, tìm kiếm, thành viên, lịch sử có thêm trường |
| Client | `Models/ChatMessage.cs` | Sửa – lệnh trên từng tin, cảm xúc, thu hồi |
| Client | `Models/ExtraModels.cs` | **Mới** – ReactionChip, MemberItem, SearchResultItem |
| Client | `Models/RoomItem.cs` | Sửa – LastSeen, "Hoạt động x phút trước" |
| Client | `Models/AvatarStore.cs` | Sửa – ảnh JPEG 512 |
| Client | `Services/SettingsService.cs` | Sửa – DarkMode, Notifications |
| Client | `Services/HiddenMessageStore.cs` | **Mới** – "xóa ở phía tôi" |
| Client | `ViewModels/ChatViewModel.cs` | Sửa – xử lý tất cả tính năng |
| Client | `ViewModels/LoginViewModel.cs` | Sửa – giữ cài đặt khi lưu |
| Client | `Views/ChatWindow.xaml` | Sửa – giao diện mới |
| Client | `Views/ChatWindow.xaml.cs` | Sửa – chế độ tối, nháy taskbar, Esc, lăn chuột |

## Hạn chế còn lại (nói trước với thầy nếu bị hỏi)

- Tin file / ảnh **vừa gửi** chưa có `msgId` từ server nên chưa thả cảm xúc / trả lời / thu hồi được; tải lại (vào lại phòng) là được.
- Tìm kiếm mở đúng cuộc trò chuyện nhưng chưa cuộn tới đúng tin.
- Emoji trong **ô nhập** vẫn hiện đen trắng (giới hạn của ô TextBox WPF); trong bong bóng tin thì có màu.
- Server phải chạy bản mới thì client mới dùng được các tính năng này: **khởi động lại server và mọi client**.

---

## Bổ sung: TLUBot – Trợ lý ảo (code của nhóm, nhánh `feature-vibot`, ghép vào ngày 07/12/2026)

- **Bot chạy trên server**, kiểu trả lời theo luật (rule-based), không gọi dịch vụ ngoài.
  - Người dùng nhắn `PRIVATE_MSG` tới `TLUBot` → server **không** chuyển cho ai, gọi `TluBot.HandleAsync`.
  - `TluBot.HandleAsync` gửi lần lượt: bản sao tin người dùng → `TYPING true` → câu trả lời (kèm `suggestions` = JSON 10 câu hỏi) → `TYPING false`.
  - Tin của bot **không lưu CSDL**; `msgId` là Guid nên client không cho thả cảm xúc / trả lời / thu hồi.
- **Cách bot hiểu câu hỏi** (`TluBot.Answer`):
  1. Chuẩn hóa: chữ thường, bỏ dấu tiếng Việt, bỏ dấu câu.
  2. Khớp **nguyên câu** với 10 câu hỏi gợi ý (khi bấm nút).
  3. Không khớp thì tìm **từ khóa** không dấu (khi tự gõ), so theo từng từ nên "hi" không khớp trong "nhin".
  4. Vẫn không khớp thì trả lời mặc định.
- **Client:** TLUBot luôn online, ghim đầu tab Mọi người, ảnh robot. Mở ra hiện lời chào + 10 nút câu hỏi; chỉ tin mới nhất của bot có nút.

| Project | File | Mới / Sửa |
|---|---|---|
| Shared | `PacketTypes.cs` | Sửa – thêm lớp `BotInfo` (tên `TLUBot`, tên hiển thị, 10 câu hỏi) |
| Server | `TluBot.cs` | **Mới** – luật trả lời; cập nhật câu [8], [9] theo tính năng bản 1.3 |
| Server | `PrivateChat.cs` | Sửa – tin gửi `TLUBot` thì chuyển cho bot |
| Client | `RoomItem.cs`, `ChatMessage.cs` | Sửa – `IsBot`, `DisplayName` / `DisplayFrom`, `Suggestions` |
| Client | `ChatViewModel.cs` | Sửa – ghim bot, lời chào, đọc `suggestions`, lệnh `SendSuggestion`, không gửi "đang nhập" / file cho bot |
| Client | `ChatWindow.xaml` | Sửa – ảnh robot, tên hiển thị, nút câu hỏi gợi ý dưới tin bot |
| Client | `Assets/tlubot.png`, `ViChat.Client.csproj` | **Mới** / Sửa – ảnh bot |
