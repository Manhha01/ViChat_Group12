# TLUChat – Bản 1.4: Giải thích các tính năng mới

Ngày: 07/12/2026 · Người làm: Hà
Chi tiết gói tin: xem `protocol.md` mục 2.10.
Áp dụng cho **cả hai bản**: bản chính (WPF, `D:\Project_LTM`) và bản web (Blazor, `D:\TLUChat_Web`). Hai bản dùng **chung một server** nên phần server chỉ viết một lần rồi chép sang.

---

## 0. Nguyên tắc chung (giữ như bản 1.3)

1. Mỗi tính năng mới = thêm vài hằng số `Type` trong `ViChat.Shared/PacketTypes.cs` + một `case` trong `switch` của `ViChat.Server/Program.cs` + xử lý ở client (`ChatViewModel.cs` bên WPF, `ChatStore.cs` bên web).
2. **Không sửa cấu trúc CSDL, không cần migration.** Dữ liệu thêm lưu thành file JSON cạnh server, giống `MessageExtras.json` của bản 1.3:
   - `OfflineQueue.json`: hộp thư chờ.
   - `Pins.json`: tin đang ghim.
   - Thư mục `RoomAvatars/`: ảnh nhóm.

---

## 1. Nhắn cho người đang offline (server làm trung gian giữ hộ tin)

**Ý tưởng (store-and-forward):** server giống bưu điện. Người nhận vắng nhà thì bưu điện giữ thư, khi họ về thì giao.

**Luồng chạy:**

1. A nhắn cho B, lúc này B đang offline.
   - Trước đây server báo lỗi `USER_OFFLINE`.
   - Giờ `PrivateChat.HandleOfflineMsgAsync` làm 3 việc:
     - Kiểm tra B có tài khoản.
     - Lưu tin vào bảng `Messages`.
     - Ghi Id tin vào **hộp thư chờ** `OfflineQueueStore` (file `OfflineQueue.json`).
2. Server gửi lại cho A bản sao tin, kèm `pending = "true"`. Bong bóng của A hiện dòng **"Đã gửi · chờ người nhận online"**.
3. B đăng nhập, mở cửa sổ chat. Client B gửi `GET_OFFLINE`, server (`Program.HandleGetOffline`) trả về:
   - `PEER_LIST`: những người B từng nhắn riêng. Tab "Mọi người" hiện lại các cuộc trò chuyện cũ, kể cả với người đang offline.
   - `OFFLINE_MSGS`: mọi tin trong hộp thư chờ của B. Giao xong thì xóa khỏi hộp thư. B thấy số tin chưa đọc và thông báo "Bạn có N tin nhắn mới nhận được trong lúc offline".
4. Nếu A còn online, server gửi `DELIVERED` cho A. Dòng "chờ người nhận online" trên bong bóng của A biến mất.

**Gửi file cho người offline cũng được:**

- `FindFileRecipients` trả mảng rỗng (thay vì `null`) khi người nhận có tài khoản nhưng đang offline. Server vẫn nhận và lưu file.
- Sau khi lưu vào CSDL (`AfterFileSaved`), tin file được xếp vào hộp thư chờ.

**Vì sao client phải tự xin bằng `GET_OFFLINE`:** nếu server gửi ngay lúc đăng nhập thì cửa sổ chat có thể chưa mở xong và gói tin bị mất. Để client xin khi đã sẵn sàng thì chắc chắn nhận được.

**File đã sửa:**
- `PrivateChat.cs`
- `Program.cs`: `HandleGetOffline`, `FindFileRecipients`, `AfterFileSaved`
- `ServerStores.cs`: `OfflineQueueStore`
- `ChatRepository.cs`: `GetMessagesByIdsAsync`, `GetPrivatePeersAsync`, `UserExists`, `GetUsernameAsync`
- Client: `OnOfflineMessages`, `OnPeerList`, `OnDelivered`

## 2. Tìm người bằng @tên (giống Telegram)

- **Dùng:** gõ `@` + tên vào ô tìm kiếm, ví dụ `@an`. Hiện mục **"Người dùng"** gồm mọi tài khoản có tên đăng nhập hoặc tên hiển thị chứa từ khóa (kể cả người offline). Bấm vào một người để mở chat riêng. Họ offline thì tin vẫn gửi được nhờ mục 1.
- **Gói tin:** `SEARCH_USER { query }` → `USER_RESULT { users = JSON }`. Server tìm trong bảng `Users` (`ChatRepository.SearchUsersAsync`), tối đa 10 người. Ai có tên bắt đầu bằng từ khóa thì xếp lên trước.
- Gõ chữ thường (không có `@`) thì vẫn tìm theo **nội dung tin nhắn** như bản 1.3.
- Phần kết bạn (gửi / chấp nhận lời mời) **chưa làm**. Bản này chọn cách tìm `@tên` kiểu Telegram: tìm thấy là nhắn được ngay.

