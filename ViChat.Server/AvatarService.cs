using ViChat.Shared;

namespace ViChat.Server;

// Lưu ảnh đại diện thành file trong thư mục "Avatars" cạnh server (không cần sửa CSDL).
// Mỗi người một file: Avatars\<username>.img (nội dung là ảnh PNG hoặc JPEG).
public static class AvatarService
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Avatars");
    private static readonly object FileLock = new();

    // Kiểm tra rồi lưu. Trả về (thành công?, thông báo lỗi)
    public static (bool ok, string message) Save(string username, string base64)
    {
        if (!IsSafeName(username)) return (false, "Tên người dùng không hợp lệ");

        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64); }
        catch { return (false, "Dữ liệu ảnh không hợp lệ"); }

        if (bytes.Length == 0 || bytes.Length > ProtocolLimits.MaxAvatarBytes)
            return (false, "Ảnh đại diện phải nhỏ hơn 200 KB");
        if (!IsPngOrJpeg(bytes))
            return (false, "Chỉ nhận ảnh PNG hoặc JPEG");

        lock (FileLock)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Path.Combine(Folder, username.ToLowerInvariant() + ".img"), bytes);
        }
        return (true, "");
    }

    // Danh sách (username, ảnh base64) của mọi người đã có ảnh
    public static List<(string username, string base64)> GetAll()
    {
        var list = new List<(string, string)>();
        lock (FileLock)
        {
            if (!Directory.Exists(Folder)) return list;
            foreach (string path in Directory.GetFiles(Folder, "*.img"))
                list.Add((Path.GetFileNameWithoutExtension(path), Convert.ToBase64String(File.ReadAllBytes(path))));
        }
        return list;
    }

    // ===================== BẢN 1.4: ẢNH NHÓM (ảnh đại diện của phòng) =====================
    // Tên phòng có dấu tiếng Việt, dấu cách... nên không dùng thẳng làm tên file:
    // đổi tên phòng (chữ thường) sang dạng HEX, ví dụ "Nhóm 12" -> "6E68C3B36D203132.img"
    private static readonly string RoomFolder = Path.Combine(AppContext.BaseDirectory, "RoomAvatars");

    public static (bool ok, string message) SaveRoom(string room, string base64)
    {
        if (room.Length == 0) return (false, "Thiếu tên phòng");

        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64); }
        catch { return (false, "Dữ liệu ảnh không hợp lệ"); }

        if (bytes.Length == 0 || bytes.Length > ProtocolLimits.MaxAvatarBytes)
            return (false, "Ảnh nhóm phải nhỏ hơn 200 KB");
        if (!IsPngOrJpeg(bytes))
            return (false, "Chỉ nhận ảnh PNG hoặc JPEG");

        lock (FileLock)
        {
            Directory.CreateDirectory(RoomFolder);
            File.WriteAllBytes(Path.Combine(RoomFolder, RoomFileName(room)), bytes);
        }
        return (true, "");
    }

    // Danh sách (tên phòng viết thường, ảnh base64) của mọi phòng đã có ảnh nhóm
    public static List<(string room, string base64)> GetAllRooms()
    {
        var list = new List<(string, string)>();
        lock (FileLock)
        {
            if (!Directory.Exists(RoomFolder)) return list;
            foreach (string path in Directory.GetFiles(RoomFolder, "*.img"))
            {
                try
                {
                    string room = System.Text.Encoding.UTF8.GetString(
                        Convert.FromHexString(Path.GetFileNameWithoutExtension(path)));
                    list.Add((room, Convert.ToBase64String(File.ReadAllBytes(path))));
                }
                catch { /* tên file lạ: bỏ qua */ }
            }
        }
        return list;
    }

    private static string RoomFileName(string room) =>
        Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(room.ToLowerInvariant())) + ".img";

    // Tên file lấy từ username nên phải chặn ký tự lạ (tránh ghi ra ngoài thư mục Avatars)
    private static bool IsSafeName(string name) =>
        name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')
        && !name.Contains("..");

    // Nhận diện ảnh qua vài byte đầu file
    private static bool IsPngOrJpeg(byte[] b) =>
        (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) ||   // PNG
        (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF);                     // JPEG
}
