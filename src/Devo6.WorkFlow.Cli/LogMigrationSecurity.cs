using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Devo6.WorkFlow.Cli;

/// <summary>既存ログを置換するときだけ、一時コピーと置換後のログのアクセス権を保護します。</summary>
internal static class LogMigrationSecurity
{
    /// <summary>リンクをたどらずにログの存在を確認し、再解析ポイントは拒否します。</summary>
    internal static bool ExistsWithoutFollowingLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to write a workflow log through a symbolic link or reparse point.");
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>既存ログのハードリンク数を確認し、複数の名前を持つ場合は更新を拒否します。</summary>
    internal static void CheckSingleLink(FileStream file)
    {
        uint links;
        if (OperatingSystem.IsWindows())
        {
            const int fileStandardInfo = 1;
            if (!GetFileInformationByHandleEx(file.SafeFileHandle, fileStandardInfo, out var value, (uint)Marshal.SizeOf<WindowsStandardInfo>()))
                throw new IOException("Cannot check the existing log link count.", new Win32Exception(Marshal.GetLastPInvokeError()));
            links = value.Links;
        }
        else if (OperatingSystem.IsLinux())
        {
            const uint nlink = 0x04; // STATX_NLINK
            Check(Statx(file.SafeFileHandle, "", 0x1000, nlink, out var value));
            if ((value.Mask & nlink) == 0) throw new IOException("Cannot check the existing log link count.");
            links = value.Links;
        }
        else
        {
            return;
        }
        if (links != 1) throw new IOException("Refusing to change a workflow log with multiple hard links.");
    }