## 3. Ghim tin nhắn

- **Dùng:**
  - Bản chính: chuột phải vào tin → **"📌 Ghim tin nhắn"**.
  - Bản web: rê chuột vào tin → nút ghim.
  - Thanh **"Tin nhắn đã ghim"** hiện dưới header: bấm để cuộn tới tin, bấm ✕ để bỏ ghim.
- Mỗi cuộc trò chuyện ghim **1 tin**. Ghim tin mới thì thay tin cũ.
- **Gói tin:** `PIN_MSG { msgId, pin }` → server kiểm tra quyền (`CanAccess`: đang ở trong phòng / là 1 trong 2 người chat riêng) → lưu `PinStore` → gửi `PINNED` cho cả cuộc trò chuyện.
  - Phòng còn nhận thêm tin hệ thống "X đã ghim một tin nhắn".
- Mở lại phòng: gói `HISTORY` / `PRIVATE_HISTORY` có thêm khóa `pinned`, nên thanh ghim vẫn còn.
- Tin đang ghim mà bị **thu hồi** thì server tự bỏ ghim.
- **File đã sửa:**
  - Server: `Program.cs` (`HandlePinMsg`, `PinnedPacket`), `ServerStores.cs` (`PinStore`).
  - Bản chính: `RoomItem.cs` (`PinnedMsgId`, `PinnedText`), `ChatWindow.xaml` (thanh ghim), `ChatWindow.xaml.cs` (`ScrollToMessage`).
  - Bản web: `Chat.razor` (`.pin-bar`), `app.js` (`scrollToMsg`).

## 4. Đổi ảnh nhóm

- **Dùng:** vào phòng → nút **"Ảnh nhóm"** trên header → chọn ảnh. Ảnh được cắt vuông và nén JPEG giống ảnh đại diện. Ảnh hiện ở danh sách phòng, header, và khi bấm vào để xem phóng to.
- **Gói tin:** `SET_ROOM_AVATAR { room, image }`. Server kiểm tra người gửi đang ở trong phòng, ảnh là PNG/JPEG ≤ 200 KB, rồi lưu vào `RoomAvatars/`. Sau đó:
  - Gửi `ROOM_AVATAR` cho mọi người online.
  - Gửi tin hệ thống "X đã đổi ảnh nhóm".
  - `GET_AVATARS` cũng trả ảnh nhóm, nên người mới đăng nhập thấy ngay.
- Tên file ảnh nhóm = mã HEX của tên phòng, vì tên phòng có dấu tiếng Việt và dấu cách nên không dùng thẳng làm tên file được.
- Ở client, ảnh nhóm dùng khóa `"#tên phòng"` để không trùng với ảnh đại diện của người có cùng tên (`RoomItem.AvatarKey`, `Conversation.AvatarKey`).

## 5. Sửa lỗi gửi ảnh / file chỉ hiện chữ

| Trước | Sau |
|---|---|
| Ảnh / file trong **lịch sử** chỉ hiện thẻ "File cũ, đang lưu trên server", không mở được | Ảnh dưới 5 MB **tự tải và hiện luôn**. File thì bấm vào bong bóng (web: nút ⬇) để tải về |
| Người nhận offline không bao giờ thấy được file | Nhận qua hộp thư chờ, rồi tải như trên |
| Gửi xong bong bóng còn dòng chữ "Đã gửi" | Bỏ dòng chữ. Ảnh hiện gọn, huy hiệu SHA-256 đã đủ báo thành công |
| File vừa gửi chưa có `msgId` nên không thả cảm xúc / trả lời / ghim được | Server báo `FILE_SAVED { fileId, msgId }` sau khi lưu CSDL, nên các nút dùng được ngay |

**Cách tải lại file cũ (`FILE_GET`):**

1. Client gửi `FILE_GET { msgId }`.
2. Server (`HandleFileGet`) kiểm tra quyền, đọc đường dẫn file trong cột `StoredPath`.
3. Server gửi lại bằng **chính `FileSender`** (FILE_START → FILE_CHUNK 64 KB → FILE_END). FILE_START có `targetType = "download"` và `msgId`.
4. Client gắn dữ liệu vào **đúng bong bóng có sẵn**, không tạo bong bóng mới. `FileReceiver` vẫn **kiểm tra SHA-256**, nên file tải lại cũng được xác thực toàn vẹn.

