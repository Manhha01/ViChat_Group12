using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ViChat.Client.Models;

// Ảnh đại diện của MỘT người. Giao diện bind vào Avatar.Image / Avatar.HasImage,
// nên khi ảnh tới (gói AVATAR) mọi chỗ đang hiện người đó tự đổi theo.
public partial class AvatarEntry : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImage))]
    private ImageSource? image;

    public bool HasImage => Image != null;
}

// Kho ảnh đại diện dùng chung cho cả ứng dụng (chỉ dùng trên luồng giao diện)
public static class AvatarStore
{
    private static readonly Dictionary<string, AvatarEntry> Entries = new(StringComparer.OrdinalIgnoreCase);

    // Luôn trả về CÙNG một đối tượng cho cùng một tên (chưa có ảnh thì Image = null)
    public static AvatarEntry For(string name)
    {
        if (!Entries.TryGetValue(name, out var entry))
        {
            entry = new AvatarEntry();
            Entries[name] = entry;
        }
        return entry;
    }

    public static void Set(string name, byte[] bytes)
    {
        var img = Load(bytes);
        if (img != null) For(name).Image = img;
    }

    private static ImageSource? Load(byte[] bytes)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // Cắt ảnh thành hình vuông ở giữa, thu về 512x512, lưu JPEG (khoảng 30-80 KB).
    // Bản 1.3: tăng từ 128 lên 512 để khi bấm xem ảnh phóng to vẫn nét.
    public static byte[] MakeAvatarJpeg(string path, int size = 512)
    {
        var src = new BitmapImage();
        src.BeginInit();
        src.CacheOption = BitmapCacheOption.OnLoad;
        src.UriSource = new Uri(path);
        src.EndInit();

        int side = Math.Min(src.PixelWidth, src.PixelHeight);
        var crop = new CroppedBitmap(src,
            new Int32Rect((src.PixelWidth - side) / 2, (src.PixelHeight - side) / 2, side, side));
        size = Math.Min(size, side);   // ảnh nhỏ thì không phóng to thêm

        // Vẽ lên nền trắng (ảnh PNG trong suốt khi lưu JPEG sẽ không bị nền đen)
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, size, size));
            dc.DrawImage(crop, new Rect(0, 0, size, size));
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}
