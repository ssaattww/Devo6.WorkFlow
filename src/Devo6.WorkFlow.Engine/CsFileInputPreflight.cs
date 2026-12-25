using System.Collections;
using Devo6.WorkFlow.Abstractions;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Devo6.WorkFlow.Engine;

/// <summary>
/// .NET 10 file-based workflow input に対する restore 前の限定検査を行います。
/// </summary>
internal static class CsFileInputPreflight
{
    private const string LockFileName = "devo6.nuget.lock.yaml";
    private static readonly Regex PackageDirective = new(
        @"^#:package\s+(?<id>[A-Za-z0-9][A-Za-z0-9._-]*)@\[(?<version>[^\]]+)\]\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ExactPackageVersion = new(
        @"^\d+(?:\.\d+){2,3}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex IncludeDirective = new(
        @"^#:include[ \t]+(?<path>[\p{L}\p{M}\p{N}_.-]+(?:/[\p{L}\p{M}\p{N}_.-]+)*)[ \t]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>ソース一覧の照合に使用するパス比較方法です。</summary>
    internal static StringComparer SourcePathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// 現在の Engine asset の target framework を取得します。
    /// </summary>
    internal static string CurrentHostTargetFramework
    {
        get
        {
#if NET10_0
            return ".NETCoreApp,Version=v10.0";
#else
            return ".NETCoreApp,Version=v8.0";
#endif
        }
    }

    /// <summary>
    /// 入力ホスト、file-based directive、および明示指定時の lock file の存在を検査します。
    /// </summary>
    internal static PreflightResult Validate(string entryPath, string? hostTargetFramework)
    {
        return Validate(entryPath, hostTargetFramework, allowedNuGetReferences: null);
    }

    /// <summary>
    /// Input, exact NuGet references, allowed references, and explicitly required lock file を restore 前に検査します。
    /// </summary>
    internal static PreflightResult Validate(
        string entryPath,
        string? hostTargetFramework,
        IReadOnlyList<CsxNuGetReference>? allowedNuGetReferences,
        bool requireNuGetLock = false)
    {
        if (!IsNet10(hostTargetFramework))
        {
            return PreflightResult.Failure(
                WorkflowErrorCodes.ScriptFileRequiresNet10Host,
                $"A .NET 10 host is required for file-based C# workflow input. Host target framework: {hostTargetFramework ?? "unknown"}.");
        }

        if (!File.Exists(entryPath))
        {
            return PreflightResult.Failure(
                WorkflowErrorCodes.EntryScriptNotFound,
                $"Entry file was not found: {entryPath}");
        }

        if (!TryValidateDirectives(Path.GetFullPath(entryPath), out Dictionary<string, string> packageReferences,
                out List<SourceInput> sources, out string directiveError))
        {
            return PreflightResult.Failure(WorkflowErrorCodes.ScriptFileDirectiveInvalid, directiveError);
        }

        if (allowedNuGetReferences is { Count: > 0 })
        {
            foreach (KeyValuePair<string, string> reference in packageReferences)
            {
                if (!allowedNuGetReferences.Any(allowed =>
                        string.Equals(allowed.PackageId, reference.Key, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(allowed.Version, reference.Value, StringComparison.OrdinalIgnoreCase)))
                {
                    return PreflightResult.Failure(
                        WorkflowErrorCodes.ScriptReferenceNotAllowed,
                        $"NuGet reference is not allowed: {reference.Key}, {reference.Value}");
                }
            }
        }

        if (!ValidateBuildEnvironment(entryPath, out string environmentError))
        {
            return PreflightResult.Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, environmentError);
        }

        string lockPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(entryPath))!, LockFileName);
        if (requireNuGetLock && !File.Exists(lockPath))
        {
            return PreflightResult.Failure(
                WorkflowErrorCodes.ScriptNugetLockMissing,
                $"NuGet lock file was not found: {lockPath}");
        }