## 6. TLUBot nằm ở danh sách Phòng (bản chính)

- Trước: TLUBot ghim đầu tab "Mọi người", lẫn với chat riêng.
- Sau: TLUBot ghim đầu tab **"Phòng"**, giống bản web.
- Cách làm: thêm `RoomItem.IsInPeopleTab = IsPrivate && !IsBot`. Bộ lọc danh sách, chọn tab, đếm số tin riêng chưa đọc và mở thông báo đều dùng thuộc tính này thay cho `IsPrivate`.
- Bên trong TLUBot vẫn là "chat riêng với người dùng ảo" (gói `PRIVATE_MSG` tới `TLUBot`). Chỉ đổi **chỗ hiển thị**, không đổi giao thức.

---

## 7. Danh sách file đã sửa

| File | Bản | Thay đổi |
|---|---|---|
| `ViChat.Shared/PacketTypes.cs` | cả hai | 12 loại gói mới + `FileKinds.TargetDownload` |
| `ViChat.Server/Program.cs` | cả hai | 5 case mới, `HandleGetOffline`, `HandleSearchUser`, `HandlePinMsg`, `HandleSetRoomAvatar`, `HandleFileGet`, `AfterFileSaved`; lịch sử kèm `pinned`; thu hồi thì bỏ ghim |
| `ViChat.Server/PrivateChat.cs` | cả hai | `HandleOfflineMsgAsync` |
| `ViChat.Server/ServerStores.cs` | cả hai | `OfflineQueueStore`, `PinStore`, `PinInfo` |
| `ViChat.Server/AvatarService.cs` | cả hai | `SaveRoom`, `GetAllRooms` |
| `ViChat.Server/Data/ChatRepository.cs` | cả hai | `SaveFileMessageAsync` trả về Id, 6 hàm truy vấn mới |
| `ViChat.Client/ViewModels/ChatViewModel.cs` | chính | Xử lý gói mới, tìm @tên, ghim, ảnh nhóm, tải file, TLUBot sang tab Phòng |
| `ViChat.Client/Models/ChatMessage.cs` | chính | `MsgId` đổi được, lệnh `Pin` / `Download`, `CanDownload` |
| `ViChat.Client/Models/RoomItem.cs` | chính | `AvatarKey`, `IsInPeopleTab`, `PinnedMsgId` / `PinnedText` |
| `ViChat.Client/Models/ExtraModels.cs` | chính | `UserResultItem` |
| `ViChat.Client/Views/ChatWindow.xaml` (+ `.cs`) | chính | Mục "Người dùng", thanh ghim, nút "Ảnh nhóm", menu Ghim / Tải về, cuộn tới tin ghim |
| `TLUChat.WebClient/Services/ChatStore.cs` | web | Giống `ChatViewModel` |
| `TLUChat.WebClient/Models/ChatModels.cs` | web | `PinnedMsgId`, `AvatarKey`, `CanDownload`, `UserHit` |
| `TLUChat.WebClient/Components/Pages/Chat.razor` (+ `.cs`) | web | Mục "Người dùng", thanh ghim, nút ghim / tải về, "Ảnh nhóm" |
| `wwwroot/js/app.js`, `wwwroot/css/app.css` | web | `scrollToMsg`, `pickAvatar(callback)`, CSS thanh ghim |

---

## 8. Bổ sung (08/12/2026): tìm tin trong cuộc trò chuyện, ngôn ngữ, hỗ trợ

### 8.1. Tìm tin nhắn trong cuộc trò chuyện (giống Zalo)
- **Dùng:** bấm kính lúp ở header, hoặc nhấn **Ctrl+F**. Hiện ô tìm dưới header, gõ chữ cần tìm.
- Tin khớp có **viền vàng**. Tin đang xem có viền đậm, phát sáng và được cuộn tới.
- Ô tìm hiện "2/5". Nút ▲ hoặc **Enter** đi tới tin cũ hơn. Nút ▼ hoặc **Shift+Enter** đi tới tin mới hơn. **Esc** để đóng.
- Phạm vi: chỉ tìm trong các tin đã tải của cuộc trò chuyện (50 tin gần nhất + tin mới).
  - Muốn tìm trong toàn bộ lịch sử trên server thì dùng ô tìm kiếm bên trái (gói `SEARCH_MSG`, có từ bản 1.3).
  - Chỉ làm ở client, **không thêm gói tin mới**.
- **File đã sửa:**
  - Bản chính: `ChatViewModel.cs` (`RunChatSearch`, `ChatSearchPrev/Next`), `ChatMessage.cs` (`IsSearchHit`, `IsCurrentHit`), `ChatWindow.xaml` (ô tìm + viền vàng).
  - Bản web: `Chat.razor(.cs)`, `app.js` (bắt phím Ctrl+F).

