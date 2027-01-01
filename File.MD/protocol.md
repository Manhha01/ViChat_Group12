# ViChat – Đặc tả giao thức (protocol.md)

Phiên bản: **1.3** (30/11/2026) – thêm gói cho thu hồi, cảm xúc, trả lời, chuyển tiếp, tìm kiếm, thành viên phòng, "hoạt động x phút trước" (mục 2.9).
Người phụ trách: Thùy. **Mọi thay đổi gói tin phải sửa file này và `PacketTypes.cs` cùng lúc**, rồi báo cả nhóm.

Ký hiệu trạng thái: ✅ đã chạy · 🚧 đang làm · ⏳ chưa làm (tên người phụ trách).

---

## 1. Quy ước chung

### 1.1 Khung gói tin trên đường truyền (TCP, cổng 5000)

```
[ 4 byte: độ dài N của phần JSON (số nguyên, big-endian) ][ N byte JSON UTF-8 ]
```

- Big-endian (thứ tự byte mạng), đúng như đề cương.
- Đọc/ghi **chỉ** qua `PacketIO.ReadAsync` / `PacketIO.WriteAsync` (đọc đủ 4 byte rồi đọc đủ N byte).
- `ReadAsync` trả `null` khi bên kia đóng kết nối.
- N tối đa **1 MB** (`ProtocolLimits.MaxPacketBytes`). Gói lớn hơn bị coi là lỗi, server ngắt kết nối.
- Server gửi tới một client **chỉ** qua `ClientSession.SendAsync` (có `SemaphoreSlim`, tránh hai luồng ghi cùng lúc).

### 1.2 Nội dung JSON

```json
{ "Type": "SEND_MSG", "Data": { "room": "General", "content": "Xin chào", "from": "Ha" } }
```

- `Type`: một trong các hằng số ở `PacketTypes`.
- `Data`: `Dictionary<string,string>` – **mọi giá trị đều là chuỗi**.
- Tên khóa trong `Data` viết `camelCase`.
- **Tạm thời** (đến khi có `LOGIN`): mọi gói client gửi đều kèm `from` = tên người dùng; server lấy tên từ đây. Khi có `LOGIN`, server bỏ qua `from` và lấy tên từ phiên đăng nhập.

### 1.3 Định dạng giá trị

| Kiểu | Định dạng | Ví dụ |
|---|---|---|
| Số nguyên | chuỗi số thập phân | `"42"` |
| Bool | `"true"` / `"false"` | `"true"` |
| Giờ tin nhắn | `HH:mm` (giờ server) | `"09:30"` |
| ID (Guid) | chuỗi Guid | `"3f2b…"` |
| Danh sách / đối tượng | **chuỗi JSON** lồng trong một khóa (trừ `ROOM_LIST`, xem 1.3.1) | `"users": "[\"an\",\"binh\"]"` |
| Dữ liệu nhị phân | Base64 | `"data": "AAEC…"` |

### 1.3.1 Danh sách lồng nhau

- `ROOM_LIST` (bản hiện tại): chuỗi `tên:số_người` ngăn bằng dấu phẩy, ví dụ `"rooms": "General:3,Nhom12:2"`.
  Vì vậy tên phòng **không được chứa** dấu `,` và `:`.
- `ONLINE_LIST`, `ROOM_MEMBERS`, `HISTORY`: chuỗi JSON lồng trong một khóa.

### 1.4 Trạng thái đăng nhập

- Hiện tại: chưa bắt buộc đăng nhập; server lấy tên từ `from` (xem 1.2).
- Khi có `LOGIN` (Kiên): client chưa đăng nhập chỉ được gửi `REGISTER`, `LOGIN`, `PING`. Gói khác → `ERROR` (`NOT_LOGGED_IN`).
- Gói có `Type` không biết → `ERROR` (`UNKNOWN_TYPE`).

### 1.5 Chiều gửi

`C→S` client gửi server · `S→C` server gửi một client · `S→C*` server phát cho nhiều client.

### 1.6 Định dạng gói lỗi

```json
{ "Type": "ERROR", "Data": { "code": "NOT_IN_ROOM", "message": "Bạn chưa vào phòng này" } }
```

`refType` (tùy chọn): loại gói gây ra lỗi.

---

