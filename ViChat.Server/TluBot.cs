using System.Globalization;
using System.Text;
using System.Text.Json;
using ViChat.Shared;

namespace ViChat.Server;

/// <summary>
/// Trợ lý ảo TLUChat: chatbot trả lời theo luật (rule-based), không gọi dịch vụ ngoài.
/// Cách làm: chuẩn hóa câu hỏi (chữ thường, bỏ dấu), rồi
///   1) khớp NGUYÊN câu hỏi (khi người dùng bấm nút gợi ý),
///   2) nếu không khớp thì tìm TỪ KHÓA (khi người dùng tự gõ).
/// </summary>
public static class TluBot
{
    // Một luật. Question != null: có nút gợi ý. Keywords viết KHÔNG DẤU, chữ thường.
    private sealed record Rule(string? Question, string[] Keywords, string Reply);

    private static readonly Rule[] Rules =
    {
        // ---- 10 câu hỏi có nút gợi ý (khớp chỉ số 0..9 trong BotInfo.Questions) ----

        // [0] Cách đăng ký và đăng nhập ViChat?
        new(BotInfo.Questions[0],
            new[] { "dang ky", "tao tai khoan", "cach dang nhap", "login", "tai khoan" },
            "Hướng dẫn đăng ký và đăng nhập TLUChat:\n" +
            "• Đăng ký: Ở màn hình khởi động, chuyển sang mục Đăng ký, nhập tên đăng nhập và mật khẩu để tạo tài khoản mới.\n" +
            "• Đăng nhập: Nhập đúng địa chỉ IP server, cổng 5000 cùng tên đăng nhập và mật khẩu (mật khẩu có phân biệt chữ hoa, chữ thường).\n" +
            "• Bảo mật: Mật khẩu của bạn được băm bằng thuật toán BCrypt trên máy chủ trước khi lưu."),

        // [1] Tại sao tôi không đăng nhập được hoặc bị báo đang đăng nhập ở máy khác?
        new(BotInfo.Questions[1],
            new[] { "khong dang nhap", "dang nhap duoc", "may khac", "2 may", "hai may", "cung luc", "mat khau", "quen mat khau" },
            "Nếu không đăng nhập được, bạn hãy kiểm tra:\n" +
            "1. Chặn đăng nhập 2 máy cùng lúc: TLUChat chỉ cho phép mỗi tài khoản đăng nhập trên 1 thiết bị tại một thời điểm. Nếu tài khoản đang online ở máy khác, hệ thống sẽ từ chối phiên mới.\n" +
            "2. Sai thông tin: Kiểm tra lại tên đăng nhập và mật khẩu (phân biệt chữ hoa/thường).\n" +
            "3. Kết nối mạng: Đảm bảo server đã chạy, đúng IP/cổng 5000, hai máy cùng mạng LAN/Wi-Fi và tường lửa không chặn cổng 5000."),

        // [2] Cách tạo phòng, vào phòng và rời phòng?
        new(BotInfo.Questions[2],
            new[] { "tao phong", "vao phong", "roi phong", "phong chat", "nhom chat" },
            "Hướng dẫn sử dụng phòng chat (chat nhóm):\n" +
            "• Tạo phòng: Bấm nút + ở góc trên cột trái, nhập tên phòng (không để trống và không chứa dấu , hoặc :) rồi bấm Tạo.\n" +
            "• Vào phòng: Chọn tab Phòng, bấm vào tên phòng muốn tham gia (khung chat sẽ hiện tin hệ thống \"... đã vào phòng\").\n" +
            "• Rời phòng: Bấm nút Rời phòng ở góc trên bên phải khung chat."),

        // [3] Cách nhắn riêng và xem ai đang online?
        new(BotInfo.Questions[3],
            new[] { "nhan rieng", "chat rieng", "1 1", "online", "offline", "ai dang" },
            "Hướng dẫn nhắn riêng 1-1 và xem trạng thái hoạt động:\n" +
            "• Xem ai đang online: Chuyển sang tab Mọi người ở cột trái. Người dùng đang trực tuyến sẽ có chấm xanh ở góc ảnh đại diện và dòng chữ \"Đang hoạt động\".\n" +
            "• Nhắn riêng 1-1: Bấm vào tên người dùng ở tab Mọi người để mở khung chat riêng. Lưu ý: hiện tại bạn chỉ nhắn riêng được cho người đang online."),

        // [4] "Đang nhập..." và "Đã xem" hoạt động thế nào?
        new(BotInfo.Questions[4],
            new[] { "da xem", "soan tin", "trang thai", "hh mm" },
            "Cơ chế hiển thị \"Đang nhập...\" và \"Đã xem HH:mm\":\n" +
            "• Phạm vi áp dụng: Cả hai trạng thái này chỉ hoạt động trong cuộc trò chuyện riêng 1-1, không hiển thị trong phòng chat nhóm.\n" +
            "• \"Đang nhập...\": Hiện ở cột trái và thanh tiêu đề khi đối phương đang gõ phím (tự tắt sau 3 giây ngừng gõ hoặc khi gửi tin).\n" +
            "• \"Đã xem HH:mm\": Ghi nhận thời điểm đối phương mở xem tin nhắn của bạn."),

        // [5] Cách gửi file, ảnh và giới hạn dung lượng?
        new(BotInfo.Questions[5],
            new[] { "gui file", "gui anh", "gui tep", "50 mb", "dung luong", "tien trinh" },
            "Hướng dẫn gửi file và ảnh:\n" +
            "• Cách gửi: Mở phòng chat, bấm biểu tượng kẹp giấy (gửi file) hoặc biểu tượng ảnh cạnh ô nhập tin nhắn và chọn tệp.\n" +
            "• Giới hạn & tiến trình: Dung lượng tối đa 50 MB/tệp, có thanh tiến trình hiển thị trực tiếp phần trăm gửi/nhận.\n" +
            "• Lưu ý: Phiên bản hiện tại hỗ trợ gửi file/ảnh trong phòng chat và người nhận cần đang trực tuyến lúc gửi."),

        // [6] Làm sao biết file nhận được còn nguyên vẹn?
        new(BotInfo.Questions[6],
            new[] { "nguyen ven", "sha 256", "sha256", "huy hieu", "kiem tra file", "hong file" },
            "Kiểm tra toàn vẹn file bằng SHA-256:\n" +
            "• Khi nhận xong tệp, TLUChat tự động tính mã băm SHA-256 và đối chiếu với mã gốc từ người gửi.\n" +
            "• Nếu khớp hoàn toàn, tệp được xác nhận nguyên vẹn (có huy hiệu kiểm chứng) và lưu vào thư mục Downloads\\TLUChat.\n" +
            "• Nếu sai lệch do lỗi đường truyền, hệ thống sẽ báo lỗi để bạn nhờ người gửi gửi lại."),

        // [7] Làm sao xem lại tin nhắn cũ?
        new(BotInfo.Questions[7],
            new[] { "lich su", "tin nhan cu", "tin cu", "xem lai", "50 tin" },
            "Cách xem lại lịch sử tin nhắn:\n" +
            "• Tin nhắn được lưu trữ trên cơ sở dữ liệu máy chủ.\n" +
            "• Khi bạn tham gia phòng chat hoặc mở cuộc trò chuyện riêng, TLUChat tự động tải và hiển thị 50 tin nhắn gần nhất lên đầu khung chat.\n" +
            "• Với file/ảnh cũ từ các phiên trước, khung chat sẽ hiển thị thông tin tệp đã lưu trên server."),

        // [8] Emoji, ảnh đại diện, tìm kiếm và số tin chưa đọc dùng thế nào?
        new(BotInfo.Questions[8],
            new[] { "emoji", "anh dai dien", "avatar", "tim kiem", "chua doc", "so tin", "tien ich" },
            "Các tiện ích hỗ trợ trên TLUChat:\n" +
            "• Emoji có màu: Bấm nút mặt cười bên phải ô nhập tin để mở bảng chọn emoji.\n" +
            "• Ảnh đại diện: Tự tạo theo chữ cái đầu; vào Cài đặt > Đổi ảnh đại diện để dùng ảnh riêng, bấm vào ảnh để xem phóng to.\n" +
            "• Số tin chưa đọc: Hiện huy hiệu đếm số tin mới ở từng hội thoại và tổng tin riêng trên tab Mọi người.\n" +
            "• Tìm kiếm: Nhập từ khóa vào ô tìm kiếm ở cột trái để lọc theo tên phòng/người dùng, từ 2 ký tự còn tìm cả NỘI DUNG tin nhắn."),

        // [9] TLUChat bản 1.3 có những tính năng mới nào? (cập nhật: các tính năng "sắp có" nay đã làm xong)
        new(BotInfo.Questions[9],
            new[] { "sap co", "tinh nang moi", "cap nhat", "ban 1 3", "thu hoi", "xoa tin", "phan hoi", "tra loi", "chuyen tiep", "tha cam xuc", "cam xuc", "sang toi", "che do toi", "thong bao", "nhac ten", "xoa thanh vien" },
            "Các tính năng mới của TLUChat bản 1.3:\n" +
            "1. Nhắc tên: gõ @ trong phòng để chọn người, người được nhắc sẽ được báo.\n" +
            "2. Thu hồi tin (với mọi người) hoặc xóa ở phía mình: chuột phải vào tin.\n" +
            "3. Thả cảm xúc 👍❤️😆😮😢😡: rê chuột vào tin.\n" +
            "4. Trả lời và chuyển tiếp tin nhắn.\n" +
            "5. Chế độ Sáng / Tối trong Cài đặt.\n" +
            "6. Thông báo khi có tin nhắn mới.\n" +
            "7. Tìm kiếm theo nội dung tin nhắn.\n" +
            "8. Quản trị phòng xóa được thành viên; chat riêng hiện \"Hoạt động x phút trước\".\n" +
            "9. Bấm ảnh đại diện để xem phóng to."),

        // ---- Các luật gõ tay không cần nút ----
        new(null,
            new[] { "bao mat", "bcrypt", "an toan", "ma hoa" },
            "Thông tin bảo mật trên TLUChat:\n" +
            "• Mật khẩu được băm bằng BCrypt trên máy chủ, không lưu dạng văn bản thô.\n" +
            "• Chặn đăng nhập đồng thời trên 2 máy giúp hạn chế chiếm phiên trái phép.\n" +
            "• Tệp truyền đi được kiểm tra toàn vẹn bằng SHA-256 (tuy nhiên vẫn không nên mở tệp lạ từ người không quen)."),

        new(null,
            new[] { "xin chao", "chao", "hello", "hi", "alo" },
            "Xin chào! Tôi là Trợ lý ảo TLUBot.\n" +
            "Bạn hãy chọn một câu hỏi gợi ý bên dưới hoặc nhập từ khóa để mình giải đáp nhé.")
    };