### 8.2. Ngôn ngữ: Tiếng Việt / English
- **Dùng:** Cài đặt → Ngôn ngữ. Chữ trên giao diện đổi ngay, không cần mở lại app. Lựa chọn được ghi nhớ:
  - Bản chính: lưu trong `settings.json`.
  - Bản web: lưu trong `localStorage`.
- **Cách làm ở bản chính (WPF):**
  - Mọi chữ cố định đưa vào 2 file từ điển `Lang/Strings.vi.xaml` và `Lang/Strings.en.xaml`, mỗi chữ một khóa `S.xxx`.
  - Giao diện dùng `{DynamicResource S.xxx}`.
  - `LanguageService.Apply("en")` thay file từ điển trong `App.Resources`, nên mọi chỗ dùng `DynamicResource` tự đổi chữ.
  - Chữ ghép bằng code (vd. "Hoạt động 5 phút trước") lấy qua `LanguageService.T/F`.
- **Cách làm ở bản web:** lớp `Lang` (`Services/Lang.cs`, mỗi người dùng một đối tượng) chứa cùng bộ khóa. Razor dùng `@L["Logout"]`.
- **Không dịch:**
  - Nội dung tin nhắn.
  - Tin hệ thống do server gửi ("X đã vào phòng"...).
  - Câu trả lời của TLUBot.
  - Màn hình đăng nhập.

### 8.3. Hỗ trợ (giống menu Hỗ trợ của Zalo)
- Cài đặt → Hỗ trợ có 3 mục:
  - **Thông tin phiên bản:** TLUChat 1.4, nhóm 12, tính năng chính.
  - **Liên hệ:** địa chỉ, email, điện thoại.
  - **Phím tắt:** Enter, Shift+Enter, Ctrl+F, Esc, @.
- Mỗi mục mở trong một hộp nổi.
- Bản chính có thêm nút **Thoát** (đóng hẳn app và ngắt kết nối gọn gàng).

---

## 9. Bản 1.5 (14/12/2026, chỉ bản web): Danh bạ kiểu Zalo, bạn bè, menu hội thoại

Server dùng chung nên đã cập nhật ở cả hai thư mục. Bản chính (WPF) chưa dùng các gói mới, chạy như cũ.

### 9.1. Bạn bè + lời mời kết bạn
- **Gói tin mới:**
  - Client gửi lên: `GET_FRIENDS`, `FRIEND_REQUEST {to}`, `FRIEND_RESPOND {from, accept}`, `FRIEND_CANCEL {to}`, `FRIEND_REMOVE {user}`.
  - Server trả về: `FRIEND_STATE {friends, incoming, outgoing, event, who}`.
- **Lưu trữ:** server lưu trong `Friends.json` (`FriendStore`).
- **Quy tắc:**
  - A gửi lời mời cho B, mà B cũng đã gửi lời mời cho A, thì hai người thành bạn luôn.
  - Mỗi lần có thay đổi, server gửi `FRIEND_STATE` mới cho **cả hai người** (nếu đang online). Người nhận lời mời thấy ngay thông báo và con số trên nút Danh bạ.
- **Chỗ kết bạn trên giao diện:**
  - Kết quả tìm `@tên`: nút Kết bạn / Thu hồi / Đồng ý / nhãn "Bạn bè".
  - Thanh gợi ý trong chat riêng với người chưa là bạn.
  - Trang "Lời mời kết bạn".

### 9.2. Tab Danh bạ (giống Zalo)
- Cột trái có 3 mục: **Danh sách bạn bè**, **Danh sách nhóm**, **Lời mời kết bạn** (có số lời mời mới).
- Khung lớn bên phải hiện nội dung của mục đang chọn:
  - **Bạn bè:** xếp A–Z, chia nhóm theo chữ cái đầu, có ô lọc. Mỗi người có nút Nhắn tin và Hủy kết bạn.
  - **Nhóm:** mọi phòng, nút Nhắn tin / Vào nhóm, và nút Tạo nhóm.
  - **Lời mời:** "Đã nhận" (Đồng ý / Từ chối) và "Đã gửi" (Thu hồi).
- Tab **Chat** giờ chứa **mọi hội thoại** (nhóm + chat riêng) như Zalo:
  - Hội thoại đã ghim ở trên.
  - Còn lại xếp theo tin mới nhất.

