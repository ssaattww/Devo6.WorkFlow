using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Devo6.WorkFlow.Cli;

/// <summary>保存ログの先頭行と、実行終了時に確定する本文行数を管理します。</summary>
internal sealed class EngineLogFile : IDisposable
{
    private const string TextPrefix = "# BodyLineCount: ";
    private const string JsonPrefix = "{\"BodyLineCount\":";
    private const int CountWidth = 19;
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly byte[] Utf8Bom = Encoding.UTF8.GetPreamble();
    private readonly StreamWriter writer;
    private readonly FileStream stream;
    private readonly FileLease lease;
    private readonly EngineLoggingFormat format;
    private readonly long headerOffset;
    private bool writeFailed;

    /// <summary>ログを開き、先頭行を未確定の行数にします。</summary>
    /// <param name="path">書き込み先。</param>
    /// <param name="format">保存形式。</param>
    public EngineLogFile(string path, EngineLoggingFormat format)
    {
        this.format = format;
        lease = new FileLease(path);
        try
        {
            headerOffset = Prepare(path, format);
            stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            try
            {
                WriteHeader(stream, headerOffset, format, null);
                stream.Seek(0, SeekOrigin.End);
                writer = new StreamWriter(stream, Utf8, leaveOpen: true) { AutoFlush = true };
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>整形済みのログを1件保存します。</summary>
    /// <param name="output">保存形式で整形された本文。</param>
    public void WriteLine(string output)
    {
        try
        {
            writer.WriteLine(output);
        }
        catch
        {
            writeFailed = true;
            throw;
        }
    }

    /// <summary>本文行数を確定し、ログと書き込み権を閉じます。</summary>
    public void Dispose()
    {
        try
        {
            using (stream)
            {
                writer.Dispose();
                if (!writeFailed)
                {
                    stream.Position = 0;
                    using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                    _ = reader.ReadLine();
                    long count = 0;
                    while (reader.ReadLine() is not null)
                    {
                        count++;
                    }

                    WriteHeader(stream, headerOffset, format, count);
                }
            }
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>既存の本文を保持したまま、必要なら先頭に行数欄を設けます。</summary>
    /// <param name="path">保存ログのパス。</param>
    /// <param name="format">保存形式。</param>
    /// <returns>バイト順マークを除いた先頭行のバイト位置。</returns>
    private static long Prepare(string path, EngineLoggingFormat format)
    {
        long offset = 0;
        string? firstLine = null;
        byte[] newline = Utf8.GetBytes(Environment.NewLine);
        bool needsLineBreak = false;
        bool replacesExisting = LogMigrationSecurity.ExistsWithoutFollowingLink(path);
        if (replacesExisting)
        {
            using var existing = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            LogMigrationSecurity.CheckSingleLink(existing);
            Span<byte> bom = stackalloc byte[3];
            if (existing.ReadAtLeast(bom, bom.Length, throwOnEndOfStream: false) == bom.Length &&
                bom.SequenceEqual(Utf8Bom))
            {
                offset = bom.Length;
            }

            existing.Position = offset;
            using (var reader = new StreamReader(existing, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
            {
                firstLine = reader.ReadLine();
            }

            if (existing.Length > offset)
            {
                existing.Position = existing.Length - 1;
                needsLineBreak = existing.ReadByte() is not ('\r' or '\n');
            }

            if (firstLine is not null)
            {
                string prefix = format == EngineLoggingFormat.Text ? TextPrefix : JsonPrefix;
                string otherPrefix = format == EngineLoggingFormat.Text ? JsonPrefix : TextPrefix;
                if (firstLine.StartsWith(otherPrefix, StringComparison.Ordinal))
                {
                    throw new IOException("The existing workflow log uses a different output format.");
                }

                if (firstLine.StartsWith(prefix, StringComparison.Ordinal))
                {
                    if (firstLine.Length != Header(format, null).Length)
                    {
                        throw new IOException("The existing workflow log has an invalid line-count header.");
                    }

                    if (needsLineBreak)
                    {
                        existing.Dispose();
                        using var append = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                        append.Write(newline);
                    }

                    return offset;
                }
            }
        }

        // Fresh and BOM-only logs need no migration or replacement.
        if (firstLine is null)
        {
            using var empty = new FileStream(path, replacesExisting ? FileMode.Open : FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.Read);
            if (empty.Length != offset)
            {
                throw new IOException("The workflow log changed while its header was being prepared.");
            }

            empty.Position = offset;
            empty.Write(Utf8.GetBytes(Header(format, null)));
            empty.Write(newline);
            return offset;
        }

        // Private staging prevents the parent directory's default ACL from exposing the legacy body.
        string unique = path + "." + Guid.NewGuid().ToString("N");
        string? directory = OperatingSystem.IsWindows() ? null : LogMigrationSecurity.CreatePrivateUnixDirectory(unique);
        string temporary = directory is null ? unique + ".tmp" : Path.Combine(directory, "log");
        bool ownsTemporary = false;
        try
        {
            if (!LogMigrationSecurity.ExistsWithoutFollowingLink(path)) throw new FileNotFoundException("The original log no longer exists.", path);
            using (var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = OperatingSystem.IsWindows()
                ? LogMigrationSecurity.CreatePrivateWindowsFile(temporary, original)
                : new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                LogMigrationSecurity.CheckSingleLink(original);
                if (offset != 0)
                {
                    output.Write(Utf8Bom);
                }

                output.Write(Utf8.GetBytes(Header(format, null)));
                output.Write(newline);
                original.Position = offset;
                original.CopyTo(output);
                if (needsLineBreak)
                {
                    output.Write(newline);
                }

                output.Flush();
                if (!OperatingSystem.IsWindows())
                {
                    LogMigrationSecurity.CopyUnixFileSecurity(original, output);
                }
            }

            if (OperatingSystem.IsWindows())
            {
                // Once native replacement starts, even an error can move the original.
                // From here on cleanup belongs to the recovery routine, not the outer finally.
                ownsTemporary = false;
                LogMigrationSecurity.ReplaceWithRecovery(temporary, path, unique + ".original", ReplacePreservingMetadata);
            }
            else
            {
                File.Move(temporary, path, overwrite: true);
            }

            return offset;
        }
        finally
        {
            if (ownsTemporary)
            {
                File.Delete(temporary);
            }

            if (directory is not null)
            {
                Directory.Delete(directory);
            }
        }
    }

    /// <summary>元のファイルを控えに残して置換し、メタデータを引き継げない場合は失敗として扱います。</summary>
    private static void ReplacePreservingMetadata(string fresh, string prior, string backup)
    {
        File.Replace(fresh, prior, backup, ignoreMetadataErrors: false);
    }

    /// <summary>保存形式の先頭行を上書きできる固定幅で整形します。</summary>
    /// <param name="format">保存形式。</param>
    /// <param name="count">本文の行数。未確定の場合は null。</param>
    /// <returns>改行を含まない先頭行。</returns>
    private static string Header(EngineLoggingFormat format, long? count)
    {
        string value = (count?.ToString(CultureInfo.InvariantCulture) ?? "null").PadLeft(CountWidth);
        return format == EngineLoggingFormat.Text ? TextPrefix + value : JsonPrefix + value + "}";
    }

    /// <summary>本文の位置を変えず、先頭行の行数欄を更新します。</summary>
    /// <param name="target">保存ログの書き込み先。</param>
    /// <param name="offset">先頭行のバイト位置。</param>
    /// <param name="format">保存形式。</param>
    /// <param name="count">本文の行数。未確定の場合は null。</param>
    private static void WriteHeader(FileStream target, long offset, EngineLoggingFormat format, long? count)
    {
        target.Position = offset;
        target.Write(Utf8.GetBytes(Header(format, count)));
        target.Flush();
    }

    /// <summary>生存中の別プロセスによる同一ファイルへの追記を防ぎます。</summary>
    private sealed class FileLease : IDisposable
    {
        private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread thread;

        /// <summary>保存ログの排他的な書き込み権を取得します。</summary>
        /// <param name="path">保存ログのパス。</param>
        public FileLease(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows())
            {
                fullPath = fullPath.ToUpperInvariant();
            }

            string identity = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(fullPath)));
            thread = new Thread(() => Hold("Devo6.WorkFlow.EngineLog." + identity)) { IsBackground = true };
            thread.Start();
            if (!ready.Task.GetAwaiter().GetResult())
            {
                thread.Join();
                throw new IOException("Another workflow is writing to the same log file.");
            }
        }

        /// <summary>書き込み権の解放が終わるまで待ちます。</summary>
        public void Dispose()
        {
            stop.TrySetResult();
            thread.Join();
        }

        /// <summary>同じスレッドで排他制御を取得し、終了通知を受けて解放します。</summary>
        /// <param name="name">保存先のパスに対応する排他制御名。</param>
        private void Hold(string name)
        {
            try
            {
                using var mutex = new Mutex(initiallyOwned: false, name);
                bool owned;
                try
                {
                    owned = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }

                ready.SetResult(owned);
                if (owned)
                {
                    try
                    {
                        stop.Task.GetAwaiter().GetResult();
                    }
                    finally
                    {
                        mutex.ReleaseMutex();
                    }
                }
            }
            catch (Exception exception)
            {
                ready.TrySetException(exception);
            }
        }
    }
}