## 2. Danh sách gói tin

### 2.1 Xác thực – ⏳ Kiên

| Type | Chiều | Data | Phản hồi / ghi chú |
|---|---|---|---|
| `REGISTER` | C→S | `username`, `password`, `displayName` (tùy chọn) | Thành công: `LOGIN_RESULT` `ok=true` (coi như đã đăng nhập). Trùng tên: `LOGIN_RESULT` `ok=false`, `code=USER_EXISTS`. Mật khẩu băm BCrypt phía server. |
| `LOGIN` | C→S | `username`, `password` | Server trả `LOGIN_RESULT`. |
| `LOGIN_RESULT` | S→C | `ok` (bool), `code` (khi lỗi), `message`, `username`, `displayName` | Lỗi: `BAD_CREDENTIALS`, `ALREADY_LOGGED_IN`, `USER_EXISTS`. Nếu `ok=true`: server gửi tiếp `ONLINE_LIST`, `ROOM_LIST` và phát `USER_STATUS` cho người khác. |
| `LOGOUT` | C→S | (trống) | Server xóa khỏi danh sách online, phát `USER_STATUS` offline. |

### 2.2 Người dùng online – ⏳ Khánh

| Type | Chiều | Data | Ghi chú |
|---|---|---|---|
| `ONLINE_LIST` | C→S | (trống) | Xin lại danh sách. |
| `ONLINE_LIST` | S→C | `users` (JSON: mảng `{username,displayName}`) | Gửi sau khi đăng nhập. `ViBot` luôn có trong danh sách. |
| `USER_STATUS` | S→C* | `username`, `status` (`online`/`offline`) | Phát khi có người vào/ra. |

### 2.3 Phòng chat – ✅ Khánh (quản trị phòng ⏳ Đạt)

Phòng được định danh bằng **tên phòng** (không phân biệt hoa thường). Có sẵn phòng `General`; client mới kết nối tự vào `General`.

| Type | Chiều | Data | Phản hồi / ghi chú |
|---|---|---|---|
| `ROOM_LIST` | C→S | (trống) | Server trả `ROOM_LIST`. |
| `ROOM_LIST` | S→C | `rooms` (`"General:3,Nhom12:2"`) | Server chưa tự phát khi phòng thay đổi; client hỏi lại định kỳ. |
| `CREATE_ROOM` | C→S | `room` | Người tạo thành quản trị phòng và tự vào phòng. Lỗi: `BAD_ROOM_NAME` (rỗng, chứa `,` hoặc `:`), `ROOM_EXISTS`. |
| `CREATE_ROOM` | S→C | `room`, `ok` (`"true"`) | Xác nhận tạo thành công. |
| `JOIN_ROOM` | C→S | `room` | Lỗi `ROOM_NOT_FOUND`. |
| `JOIN_ROOM` | S→C | `room`, `ok` | Người khác trong phòng nhận tin hệ thống "… đã vào phòng". |
| `LEAVE_ROOM` | C→S | `room` | Lỗi `NOT_IN_ROOM`. |
| `LEAVE_ROOM` | S→C | `room`, `ok` | Người còn lại nhận tin hệ thống "… đã rời phòng". |
| `ROOM_MEMBERS` | S→C | `room`, `members` (JSON: mảng `{username,isAdmin}`) | ⏳ Đạt. Cập nhật khi có người vào/ra/bị kick. |
| `KICK_MEMBER` | C→S | `room`, `username` | ⏳ Đạt. Chỉ quản trị phòng; lỗi `NOT_ADMIN`, `USER_NOT_FOUND`. Người bị kick nhận tin hệ thống "Bạn đã bị mời khỏi phòng …". |

Khi client ngắt kết nối, server tự cho rời mọi phòng (`RoomManager.LeaveAll`).

### 2.4 Tin nhắn

