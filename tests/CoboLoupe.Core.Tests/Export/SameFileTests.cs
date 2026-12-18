using System.Runtime.InteropServices;
using CoboLoupe.Core.Export;

namespace CoboLoupe.Core.Tests.Export;

/// <summary>書き出し先が元のファイルと同じかの判定（パスの文字列が違っても同じ実体なら同じ）。</summary>
public class SameFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cobo-same-" + Guid.NewGuid().ToString("N"));
    public SameFileTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Make(string name) { var p = Path.Combine(_dir, name); File.WriteAllText(p, name); return p; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newName, string existing, IntPtr sa);

    [Fact] public void SamePath_IsSame()
    {
        var a = Make("a.dat");
        Assert.True(RecordWriter.IsSameFile(a, Path.Combine(_dir, ".", "a.dat")));
    }

    [Fact] public void DifferentFiles_AreNotSame()
    {
        Assert.False(RecordWriter.IsSameFile(Make("a.dat"), Make("b.dat")));
    }

    [Fact] public void MissingDestination_IsNotSame()
    {
        Assert.False(RecordWriter.IsSameFile(Path.Combine(_dir, "new.dat"), Make("a.dat")));
    }

    [Fact] public void HardLink_IsSame_OnWindows()
    {
        if (!OperatingSystem.IsWindows()) return; // Unix のハードリンクは対象外（シンボリックリンクは下で確認）
        var a = Make("a.dat");
        var b = Path.Combine(_dir, "b.dat");
        Assert.True(CreateHardLink(b, a, IntPtr.Zero));
        Assert.True(RecordWriter.IsSameFile(b, a));
    }

    [Fact] public void SymlinkedDirectory_IsSame_OnUnix() // Mac の /tmp → /private/tmp と同じ形
    {
        if (OperatingSystem.IsWindows()) return; // Windows はシンボリックリンク作成に権限が要る。ファイル ID 比較で同じ扱いになる
        var real = Path.Combine(_dir, "real"); Directory.CreateDirectory(real);
        var a = Path.Combine(real, "a.dat"); File.WriteAllText(a, "x");
        var alias = Path.Combine(_dir, "alias"); Directory.CreateSymbolicLink(alias, real);
        Assert.True(RecordWriter.IsSameFile(Path.Combine(alias, "a.dat"), a));
    }

    [Fact] public void CaseDifference_FollowsFileSystem()
    {
        var a = Make("data.dat");
        var upper = Path.Combine(_dir, "DATA.dat");
        if (OperatingSystem.IsLinux())
        {
            File.WriteAllText(upper, "other");
            Assert.False(RecordWriter.IsSameFile(upper, a));
        }
        else Assert.True(RecordWriter.IsSameFile(upper, a)); // Windows・Mac（既定）は大文字小文字を区別しない
    }
}
