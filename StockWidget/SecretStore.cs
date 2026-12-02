using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace StockWidget;
static class SecretStore
{
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
    static byte[] Transform(byte[] bytes, bool protect)
    {
        var input = new Blob { Length = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) }; Marshal.Copy(bytes, 0, input.Data, bytes.Length);
        try { Blob result; bool ok = protect ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out result) : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out result); if (!ok) throw new System.ComponentModel.Win32Exception(); try { var output = new byte[result.Length]; Marshal.Copy(result.Data, output, 0, output.Length); return output; } finally { LocalFree(result.Data); } }
        finally { Marshal.FreeHGlobal(input.Data); }
    }
    public static void Write(string directory, string id, string secret)
    {
        Directory.CreateDirectory(directory);
        var plain = JsonSerializer.SerializeToUtf8Bytes(new[] { id, secret });
        var temporary = Path.Combine(directory, $"credentials-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, Transform(plain, true));
            File.Move(temporary, Path.Combine(directory, "credentials.dat"), overwrite: true);
        }
        finally
        {
            Array.Clear(plain);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
    public static string[] Read(string directory) { var plain = Transform(File.ReadAllBytes(Path.Combine(directory, "credentials.dat")), false); try { var data = JsonSerializer.Deserialize<string[]>(plain); return data is { Length: 2 } ? data : throw new InvalidDataException(); } finally { Array.Clear(plain); } }
}
