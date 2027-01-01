using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ViChat.Shared;

namespace ViChat.Client.Models;

// Một tin nhắn hiển thị trong khung chat: tin chữ, thẻ file hoặc ảnh.
// Kế thừa ObservableObject để thanh tiến trình, trạng thái, ảnh tự cập nhật trên giao diện.
public partial class ChatMessage : ObservableObject
{
    // ===== Phần cũ (tin chữ) =====
    public string Room { get; init; } = "";
    // Id của tin trong CSDL server (để không hiện trùng khi tải lịch sử).
    // Bản 1.4: đổi được (file vừa gửi chưa có Id, server báo FILE_SAVED thì mới có) -> các nút tự bật lên
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasServerId), nameof(CanDownload))]
    [NotifyCanExecuteChangedFor(nameof(ReplyCommand), nameof(RecallCommand), nameof(ReactCommand),
                                nameof(PinCommand), nameof(OpenCommand), nameof(DownloadCommand))]
    private string msgId = "";
    public string From { get; init; } = "";
    // Tin chữ; với file là dòng tóm tắt "📎 tên file". Đổi được (khi tin bị thu hồi).
    [ObservableProperty] private string content = "";
    public string Time { get; init; } = "";
    public bool IsMine { get; init; }     // tin của mình -> bong bóng tím bên phải
    public bool IsSystem { get; init; }   // "... đã vào phòng" -> chữ xám ở giữa

    // Bản 1.4: tìm tin trong cuộc trò chuyện (Ctrl+F) -> viền vàng cho tin khớp, viền đậm cho tin đang xem
    [ObservableProperty] private bool isSearchHit;
    [ObservableProperty] private bool isCurrentHit;

    // Tin thuộc chat riêng (khóa bắt đầu bằng "@") -> không cần hiện tên người gửi
    public bool IsPrivateChat => Room.StartsWith("@");

    // ===== TLUBot =====
    public bool IsBot => From.Equals(BotInfo.Username, StringComparison.OrdinalIgnoreCase);
    public string DisplayFrom => IsBot ? BotInfo.DisplayName : From;

    // Câu hỏi gợi ý bot gửi kèm (hiện thành nút dưới tin). Chỉ tin mới nhất của bot có nút.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestions))]
    private string[] suggestions = Array.Empty<string>();
    public bool HasSuggestions => Suggestions.Length > 0;

    public string Initials => AvatarHelper.Initials(From);
    public string AvatarColor => AvatarHelper.ColorFor(From);
    public AvatarEntry Avatar => AvatarStore.For(From);   // ảnh đại diện thật (nếu người gửi đã đặt)

    // ===== Bản 1.3: trả lời, chuyển tiếp, nhắc tên, thu hồi, cảm xúc =====
    public string ReplyTo { get; init; } = "";     // Id tin được trả lời ("" = không trả lời tin nào)
    public string ReplyFrom { get; init; } = "";   // người viết tin được trả lời
    public string ReplyText { get; init; } = "";   // nội dung trích ngắn của tin được trả lời
    public bool HasReply => ReplyTo.Length > 0;
    public string ReplyHeader => $"↩ Trả lời {ReplyFrom}";

    public bool IsForwarded { get; init; }         // tin được chuyển tiếp từ nơi khác
    public bool MentionsMe { get; init; }          // nội dung có "@tên của mình"

    // Tin có Id thật trong CSDL (tin hệ thống, file đang gửi thì không có) -> mới thả cảm xúc / trả lời / thu hồi được
    public bool HasServerId => long.TryParse(MsgId, out _);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReplyCommand), nameof(RecallCommand), nameof(ReactCommand),
                                nameof(CopyCommand), nameof(ForwardCommand), nameof(PinCommand))]
    private bool isRecalled;                       // true -> hiện "Tin nhắn đã được thu hồi"

    // Các "viên" cảm xúc dưới bong bóng: ❤️ 2, 😆 1...
    public ObservableCollection<ReactionChip> ReactionChips { get; } = new();
    public bool HasReactions => ReactionChips.Count > 0;

    // Cập nhật cảm xúc từ bảng { emoji: [user, ...] } server gửi về
    public void SetReactions(Dictionary<string, List<string>>? map, string me)
    {
        ReactionChips.Clear();
        if (map != null)
            foreach (var (emoji, users) in map)
                if (users.Count > 0)
                    ReactionChips.Add(new ReactionChip(emoji, users, me));
        OnPropertyChanged(nameof(HasReactions));
    }

    // ----- Các thao tác trên một tin (menu chuột phải, thanh cảm xúc) -----
    // ChatMessage không biết gì về mạng, nên chỉ "báo lên" cho ChatViewModel xử lý.
    public static event Action<ChatMessage, string, string?>? ActionRequested;

    private bool CanUseServer() => HasServerId && !IsRecalled;
    private bool CanRecall() => IsMine && HasServerId && !IsRecalled;
    private bool CanCopyOrForward() => !IsRecalled && !IsSystem;

    [RelayCommand(CanExecute = nameof(CanUseServer))]
    private void Reply() => ActionRequested?.Invoke(this, "reply", null);

    [RelayCommand(CanExecute = nameof(CanUseServer))]
    private void React(string emoji) => ActionRequested?.Invoke(this, "react", emoji);

    [RelayCommand(CanExecute = nameof(CanCopyOrForward))]
    private void Forward() => ActionRequested?.Invoke(this, "forward", null);

    [RelayCommand(CanExecute = nameof(CanCopyOrForward))]
    private void Copy() => ActionRequested?.Invoke(this, "copy", null);

    [RelayCommand(CanExecute = nameof(CanRecall))]
    private void Recall() => ActionRequested?.Invoke(this, "recall", null);

    [RelayCommand]
    private void DeleteForMe() => ActionRequested?.Invoke(this, "delete", null);

    // Bản 1.4: ghim tin (hiện ở thanh ghim dưới header), tải file cũ từ server
    [RelayCommand(CanExecute = nameof(CanUseServer))]
    private void Pin() => ActionRequested?.Invoke(this, "pin", null);

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private void Download() => ActionRequested?.Invoke(this, "download", null);

    // File / ảnh đã lưu trên server mà máy này chưa có bản sao -> tải được
    public bool CanDownload =>
        (Kind == FileKinds.File || Kind == FileKinds.Image) && HasServerId && !IsRecalled &&
        !IsTransferring && string.IsNullOrEmpty(SavedPath);

    // ===== Phần mới (file / ảnh) =====
    public string Kind { get; init; } = "text";   // "text" | FileKinds.File ("file") | FileKinds.Image ("image")
    public string FileId { get; set; } = "";      // bên gửi chỉ biết sau khi FileSender tạo FILE_START
    public string FileName { get; init; } = "";
    public long FileSize { get; init; }
    public string FileSizeText => FormatSize(FileSize);

    [ObservableProperty] private int progress;            // 0..100

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(DownloadCommand))]
    private bool isTransferring;                          // true -> hiện thanh tiến trình

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string status = "";                           // "Đang gửi...", "Đã gửi", "Lỗi: ..."
    public bool HasStatus => Status.Length > 0;

    // true khi file đã được kiểm tra mã SHA-256 khớp -> hiện huy hiệu "SHA-256 ✓"
    [ObservableProperty] private bool isVerified;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(DownloadCommand))]
    private string? savedPath;                            // đường dẫn file trên máy (để mở / xem ảnh)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    private ImageSource? thumbnail;                       // ảnh thu nhỏ hiển thị trong bong bóng
    public bool HasThumbnail => Thumbnail != null;

    // Thư viện tự gọi khi SavedPath đổi: nếu là ảnh thì nạp ảnh để hiển thị
    partial void OnSavedPathChanged(string? value)
    {
        if (Kind == FileKinds.Image && !string.IsNullOrEmpty(value))
            Thumbnail = LoadImage(value);
    }

    // Bấm vào bong bóng -> mở file bằng chương trình mặc định của Windows.
    // Bản 1.4: máy này chưa có file (file cũ / nhận lúc offline) -> bấm vào là tải từ server về
    private bool CanOpen() => !string.IsNullOrEmpty(SavedPath) && File.Exists(SavedPath);
    private bool CanOpenOrDownload() => CanOpen() || CanDownload;

    [RelayCommand(CanExecute = nameof(CanOpenOrDownload))]
    private void Open()
    {
        if (!CanOpen())
        {
            if (CanDownload) ActionRequested?.Invoke(this, "download", null);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(SavedPath!) { UseShellExecute = true });
        }
        catch
        {
            Status = "Không mở được file.";
        }
    }

    // ===== Hàm phụ =====
    private static ImageSource? LoadImage(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // đọc xong đóng file ngay, không khóa file
            bmp.DecodePixelWidth = 560;                   // thu nhỏ khi giải mã cho đỡ tốn RAM
            bmp.UriSource = new Uri(Path.GetFullPath(path));
            bmp.EndInit();
            bmp.Freeze();                                 // cho phép dùng ở mọi luồng
            return bmp;
        }
        catch
        {
            return null;   // ảnh hỏng/không đọc được -> vẫn hiện dạng thẻ file
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB"
    };
}