        return PreflightResult.Successful(packageReferences, lockPath, sources);
    }

    /// <summary>
    /// Restore 前に MSBuild response file と環境変数による property override を拒否します。
    /// </summary>
    internal static bool ValidateBuildEnvironment(string entryPath, out string error, IDictionary? environment = null)
    {
        error = "";
        string[] responseFiles = [
            "Directory.Build.rsp", "MSBuild.rsp", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
        ];
        string directory = Path.GetDirectoryName(Path.GetFullPath(entryPath))!;
        for (DirectoryInfo? current = new(directory); current is not null; current = current.Parent)
        {
            foreach (string fileName in responseFiles)
            {
                string responsePath = Path.Combine(current.FullName, fileName);
                if (File.Exists(responsePath))
                {
                    error = $"Inherited MSBuild configuration is not supported for file-based workflow input: {responsePath}";
                    return false;
                }
            }
        }

        string[] overriddenProperties =
        [
            "TargetFramework", "TargetFrameworks", "OutputType", "PublishAot",
            "RestoreSources", "RestoreAdditionalProjectSources", "RestoreConfigFile",
            "RestorePackagesWithLockFile", "RestoreLockedMode", "ManagePackageVersionsCentrally",
            "MSBuildProjectExtensionsPath", "MSBuildProjectDirectory",
            "DirectoryBuildPropsPath", "DirectoryBuildTargetsPath",
            "CustomBeforeMicrosoftCommonProps", "CustomAfterMicrosoftCommonProps",
            "CustomBeforeMicrosoftCommonTargets", "CustomAfterMicrosoftCommonTargets",
            "CustomBeforeMicrosoftCSharpTargets", "CustomAfterMicrosoftCSharpTargets",
        ];
        HashSet<string> propertyNames = new(overriddenProperties, StringComparer.OrdinalIgnoreCase);
        IDictionary variables = environment ?? Environment.GetEnvironmentVariables();
        foreach (DictionaryEntry variable in variables)
        {
            string name = variable.Key?.ToString() ?? "";
            string value = variable.Value?.ToString() ?? "";
            if (propertyNames.Contains(name) && !string.IsNullOrWhiteSpace(value))
            {
                error = $"MSBuild environment property override is not supported: {name}";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// host target framework が .NET 10 か判定します。
    /// </summary>
    private static bool IsNet10(string? targetFramework)
    {
        return string.Equals(targetFramework, "net10.0", StringComparison.OrdinalIgnoreCase)
            || string.Equals(targetFramework, ".NETCoreApp,Version=v10.0", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 許可 directive、固定 package version、Library properties を検証します。
    /// </summary>
    private static bool TryValidateDirectives(
        string entryPath,
        out Dictionary<string, string> packageReferences,
        out List<SourceInput> sources,
        out string error)
    {
        error = "";
        packageReferences = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        sources = [];
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        var entryPropertyDirectives = new HashSet<string>(StringComparer.Ordinal);
        var entryPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var includes = new List<string>();
        var paths = new HashSet<string>(SourcePathComparer) { entryPath };
        if (!TryReadSource(entryPath, relativePath: null, out SourceInput entry, out byte[] entryBytes, out error))
        {
            return false;
        }

        sources.Add(entry);
        using var reader = new StreamReader(new MemoryStream(entryBytes));
        while (reader.ReadLine() is { } line)
        {
            string directive = line;
            if (!directive.StartsWith("#:", StringComparison.Ordinal))
            {
                if (directive.TrimStart().StartsWith("#:", StringComparison.Ordinal))
                {
                    error = $"File-based directives must start at the beginning of a line: {line}";
                    return false;
                }

                continue;
            }

            if (directive.StartsWith("#:property", StringComparison.Ordinal))
            {
                string assignment = directive["#:property".Length..].Trim();
                int separator = assignment.IndexOf('=');
                if (separator <= 0 || separator == assignment.Length - 1)
                {
                    error = $"Malformed file-based property directive: {line}";
                    return false;
                }

                string name = assignment[..separator].Trim();
                string value = assignment[(separator + 1)..].Trim();
                if (name is not ("OutputType" or "TargetFramework" or "PublishAot")
                    || !properties.TryAdd(name, value))
                {
                    error = $"Unsupported or duplicate file-based property directive: {line}";
                    return false;
                }

                entryPropertyDirectives.Add(directive.TrimEnd());
                continue;
            }

            if (directive.StartsWith("#:package", StringComparison.Ordinal))
            {
                if (!TryAddPackageDirective(directive, entryPath, entryPackages, packageReferences, out error))
                {
                    return false;
                }

                continue;
            }

            if (directive.StartsWith("#:include", StringComparison.Ordinal))
            {
                Match match = IncludeDirective.Match(directive);
                string relativePath = match.Groups["path"].Value;
                if (!match.Success || !relativePath.EndsWith(".cs", StringComparison.Ordinal)
                    || relativePath.Split('/').Any(segment => segment.EndsWith('.')))
                {
                    error = $"An include must name one relative .cs file beneath the entry directory: {line}";
                    return false;
                }

                string fullPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(entryPath)!, relativePath));
                if (!paths.Add(fullPath))
                {
                    error = $"A source file may be included only once: {relativePath}";
                    return false;
                }

                includes.Add(relativePath);
                continue;
            }

            error = $"Unsupported file-based directive: {line}";
            return false;
        }

        foreach ((string name, string value) in new[]
        {
            ("OutputType", "Library"),
            ("TargetFramework", "net10.0"),
            ("PublishAot", "false"),
        })
        {
            if (!properties.TryGetValue(name, out string? actual) || !string.Equals(actual, value, StringComparison.OrdinalIgnoreCase))
            {
                error = $"File-based property must be set to {name}={value}.";
                return false;
            }
        }

        foreach (string relativePath in includes)
        {
            if (!TryReadSource(entryPath, relativePath, out SourceInput include, out byte[] includeBytes, out error))
            {
                return false;
            }

            var permittedProperties = new HashSet<string>(entryPropertyDirectives, StringComparer.Ordinal);
            var includePackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var includeReader = new StreamReader(new MemoryStream(includeBytes));
            while (includeReader.ReadLine() is { } includeLine)
            {
                if (includeLine.StartsWith("#:package", StringComparison.Ordinal))
                {
                    if (!TryAddPackageDirective(includeLine, relativePath, includePackages, packageReferences, out error))
                    {
                        return false;
                    }

                    continue;
                }

                if (includeLine.TrimStart().StartsWith("#:", StringComparison.Ordinal)
                    && !permittedProperties.Remove(includeLine.TrimEnd()))
                {
                    error = $"An included file may declare fixed-version packages and repeat the entry's properties once each: {relativePath}: {includeLine}";
                    return false;
                }
            }

            sources.Add(include);
        }

        if (!packageReferences.ContainsKey("Devo6.WorkFlow.Engine"))
        {
            error = "A fixed-version Devo6.WorkFlow.Engine package directive is required.";
            return false;
        }

        return true;
    }

    /// <summary>ファイル内の重複とファイル間の版の競合を検査し、固定パッケージ参照を集約します。</summary>
    private static bool TryAddPackageDirective(string directive, string source, HashSet<string> filePackages,
        Dictionary<string, string> packageReferences, out string error)
    {
        Match match = PackageDirective.Match(directive);
        string id = match.Groups["id"].Value;
        string version = match.Groups["version"].Value;
        if (!match.Success || !ExactPackageVersion.IsMatch(version))
        {
            error = $"A package directive must use an exact version: {source}: {directive}";
            return false;
        }

        if (!filePackages.Add(id))
        {
            error = $"A package may be referenced only once per file: {source}: {id}";
            return false;
        }

        if (packageReferences.TryGetValue(id, out string? existing) && !string.Equals(existing, version, StringComparison.Ordinal))
        {
            error = $"Conflicting versions for package {id}: {existing} and {version} ({source}).";
            return false;
        }

        packageReferences.TryAdd(id, version);
        error = "";
        return true;
    }

    /// <summary>コードを解析したバイト列と照合用の指紋を同じ読み込みから取得します。</summary>
    private static bool TryReadSource(string entryPath, string? relativePath, out SourceInput source,
        out byte[] bytes, out string error)
    {
        string path = entryPath;
        try
        {
            if (relativePath is not null)
            {
                path = Path.GetDirectoryName(entryPath)!;
                string[] segments = relativePath.Split('/');
                for (int index = 0; index < segments.Length; index++)
                {
                    path = Path.Combine(path, segments[index]);
                    FileAttributes attributes = File.GetAttributes(path);
                    bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if ((attributes & FileAttributes.ReparsePoint) != 0 || isDirectory != (index < segments.Length - 1))
                    {
                        throw new IOException("Includes must refer to files and directories without symbolic links.");
                    }
                }
            }

            bytes = File.ReadAllBytes(path);
            source = new SourceInput(Path.GetFullPath(path), relativePath, Convert.ToHexString(SHA256.HashData(bytes)));
            error = "";
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            source = default;
            bytes = [];
            error = $"Cannot read workflow source {relativePath ?? entryPath}: {exception.Message}";
            return false;
        }
    }

    /// <summary>検査したソースが引き続き同じ内容であることを確認します。</summary>
    internal static bool SourceInputsMatch(string entryPath, IReadOnlyList<SourceInput> sources, out string error)
    {
        foreach (SourceInput expected in sources)
        {
            if (!TryReadSource(entryPath, expected.RelativePath, out SourceInput current, out _, out error))
            {
                return false;
            }

            if (!string.Equals(current.Fingerprint, expected.Fingerprint, StringComparison.Ordinal))
            {
                error = $"Workflow source changed: {expected.FullPath}";
                return false;
            }
        }

        error = "";
        return true;
    }

    /// <summary>検査したソースのパスと内容の指紋です。</summary>
    /// <param name="FullPath">ソースファイルの絶対パスです。</param>
    /// <param name="RelativePath">起点ファイルからの相対パスです。起点ファイル自体の場合は null です。</param>
    /// <param name="Fingerprint">入力検査時点のソース内容の指紋です。</param>
    internal readonly record struct SourceInput(string FullPath, string? RelativePath, string Fingerprint);

    /// <summary>
    /// restore 前入力検査の結果を保持します。
    /// </summary>
    internal sealed record PreflightResult(
        bool Succeeded,
        string ErrorCode,
        string ErrorMessage,
        IReadOnlyDictionary<string, string> PackageReferences,
        string LockFilePath,
        IReadOnlyList<SourceInput> Sources)
    {
        /// <summary>
        /// 前提検査の成功結果を作成します。
        /// </summary>
        internal static PreflightResult Successful(IReadOnlyDictionary<string, string> packageReferences, string lockFilePath,
            IReadOnlyList<SourceInput> sources) =>
            new(true, "", "", packageReferences, lockFilePath, sources);

        /// <summary>
        /// workflow 検証または実行の失敗結果を作成します。
        /// </summary>
        internal static PreflightResult Failure(string errorCode, string errorMessage) =>
            new(false, errorCode, errorMessage, new Dictionary<string, string>(), "", []);
    }
}
