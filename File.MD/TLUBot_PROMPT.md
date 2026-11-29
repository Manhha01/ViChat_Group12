# Prompt mẫu: dán vào AI hỗ trợ code (Claude, ChatGPT, Copilot...)

Đính kèm các file liệt kê ở mục 8 của `TLUBot_HANDOFF.md` (kèm chính file đó), rồi dán đoạn sau:

---

Bạn là lập trình viên C# .NET 10 (WPF MVVM với CommunityToolkit.Mvvm, server Console dùng TCP, EF Core + SQL Server LocalDB).
Mình đang làm tiếp dự án nhắn tin LAN "TLUChat" (namespace ViChat). File `TLUBot_HANDOFF.md` mô tả dự án, giao thức, luồng code hiện tại và thiết kế cần làm.

Nhiệm vụ: làm chức năng **TLUBot** đúng theo mục 4 (yêu cầu) và mục 5 (thiết kế) của file đó.

Yêu cầu khi trả lời:
1. Đọc kỹ các file đính kèm trước, dùng đúng tên lớp, tên hàm, tên khóa gói tin đang có. Không đổi tên gói hay khóa cũ, chỉ thêm khóa `suggestions`.
2. Với mỗi file: file mới thì đưa code đầy đủ; file có sẵn thì chỉ rõ **chèn/sửa ở đâu** (sau dòng nào, trong hàm nào) và đưa đoạn code thay thế.
3. Làm theo thứ tự: Shared → Server (TluBot.cs, tạo user bot, chặn trong HandlePrivateMsgAsync, cấm đăng ký tên TLUBot) → Client (RoomItem, ChatMessage, ChatViewModel, ChatWindow.xaml).
4. Comment tiếng Việt ngắn gọn, dễ hiểu cho sinh viên.
5. Cuối cùng liệt kê các bước chạy thử theo bảng kiểm thử ở mục 7.