| Type | Chiều | Data | Ghi chú |
|---|---|---|---|
| `SEND_MSG` ✅ | C→S | `room`, `content` | Phải đang ở trong phòng (`NOT_IN_ROOM`), phòng phải tồn tại (`ROOM_NOT_FOUND`). Emoji là ký tự Unicode trong `content`. |
| `NEW_MSG` ✅ | S→C* | `room`, `msgId` (Guid), `from`, `content`, `time` (`HH:mm`) | Gửi cho mọi người trong phòng **kể cả người gửi**. Tin hệ thống: `from = "Hệ thống"`. Khi ghép file sẽ thêm `kind` (`text`/`file`/`image`), `fileId`, `fileName`, `fileSize`. |
| `PRIVATE_MSG` ⏳ Khánh | C→S | `to`, `content` | Lỗi `USER_NOT_FOUND` (không có hoặc đang offline). |
| `PRIVATE_MSG` ⏳ Khánh | S→C | `msgId`, `from`, `to`, `content`, `time` | Gửi cho người nhận và một bản sao cho người gửi. |
| `TYPING` ⏳ Khánh | C→S | `targetType` (`room`/`user`), `target` (tên phòng hoặc username), `isTyping` (bool) | Không lưu CSDL. |
| `TYPING` ⏳ Khánh | S→C | như trên + `from` | |
| `SEEN` ⏳ Khánh | C→S | `targetType`, `target`, `lastMsgId` | Báo đã xem tới tin `lastMsgId`. |
| `SEEN` ⏳ Khánh | S→C | như trên + `from` | |
| `GET_HISTORY` ⏳ Kiên | C→S | `targetType`, `target`, `beforeMsgId` (tùy chọn), `limit` (mặc định `"50"`) | Server trả `HISTORY`. |
| `HISTORY` ⏳ Kiên | S→C | `targetType`, `target`, `messages` (JSON: mảng `{msgId,from,content,time,kind,...}`), `hasMore` (bool) | Thứ tự cũ → mới. |

### 2.5 Truyền file / ảnh – 🚧 Thùy

Ảnh là file có `kind=image`; ảnh và file dùng chung một quy trình (`FileSender`, `FileReceiver`, `FileRelay`).

| Type | Chiều | Data | Ghi chú |
|---|---|---|---|
| `FILE_START` | C→S, rồi S→C* | `fileId` (Guid), `name`, `size` (byte), `sha256` (hex 64 ký tự), `kind` (`image`/`file`), `targetType` (`room`/`user`), `target` (tên phòng hoặc username). Server thêm `from` khi chuyển tiếp. | Báo bắt đầu gửi. `size` ≤ 50 MB. |
| `FILE_CHUNK` | C→S, rồi S→C* | `fileId`, `index` (0, 1, 2, … liên tục), `data` (Base64 của ≤ 64 KB) | Gửi lần lượt theo `index`; sai thứ tự → `FILE_CORRUPT`. Server không in log gói này. |
| `FILE_END` | C→S, rồi S→C* | `fileId`, `totalChunks` | Bên nhận kiểm tra `totalChunks`, tổng byte và SHA-256. |
| `FILE_RESULT` | S→C | `fileId`, `name`, `ok` (bool), `code`, `message` | Gửi cho **người gửi** khi server nhận xong hoặc lỗi. Gửi cho **người nhận** với `ok=false` nghĩa là file bị hủy giữa chừng: client xóa file tạm (`FileReceiver.Abort`). |

Quy trình:

```
Người gửi          Server                 Người nhận
FILE_START  ──►   kiểm tra, lưu ──►    FILE_START (+from)
FILE_CHUNK  ──►   ghi + chuyển tiếp ─► FILE_CHUNK
   ... lặp ...
FILE_END    ──►   đóng, SHA-256  ──►   FILE_END  (tự kiểm tra SHA-256)
         ◄── FILE_RESULT (ok / lỗi)
```

- Server lưu một bản vào thư mục `Uploads/` và chuyển tiếp cho người nhận.
- **Bản tạm hiện tại:** server chuyển file cho **mọi client khác**, chưa lọc theo `target`. Sẽ sửa thành chỉ gửi cho người trong phòng / người nhận.
- Khi người gửi ngắt kết nối giữa chừng, server hủy file dở và gửi `FILE_RESULT ok=false` cho người nhận (`FileRelay.OnDisconnectedAsync`).
- Tiến trình %: bên gửi = `byte đã gửi / size`; bên nhận = `byte đã nhận / size` (không có gói tiến trình riêng).
- Mã lỗi riêng của file: `FILE_TOO_LARGE`, `FILE_CORRUPT`, `FILE_UNKNOWN` (chunk/end của `fileId` chưa START), `ROOM_NOT_FOUND`, `USER_NOT_FOUND`, `BAD_REQUEST`.
- Giới hạn: file ≤ 50 MB; chunk 64 KB (≈ 87 KB sau Base64, nằm trong giới hạn gói 1 MB).

