using Devo6.WorkFlow.Cli;
using Xunit;

namespace Devo6.WorkFlow.Tests;

/// <summary>Windows 置換APIが返す失敗時のファイル配置と旧ログ回収を、実ファイルで確認します。</summary>
public sealed class LegacyLogRecoveryTests
{
    /// <summary>元の名前が残る場合、改名済みの場合、復元先が再利用された場合のすべてで旧本文が残ります。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PartialReplacementNeverDiscardsOriginal(bool originalWasRenamed, bool nameReused)
    {
        var directory = Directory.CreateTempSubdirectory("devo6-recovery-");
        try
        {
            string path = Path.Combine(directory.FullName, "test.log");
            string candidate = path + ".tmp";
            string backup = path + ".original";
            File.WriteAllText(path, "prior data"); File.WriteAllText(candidate, "new data");
            var error = Assert.Throws<IOException>(() => LogMigrationSecurity.ReplaceWithRecovery(candidate, path, backup,
                (fresh, prior, recovery) =>
                {
                    if (originalWasRenamed) File.Move(prior, recovery);
                    if (nameReused) File.WriteAllText(prior, "other content");
                    throw new IOException("Injected native partial replacement.");
                }));
            Assert.Contains(backup, error.Message);
            Assert.Equal("prior data", File.ReadAllText(nameReused ? backup : path));
            Assert.Equal("new data", File.ReadAllText(candidate));
            if (nameReused) Assert.Equal("other content", File.ReadAllText(path));
        }
        finally { directory.Delete(true); }
    }

    /// <summary>リンクを経由しても、リンク元・リンク先のどちらも旧本文から変わらないことを確認します。</summary>
    [LinuxLinksTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinkedLogRemainsUnchanged(bool hardLink)
    {
        var directory = Directory.CreateTempSubdirectory("devo6-log-link-");
        try
        {
            string target = Path.Combine(directory.FullName, "actual.log");
            string alias = Path.Combine(directory.FullName, "alias.log");
            File.WriteAllText(target, "original log");
            if (hardLink)
                Assert.Equal(0, Link(target, alias));
            else
                File.CreateSymbolicLink(alias, target);
            Assert.Throws<IOException>(() => { using var log = new EngineLogFile(alias, EngineLoggingFormat.Text); });
            Assert.Equal("original log", File.ReadAllText(target));
            Assert.Equal("original log", File.ReadAllText(alias));
            if (!hardLink) Assert.Equal(target, new FileInfo(alias).LinkTarget);
        }
        finally { directory.Delete(true); }
    }

    private sealed class LinuxLinksTheoryAttribute : TheoryAttribute
    {
        /// <summary>POSIX のリンクを使う試験を Linux でのみ有効にします。</summary>
        public LinuxLinksTheoryAttribute()
        {
            if (!OperatingSystem.IsLinux()) Skip = "Uses POSIX link fixtures.";
        }
    }

    /// <summary>試験用ファイルにハードリンクを作成します。</summary>
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link(string source, string destination);
}
