using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ChatTop.Client.Services;

/// <summary>
/// 头像图片的解码与压缩。
/// 服务端只存一张 128×128 的小图（Base64），这里负责：
/// ① 把用户选的图中心裁剪成正方形、缩到 128 再压成 JPEG 上传；
/// ② 把拿到的 Base64 解码成可复用的 BitmapSource，并按内容缓存，避免列表滚动时反复解码。
/// </summary>
public static class AvatarStore
{
    /// <summary>上传时编码的边长：128 在 64px 头像框里已经够用，体积只有 5~10KB。</summary>
    private const int UploadSize = 128;

    /// <summary>解码尺寸与编码一致，列表里再小也只做缩放。</summary>
    private const int DecodeSize = 128;

    /// <summary>单张头像的二进制上限，与服务端一致（24KB）。</summary>
    private const int MaxUploadBytes = 24 * 1024;

    private static readonly Dictionary<string, BitmapSource> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> Order = new();
    private const int MaxCached = 120;

    public static BitmapSource? Decode(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64)) return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(base64, out var hit)) return hit;
        }

        try
        {
            var bytes = Convert.FromBase64String(base64);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = DecodeSize;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            lock (Cache)
            {
                if (!Cache.ContainsKey(base64))
                {
                    Cache[base64] = bmp;
                    Order.Enqueue(base64);
                    while (Cache.Count > MaxCached && Order.Count > 0)
                    {
                        var old = Order.Dequeue();
                        if (old != base64) Cache.Remove(old);
                    }
                }
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读用户选的图片 → 中心裁剪成正方形 → 128×128 JPEG → Base64。失败返回 null 并给出原因。</summary>
    public static string? FromFile(string path, out string? error)
    {
        error = null;
        try
        {
            var src = new BitmapImage();
            src.BeginInit();
            src.CacheOption = BitmapCacheOption.OnLoad;
            src.UriSource = new Uri(path);
            src.EndInit();

            var side = Math.Min(src.PixelWidth, src.PixelHeight);
            if (side <= 0) { error = "这张图片读不出尺寸"; return null; }

            var square = new CroppedBitmap(src,
                new Int32Rect((src.PixelWidth - side) / 2, (src.PixelHeight - side) / 2, side, side));
            var scaled = new TransformedBitmap(square, new ScaleTransform((double)UploadSize / side, (double)UploadSize / side));

            var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            var bytes = ms.ToArray();

            if (bytes.Length > MaxUploadBytes)
            {
                error = $"压到 128×128 还有 {bytes.Length / 1024} KB，超过 24KB 上限，换一张吧";
                return null;
            }
            return Convert.ToBase64String(bytes);
        }
        catch (Exception ex)
        {
            error = "读取图片失败：" + ex.Message;
            return null;
        }
    }
}
