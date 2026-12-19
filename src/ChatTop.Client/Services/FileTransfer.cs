using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChatTop.Client.Services;

/// <summary>
/// 文件收发。字节不经过服务端：客户端分块 AES-GCM 加密后直传 Supabase 私有桶，
/// 服务端只签发一次性的上传/下载地址，存储桶里从头到尾都是密文。
/// 密钥串 = base64(32 字节密钥 + 12 字节起始 IV)，放在聊天消息里一起发。
/// </summary>
public static class FileTransfer
{
    public const long MaxBytes = 50L * 1024 * 1024;
    private const int ChunkSize = 1 << 20;          // 1MB 一块
    private const int TagSize = 16;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public record Ticket(string Path, string UploadUrl);

    /// <summary>加密到临时文件；成功返回密文路径，失败返回错误文本。</summary>
    public static async Task<(string? cipherPath, string keyBlob, string? error)> EncryptAsync(string sourcePath)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            if (info.Length <= 0) return (null, "", "空文件没什么可发的");
            if (info.Length > MaxBytes) return (null, "", $"单文件最大 {MaxBytes / 1024 / 1024}MB");

            var key = RandomNumberGenerator.GetBytes(32);
            var iv = RandomNumberGenerator.GetBytes(12);
            var keyBlob = Convert.ToBase64String(key.Concat(iv).ToArray());

            var target = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "chattop_" + Guid.NewGuid().ToString("N") + ".ctf");

            await using var src = File.OpenRead(sourcePath);
            await using var dst = File.Create(target);

            var plain = new byte[ChunkSize];
            var cipher = new byte[ChunkSize];
            var tag = new byte[TagSize];
            var nonce = new byte[12];
            iv.CopyTo(nonce, 0);

            using var aes = new AesGcm(key, TagSize);
            for (long i = 0; ; i++)
            {
                var read = await src.ReadAsync(plain);
                if (read <= 0) break;
                BitConverter.TryWriteBytes(nonce.AsSpan(4), i);
                aes.Encrypt(nonce, plain.AsSpan(0, read), cipher.AsSpan(0, read), tag);
                await dst.WriteAsync(cipher, 0, read);
                await dst.WriteAsync(tag, 0, TagSize);
            }

            return (target, keyBlob, null);
        }
        catch (Exception ex)
        {
            return (null, "", "加密失败：" + ex.Message);
        }
    }

    /// <summary>解密到临时文件。</summary>
    public static async Task<(string? plainPath, string? error)> DecryptAsync(string cipherPath, string keyBlob)
    {
        try
        {
            var all = Convert.FromBase64String(keyBlob);
            if (all.Length != 44) return (null, "密钥信息不完整");

            var key = all[..32];
            var iv = all[32..44];

            var target = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "chattop_open_" + Guid.NewGuid().ToString("N") + ".bin");

            await using var src = File.OpenRead(cipherPath);
            await using var dst = File.Create(target);

            var buffer = new byte[ChunkSize + TagSize];
            var plain = new byte[ChunkSize];
            var nonce = new byte[12];
            iv.CopyTo(nonce, 0);

            using var aes = new AesGcm(key, TagSize);
            for (long i = 0; ; i++)
            {
                var read = await ReadFullAsync(src, buffer);
                if (read <= 0) break;
                if (read <= TagSize) return (null, "文件内容不完整");

                var data = read - TagSize;
                BitConverter.TryWriteBytes(nonce.AsSpan(4), i);
                aes.Decrypt(nonce, buffer.AsSpan(0, data), buffer.AsSpan(data, TagSize), plain.AsSpan(0, data));
                await dst.WriteAsync(plain, 0, data);
            }

            return (target, null);
        }
        catch (CryptographicException)
        {
            return (null, "解密失败：密钥对不上，或文件在传输中被改过");
        }
        catch (Exception ex)
        {
            return (null, "解密失败：" + ex.Message);
        }
    }

    private static async Task<int> ReadFullAsync(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total));
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    /// <summary>向服务端要一个存储路径和上传地址。</summary>
    public static async Task<(Ticket? ticket, string? error)> RequestTicketAsync(string baseUrl, string token, long size)
    {
        try
        {
            var url = $"{baseUrl.TrimEnd('/')}/api/file/ticket?token={Uri.EscapeDataString(token)}&size={size}";
            using var resp = await Http.GetAsync(url);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                return (null, root.TryGetProperty("error", out var e) ? e.GetString() : "服务端拒绝了这次上传");
            return (new Ticket(root.GetProperty("path").GetString()!, root.GetProperty("uploadUrl").GetString()!), null);
        }
        catch (Exception ex)
        {
            return (null, "拿不到上传地址：" + ex.Message);
        }
    }

    /// <summary>把密文 PUT 到签名地址；成功返回 null。</summary>
    public static async Task<string?> UploadAsync(string uploadUrl, string cipherPath)
    {
        try
        {
            await using var stream = File.OpenRead(cipherPath);
            using var content = new StreamContent(stream);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var resp = await Http.PutAsync(uploadUrl, content);
            return resp.IsSuccessStatusCode ? null : "上传失败：" + (int)resp.StatusCode;
        }
        catch (Exception ex)
        {
            return "上传失败：" + ex.Message;
        }
    }

    /// <summary>要一个下载地址（10 分钟内有效）。</summary>
    public static async Task<(string? url, string? error)> RequestDownloadUrlAsync(string baseUrl, string token, string path)
    {
        try
        {
            var url = $"{baseUrl.TrimEnd('/')}/api/file/link?token={Uri.EscapeDataString(token)}&path={Uri.EscapeDataString(path)}";
            using var resp = await Http.GetAsync(url);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                return (null, root.TryGetProperty("error", out var e) ? e.GetString() : "服务端没给下载地址");
            return (root.GetProperty("url").GetString(), null);
        }
        catch (Exception ex)
        {
            return (null, "拿不到下载地址：" + ex.Message);
        }
    }

    /// <summary>下载密文到临时文件。</summary>
    public static async Task<(string? path, string? error)> DownloadAsync(string url)
    {
        try
        {
            var target = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "chattop_dl_" + Guid.NewGuid().ToString("N") + ".ctf");
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode) return (null, "下载失败：" + (int)resp.StatusCode);

            await using (var src = await resp.Content.ReadAsStreamAsync())
            await using (var dst = File.Create(target))
            {
                await src.CopyToAsync(dst);
            }
            return (target, null);
        }
        catch (Exception ex)
        {
            return (null, "下载失败：" + ex.Message);
        }
    }
}