### 2.6 Hệ thống

| Type | Chiều | Data | Ghi chú |
|---|---|---|---|
| `ERROR` ✅ | S→C | `code`, `message`, `refType` (tùy chọn) | Xem mục 3. |
| `PING` ⏳ | C→S | (trống) | Gửi định kỳ (ví dụ 30 giây) để giữ và kiểm tra kết nối. Cho phép khi chưa đăng nhập. |
| `PONG` ⏳ | S→C | (trống) | Trả lời `PING`. |

### 2.7 TLUBot (trợ lý ảo) – ⏳ đang giao việc

TLUBot là người dùng ảo trên server (có một dòng trong bảng `Users`), không cần gói riêng:

- Client nhắn cho bot bằng `PRIVATE_MSG` với `to = "TLUBot"`.
- Server trả lời bằng `PRIVATE_MSG` (`from = "TLUBot"`) kèm thêm khóa `suggestions` (JSON: mảng chuỗi gợi ý nhanh), ví dụ `"[\"Hướng dẫn gửi file\",\"Tạo nhóm chat\",\"Kiểm tra kết nối\"]"`.
- Trước khi trả lời, server gửi `TYPING` (`from = "TLUBot"`, `isTyping = "true"`), trả lời xong gửi `isTyping = "false"`.
- Nút gợi ý nhanh trên giao diện chỉ gửi lại `PRIVATE_MSG` với `content` là nội dung gợi ý.
- Bot luôn "online": gửi tới `TLUBot` không bao giờ bị `USER_OFFLINE`. Không đăng ký được tài khoản tên `TLUBot`.
- Chi tiết cách làm: `File.MD/TLUBot_HANDOFF.md`.

### 2.8 Ảnh đại diện – ✅ Hà

| Type | Chiều | Data | Ghi chú |
|---|---|---|---|
| `SET_AVATAR` ✅ | C→S | `image` (base64 PNG/JPEG, ≤ 200 KB) | Server lưu `Avatars/<username>.img` cạnh file chạy server, rồi gửi `AVATAR` cho mọi người đang online. Sai định dạng → `ERROR` mã `BAD_AVATAR`. |
| `GET_AVATARS` ✅ | C→S | (trống) | Client gửi ngay sau khi vào màn chat. |
| `AVATAR` ✅ | S→C | `username`, `image` (base64) | Mỗi người đã có ảnh một gói. Client cắt vuông, nén JPEG 512×512 (bản 1.3, để xem phóng to vẫn nét) trước khi gửi. |

### 2.9 Tính năng bản 1.3 – ✅ Hà

**Trường thêm vào gói có sẵn** (không bắt buộc, client cũ bỏ qua được):

| Gói | Trường thêm | Ý nghĩa |
|---|---|---|
| `SEND_MSG`, `PRIVATE_MSG` (C→S) | `replyTo` | `msgId` của tin đang được trả lời |
| | `forwarded` = `"true"` | Tin này là tin chuyển tiếp |
| `NEW_MSG`, `PRIVATE_MSG` (S→C) | `replyTo`, `replyFrom`, `replyText` | Tin được trả lời: id, người gửi, 80 ký tự đầu |
| | `forwarded` | Như trên |
| `HISTORY` (mỗi phần tử) | `replyTo`, `replyFrom`, `replyText`, `forwarded`, `reactions`, `kind = "recalled"` | Lịch sử mang đủ thông tin trên |
| `USER_STATUS` (offline) | `lastSeen` | Thời điểm thoát (ISO 8601) |

**Gói mới:**

