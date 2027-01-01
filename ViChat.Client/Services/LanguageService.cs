using System.Windows;

namespace ViChat.Client.Services;

// Bản 1.4: đổi ngôn ngữ giao diện Tiếng Việt <-> English.
// Chữ trên giao diện nằm trong Lang/Strings.vi.xaml và Lang/Strings.en.xaml (mỗi chữ một khóa "S.xxx").
// XAML dùng {DynamicResource S.xxx}: thay file từ điển trong Application.Resources là chữ đổi ngay.
public static class LanguageService
{
    public static string Current { get; private set; } = "vi";

    // Báo cho các chỗ tự ghép chữ bằng code (vd. "Hoạt động 5 phút trước") để vẽ lại
    public static event Action? Changed;

    public static void Apply(string? code)
    {
        code = code == "en" ? "en" : "vi";
        var app = Application.Current;
        if (app == null) return;

        var dicts = app.Resources.MergedDictionaries;
        var old = dicts.FirstOrDefault(d => d.Source != null && d.Source.OriginalString.Contains("Lang/Strings."));
        var fresh = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Lang/Strings.{code}.xaml", UriKind.Absolute)
        };
        if (old != null) dicts[dicts.IndexOf(old)] = fresh;
        else dicts.Add(fresh);

        Current = code;
        Changed?.Invoke();
    }

    // Lấy chữ theo khóa (không có "S."), không thấy thì dùng chữ dự phòng
    public static string T(string key, string fallback = "") =>
        Application.Current?.TryFindResource("S." + key) as string ?? fallback;

    // Chữ có chỗ trống {0}, vd. F("Members", "{0} thành viên", 5)
    public static string F(string key, string fallback, params object[] args) =>
        string.Format(T(key, fallback), args);
}
