using System.ComponentModel;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ViChat.Client.ViewModels;

namespace ViChat.Client.Views;

public partial class ChatWindow : Window
{
    private readonly ChatViewModel _vm;

    public ChatWindow()
    {
        InitializeComponent();

        _vm = new ChatViewModel();
        _vm.MessagesChanged += ScrollToBottom;
        _vm.LogoutRequested += Logout;
        _vm.NotificationRequested += OnNotificationRequested;   // bản 1.3
        _vm.FocusInputRequested += FocusInput;                  // bản 1.3
        _vm.PropertyChanged += OnViewModelPropertyChanged;      // bản 1.3: bật/tắt chế độ tối
        _vm.ScrollToMessageRequested += ScrollToMessage;        // bản 1.4: bấm thanh ghim -> cuộn tới tin
        _vm.ChatSearchFocusRequested += () =>                   // bản 1.4: Ctrl+F -> con trỏ vào ô tìm
            Dispatcher.InvokeAsync(() => { ChatSearchBox.Focus(); ChatSearchBox.SelectAll(); }, DispatcherPriority.Input);
        DataContext = _vm;

        App.Network.Disconnected += OnDisconnected;

        // Bản 1.3: biết cửa sổ có đang được chọn không (để quyết định có hiện thông báo không)
        Activated += (_, _) => _vm.IsWindowActive = true;
        Deactivated += (_, _) => _vm.IsWindowActive = false;

        // Đóng cửa sổ: dọn dẹp để cửa sổ cũ không còn "nghe" gói tin
        Closed += (_, _) =>
        {
            _vm.Cleanup();
            App.Network.Disconnected -= OnDisconnected;
        };

        ApplyTheme(_vm.IsDarkMode);              // áp dụng giao diện sáng/tối đã lưu
        Loaded += (_, _) => MessageBox.Focus(); // mở ra là gõ được ngay
    }

    // Cuộn sau khi giao diện vẽ xong tin mới (ưu tiên Background = làm sau cùng)
    private void ScrollToBottom() =>
        Dispatcher.InvokeAsync(() => MessagesScroll.ScrollToEnd(), DispatcherPriority.Background);

    private void OnDisconnected(string reason)
    {
        System.Windows.MessageBox.Show(reason, "TLUChat", MessageBoxButton.OK, MessageBoxImage.Warning);
        BackToLogin();
    }

    private void Logout()
    {
        App.Network.Disconnect();
        BackToLogin();
    }

    private void BackToLogin()
    {
        var login = new LoginWindow();
        Application.Current.MainWindow = login;
        login.Show();
        Close();
    }

    // ===================== BẢN 1.4 =====================

    // Cuộn tới đúng bong bóng của tin đã ghim (ItemsControl không ảo hóa nên bong bóng nào cũng đã có sẵn)
    private void ScrollToMessage(ViChat.Client.Models.ChatMessage msg)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (MessagesList.ItemContainerGenerator.ContainerFromItem(msg) is FrameworkElement item)
            {
                var top = item.TransformToAncestor(MessagesScroll).Transform(new Point(0, 0)).Y;
                MessagesScroll.ScrollToVerticalOffset(MessagesScroll.VerticalOffset + top - 20);
            }
        }, DispatcherPriority.Background);
    }

    // ===================== BẢN 1.3 =====================

    // Đưa con trỏ về cuối ô nhập (sau khi chọn tên @ hoặc bấm "Trả lời")
    private void FocusInput()
    {
        MessageBox.Focus();
        MessageBox.CaretIndex = MessageBox.Text.Length;
    }

    // Esc: đóng các lớp phủ (ảnh phóng to, chuyển tiếp, thành viên, gợi ý @, trả lời)
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) _vm.CloseOverlays();

        // Bản 1.4: Ctrl+F -> mở ô tìm tin trong cuộc trò chuyện
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _vm.OpenChatSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    // Lăn chuột trên lớp xem ảnh đại diện: phóng to / thu nhỏ
    private void AvatarZoom_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta > 0) _vm.ZoomInCommand.Execute(null);
        else _vm.ZoomOutCommand.Execute(null);
        e.Handled = true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatViewModel.IsDarkMode)) ApplyTheme(_vm.IsDarkMode);
    }

    // Có tin mới khi cửa sổ không được chọn: nháy nút trên thanh taskbar + phát tiếng "ting"
    private void OnNotificationRequested()
    {
        if (IsActive) return;
        SystemSounds.Asterisk.Play();

        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = new WindowInteropHelper(this).Handle,
            dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,   // nháy đến khi người dùng mở lại cửa sổ
            uCount = 5,
            dwTimeout = 0
        };
        FlashWindowEx(ref info);
    }

    // ----- Chế độ sáng / tối: thay giá trị các màu Ds* (XAML dùng DynamicResource nên tự đổi theo) -----
    private static readonly Dictionary<string, (string Light, string Dark)> Palette = new()
    {
        ["DsSurface"] = ("#FFFFFF", "#1E232B"),       // nền chính
        ["DsChatBg"] = ("#F8FAFC", "#161A20"),        // nền khung tin nhắn
        ["DsText"] = ("#1B2433", "#E6EAF0"),          // chữ chính
        ["DsSub"] = ("#5A6475", "#A3ACB9"),           // chữ phụ
        ["DsMuted"] = ("#8E97A6", "#7D8693"),         // giờ, ghi chú
        ["DsBorder"] = ("#E1E6EE", "#2C333D"),        // đường kẻ
        ["DsInput"] = ("#F1F3F7", "#262C35"),         // ô tìm kiếm, ô nhập
        ["DsBubbleIn"] = ("#E8ECF2", "#2A313B"),      // bong bóng người khác
        ["DsHover"] = ("#F2F5FA", "#252B34"),         // rê chuột
        ["DsSelected"] = ("#E3ECF7", "#2B3A4F"),      // dòng đang chọn
        ["DsPrimarySoft"] = ("#E8EFF8", "#23344A"),   // nền nút tròn
        ["DsNav"] = ("#004B8D", "#0B2A4A"),           // thanh menu dọc
    };

    private void ApplyTheme(bool dark)
    {
        foreach (var (key, colors) in Palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(dark ? colors.Dark : colors.Light);
            Resources[key] = new SolidColorBrush(color);
        }
    }

    // ----- Gọi hàm FlashWindowEx của Windows (user32.dll) để nháy taskbar -----
    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    private const uint FLASHW_ALL = 3;
    private const uint FLASHW_TIMERNOFG = 12;

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
}
