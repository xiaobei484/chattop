using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ChatTop.Client.Services;

/// <summary>
/// 聊天图片的压缩与解码。
/// 跟头像不一样：头像要方、要小；聊天图得保留比例、看得清。
/// 做法是长边压到 720，再按质量阶梯往下试，直到塞进 45KB（Base64 之后约 60KB）。
/// </summary>
public static class ChatImage
{
    private const int MaxEdge = 720;           // 长边像素
    private const int MaxBytes = 45 * 1024;    // 编码后的 JPEG 原始字节
    private const int DecodeWidth = 360;       // 气泡里显示用的解码宽度

    private static readonly int[] Qualities = { 85, 78, 70, 62, 55 };

    private static readonly Dictionary<string, BitmapSource> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> Order = new();
    private const int MaxCached = 60;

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
            return FromBitmapSource(src, out error);
        }
        catch (Exception ex)
        {
            error = "读取图片失败：" + ex.Message;
            return null;
        }
    }

    public static string? FromBitmapSource(BitmapSource src, out string? error)
    {
        error = null;
        try
        {
            if (src.PixelWidth <= 0 || src.PixelHeight <= 0)
            {
                error = "这张图片读不出尺寸";
                return null;
            }

            var scale = Math.Min(1.0, (double)MaxEdge / Math.Max(src.PixelWidth, src.PixelHeight));

            for (var round = 0; round < 3; round++)
            {
                var target = scale * Math.Pow(0.8, round);
                BitmapSource frame = src;
                if (target < 1.0)
                {
                    var w = Math.Max(1, (int)Math.Round(src.PixelWidth * target));
                    var h = Math.Max(1, (int)Math.Round(src.PixelHeight * target));
                    frame = new TransformedBitmap(src, new ScaleTransform((double)w / src.PixelWidth, (double)h / src.PixelHeight));
                }

                foreach (var q in Qualities)
                {
                    var encoder = new JpegBitmapEncoder { QualityLevel = q };
                    encoder.Frames.Add(BitmapFrame.Create(frame));
                    using var ms = new MemoryStream();
                    encoder.Save(ms);
                    var bytes = ms.ToArray();
                    if (bytes.Length <= MaxBytes) return Convert.ToBase64String(bytes);
                }
            }

            error = "这张图压到 720、质量 55 还是超过 45KB，换一张小点的吧";
            return null;
        }
        catch (Exception ex)
        {
            error = "处理图片失败：" + ex.Message;
            return null;
        }
    }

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
            bmp.DecodePixelWidth = DecodeWidth;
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
}