| Gói | Chiều | Trường | Ghi chú |
|---|---|---|---|
| `RECALL_MSG` | C→S | `msgId` | Chỉ người gửi được thu hồi. Lỗi: `BAD_REQUEST`, `NOT_ALLOWED` |
| `MSG_RECALLED` | S→C | `msgId` | Gửi cho cả phòng / hai người chat riêng. Nội dung trong DB đổi thành "Tin nhắn đã được thu hồi" |
| `REACT` | C→S | `msgId`, `emoji` | Mỗi người 1 cảm xúc / tin; gửi lại đúng emoji đang chọn = bỏ |
| `REACTIONS` | S→C | `msgId`, `reactions` | `reactions` = chuỗi JSON `{"👍":["an","binh"],"❤️":["hà"]}` |
| `SEARCH_MSG` | C→S | `query` | Từ 2 ký tự. Chỉ tìm trong phòng mình là thành viên + chat riêng của mình |
| `SEARCH_RESULT` | S→C | `query`, `results` | `results` = JSON `[{msgId, from, content, time, room, peer}]`, tối đa 30 |
| `GET_ROOM_MEMBERS` | C→S | `room` | Phải đang ở trong phòng |
| `ROOM_MEMBERS` | S→C | `room`, `members`, `isAdmin` | `members` = JSON `[{username, isAdmin, online}]`; `isAdmin` = người nhận có phải quản trị |
| `KICK_MEMBER` | C→S | `room`, `username` | Chỉ quản trị. Lỗi: `NOT_ADMIN`, `USER_NOT_FOUND`, `BAD_REQUEST` (tự xóa mình) |
| `KICKED` | S→C | `room`, `by` | Gửi cho người bị xóa (nếu đang online) |
| `LAST_SEEN_LIST` | S→C | `users` | Gửi ngay sau đăng nhập: JSON `{"an":"2026-11-30T08:00:00Z", ...}` |

**Lưu trữ phía server** (không đổi cấu trúc DB, không cần migration): `MessageExtras.json` (cảm xúc, trả lời, chuyển tiếp theo `msgId`) và `LastSeen.json` (giờ thoát của từng người), nằm cạnh file chạy của server.

---

## 2.10. Bản 1.4: tin offline, tìm @tên, ghim tin, ảnh nhóm, tải lại file cũ

| Gói | Chiều | Data | Ghi chú |
|---|---|---|---|
| `PRIVATE_MSG` (bổ sung) | S→C | thêm `pending = "true"` | Người nhận đang offline: server đã lưu, đang giữ hộ |
| `GET_OFFLINE` | C→S | – | Client gửi ngay khi mở cửa sổ chat |
| `PEER_LIST` | S→C | `users` = JSON `["an","binh"]` | Những người mình đã từng nhắn riêng |
| `OFFLINE_MSGS` | S→C | `messages` = JSON giống `HISTORY` | Tin (chữ / file) nhận được lúc offline; gửi xong server xóa khỏi hộp thư chờ |
| `DELIVERED` | S→C | `msgIds` = JSON `["12","13"]` | Báo người gửi: tin offline đã tới người nhận |
| `SEARCH_USER` | C→S | `query` (vd. `@an`) | Tìm theo tên đăng nhập / tên hiển thị, tối đa 10 người |
| `USER_RESULT` | S→C | `query`, `users` = JSON `[{username, displayName, online}]` | |
| `PIN_MSG` | C→S | `msgId`, `pin` = `true`/`false` | Ai trong cuộc trò chuyện cũng ghim được; mỗi cuộc 1 tin |
| `PINNED` | S→C | `msgId` (rỗng = bỏ ghim), `from`, `content`, `by`, + `room` **hoặc** `userA`,`userB` | Gửi cho cả cuộc trò chuyện |
| `HISTORY` / `PRIVATE_HISTORY` (bổ sung) | S→C | thêm `pinned` = JSON `{msgId, from, content, by}` hoặc `""` | |
| `SET_ROOM_AVATAR` | C→S | `room`, `image` (base64 PNG/JPEG ≤ 200 KB) | Thành viên đang ở trong phòng mới đổi được |
| `ROOM_AVATAR` | S→C | `room`, `image` | Gửi cho mọi người online; `GET_AVATARS` cũng trả kèm |
| `FILE_GET` | C→S | `msgId` | Xin tải lại file / ảnh đang lưu trên server |
| `FILE_START` (bổ sung) | S→C | `targetType = "download"`, `msgId` | Trả lời `FILE_GET`, sau đó là `FILE_CHUNK`… `FILE_END` như file thường |
| `FILE_SAVED` | S→C | `fileId`, `msgId` | File vừa gửi đã lưu vào CSDL → bong bóng file có msgId (ghim, thả cảm xúc, trả lời được) |

