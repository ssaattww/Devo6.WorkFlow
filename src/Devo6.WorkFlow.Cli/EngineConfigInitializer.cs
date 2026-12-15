using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Devo6.WorkFlow.Cli;

/// <summary>
/// 配布物の既定設定を、ワークフローを読み込まずに利用者の作業先へ生成します。
/// </summary>
internal static class EngineConfigInitializer
{
    /// <summary>初期化コマンドの利用形式です。</summary>
    internal const string Usage = "Usage: engine init [--directory DIR]";

    /// <summary>
    /// 初期化の引数を確認し、既定設定を変換せずにコピーします。
    /// </summary>
    internal static int Run(string[] args, string defaultsPath, TextWriter error)
    {
        string? directory = args switch
        {
            ["init"] => ".",
            ["init", "--directory", var path] when !string.IsNullOrWhiteSpace(path)
                && !path.StartsWith("--", StringComparison.Ordinal) => path,
            _ => null,
        };
        if (directory is null)
        {
            error.WriteLine(Usage);
            return 2;
        }

        byte[] contents;
        try
        {
            contents = File.ReadAllBytes(defaultsPath);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            error.WriteLine($"I/O error reading engine defaults '{defaultsPath}': {ex.Message}");
            return 1;
        }

        return Write(directory, file => file.Write(contents), error);
    }

    /// <summary>
    /// 同じディレクトリで書込みを完了してから確定し、この呼出しで作成した一時ファイルだけを回収します。
    /// </summary>
    internal static int Write(string directory, Action<FileStream> write, TextWriter error)
    {
        string path = directory;
        string? ownedTemp = null;
        int result = 1;
        try
        {
            string folder = Path.GetFullPath(directory);
            path = Path.Combine(folder, $".engine.{Guid.NewGuid():N}.tmp");
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownedTemp = path;
                write(file);
            }

            path = Path.Combine(folder, "engine.yaml");
            if (TryPublish(ownedTemp, path))
            {
                result = 0;
            }
            else
            {
                error.WriteLine($"Engine configuration already exists: '{path}'.");
            }
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            error.WriteLine($"I/O error creating engine configuration '{path}': {ex.Message}");
        }
        finally
        {
            if (ownedTemp is not null)
            {
                try
                {
                    File.Delete(ownedTemp);
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    error.WriteLine($"I/O error removing temporary file '{ownedTemp}': {ex.Message}");
                    result = 1;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 完成済みのファイルに確定名を追加します。既存名なら false を返し、リンク非対応時もコピーに切り替えません。
    /// </summary>
    private static bool TryPublish(string source, string destination)
    {
        bool windows = OperatingSystem.IsWindows();
        bool linked = windows
            ? CreateHardLink(destination, source, IntPtr.Zero)
            : Link(source, destination) == 0;
        if (linked)
        {
            return true;
        }

        const int fileExists = 80, alreadyExists = 183, accessDenied = 5, eexist = 17;
        int code = Marshal.GetLastPInvokeError();
        bool conflict = windows
            ? code is fileExists or alreadyExists || (code == accessDenied && Path.Exists(destination))
            : code == eexist;
        if (!conflict)
        {
            throw new IOException(new Win32Exception(code).Message);
        }

        return false;
    }

    /// <summary>
    /// パスの解決や入出力、確定処理に起因する失敗か判定します。
    /// </summary>
    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException;

    /// <summary>
    /// POSIX の link を使って、既存名を置換せずに公開します。
    /// </summary>
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link(string source, string destination);

    /// <summary>
    /// Windows では新しい名前を先に渡します。
    /// </summary>
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateHardLink(string destination, string source, IntPtr securityAttributes);
}
