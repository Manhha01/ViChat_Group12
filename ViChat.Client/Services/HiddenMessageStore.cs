using System.IO;
using System.Text.Json;

namespace ViChat.Client.Services;

// "Xóa ở phía tôi": chỉ ẩn tin trên máy mình, người khác vẫn thấy.
// Lưu Id các tin đã ẩn vào AppData\Roaming\ViChat\hidden_<username>.json để mở lại ứng dụng vẫn ẩn.
public class HiddenMessageStore
{
    private readonly string _path;
    private readonly HashSet<string> _ids;

    public HiddenMessageStore(string username)
    {
        string safe = string.Concat(username.Split(Path.GetInvalidFileNameChars()));
        _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                             "ViChat", $"hidden_{safe}.json");
        try
        {
            _ids = File.Exists(_path)
                ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(_path)) ?? new()
                : new();
        }
        catch
        {
            _ids = new();
        }
    }

    public bool IsHidden(string msgId) => msgId.Length > 0 && _ids.Contains(msgId);

    public void Hide(string msgId)
    {
        if (msgId.Length == 0 || !_ids.Add(msgId)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_ids));
        }
        catch { /* không ghi được file thì chỉ ẩn trong lần chạy này */ }
    }
}
