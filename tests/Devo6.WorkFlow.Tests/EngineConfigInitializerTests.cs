using Devo6.WorkFlow.Cli;

namespace Devo6.WorkFlow.Tests;

/// <summary>
/// 初期設定を確定する直前の競合と入出力エラーを再現します。
/// </summary>
public sealed class EngineConfigInitializerTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("devo6-write-").FullName;
    private readonly StringWriter error = new();

    /// <summary>
    /// 同梱設定を読み込めなければそのパスを示し、作業先には何も作りません。
    /// </summary>
    [Fact]
    public void MissingDefaultsAreDiagnosedBeforeWriting()
    {
        string missing = Path.Combine(root, "missing.yaml");

        int result = EngineConfigInitializer.Run(["init", "--directory", root], missing, error);

        Assert.Equal(1, result);
        Assert.Contains(missing, error.ToString());
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    /// <summary>
    /// 書込み途中で失敗した場合、部分的なファイルを確定せず、同時に存在する他の一時ファイルを保護します。
    /// </summary>
    [Fact]
    public void InterruptedWriteRemovesOnlyOwnedTemp()
    {
        string other = Path.Combine(root, ".engine.other.tmp");
        File.WriteAllText(other, "other");

        int result = EngineConfigInitializer.Write(root, file =>
        {
            file.WriteByte(1);
            file.Flush();
            throw new IOException("write failed");
        }, error);

        Assert.Equal(1, result);
        Assert.Contains("write failed", error.ToString());
        Assert.Equal(other, Assert.Single(Directory.GetFileSystemEntries(root)));
        Assert.Equal("other", File.ReadAllText(other));
    }

    /// <summary>
    /// 書込み開始後に確定名が作成された場合も、先に確定した内容を変更しません。
    /// </summary>
    [Fact]
    public void ExistingNameAtCommitWins()
    {
        string output = Path.Combine(root, "engine.yaml");

        int result = EngineConfigInitializer.Write(root, file =>
        {
            file.WriteByte(2);
            File.WriteAllText(output, "winner");
        }, error);

        Assert.Equal(1, result);
        Assert.Contains("already exists", error.ToString());
        Assert.Equal(output, Assert.Single(Directory.GetFileSystemEntries(root)));
        Assert.Equal("winner", File.ReadAllText(output));
    }

    /// <summary>
    /// この試験の一時領域を回収します。
    /// </summary>
    public void Dispose()
    {
        error.Dispose();
        Directory.Delete(root, recursive: true);
    }
}
