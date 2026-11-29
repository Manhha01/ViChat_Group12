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

    // Cắt ảnh thành hình vuông ở giữa, thu nhỏ còn 128x128, lưu PNG (vài chục KB)
    public static byte[] MakeAvatarPng(string path, int size = 128)
    {
        var src = new BitmapImage();
        src.BeginInit();
        src.CacheOption = BitmapCacheOption.OnLoad;
        src.UriSource = new Uri(path);
        src.EndInit();

        int side = Math.Min(src.PixelWidth, src.PixelHeight);
        var crop = new CroppedBitmap(src,
            new Int32Rect((src.PixelWidth - side) / 2, (src.PixelHeight - side) / 2, side, side));

        // TransformedBitmap tính theo pixel của ảnh gốc
        double scale = (double)size / side;
        var scaled = new TransformedBitmap(crop, new ScaleTransform(scale, scale));

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(scaled));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}