    /// <summary>旧ログの控えを取りながら置換し、失敗時は既存の復元先を上書きせずに元のログを戻します。</summary>
    internal static void ReplaceWithRecovery(string candidate, string path, string backup, Action<string, string, string> replace)
    {
        try
        {
            replace(candidate, path, backup);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // With a named backup, 1176 leaves the original in place; 1177 renames it to backup.
            // NEVER overwrite a path that appears during recovery, or erase an uncertain copy.
            if (File.Exists(backup))
            {
                try
                {
                    File.Move(backup, path, overwrite: false);
                }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Log not updated. Original recovery file: '{backup}'. Staged log: '{candidate}'. Nothing was overwritten.",
                        new AggregateException(failure, restore));
                }
            }
            throw new IOException($"Log not updated. Check the original '{path}', recovery file '{backup}' and staged log '{candidate}'.", failure);
        }

        // A successful return is the only point where this backup is expendable.
        File.Delete(backup);
    }

    /// <summary>一時ログを現在のユーザーだけが開ける状態で作成し、元の所有者とグループを維持できることを確認します。</summary>
    [SupportedOSPlatform("windows")]
    internal static FileStream CreatePrivateWindowsFile(string path, FileStream original)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            identity.User ?? throw new IOException("The current Windows user has no SID."),
            FileSystemRights.FullControl, AccessControlType.Allow));
        if ((File.GetAttributes(original.Name) & FileAttributes.Encrypted) != 0)
            throw new IOException("Cannot migrate an encrypted legacy log to a new file safely.");

        var output = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl,
            FileShare.None, 4096, FileOptions.None, security);
        try
        {
            var staged = output.GetAccessControl();
            var actual = staged.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            if (!staged.AreAccessRulesProtected || actual.Length != 1 || actual[0].AccessControlType != AccessControlType.Allow
                || !Equals(actual[0].IdentityReference, identity.User))
                throw new IOException("The filesystem did not apply a private ACL to the staged log.");
            // ReplaceFile preserves DACLs, but does not promise to preserve the file owner.
            // Ownership can confer the ability to grant permissions, so do not silently transfer it.
            var old = original.GetAccessControl();
            if (staged.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner
                || !Equals(owner, old.GetOwner(typeof(SecurityIdentifier)))
                || !Equals(staged.GetGroup(typeof(SecurityIdentifier)), old.GetGroup(typeof(SecurityIdentifier))))
                throw new IOException("Cannot preserve this legacy log's Windows ownership.");
            return output;
        }
        catch
        {
            output.Dispose();
            File.Delete(path); // contains no user data yet
            throw;
        }
    }

    /// <summary>ローカルの対応ファイルシステム上に、所有者だけが利用できる作業ディレクトリを作成します。</summary>
    [UnsupportedOSPlatform("windows")]
    internal static string CreatePrivateUnixDirectory(string path)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Cannot securely migrate a nonempty legacy log on this platform.");

        // Do not trust a server-side ACL model that is not represented by local POSIX ownership/mode/xattrs.
        Check(Statfs(Path.GetDirectoryName(path)!, out var mount));
        if (unchecked((uint)mount.Type) is not (0xEF53 or 0x58465342 or 0x9123683E or 0x01021994 or 0xF2F52010 or 0x794c7630))
            throw new IOException("Secure legacy log migration requires a supported local POSIX filesystem.");

        // mkdir, unlike Directory.CreateDirectory, refuses an existing path.
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Check(Mkdir(path, (uint)ownerOnly));
        try
        {
            // A parent default ACL can remove the owner's search permission even when mkdir requests 0700.
            // Only the staging owner gains permissions; the group/ACL mask and other bits stay zero.
            File.SetUnixFileMode(path, ownerOnly);
            return path;
        }
        catch
        {
            Directory.Delete(path);
            throw;
        }
    }

    /// <summary>旧ログの所有者・モード・拡張属性を一時ファイルに写し、元と一致することを確認します。</summary>
    [UnsupportedOSPlatform("windows")]
    internal static void CopyUnixFileSecurity(FileStream source, FileStream destination)
    {
        SafeFileHandle from = source.SafeFileHandle, to = destination.SafeFileHandle;
        const uint ownershipAndMode = 0x1a; // STATX_UID | STATX_GID | STATX_MODE
        /// <summary>開いているファイルから、所有者・グループ・モードを取得します。</summary>
        LinuxStat Attributes(SafeFileHandle fd)
        {
            Check(Statx(fd, "", 0x1000, ownershipAndMode, out var value)); // AT_EMPTY_PATH
            if ((value.Mask & ownershipAndMode) != ownershipAndMode)
                throw new IOException("Cannot determine existing log permissions.");
            return value;
        }

        var original = Attributes(from);
        var temporary = Attributes(to);
        var wanted = ExtendedAttributes(from);
        var inherited = ExtendedAttributes(to);
        if ((original.Mode & 0xC00) != 0 || wanted.ContainsKey("security.capability"))
            throw new IOException("Refusing to replace a privileged file as a workflow log.");

        if (original.Uid != temporary.Uid || original.Gid != temporary.Gid)
            Check(Chown(to, original.Uid, original.Gid));

        // The staging directory remains private while changing inherited attributes and ACL masks.
        foreach (string name in inherited.Keys.Except(wanted.Keys))
            Check(RemoveXattr(to, name));
        File.SetUnixFileMode(to, (UnixFileMode)(original.Mode & 0xfff));
        foreach (var (name, value) in wanted)
        {
            if (!inherited.TryGetValue(name, out var previous) || !previous.AsSpan().SequenceEqual(value)
                || name == "system.posix_acl_access")
                Check(SetXattr(to, name, value, (nuint)value.Length, 0));
        }

        temporary = Attributes(to);
        var actual = ExtendedAttributes(to);
        if (original.Uid != temporary.Uid || original.Gid != temporary.Gid || original.Mode != temporary.Mode
            || actual.Count != wanted.Count || wanted.Any(x => !actual.TryGetValue(x.Key, out var value)
                || !value.AsSpan().SequenceEqual(x.Value)))
            throw new IOException("The temporary log did not retain the existing file's access restrictions.");
    }

    // Linux xattr names and values are bounded by 64 KiB. Refuse an unsupported name rather than losing it.
    private static Dictionary<string, byte[]> ExtendedAttributes(SafeFileHandle fd)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var buffer = new byte[65536];
        nint n = ListXattr(fd, buffer, (nuint)buffer.Length);
        Check(n);
        var names = new UTF8Encoding(false, true).GetString(buffer, 0, checked((int)n))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        foreach (string name in names)
        {
            n = GetXattr(fd, name, buffer, (nuint)buffer.Length);
            Check(n);
            result.Add(name, buffer.AsSpan(0, checked((int)n)).ToArray());
        }
        return result;
    }

    /// <summary>ネイティブ関数が失敗を返した場合、元のエラー番号を添えて例外にします。</summary>
    private static void Check(nint result)
    {
        if (result < 0)
            throw new IOException("Cannot preserve the existing workflow log safely.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(24)] public uint Gid;
        [FieldOffset(28)] public ushort Mode;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct WindowsStandardInfo
    {
        [FieldOffset(16)] public uint Links;
    }

    /// <summary>Windows のファイルハンドルから標準情報を読み取ります。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle fd, int info, out WindowsStandardInfo output, uint size);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFs
    {
        [FieldOffset(0)] public nint Type;
    }

    /// <summary>指定パスがあるファイルシステムの種類を取得します。</summary>
    [DllImport("libc", EntryPoint = "statfs", SetLastError = true)]
    private static extern int Statfs(string path, out LinuxFs fileSystem);
    /// <summary>指定したモードで新規ディレクトリを作成します。</summary>
    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int Mkdir(string path, uint mode);
    /// <summary>指定したファイル属性を取得します。</summary>
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(SafeFileHandle fd, string path, int flags, uint mask, out LinuxStat stat);
    /// <summary>ファイルハンドルが指すファイルの所有者とグループを変更します。</summary>
    [DllImport("libc", EntryPoint = "fchown", SetLastError = true)]
    private static extern int Chown(SafeFileHandle fd, uint uid, uint gid);
    /// <summary>ファイルハンドルが指すファイルの拡張属性名を列挙します。</summary>
    [DllImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
    private static extern nint ListXattr(SafeFileHandle fd, [Out] byte[] bytes, nuint length);
    /// <summary>指定した拡張属性の値を読み取ります。</summary>
    [DllImport("libc", EntryPoint = "fgetxattr", SetLastError = true)]
    private static extern nint GetXattr(SafeFileHandle fd, string name, [Out] byte[] bytes, nuint length);
    /// <summary>指定した拡張属性の値を書き込みます。</summary>
    [DllImport("libc", EntryPoint = "fsetxattr", SetLastError = true)]
    private static extern int SetXattr(SafeFileHandle fd, string name, byte[] bytes, nuint length, int flags);
    /// <summary>指定した拡張属性を削除します。</summary>
    [DllImport("libc", EntryPoint = "fremovexattr", SetLastError = true)]
    private static extern int RemoveXattr(SafeFileHandle fd, string name);
}
