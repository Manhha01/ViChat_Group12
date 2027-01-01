using System.Windows;
using ViChat.Client.Services;

namespace ViChat.Client;

public partial class App : Application
{
    // Một kết nối duy nhất, màn đăng nhập và màn chat cùng dùng
    public static NetworkClient Network { get; } = new();

    // Bản 1.4: mở app là dùng ngay ngôn ngữ đã chọn lần trước
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        LanguageService.Apply(SettingsService.Load().Language);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Network.Disconnect(); // đóng ứng dụng thì ngắt kết nối gọn gàng
        base.OnExit(e);
    }
}