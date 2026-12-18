using System.Text;

namespace CoboLoupe.Core.Tests;

/// <summary>テスト用の一時ファイルと Fixture のパス。</summary>
public sealed class TempFile : IDisposable
{
    public string Path { get; }
    public TempFile(byte[] content, string ext = ".dat")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "coboloupe_" + Guid.NewGuid().ToString("N") + ext);
        File.WriteAllBytes(Path, content);
    }
    public static TempFile Text(string text, Encoding enc, string ext = ".cpy") => new(enc.GetBytes(text), ext);
    public void Dispose()
    {
        try { if (File.Exists(Path)) File.Delete(Path); } catch { }
        try { if (File.Exists(Path + ".tmp")) File.Delete(Path + ".tmp"); } catch { }
    }
    public static implicit operator string(TempFile t) => t.Path;
}

public static class Fx
{
    public static string P(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
    public static string NewOutPath(string ext = ".dat") =>
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "coboloupe_out_" + Guid.NewGuid().ToString("N") + ext);
    static Fx() { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }
    public static Encoding Sjis => Encoding.GetEncoding(932);
}
