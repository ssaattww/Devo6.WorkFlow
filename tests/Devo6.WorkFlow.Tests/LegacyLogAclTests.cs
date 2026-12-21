using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Devo6.WorkFlow.Cli;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Devo6.WorkFlow.Tests;

/// <summary>旧ログの初回追記で、共有ディレクトリの既定ACLによる上書きを防ぐことを確認します。</summary>
public sealed class LegacyLogAclTests
{
    private const string Access = "system.posix_acl_access";
    private const string Default = "system.posix_acl_default";

    /// <summary>旧ログの名前付きACLが、親の同じ名前の許可に変わらないことを確認します。</summary>
    [LinuxAclFact]
    public void LegacyAppendPreservesNamedAclRatherThanDirectoriesDefault()
    {
        var directory = Directory.CreateTempSubdirectory("devo6-legacy-acl-");
        try
        {
            Put(directory.FullName, Default, Acl(4));
            string path = Path.Combine(directory.FullName, "legacy.log");
            File.WriteAllText(path, "previous");
            Put(path, Access, Acl(0));
            var original = Read(path);
            Assert.NotEqual(Acl(4), original);

            using (var provider = new EngineLoggingProvider(new EngineLoggingOptions
            {
                ConsoleEnabled = false,
                FileEnabled = true,
                FileDirectory = directory.FullName,
                FileNameFormat = "legacy.log",
            }, null))
            {
                provider.CreateLogger("test").LogInformation("new");
            }

            Assert.Equal(original, Read(path));
            string[] lines = File.ReadAllLines(path);
            Assert.Equal("previous", lines[1]);
            Assert.Equal(lines.Length - 1, int.Parse(lines[0].Split(':')[1], System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Linux's UAPI stores version 2 followed by ordered little-endian (tag, permissions, ID) entries.
    /// <summary>名前付きユーザーの権限だけが異なる ACL の試験データを作成します。</summary>
    private static byte[] Acl(ushort namedRead)
    {
        var buffer = new byte[44];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 2);
        (ushort Tag, ushort Bits, uint Id)[] entries =
        [
            (1, 6, uint.MaxValue), (2, namedRead, GetUid()), (4, 0, uint.MaxValue),
            (16, 4, uint.MaxValue), (32, 0, uint.MaxValue),
        ];
        for (int i = 0; i < entries.Length; i++)
        {
            var entry = buffer.AsSpan(4 + i * 8);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, entries[i].Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], entries[i].Bits);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], entries[i].Id);
        }
        return buffer;
    }

    /// <summary>試験用ファイルまたはディレクトリに指定した ACL を設定します。</summary>
    private static void Put(string path, string key, byte[] bytes)
    {
        if (SetXattr(path, key, bytes, (nuint)bytes.Length, 0) < 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    /// <summary>試験用ファイルのアクセス ACL を読み取ります。</summary>
    private static byte[] Read(string path)
    {
        var bytes = new byte[256];
        nint n = GetXattr(path, Access, bytes, (nuint)bytes.Length);
        if (n < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return bytes[..(int)n];
    }

    private sealed class LinuxAclFactAttribute : FactAttribute
    {
        /// <summary>POSIX ACL に対応する Linux でのみ試験を有効にします。</summary>
        public LinuxAclFactAttribute()
        {
            if (!OperatingSystem.IsLinux())
            {
                Skip = "Requires a Linux filesystem with POSIX default and access ACLs.";
                return;
            }

            var directory = Directory.CreateTempSubdirectory("devo6-acl-probe-");
            try
            {
                Put(directory.FullName, Default, Acl(4));
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 95) // EOPNOTSUPP
            {
                Skip = "The test filesystem does not support POSIX ACLs.";
            }
            finally
            {
                directory.Delete();
            }
        }
    }

    /// <summary>実行ユーザーの識別番号を取得します。</summary>
    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUid();
    /// <summary>試験用パスに拡張属性を書き込みます。</summary>
    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
    private static extern int SetXattr(string path, string name, byte[] value, nuint length, int flags);
    /// <summary>試験用パスから拡張属性の値を読み取ります。</summary>
    [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)]
    private static extern nint GetXattr(string path, string name, [Out] byte[] value, nuint length);
}
