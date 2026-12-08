using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace KeyboardTyper;

/// <summary>
/// Compact single-line share code for macros (inspired by Logitech OMM's HITS share/import code).
/// Format: ITB1:&lt;Base64Url(Deflate(UTF8(MacroCode JSON)))&gt;
/// </summary>
internal static class MacroShareCode
{
    internal const string Prefix = "ITB1:";
    private const int MaxDecodedBytes = 2_000_000;

    internal static string Encode(MacroRecipe macro)
    {
        string json = MacroCode.Write(macro);
        byte[] raw = Encoding.UTF8.GetBytes(json);
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(raw, 0, raw.Length);
        string encoded = Convert.ToBase64String(output.ToArray())
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return Prefix + encoded;
    }

    internal static MacroRecipe Decode(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new FormatException("分享码为空。");
        string trimmed = code.Trim();
        if (trimmed.StartsWith("{", StringComparison.Ordinal))
            return MacroCode.ReadMacro(trimmed);
        if (!trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"分享码格式不正确，应以 {Prefix} 开头或为完整宏 JSON。");

        string payload = trimmed.Substring(Prefix.Length).Replace('-', '+').Replace('_', '/');
        int pad = (4 - payload.Length % 4) % 4;
        if (pad > 0)
            payload += new string('=', pad);

        byte[] compressed;
        try
        {
            compressed = Convert.FromBase64String(payload);
        }
        catch (FormatException error)
        {
            throw new FormatException("分享码包含无效字符，请确认已完整复制。", error);
        }

        string json;
        try
        {
            using var input = new MemoryStream(compressed);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] buffer = new byte[4096];
            int total = 0;
            int read;
            while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxDecodedBytes)
                    throw new FormatException("分享码解压后超出大小限制。");
                output.Write(buffer, 0, read);
            }
            json = Encoding.UTF8.GetString(output.ToArray());
        }
        catch (FormatException)
        {
            throw;
        }
        catch (Exception error) when (error is InvalidDataException or DecoderFallbackException)
        {
            throw new FormatException("分享码已损坏或无法解压。", error);
        }

        return MacroCode.ReadMacro(json);
    }
}