Lưu trữ phía server (file JSON cạnh server, **không đổi cấu trúc CSDL**): `OfflineQueue.json` (hộp thư chờ: username → danh sách msgId), `Pins.json` (khóa `#phòng` hoặc `@a|b` → tin ghim), thư mục `RoomAvatars/` (ảnh nhóm, tên file = mã HEX của tên phòng).

---

## 3. Mã lỗi (`ErrorCodes`)

| Mã | Ý nghĩa |
|---|---|
| `NOT_LOGGED_IN` | Chưa đăng nhập mà gửi gói không được phép |
| `BAD_CREDENTIALS` | Sai tên đăng nhập / mật khẩu |
| `USER_EXISTS` | Tên đăng nhập đã tồn tại |
| `ALREADY_LOGGED_IN` | Tài khoản đang đăng nhập ở nơi khác |
| `BAD_ROOM_NAME` | Tên phòng rỗng hoặc chứa `,` `:` |
| `ROOM_NOT_FOUND` | Không có phòng này |
| `ROOM_EXISTS` | Tên phòng đã tồn tại |
| `NOT_IN_ROOM` | Chưa vào phòng |
| `NOT_ADMIN` | Không phải quản trị phòng |
| `USER_NOT_FOUND` | Không có người dùng này (hoặc offline khi gửi) |
| `BAD_REQUEST` | Thiếu trường / sai định dạng |
| `UNKNOWN_TYPE` | `Type` không tồn tại |
| `FILE_TOO_LARGE` | File vượt giới hạn |
| `FILE_CORRUPT` | File sai thứ tự chunk, thiếu dữ liệu hoặc SHA-256 không khớp |
| `FILE_UNKNOWN` | `fileId` chưa được `FILE_START` |
| `SERVER_ERROR` | Lỗi nội bộ server |

---

## 4. Các điểm cần chốt

| # | Câu hỏi | Đề xuất | Trạng thái |
|---|---|---|---|
| 1 | Đăng nhập trùng: từ chối bản mới hay đá bản cũ? | Từ chối bản mới (`ALREADY_LOGGED_IN`) | Chờ họp |
| 2 | `ONLINE_LIST` có tên hiển thị? | Có `displayName` | Chờ họp |
| 3 | `PRIVATE_MSG` gửi bản sao cho người gửi? | Có | Chờ họp |
| 4 | File: chỉ relay hay lưu thêm? | Vừa lưu vào `Uploads/` vừa relay | Đang làm theo đề xuất |
| 5 | Người nhận offline có nhận file sau? | Có (bản 1.4): server lưu file, đăng nhập lại nhận qua `OFFLINE_MSGS` + `FILE_GET` | Đã làm |

### Quyết định đã chốt

- **02/11/2026**: Phần phòng chat giữ theo code đang chạy (định danh bằng tên phòng, khóa `room`/`content`, `ROOM_LIST` dạng `tên:số`). Bổ sung `msgId` vào `NEW_MSG`. Các gói chưa làm dùng `content` cho nội dung tin để thống nhất.

---

## 5. Lịch sử thay đổi

| Phiên bản | Ngày | Nội dung |
|---|---|---|
| 1.0 | – | Bản đề xuất đầu tiên (Thùy) |
| 1.1 | 02/11/2026 | Viết lại phần phòng chat theo code hiện tại; thêm `msgId` vào `NEW_MSG`; thêm `BAD_ROOM_NAME`; thống nhất khóa `content`; khung gói big-endian; ghi trạng thái từng phần |
| 1.2 | 29/11/2026 | Đổi ViBot thành TLUBot (mục 2.7, thêm `TYPING` từ bot); thêm gói ảnh đại diện (mục 2.8) |
| 1.3 | 30/11/2026 | Thêm mục 2.9: thu hồi, cảm xúc, trả lời, chuyển tiếp, tìm theo nội dung, xem / xóa thành viên phòng, giờ hoạt động gần nhất |
| 1.4 | 07/12/2026 | Thêm mục 2.10: nhắn cho người offline (server giữ hộ), tìm người bằng @tên, ghim tin, ảnh nhóm, tải lại file cũ từ server |
