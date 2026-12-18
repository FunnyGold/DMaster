using System.ComponentModel;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DMaster.Core;

/// <summary>
/// 敏感字符串字段的 JSON 转换器：Windows 上使用 DPAPI（CurrentUser）加密落盘，
/// 序列化格式为 <c>dpapi:base64</c>。读取时兼容旧版本的明文；null 和空字符串原样保留。
/// </summary>
public sealed class ProtectedStringJsonConverter : JsonConverter<string?>
{
    public const string Prefix = "dpapi:";

    public static ProtectedStringJsonConverter Instance { get; } = new();

    private const int CryptProtectUiForbidden = 0x1;

    // DPAPI 每次加密会带随机盐；缓存同一进程内的密文，保证内容没变时 tasks.json 序列化结果稳定，
    // AppServices.SaveTasks 才能按内容去重，不会因为随机密文每 3 秒重写一次文件。
    private static readonly ConcurrentDictionary<string, string> ProtectedCache = new(StringComparer.Ordinal);

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("敏感字段应为字符串。");

        var value = reader.GetString();
        if (string.IsNullOrEmpty(value)) return value;

        // 旧数据里的明文直接使用，下次保存时会自动改写成密文。
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return value;
        if (!OperatingSystem.IsWindows()) return value;

        if (TryUnprotect(value, out var plain, logFailure: true)) return plain;

        // 解密失败不丢字段：保留原字符串，避免整份任务/设置被判为损坏。
        return value;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (value.Length == 0)
        {
            writer.WriteStringValue(value);
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            writer.WriteStringValue(value);
            return;
        }

        // 已经是能解开的密文（例如外部传入）就不重复包裹；否则一律按明文加密。
        if (value.StartsWith(Prefix, StringComparison.Ordinal) &&
            TryUnprotect(value, out _, logFailure: false))
        {
            writer.WriteStringValue(value);
            return;
        }

        if (!TryProtect(value, out var protectedValue))
            throw new JsonException("敏感字段加密失败。");

        writer.WriteStringValue(protectedValue);
    }

    private static bool TryProtect(string plain, out string protectedValue)
    {
        if (ProtectedCache.TryGetValue(plain, out var cached))
        {
            protectedValue = cached;
            return true;
        }

        protectedValue = "";
        try
        {
            var cipher = Protect(Encoding.UTF8.GetBytes(plain));
            var candidate = Prefix + Convert.ToBase64String(cipher);
            if (ProtectedCache.Count > 1024) ProtectedCache.Clear();
            protectedValue = ProtectedCache.GetOrAdd(plain, candidate);
            return true;
        }
        catch (Exception ex)
        {
            CoreLog.Note($"[warn] DPAPI 加密失败：{ex.GetType().Name}");
            return false;
        }
    }

    private static bool TryUnprotect(string value, out string plain, bool logFailure)
    {
        plain = "";
        try
        {
            var payload = value.Substring(Prefix.Length);
            var cipher = Convert.FromBase64String(payload);
            plain = Encoding.UTF8.GetString(Unprotect(cipher));
            return true;
        }
        catch (Exception ex)
        {
            if (logFailure)
                CoreLog.Note($"[warn] DPAPI 解密失败：{ex.GetType().Name}");
            return false;
        }
    }

    private static byte[] Protect(byte[] data)
    {
        var inputPtr = IntPtr.Zero;
        var output = new DataBlob();
        try
        {
            inputPtr = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, inputPtr, data.Length);

            var input = new DataBlob { cbData = data.Length, pbData = inputPtr };
            if (!CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                                  CryptProtectUiForbidden, out output))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var result = new byte[output.cbData];
            if (output.cbData > 0)
                Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            if (inputPtr != IntPtr.Zero) Marshal.FreeHGlobal(inputPtr);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    private static byte[] Unprotect(byte[] data)
    {
        var inputPtr = IntPtr.Zero;
        var output = new DataBlob();
        try
        {
            inputPtr = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, inputPtr, data.Length);

            var input = new DataBlob { cbData = data.Length, pbData = inputPtr };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                                    CryptProtectUiForbidden, out output))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var result = new byte[output.cbData];
            if (output.cbData > 0)
                Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            if (inputPtr != IntPtr.Zero) Marshal.FreeHGlobal(inputPtr);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }
}