### 9.3. Menu hội thoại (chuột phải hoặc nút "..." trên mỗi dòng)
- **Ghim / Bỏ ghim hội thoại.**
- **Tắt thông báo:** trong 1 giờ, 4 giờ, đến 8:00 sáng, hoặc cho đến khi được mở lại.
  - Không bật thông báo cho hội thoại này.
  - Số tin chưa đọc đổi sang màu xám và không cộng vào số trên nút Chat.
- **Ẩn trò chuyện:** bỏ khỏi danh sách. Hiện lại khi gõ tìm tên hoặc khi có tin mới.
- **Xóa hội thoại:** xóa tin phía mình.
  - Lưu mốc Id tin cuối, nên lần tải lịch sử sau cũng không hiện lại các tin đã xóa.
  - Người khác vẫn thấy tin.
- **Báo xấu:** chọn lý do (Nội dung nhạy cảm / Làm phiền / Lừa đảo / Khác) và mô tả thêm.
  - Gói `REPORT`, server ghi vào `Reports.json` và in ra console.
  - Server trả `REPORT_OK`.
- Các cài đặt ghim / tắt thông báo / ẩn / xóa được lưu **trên server** qua gói `GET_PREFS` / `SAVE_PREFS` / `PREFS` (file `ConvPrefs.json`), nên mở trình duyệt khác vẫn giữ nguyên.
- Không làm "Phân loại" và "Đánh dấu chưa đọc" (theo yêu cầu).

---

## 10. Bản 1.6 (15/12/2026, bản web): nhắc hẹn, Cloud của tôi, giao diện theo ảnh mẫu

### 10.1. Tạo nhắc hẹn (giống Zalo)
- **Dùng:** thanh nhập → nút **"..."** → **Tạo nhắc hẹn**. Hộp thoại gồm:
  - Nội dung.
  - Kiểu nhắc hẹn: **Tất cả** hoặc **Chỉ mình tôi**.
  - Chọn nhanh thời gian: 15 phút nữa, 30 phút nữa, 9:00 ngày mai, Khác.
  - Chọn ngày giờ.
  - Lặp lại: không, hằng ngày, hằng tuần, hằng tháng.
- **Gói tin:** `REMINDER_CREATE` → server lưu `Reminders.json` → gửi `REMINDER_CREATED` (hội thoại hiện dòng "⏰ X đã tạo nhắc hẹn...").
- **Luồng nền** `ReminderLoopAsync` trên server cứ 10 giây kiểm tra một lần. Đến giờ thì gửi `REMINDER_FIRE`:
  - Hội thoại hiện "⏰ Nhắc hẹn: ...", có thông báo.
  - Kiểu **"Tất cả"** gửi cho cả phòng hoặc cả hai người chat riêng (người đang online).
  - Kiểu **"Chỉ mình tôi"** chỉ gửi cho người tạo.
  - Nhắc hẹn có lặp lại thì server tự dời sang lần sau.

### 10.2. Cloud của tôi
- Chat với chính mình để lưu ghi chú và file. Hội thoại này được ghim dưới TLUBot và có mục riêng trong Danh bạ.
- Server cho phép `PRIVATE_MSG` tới chính mình (lưu CSDL, người gửi = người nhận) và gửi file cho chính mình.

### 10.3. Giao diện theo ảnh mẫu
- **Danh sách hội thoại:**
  - Ô tìm kiếm "Tìm kiếm... (Ctrl+K)", phím **Ctrl+K** đưa con trỏ vào ô tìm.
  - Tab **Tất cả / Chưa đọc**.
  - Giờ hiện kiểu "Vài giây / 5 phút / 3 giờ / 2 ngày / dd/MM". Server gửi kèm thời điểm đầy đủ `at` trong lịch sử để tính.
  - Ghim và tắt thông báo ở góc dưới phải.
  - Tin soạn dở hiện **"[Nháp]"** màu đỏ.
- **Khung chat:**
  - Vạch ngày "Hôm nay / Hôm qua / Thứ..., dd/MM/yyyy" giữa các tin.
  - Nút **↓** về tin mới nhất khi đã cuộn lên.
- **Danh bạ:**
  - Cột trái có tiêu đề và các ô màu, mỗi ô có dòng phụ ("9 bạn · 3 đang online", "4 nhóm đang tham gia"...).
  - Trang bạn bè: "Danh sách bạn bè (N)", nút "+ Thêm bạn @tên", ô tìm và sắp xếp, nhóm A–Z. Mỗi người có nút **Nhắn tin** và menu "..." (Xem ảnh đại diện, Hủy kết bạn).
  - Trang nhóm: "Danh sách nhóm (N)", ô tìm và sắp xếp. Mỗi nhóm có nhãn số thành viên, tin cuối kèm giờ, nút **Vào nhóm** và menu "...".
