using Devo6.WorkFlow.Cli;
using System.Diagnostics;
using Xunit.Abstractions;

namespace Devo6.WorkFlow.Tests;

/// <summary>
/// 利用者の作業ディレクトリから初期化コマンドを実行し、生成結果と既存ファイルの保護を確認します。
/// </summary>
/// <param name="log">試験の前提を満たさない環境で、その理由を記録します。</param>
public sealed class CliInitTests(ITestOutputHelper log) : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("devo6-init-").FullName;
    private readonly string defaults = Path.Combine(AppContext.BaseDirectory, "config", "engine.defaults.yaml");

    /// <summary>
    /// 作業先に同名の既定ファイルや副作用のある入口があっても、配布物から設定だけを生成します。
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("main.csx")]
    [InlineData("main.cs")]
    public async Task WritesOnlyPackagedDefaultsWithoutRunningEntry(string? entry)
    {
        Directory.CreateDirectory(Path.Combine(root, "config"));
        File.WriteAllText(Path.Combine(root, "config", "engine.defaults.yaml"), "unexpected");
        if (entry is not null)
        {
            File.WriteAllText(Path.Combine(root, entry), """System.IO.File.WriteAllText("executed", "yes");""");
        }

        var result = await ExecuteAsync("init");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal(File.ReadAllBytes(defaults), File.ReadAllBytes(Path.Combine(root, "engine.yaml")));
        Assert.False(File.Exists(Path.Combine(root, "executed")));
        Assert.Equal(entry is null ? 2 : 3, Directory.GetFileSystemEntries(root).Length);
    }

    /// <summary>
    /// 相対指定と絶対指定のどちらでも、指定した既存ディレクトリだけに生成します。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolvesDirectoryFromWorkingDirectory(bool absolute)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, "作業 folder")).FullName;

        var result = await ExecuteAsync("init", "--directory", absolute ? path : "作業 folder");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal(File.ReadAllBytes(defaults), File.ReadAllBytes(Path.Combine(path, "engine.yaml")));
        Assert.False(File.Exists(Path.Combine(root, "engine.yaml")));
    }

    /// <summary>
    /// 存在しないディレクトリや通常ファイルの指定では、作成・変更せず入出力エラーを報告します。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectsInvalidDirectoryWithoutCreatingIt(bool existingFile)
    {
        string path = Path.Combine(root, "not-a-directory");
        if (existingFile)
        {
            File.WriteAllText(path, "original");
        }

        var result = await ExecuteAsync("init", "--directory", path);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("I/O", result.Error);
        Assert.Contains(path, result.Error);
        Assert.False(Directory.Exists(path));
        Assert.Equal(existingFile ? "original" : null, File.Exists(path) ? File.ReadAllText(path) : null);
        Assert.False(File.Exists(Path.Combine(root, "engine.yaml")));
    }

    /// <summary>
    /// 既存の出力ファイル・ディレクトリと他の生成処理の一時ファイルを変更しません。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NeverReplacesExistingEntryOrDeletesOtherTemps(bool directory)
    {
        string output = Path.Combine(root, "engine.yaml");
        string other = Path.Combine(root, ".engine.other.tmp");
        File.WriteAllText(other, "other");
        string original = directory ? Path.Combine(Directory.CreateDirectory(output).FullName, "child") : output;
        File.WriteAllText(original, "original");

        var result = await ExecuteAsync("init");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("already exists", result.Error);
        Assert.Contains(output, result.Error);
        Assert.Equal("original", File.ReadAllText(original));
        Assert.Equal("other", File.ReadAllText(other));
        Assert.Equal(2, Directory.GetFileSystemEntries(root).Length);
    }

    /// <summary>
    /// リンク先の有無にかかわらず、確定名にあるリンクをたどったり置換したりしません。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NeverReplacesSymlinksOrTheirTargets(bool dangling)
    {
        string target = Path.Combine(root, "target");
        string output = Path.Combine(root, "engine.yaml");
        if (!dangling)
        {
            File.WriteAllText(target, "original");
        }

        const int privilegeNotHeld = unchecked((int)0x80070522);
        try
        {
            File.CreateSymbolicLink(output, target);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows()
            && ex is UnauthorizedAccessException or IOException { HResult: privilegeNotHeld })
        {
            log.WriteLine("Windows で試験用リンクの作成権限がないため、このケースは未検証です。");
            return;
        }

        var result = await ExecuteAsync("init");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("already exists", result.Error);
        Assert.Equal(target, new FileInfo(output).LinkTarget);
        Assert.Equal(dangling ? null : "original", File.Exists(target) ? File.ReadAllText(target) : null);
        Assert.Equal(dangling ? 1 : 2, Directory.GetFileSystemEntries(root).Length);
    }

    /// <summary>
    /// 不正な引数では使い方を表示し、ファイルを生成しません。
    /// </summary>
    [Theory]
    [InlineData("entry.csx")]
    [InlineData("--unknown")]
    [InlineData("--directory")]
    [InlineData("--directory", "")]
    [InlineData("--directory", " ")]
    [InlineData("--directory", "--force")]
    [InlineData("--directory", ".", "--directory", ".")]
    public async Task RejectsInvalidOptionsBeforeWriting(params string[] options)
    {
        var result = await ExecuteAsync(["init", .. options]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("engine init [--directory DIR]", result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    /// <summary>
    /// 生成した設定を同じ入口に適用し、コンソールの切替と不正な値の診断を確認します。
    /// </summary>
    [Fact]
    public async Task RunReadsGeneratedConfigRelativeToTheEntry()
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "flow")).FullName;
        File.WriteAllText(Path.Combine(folder, "main.csx"), """
            using Devo6.WorkFlow.Abstractions;
            using Devo6.WorkFlow.Engine;
            public sealed class MainStep : IStep<string>
            {
                public string Execute(StepInput input) => "main";
            }
            var Main = CompositeStep.Define("Main").Run<MainStep, string>().StoreAs();
            """);
        Assert.Equal(0, (await ExecuteAsync("init", "--directory", folder)).ExitCode);
        string config = Path.Combine(folder, "engine.yaml");
        string original = File.ReadAllText(config);
        string[] args = ["run", Path.Combine("flow", "main.csx"), "--engine-config", "engine.yaml"];

        var enabled = await ExecuteAsync(args);
        Assert.True(enabled.ExitCode == 0, enabled.Error);
        Assert.Contains("Entry started", enabled.Output);
        Assert.Contains("Succeeded: Main", enabled.Output);

        const string console = "Console:\n    Enabled: ";
        string normalized = original.ReplaceLineEndings("\n");
        File.WriteAllText(config, normalized.Replace(console + "true", console + "false", StringComparison.Ordinal));
        var disabled = await ExecuteAsync(args);
        Assert.True(disabled.ExitCode == 0, disabled.Error);
        Assert.DoesNotContain("Entry started", disabled.Output);
        Assert.Contains("Succeeded: Main", disabled.Output);

        File.WriteAllText(config, normalized.Replace(console + "true", console + "invalid", StringComparison.Ordinal));
        var invalid = await ExecuteAsync(args);
        Assert.Equal(1, invalid.ExitCode);
        Assert.Contains("CONFIG_LOAD_FAILED", invalid.Error);
    }

    /// <summary>
    /// 同一の CLI を一時ディレクトリで起動し、終了コードと両出力を返します。
    /// </summary>
    private async Task<(int ExitCode, string Output, string Error)> ExecuteAsync(params string[] arguments)
    {
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = root,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            ArgumentList = { typeof(Program).Assembly.Location },
        }.AddArguments(arguments)) ?? throw new InvalidOperationException("CLI process could not be started.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout, await stderr);
    }

    /// <summary>
    /// この試験が作成した作業先だけを回収します。
    /// </summary>
    public void Dispose() => Directory.Delete(root, recursive: true);
}