    private const string DefaultReply =
        "Xin lỗi, mình chưa hiểu ý bạn. Bạn hãy chọn một trong các câu hỏi gợi ý bên dưới nhé.";

    /// <summary>Có phải tên của bot không (không phân biệt hoa thường).</summary>
    public static bool IsBot(string? name) =>
        string.Equals(name, BotInfo.Username, StringComparison.OrdinalIgnoreCase);

    /// <summary>Tìm câu trả lời cho một câu hỏi.</summary>
    public static string Answer(string question)
    {
        string norm = Normalize(question);

        // 1) Khớp nguyên câu hỏi (người dùng bấm nút)
        foreach (var rule in Rules)
            if (rule.Question != null && Normalize(rule.Question) == norm)
                return rule.Reply;

        // 2) Tìm từ khóa (người dùng tự gõ). Thêm dấu cách hai đầu để khớp theo TỪ:
        //    "hi" không khớp bên trong "nhin".
        string q = " " + norm + " ";
        foreach (var rule in Rules)
            foreach (var kw in rule.Keywords)
                if (q.Contains(" " + kw + " "))
                    return rule.Reply;

        return DefaultReply;
    }

    /// <summary>Chữ thường, bỏ dấu tiếng Việt, dấu câu thành khoảng trắng, gộp khoảng trắng.</summary>
    public static string Normalize(string s)
    {
        string d = s.Trim().ToLowerInvariant().Replace('đ', 'd')
                    .Normalize(NormalizationForm.FormD);

        var sb = new StringBuilder();
        foreach (char c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;                                          // bỏ dấu
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');          // [ ] , / ? ... thành khoảng trắng
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Xử lý một tin người dùng gửi cho bot:
    /// bản sao tin của người dùng → "Đang nhập..." → câu trả lời → tắt "Đang nhập...".
    /// </summary>
    public static async Task HandleAsync(ClientSession from, string content)
    {
        string me = from.Username ?? "";

        // 1) Gửi lại tin của người dùng cho chính họ (client không tự thêm tin của mình)
        await PrivateChat.TrySendAsync(from, MakeMsg(me, BotInfo.Username, content, null));

        // 2) Bot "đang nhập"
        await PrivateChat.TrySendAsync(from, MakeTyping(true));
        await Task.Delay(700);

        // 3) Câu trả lời + bộ câu hỏi gợi ý để hỏi tiếp
        await PrivateChat.TrySendAsync(from,
            MakeMsg(BotInfo.Username, me, Answer(content), BotInfo.Questions));

        // 4) Hết "đang nhập"
        await PrivateChat.TrySendAsync(from, MakeTyping(false));
    }

    // ---------------- hàm phụ ----------------

    // Tạo gói PRIVATE_MSG giống hệt định dạng chat riêng của nhóm (thêm khóa suggestions nếu có)
    private static Packet MakeMsg(string fromName, string toName, string content, string[]? suggestions)
    {
        var p = PrivateChat.MakePacket("PRIVATE_MSG",
            ("from", fromName),
            ("to", toName),
            ("content", content),
            ("msgId", Guid.NewGuid().ToString()),
            ("time", DateTime.Now.ToString("HH:mm")));

        if (suggestions != null)
            p.Data["suggestions"] = JsonSerializer.Serialize(suggestions);
        return p;
    }

    private static Packet MakeTyping(bool isTyping) =>
        PrivateChat.MakePacket("TYPING",
            ("from", BotInfo.Username),
            ("isTyping", isTyping ? "true" : "false"));
}