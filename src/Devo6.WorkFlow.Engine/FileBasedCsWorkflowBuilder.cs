#if NET10_0
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Devo6.WorkFlow.Abstractions;
using NuGet.Configuration;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Devo6.WorkFlow.Engine;

/// <summary>
/// .NET 10 file-based C# source を class-only Library として restore / build します。
/// </summary>
public sealed class FileBasedCsWorkflowBuilder
{
    private const string EffectiveProjectProperties =
        "TargetFramework,TargetFrameworks,OutputType,PublishAot,NETCoreSdkVersion,RestoreSources,RestorePackagesPath,RestoreAdditionalProjectSources,RestoreConfigFile,RestorePackagesWithLockFile,RestoreLockedMode,ManagePackageVersionsCentrally,MSBuildSDKsPath,MSBuildExtensionsPath,BaseOutputPath,OutputPath,OutDir,BaseIntermediateOutputPath,IntermediateOutputPath,MSBuildProjectExtensionsPath,TargetPath,ArtifactsPath,RuntimeIdentifier,RuntimeIdentifiers";
    private const string SdkIdentityTargets = """
        <Project>
          <Target Name="Devo6RecordSdkIdentity" BeforeTargets="Restore;Build">
            <WriteLinesToFile File="$(Devo6SdkIdentityRecordPath).version" Lines="$(NETCoreSdkVersion)" Overwrite="true" />
            <WriteLinesToFile File="$(Devo6SdkIdentityRecordPath).sdks" Lines="$(MSBuildSDKsPath)" Overwrite="true" />
            <WriteLinesToFile File="$(Devo6SdkIdentityRecordPath).extensions" Lines="$(MSBuildExtensionsPath)" Overwrite="true" />
          </Target>
        </Project>
        """;
    private static readonly IDeserializer LockDeserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();
    private readonly IFileBasedSdkRunner sdkRunner;
    private readonly Func<string> sdkRunFileRootProvider;
    private readonly Func<string>? sdkSessionRootProvider;
    private readonly bool sessionRootUsesRunFileRoot;
    private readonly Action<string>? outputLockContentionObserver;

    /// <summary>
    /// .NET 10 file-based C# builder を作成します。
    /// </summary>
    public FileBasedCsWorkflowBuilder()
        : this(new DotnetFileBasedSdkRunner())
    {
    }

    /// <summary>
    /// file-based C# workflow の restore、build、検証、実行を構成します。
    /// </summary>
    internal FileBasedCsWorkflowBuilder(IFileBasedSdkRunner sdkRunner)
        : this(sdkRunner, sdkRunFileRootProvider: null)
    {
    }

    /// <summary>
    /// SDK runner と isolatable artifact root を指定して builder を作成します。
    /// </summary>
    /// <param name="sdkRunner">SDK process の実行を担当する runner。</param>
    /// <param name="sdkRunFileRootProvider">SDK runfile 出力の調整用 lock root を返す関数。</param>
    /// <param name="outputLockContentionObserver">排他の競合を観測する任意 callback。</param>
    /// <param name="sdkSessionRootProvider">要求専用 SDK session を作る一時 root を返す関数。</param>
    internal FileBasedCsWorkflowBuilder(
        IFileBasedSdkRunner sdkRunner,
        Func<string>? sdkRunFileRootProvider,
        Action<string>? outputLockContentionObserver = null,
        Func<string>? sdkSessionRootProvider = null)
    {
        this.sdkRunner = sdkRunner;
        this.sdkRunFileRootProvider = sdkRunFileRootProvider ?? GetCurrentSdkRunFileRoot;
        this.sdkSessionRootProvider = sdkSessionRootProvider;
        sessionRootUsesRunFileRoot = sdkRunFileRootProvider is not null && sdkSessionRootProvider is null;
        this.outputLockContentionObserver = outputLockContentionObserver;
    }

    /// <summary>
    /// 信頼済み `.cs` file を SDK 10.0.4xx で一度 restore し、assets を直接参照と任意の lock と照合後に build します。
    /// </summary>
    /// <param name="entryPath">class-only file-based workflow source。</param>
    /// <param name="hostPackageVersion">呼出元が実際に配布する Engine / CLI の NuGet package version。</param>
    /// <param name="cancellationToken">処理のキャンセル。</param>
    /// <returns>build 結果と SDK が生成した分離成果物 path。成功結果は成果物利用後に <see cref="FileBasedCsBuildResult.Dispose"/> して一時資材を回収します。</returns>
    public FileBasedCsBuildResult Build(
        string entryPath,
        string hostPackageVersion,
        CancellationToken cancellationToken = default,
        IReadOnlyList<CsxNuGetReference>? allowedNuGetReferences = null)
    {
        return BuildCore(
            entryPath,
            hostPackageVersion,
            cancellationToken,
            afterBuild: null,
            allowedNuGetReferences: allowedNuGetReferences,
            propagateCancellation: true);
    }

    /// <summary>
    /// File-based Library を生成し、実行せずに Entry metadata を検証します。
    /// </summary>
    /// <param name="entryPath">class-only file-based workflow source。</param>
    /// <param name="hostPackageVersion">呼出元が実際に配布する Engine / CLI の NuGet package version。</param>
    /// <param name="entryName">検証する Entry 名。未指定時は Main。</param>
    /// <param name="configPaths">存在を事前確認する workflow / engine config path。</param>
    /// <param name="cancellationToken">処理のキャンセル。</param>
    /// <returns>検証で見つかった error。成果物の build / metadata 検証中は出力 lock を保持します。</returns>
    public WorkflowValidationResult Validate(
        string entryPath,
        string hostPackageVersion,
        string? entryName = null,
        IReadOnlyList<string>? configPaths = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<CsxNuGetReference>? allowedNuGetReferences = null) =>
        Validate(entryPath, hostPackageVersion, entryName, configPaths, cancellationToken, allowedNuGetReferences, false);

    /// <summary>明示したロック必須条件を含め、ファイルベースフローを検証します。</summary>
    internal WorkflowValidationResult Validate(
        string entryPath,
        string hostPackageVersion,
        string? entryName,
        IReadOnlyList<string>? configPaths,
        CancellationToken cancellationToken,
        IReadOnlyList<CsxNuGetReference>? allowedNuGetReferences,
        bool requireNuGetLock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPath);
        string entryDirectory = Path.GetDirectoryName(Path.GetFullPath(entryPath))!;
        foreach (string configPath in configPaths ?? [])
        {
            string fullConfigPath = Path.GetFullPath(Path.IsPathRooted(configPath)
                ? configPath
                : Path.Combine(entryDirectory, configPath));
            if (!File.Exists(fullConfigPath))
            {
                return Failure(
                    fullConfigPath,
                    WorkflowErrorCodes.ConfigNotFound,
                    $"Workflow config file was not found: {fullConfigPath}");
            }
        }

        WorkflowValidationResult? metadataResult = null;
        FileBasedCsBuildResult buildResult = BuildCore(
            entryPath,
            hostPackageVersion,
            cancellationToken,
            assemblyPath => metadataResult = FileBasedCsMetadataValidator.Validate(assemblyPath, entryName),
            allowedNuGetReferences,
            requireNuGetLock: requireNuGetLock);
        if (!buildResult.Succeeded)
        {
            return Failure(entryPath, buildResult.ErrorCode, FormatBuildFailure(buildResult));
        }

        if (metadataResult?.Succeeded == true)
        {
            buildResult.Dispose();
        }

        WorkflowValidationResult result = metadataResult ?? Failure(
            entryPath,
            WorkflowErrorCodes.ScriptLoadFailed,
            "Metadata validation did not produce a result.");
        return result.Succeeded
            ? result
            : WithDiagnosticDirectory(result, buildResult.TemporaryDirectory);
    }

    /// <summary>
    /// File-based Library を生成し、metadata-only 検査に合格した Provider だけを同じ出力 lock 内で実行します。
    /// </summary>
    public WorkflowResult Run(
        string entryPath,
        string hostPackageVersion,
        string? entryName = null,
        WorkflowExecutionOptions? options = null,
        IReadOnlyList<string>? configPaths = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<CsxNuGetReference>? allowedNuGetReferences = null) =>
        Run(entryPath, hostPackageVersion, entryName, options, configPaths, cancellationToken, allowedNuGetReferences, false);

    /// <summary>明示したロック必須条件を含め、ファイルベースフローを実行します。</summary>
    internal WorkflowResult Run(
        string entryPath,
        string hostPackageVersion,
        string? entryName,
        WorkflowExecutionOptions? options,
        IReadOnlyList<string>? configPaths,
        CancellationToken cancellationToken,
        IReadOnlyList<CsxNuGetReference>? allowedNuGetReferences,
        bool requireNuGetLock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPath);
        string entryDirectory = Path.GetDirectoryName(Path.GetFullPath(entryPath))!;
        foreach (string configPath in configPaths ?? [])
        {
            string fullConfigPath = Path.GetFullPath(Path.IsPathRooted(configPath)
                ? configPath
                : Path.Combine(entryDirectory, configPath));
            if (!File.Exists(fullConfigPath))
            {
                return ExecutionFailure(fullConfigPath, WorkflowErrorCodes.ConfigNotFound,
                    $"Workflow config file was not found: {fullConfigPath}");
            }
        }

        WorkflowResult? executionResult = null;
        FileBasedCsBuildResult buildResult = BuildCore(
            entryPath,
            hostPackageVersion,
            cancellationToken,
            assemblyPath =>
            {
                WorkflowValidationResult metadataResult = FileBasedCsMetadataValidator.Validate(
                    assemblyPath, entryName, out string? providerTypeName, out string? qualifiedEntryName);
                if (!metadataResult.Succeeded || providerTypeName is null || qualifiedEntryName is null)
                {
                    ValidationError? error = metadataResult.Errors.FirstOrDefault();
                    executionResult = ExecutionFailure(entryPath,
                        error?.Code ?? WorkflowErrorCodes.ScriptLoadFailed,
                        error?.Message ?? "Metadata validation did not produce an Entry Provider.");
                    return;
                }

                executionResult = FileBasedWorkflowExecutor.Execute(
                    assemblyPath, providerTypeName, qualifiedEntryName, options, cancellationToken);
            },
            allowedNuGetReferences,
            requireNuGetLock: requireNuGetLock);
        if (!buildResult.Succeeded)
        {
            return ExecutionFailure(entryPath, buildResult.ErrorCode, FormatBuildFailure(buildResult));
        }

        if (executionResult?.Succeeded == true)
        {
            buildResult.Dispose();
        }

        WorkflowResult result = executionResult ?? ExecutionFailure(entryPath, WorkflowErrorCodes.ScriptLoadFailed,
            "Provider execution did not produce a result.");
        return result.Succeeded
            ? result
            : WithDiagnosticDirectory(result, buildResult.TemporaryDirectory);
    }

    /// <summary>
    /// file-based workflow の実行失敗を作成します。
    /// </summary>
    private static WorkflowResult ExecutionFailure(string entryName, string code, string message) => new()
    {
        EntryName = entryName,
        ErrorCode = code,
        ErrorMessage = message,
    };

    /// <summary>
    /// build failure の診断 directory を、保持する必要がある場合だけ利用者へ示します。
    /// </summary>
    /// <param name="buildResult">SDK build の失敗結果。</param>
    /// <returns>一時診断 directory を含めた failure message。</returns>
    private static string FormatBuildFailure(FileBasedCsBuildResult buildResult) =>
        string.IsNullOrWhiteSpace(buildResult.TemporaryDirectory)
            ? buildResult.ErrorMessage
            : $"{buildResult.ErrorMessage}{Environment.NewLine}Diagnostic state retained at: {buildResult.TemporaryDirectory}";

    /// <summary>
    /// metadata validation failure が残した SDK session の場所を各診断へ追加します。
    /// </summary>
    private static WorkflowValidationResult WithDiagnosticDirectory(
        WorkflowValidationResult result,
        string? diagnosticDirectory) => string.IsNullOrWhiteSpace(diagnosticDirectory)
        ? result
        : new WorkflowValidationResult
        {
            Errors = result.Errors.Select(error => new ValidationError
            {
                Path = error.Path,
                Code = error.Code,
                Message = $"{error.Message}{Environment.NewLine}Diagnostic state retained at: {diagnosticDirectory}",
            }).ToArray(),
        };

    /// <summary>
    /// workflow 実行失敗が残した SDK session の場所を error message に追加します。
    /// </summary>
    private static WorkflowResult WithDiagnosticDirectory(WorkflowResult result, string? diagnosticDirectory) =>
        string.IsNullOrWhiteSpace(diagnosticDirectory)
            ? result
            : new WorkflowResult
            {
                EntryName = result.EntryName,
                Succeeded = result.Succeeded,
                ErrorCode = result.ErrorCode,
                ErrorMessage = $"{result.ErrorMessage}{Environment.NewLine}Diagnostic state retained at: {diagnosticDirectory}",
                Trace = result.Trace,
            };

    /// <summary>
    /// 入力を前提検査し、SDK restore と build を行って callback を実行します。
    /// </summary>
    private FileBasedCsBuildResult BuildCore(
        string entryPath,
        string hostPackageVersion,
        CancellationToken cancellationToken,
        Action<string>? afterBuild,
        IReadOnlyList<CsxNuGetReference>? allowedNuGetReferences,
        bool propagateCancellation = false,
        bool requireNuGetLock = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPath);
        FileBasedSdkRunContext? sdkRunContext = null;
        /// <summary>
        /// SDK 処理の失敗を、利用可能な診断 session の場所とともに作成します。
        /// </summary>
        FileBasedCsBuildResult Failure(string code, string message) =>
            FileBasedCsBuildResult.Failure(code, message, sdkRunContext?.SessionDirectory);

        string fullEntryPath = Path.GetFullPath(entryPath);
        string lockPath = Path.Combine(Path.GetDirectoryName(fullEntryPath)!, "devo6.nuget.lock.yaml");
        Dictionary<string, string?>? preflightSdkSettings = null;
        string settingsCaptureError = "";
        try
        {
            preflightSdkSettings = CaptureSdkSettings(fullEntryPath, lockPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            settingsCaptureError = exception.Message;
        }

        CsFileInputPreflight.PreflightResult preflight = CsFileInputPreflight.Validate(
            fullEntryPath,
            CsFileInputPreflight.CurrentHostTargetFramework,
            allowedNuGetReferences,
            requireNuGetLock);
        if (!preflight.Succeeded)
        {
            return Failure(preflight.ErrorCode, preflight.ErrorMessage);
        }

        if (preflightSdkSettings is null)
        {
            return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported,
                $"The SDK and NuGet configuration could not be fingerprinted: {settingsCaptureError}");
        }

        if (!SdkSettingsMatch(preflightSdkSettings, fullEntryPath, lockPath, out string preflightSettingsError))
        {
            return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, preflightSettingsError);
        }

        if (!IsExactPackageVersion(hostPackageVersion))
        {
            return Failure(
                WorkflowErrorCodes.PackageVersionUnknown,
                "The host NuGet package version is missing or invalid.");
        }

        if (!preflight.PackageReferences.TryGetValue("Devo6.WorkFlow.Engine", out string? requestedEngineVersion)
            || !string.Equals(requestedEngineVersion, hostPackageVersion, StringComparison.OrdinalIgnoreCase))
        {
            return Failure(
                WorkflowErrorCodes.ScriptApiIdentityMismatch,
                $"The Devo6.WorkFlow.Engine package version must exactly match the host package version {hostPackageVersion}.");
        }

        if (requireNuGetLock && preflightSdkSettings[lockPath] is null)
        {
            return Failure(WorkflowErrorCodes.ScriptNugetLockMissing, $"NuGet lock file was not found: {lockPath}");
        }

        FileBasedNuGetLock? lockFile = null;
        if (preflightSdkSettings[lockPath] is not null
            && !TryReadAndValidateLock(preflight, fullEntryPath, out lockFile, out string lockError))
        {
            return Failure(WorkflowErrorCodes.ScriptNugetLockMismatch, lockError);
        }

        if (!SdkSettingsMatch(preflightSdkSettings, fullEntryPath, preflight.LockFilePath, out string lockSettingsError))
        {
            return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, lockSettingsError);
        }

        string workingDirectory = Path.GetDirectoryName(fullEntryPath)!;
        string runFileRoot;
        try
        {
            runFileRoot = sdkRunFileRootProvider();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Failure(WorkflowErrorCodes.ScriptBuildFailed, exception.Message);
        }

        FileStream outputLock;
        try
        {
            outputLock = AcquireFileBasedOutputLock(fullEntryPath, runFileRoot, cancellationToken, outputLockContentionObserver);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            return FileBasedCsBuildResult.Failure(
                WorkflowErrorCodes.ScriptBuildFailed,
                $"Could not acquire the file-based output lock: {exception.Message}");
        }

        using (outputLock)
        {
            try
            {
            try
            {
                string sdkSessionRoot = sdkSessionRootProvider?.Invoke()
                    ?? (sessionRootUsesRunFileRoot ? runFileRoot : Path.GetTempPath());
                sdkRunContext = FileBasedSdkRunContext.Create(sdkSessionRoot);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                return Failure(
                    WorkflowErrorCodes.ScriptBuildFailed,
                    $"Could not create an isolated SDK output directory: {exception.Message}");
            }

            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string sdkVersionSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, sdkVersionSettingsError);
            }

            FileBasedSdkProcessResult sdkVersionResult;
            try
            {
                sdkVersionResult = sdkRunner.Run(["--version"], workingDirectory, cancellationToken, sdkRunContext);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Failure(WorkflowErrorCodes.ScriptSdkUnavailable, exception.Message);
            }
            cancellationToken.ThrowIfCancellationRequested();
            string selectedSdkVersion = sdkVersionResult.StandardOutput.Trim();
            if (!sdkVersionResult.Succeeded || !IsSupportedSdkVersion(selectedSdkVersion))
            {
                return Failure(
                    WorkflowErrorCodes.ScriptSdkUnavailable,
                    $".NET SDK 10.0.404 or later in feature band 10.0.4xx is required. Selected SDK: {selectedSdkVersion}. {FormatProcessFailure(sdkVersionResult)}");
            }

            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string selectedSdkSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, selectedSdkSettingsError);
            }

            FileBasedSdkProcessResult sdkInfoResult;
            try
            {
                sdkInfoResult = sdkRunner.Run(["--info"], workingDirectory, cancellationToken, sdkRunContext);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Failure(WorkflowErrorCodes.ScriptSdkUnavailable, exception.Message);
            }
            cancellationToken.ThrowIfCancellationRequested();

            if (!sdkInfoResult.Succeeded
                || !TryGetSdkSdksPath(sdkInfoResult.StandardOutput, selectedSdkVersion, out string expectedSdkSdksPath))
            {
                return Failure(
                    WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported,
                    "The selected SDK installation path could not be verified before restore.");
            }

            string sdkIdentityTargetsPath = Path.Combine(sdkRunContext.SessionDirectory, "sdk-identity.targets");
            try
            {
                File.WriteAllText(sdkIdentityTargetsPath, SdkIdentityTargets);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported,
                    $"The selected SDK could not be verified from its restore and build processes: {exception.Message}");
            }

            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string sdkInfoSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, sdkInfoSettingsError);
            }

            if (!TryVerifySdkSelection(sdkRunner, workingDirectory, cancellationToken, sdkRunContext,
                    selectedSdkVersion, expectedSdkSdksPath, "evaluation", out string beforeEvaluationSdkError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, beforeEvaluationSdkError);
            }

            if (!CsFileInputPreflight.SourceInputsMatch(fullEntryPath, preflight.Sources, out string beforeEvaluationSourceError))
            {
                return Failure(WorkflowErrorCodes.ScriptFileDirectiveInvalid, beforeEvaluationSourceError);
            }

            string getItems = preflight.Sources.Count > 1 ? "-getItem:PackageReference,Compile" : "-getItem:PackageReference";
            FileBasedSdkProcessResult evaluationResult;
            try
            {
                evaluationResult = sdkRunner.Run(
                    ["build", fullEntryPath, "--no-restore", RestorePackagesPathArgument(sdkRunContext), $"-getProperty:{EffectiveProjectProperties}", getItems],
                    workingDirectory,
                    cancellationToken,
                    sdkRunContext);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, exception.Message);
            }
            cancellationToken.ThrowIfCancellationRequested();

            string evaluationError = "";
            if (!evaluationResult.Succeeded
                || !TryValidateEffectiveProject(
                    evaluationResult.StandardOutput,
                    preflight,
                    lockFile,
                    expectedSdkSdksPath,
                    selectedSdkVersion,
                    GetSdkArtifactsDirectory(fullEntryPath, sdkRunContext.RunFileRoot),
                    sdkRunContext.NuGetPackagesDirectory,
                    fullEntryPath,
                    out evaluationError))
            {
                string detail = evaluationResult.Succeeded
                    ? evaluationError
                    : FormatProcessFailure(evaluationResult);
                return Failure(
                    WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported,
                    $"The effective file-based project could not be verified before restore: {detail}");
            }

            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string evaluationSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, evaluationSettingsError);
            }

            if (!TryVerifySdkSelection(sdkRunner, workingDirectory, cancellationToken, sdkRunContext,
                    selectedSdkVersion, expectedSdkSdksPath, "restore", out string beforeRestoreSdkError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, beforeRestoreSdkError);
            }

            if (!CsFileInputPreflight.SourceInputsMatch(fullEntryPath, preflight.Sources, out string beforeRestoreSourceError))
            {
                return Failure(WorkflowErrorCodes.ScriptFileDirectiveInvalid, beforeRestoreSourceError);
            }

            FileBasedSdkProcessResult restoreResult;
            try
            {
                restoreResult = sdkRunner.Run(
                    WithSdkIdentityCapture(
                        ["restore", fullEntryPath, "--verbosity", "quiet", RestorePackagesPathArgument(sdkRunContext)],
                        sdkIdentityTargetsPath,
                        GetSdkIdentityRecordPath(sdkRunContext, "restore")),
                    workingDirectory,
                    cancellationToken,
                    sdkRunContext);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Failure(WorkflowErrorCodes.ScriptNugetRestoreFailed, exception.Message);
            }
            cancellationToken.ThrowIfCancellationRequested();
            string restoreIdentityPath = GetSdkIdentityRecordPath(sdkRunContext, "restore");
            if ((restoreResult.Succeeded || HasSdkIdentityRecord(restoreIdentityPath))
                && !TryValidateSdkProcessIdentity(
                    restoreIdentityPath,
                    "restore",
                    selectedSdkVersion,
                    expectedSdkSdksPath,
                    out string restoreSdkIdentityError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, restoreSdkIdentityError);
            }

            if (!restoreResult.Succeeded)
            {
                return Failure(
                    WorkflowErrorCodes.ScriptNugetRestoreFailed,
                    FormatProcessFailure(restoreResult));
            }

            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string restoreSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, restoreSettingsError);
            }

            if (!TryVerifySdkSelection(sdkRunner, workingDirectory, cancellationToken, sdkRunContext,
                    selectedSdkVersion, expectedSdkSdksPath, "post-restore", out string afterRestoreSdkError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, afterRestoreSdkError);
            }

            string? assetsPath = FindAssetsFile(fullEntryPath, sdkRunContext.RunFileRoot);
            string assetsError = "";
            if (assetsPath is null || !TryValidateAssets(
                    assetsPath,
                    preflight,
                    lockFile,
                    sdkRunContext.NuGetPackagesDirectory,
                    out assetsError))
            {
                return Failure(
                    WorkflowErrorCodes.ScriptNugetLockMismatch,
                    assetsPath is null ? "The SDK did not produce the expected project.assets.json." : assetsError);
            }

            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string beforeBuildSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, beforeBuildSettingsError);
            }

            if (!TryVerifySdkSelection(sdkRunner, workingDirectory, cancellationToken, sdkRunContext,
                    selectedSdkVersion, expectedSdkSdksPath, "build", out string beforeBuildSdkError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, beforeBuildSdkError);
            }

            if (!CsFileInputPreflight.SourceInputsMatch(fullEntryPath, preflight.Sources, out string afterRestoreSourceError))
            {
                return Failure(WorkflowErrorCodes.ScriptFileDirectiveInvalid,
                    $"The restored assets were discarded: {afterRestoreSourceError}");
            }

            FileBasedSdkProcessResult buildResult;
            try
            {
                buildResult = sdkRunner.Run(
                    WithSdkIdentityCapture(
                        ["build", fullEntryPath, "--no-restore", "--verbosity", "quiet", RestorePackagesPathArgument(sdkRunContext), "-p:CopyLocalLockFileAssemblies=true"],
                        sdkIdentityTargetsPath,
                        GetSdkIdentityRecordPath(sdkRunContext, "build")),
                    workingDirectory,
                    cancellationToken,
                    sdkRunContext);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Failure(WorkflowErrorCodes.ScriptBuildFailed, exception.Message);
            }
            cancellationToken.ThrowIfCancellationRequested();
            string buildIdentityPath = GetSdkIdentityRecordPath(sdkRunContext, "build");
            if ((buildResult.Succeeded || HasSdkIdentityRecord(buildIdentityPath))
                && !TryValidateSdkProcessIdentity(
                    buildIdentityPath,
                    "build",
                    selectedSdkVersion,
                    expectedSdkSdksPath,
                    out string buildSdkIdentityError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, buildSdkIdentityError);
            }

            if (!buildResult.Succeeded)
            {
                return Failure(
                    ClassifyBuildFailure(buildResult),
                    FormatProcessFailure(buildResult));
            }

            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string buildSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, buildSettingsError);
            }

            if (!TryVerifySdkSelection(sdkRunner, workingDirectory, cancellationToken, sdkRunContext,
                    selectedSdkVersion, expectedSdkSdksPath, "post-build", out string afterBuildSdkError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, afterBuildSdkError);
            }

            if (!CsFileInputPreflight.SourceInputsMatch(fullEntryPath, preflight.Sources, out string afterBuildSourceError))
            {
                return Failure(
                    WorkflowErrorCodes.ScriptFileDirectiveInvalid,
                    $"The generated assembly was discarded after build: {afterBuildSourceError}");
            }

            string assemblyPath = GetSdkOutputAssemblyPath(fullEntryPath, sdkRunContext.RunFileRoot);
            if (!File.Exists(assemblyPath) || IsInsideDirectory(assemblyPath, workingDirectory))
            {
                return Failure(
                    WorkflowErrorCodes.ScriptBuildFailed,
                    "The SDK output was missing or was not isolated from the workflow source directory.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!SdkSettingsMatch(preflightSdkSettings!, fullEntryPath, preflight.LockFilePath, out string finalSettingsError))
            {
                return Failure(WorkflowErrorCodes.ScriptBuildEnvironmentUnsupported, finalSettingsError);
            }

            afterBuild?.Invoke(assemblyPath);
            return FileBasedCsBuildResult.Success(assemblyPath, assetsPath, selectedSdkVersion, sdkRunContext);
        }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (propagateCancellation)
                {
                    throw;
                }

                return Failure(
                    WorkflowErrorCodes.StepCanceled,
                    "The file-based SDK request was cancelled before its generated assembly could be used.");
            }
            }
    }

    /// <summary>
    /// workflow 検証または実行の失敗結果を作成します。
    /// </summary>
    private static WorkflowValidationResult Failure(string path, string code, string message)
    {
        return new WorkflowValidationResult
        {
            Errors =
            [
                new ValidationError
                {
                    Path = path,
                    Code = code,
                    Message = message,
                },
            ],
        };
    }

    /// <summary>
    /// 入力隣接 NuGet lock の direct references と source を照合します。
    /// </summary>
    private static bool TryReadAndValidateLock(
        CsFileInputPreflight.PreflightResult preflight,
        string entryPath,
        out FileBasedNuGetLock? lockFile,
        out string error)
    {
        lockFile = null;
        error = "";
        try
        {
            FileBasedNuGetLock? parsedLock = LockDeserializer.Deserialize<FileBasedNuGetLock>(File.ReadAllText(preflight.LockFilePath));
            lockFile = parsedLock;
            if (parsedLock is null || parsedLock.Version != 1)
            {
                error = "NuGet lock file version is missing or unsupported.";
                return false;
            }

            if (!string.Equals(parsedLock.TargetFramework, "net10.0", StringComparison.OrdinalIgnoreCase))
            {
                error = "NuGet lock targetFramework must be net10.0.";
                return false;
            }

            if (parsedLock.DirectReferences.Count != preflight.PackageReferences.Count
                || preflight.PackageReferences.Any(reference => !parsedLock.DirectReferences.Any(locked =>
                    string.Equals(locked.PackageId, reference.Key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(locked.Version, reference.Value, StringComparison.OrdinalIgnoreCase))))
            {
                error = "NuGet direct references do not exactly match the file-based package directives.";
                return false;
            }

            if (parsedLock.PackageSources.Count == 0 || !parsedLock.VerifyPackageSources)
            {
                error = "NuGet lock file must enable package source verification and list its sources.";
                return false;
            }

            IReadOnlyList<string> configuredSources = ReadPackageSources(Path.GetDirectoryName(entryPath)!);
            if (!PackageSourcesEqual(configuredSources, parsedLock.PackageSources, Path.GetDirectoryName(entryPath)!))
            {
                error = "Configured NuGet package sources do not match the lock file.";
                return false;
            }

            if (parsedLock.ResolvedDependencies.Count == 0
                || parsedLock.ResolvedDependencies.GroupBy(item => item.PackageId, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() != 1))
            {
                error = "NuGet lock file must list each resolved package exactly once.";
                return false;
            }

            foreach (KeyValuePair<string, string> direct in preflight.PackageReferences)
            {
                FileBasedLockedPackage? package = parsedLock.ResolvedDependencies.SingleOrDefault(item =>
                    string.Equals(item.PackageId, direct.Key, StringComparison.OrdinalIgnoreCase));
                if (package is null
                    || !package.Direct
                    || !string.Equals(package.Version, direct.Value, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"NuGet lock direct package {direct.Key} does not match exact version {direct.Value}.";
                    return false;
                }
            }

            return true;
        }
        catch (Exception exception)
        {
            error = $"NuGet lock file could not be read: {exception.Message}";
            return false;
        }
    }

    /// <summary>
    /// restore 済み assets と要求 lock の依存 graph を照合します。
    /// </summary>
    private static bool TryValidateAssets(
        string assetsPath,
        CsFileInputPreflight.PreflightResult preflight,
        FileBasedNuGetLock? lockFile,
        string expectedNuGetPackagesDirectory,
        out string error)
    {
        error = "";
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(assetsPath));
            JsonElement root = document.RootElement;
            if (!root.TryGetProperty("targets", out JsonElement targets)
                || targets.EnumerateObject().Count() != 1
                || !targets.TryGetProperty("net10.0", out _))
            {
                error = "Restored assets do not target only net10.0.";
                return false;
            }

            if (!root.TryGetProperty("libraries", out JsonElement libraries))
            {
                error = "Restored assets do not contain a libraries graph.";
                return false;
            }

            JsonElement frameworkDependencies = root.GetProperty("project")
                .GetProperty("frameworks")
                .GetProperty("net10.0")
                .GetProperty("dependencies");
            if (frameworkDependencies.EnumerateObject().Count() != preflight.PackageReferences.Count
                || preflight.PackageReferences.Any(reference =>
                    !frameworkDependencies.TryGetProperty(reference.Key, out JsonElement dependency)
                    || !string.Equals(dependency.GetProperty("target").GetString(), "Package", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(
                        dependency.GetProperty("version").GetString(),
                        $"[{reference.Value}, {reference.Value}]",
                        StringComparison.OrdinalIgnoreCase)))
            {
                error = "The evaluated PackageReference set or exact version range differs from the file-based directives.";
                return false;
            }

            var actual = new Dictionary<string, FileBasedLockedPackage>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty library in libraries.EnumerateObject())
            {
                if (!string.Equals(library.Value.GetProperty("type").GetString(), "package", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int separator = library.Name.LastIndexOf('/');
                if (separator <= 0 || separator == library.Name.Length - 1)
                {
                    error = $"Restored package identity is malformed: {library.Name}";
                    return false;
                }

                string packageId = library.Name[..separator];
                string packageVersion = library.Name[(separator + 1)..];
                actual.Add(packageId, new FileBasedLockedPackage
                {
                    PackageId = packageId,
                    Version = packageVersion,
                    Direct = preflight.PackageReferences.ContainsKey(packageId),
                });
            }

            if (preflight.PackageReferences.Any(reference => !actual.TryGetValue(reference.Key, out FileBasedLockedPackage? resolved)
                    || !string.Equals(reference.Value, resolved.Version, StringComparison.OrdinalIgnoreCase)))
            {
                error = "Restored direct package versions do not match the exact file-based directives.";
                return false;
            }

            if (lockFile is not null && (actual.Count != lockFile.ResolvedDependencies.Count
                || lockFile.ResolvedDependencies.Any(locked => !actual.TryGetValue(locked.PackageId, out FileBasedLockedPackage? resolved)
                    || !string.Equals(locked.Version, resolved.Version, StringComparison.OrdinalIgnoreCase)
                    || locked.Direct != resolved.Direct)))
            {
                error = "Resolved NuGet package versions or direct/transitive flags do not match the lock file.";
                return false;
            }

            JsonElement restore = root.GetProperty("project").GetProperty("restore");
            if (!PathsEqual(
                    restore.GetProperty("packagesPath").GetString() ?? "",
                    expectedNuGetPackagesDirectory)
                || !root.TryGetProperty("packageFolders", out JsonElement packageFolders)
                || packageFolders.ValueKind != JsonValueKind.Object
                || packageFolders.EnumerateObject().Count() != 1
                || !PathsEqual(packageFolders.EnumerateObject().First().Name, expectedNuGetPackagesDirectory))
            {
                error = "Restored assets use a NuGet package cache outside the request-owned directory.";
                return false;
            }

            IReadOnlyList<string> restoredSources = restore.GetProperty("sources").EnumerateObject().Select(item => item.Name).ToArray();
            if (lockFile is not null && !PackageSourcesEqual(restoredSources, lockFile.PackageSources, Path.GetDirectoryName(preflight.LockFilePath)!))
            {
                error = "Restored NuGet package sources do not match the lock file.";
                return false;
            }

            if (restore.TryGetProperty("runtimeIdentifier", out JsonElement runtimeIdentifier)
                && !string.Equals(runtimeIdentifier.GetString() ?? "", lockFile?.RuntimeIdentifier ?? "", StringComparison.OrdinalIgnoreCase))
            {
                error = "Restored runtime identifier does not match the lock file.";
                return false;
            }

            return true;
        }
        catch (Exception exception)
        {
            error = $"Restored NuGet assets could not be checked: {exception.Message}";
            return false;
        }
    }

    /// <summary>
    /// SDK の evaluation-only 出力から実効 project properties と直接参照を確認します。
    /// </summary>
    private static bool TryValidateEffectiveProject(
        string evaluationJson,
        CsFileInputPreflight.PreflightResult preflight,
        FileBasedNuGetLock? lockFile,
        string expectedSdkSdksPath,
        string expectedSdkVersion,
        string expectedArtifactsDirectory,
        string expectedRestorePackagesPath,
        string entryPath,
        out string error)
    {
        return ValidateEffectiveProjectJson(
            evaluationJson,
            preflight.PackageReferences,
            lockFile?.PackageSources ?? ReadPackageSources(Path.GetDirectoryName(entryPath)!),
            expectedSdkSdksPath,
            expectedArtifactsDirectory,
            entryPath,
            out error,
            expectedRestorePackagesPath,
            expectedSdkVersion,
            preflight.Sources.Count > 1 ? preflight.Sources : null);
    }

    /// <summary>
    /// Evaluation-only JSON の TFM、build properties、source、直接参照を照合します。
    /// </summary>
    internal static bool ValidateEffectiveProjectJson(
        string evaluationJson,
        IReadOnlyDictionary<string, string> expectedPackageReferences,
        IReadOnlyList<string> expectedSources,
        string expectedSdkSdksPath,
        string expectedArtifactsDirectory,
        string entryPath,
        out string error,
        string? expectedRestorePackagesPath = null,
        string? expectedSdkVersion = null,
        IReadOnlyList<CsFileInputPreflight.SourceInput>? expectedSourcesToCompile = null)
    {
        error = "";
        try
        {
            using JsonDocument document = JsonDocument.Parse(evaluationJson);
            JsonElement root = document.RootElement;
            JsonElement properties = root.GetProperty("Properties");
            string targetFramework = GetProperty(properties, "TargetFramework");
            string targetFrameworks = GetProperty(properties, "TargetFrameworks");
            string outputType = GetProperty(properties, "OutputType");
            string publishAot = GetProperty(properties, "PublishAot");
            string packageLockEnabled = GetProperty(properties, "RestorePackagesWithLockFile");
            string restoreLockedMode = GetProperty(properties, "RestoreLockedMode");
            string centralVersionsEnabled = GetProperty(properties, "ManagePackageVersionsCentrally");
            string additionalSources = GetProperty(properties, "RestoreAdditionalProjectSources");
            string restoreConfigFile = GetProperty(properties, "RestoreConfigFile");
            string restoreSources = GetProperty(properties, "RestoreSources");
            string restorePackagesPath = GetProperty(properties, "RestorePackagesPath");
            string msbuildSdksPath = GetProperty(properties, "MSBuildSDKsPath");
            string msbuildExtensionsPath = GetProperty(properties, "MSBuildExtensionsPath");
            string baseOutputPath = GetProperty(properties, "BaseOutputPath");
            string outputPath = GetProperty(properties, "OutputPath");
            string outDir = GetProperty(properties, "OutDir");
            string baseIntermediateOutputPath = GetProperty(properties, "BaseIntermediateOutputPath");
            string intermediateOutputPath = GetProperty(properties, "IntermediateOutputPath");
            string projectExtensionsPath = GetProperty(properties, "MSBuildProjectExtensionsPath");
            string targetPath = GetProperty(properties, "TargetPath");
            string artifactsPath = GetProperty(properties, "ArtifactsPath");
            string runtimeIdentifier = GetProperty(properties, "RuntimeIdentifier");
            string runtimeIdentifiers = GetProperty(properties, "RuntimeIdentifiers");
            string netCoreSdkVersion = GetProperty(properties, "NETCoreSdkVersion");

            if (expectedSdkVersion is not null
                && !string.Equals(netCoreSdkVersion, expectedSdkVersion, StringComparison.Ordinal))
            {
                error = $"The evaluated SDK version does not match the selected SDK version: {netCoreSdkVersion}";
                return false;
            }

            if (!string.Equals(targetFramework, "net10.0", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(targetFrameworks)
                || !string.Equals(outputType, "Library", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(publishAot, "false", StringComparison.OrdinalIgnoreCase))
            {
                error = "The evaluated project must target only net10.0, produce a Library, and disable AOT.";
                return false;
            }

            if (!PathsEqual(msbuildSdksPath, expectedSdkSdksPath))
            {
                error = $"The evaluated MSBuild SDK path does not match the selected SDK installation: {msbuildSdksPath}";
                return false;
            }

            if (expectedRestorePackagesPath is not null
                && !PathsEqual(restorePackagesPath, expectedRestorePackagesPath))
            {
                error = $"The effective NuGet package cache does not match the request-owned directory: {restorePackagesPath}";
                return false;
            }

            string expectedMsbuildExtensionsPath = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(expectedSdkSdksPath)) ?? "";
            if (!PathsEqual(msbuildExtensionsPath, expectedMsbuildExtensionsPath))
            {
                error = $"The evaluated MSBuild extensions path does not match the selected SDK installation: {msbuildExtensionsPath}";
                return false;
            }

            string expectedArtifacts = Path.GetFullPath(expectedArtifactsDirectory);
            string expectedBin = Path.Combine(expectedArtifacts, "bin");
            string expectedOutput = Path.Combine(expectedBin, "debug");
            string expectedObj = Path.Combine(expectedArtifacts, "obj");
            string expectedTarget = Path.Combine(expectedOutput, Path.GetFileNameWithoutExtension(entryPath) + ".dll");
            if (!PathsEqual(baseOutputPath, expectedBin)
                || !PathsEqual(outputPath, expectedOutput)
                || !PathsEqual(outDir, expectedOutput)
                || !PathsEqual(baseIntermediateOutputPath, expectedObj)
                || !PathsEqual(intermediateOutputPath, Path.Combine(expectedObj, "debug"))
                || !PathsEqual(projectExtensionsPath, expectedObj)
                || !PathsEqual(targetPath, expectedTarget)
                || !PathsEqual(artifactsPath, expectedArtifacts)
                || !string.IsNullOrWhiteSpace(runtimeIdentifier)
                || !string.IsNullOrWhiteSpace(runtimeIdentifiers))
            {
                error = "The effective SDK output, intermediate, assets, or target path differs from the locked file-based artifact directory.";
                return false;
            }

            if (IsEnabled(packageLockEnabled) || IsEnabled(restoreLockedMode) || IsEnabled(centralVersionsEnabled)
                || !string.IsNullOrWhiteSpace(additionalSources)
                || !string.IsNullOrWhiteSpace(restoreConfigFile))
            {
                error = "The evaluated project uses an unsupported lock, central package version, or NuGet source override.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(restoreSources))
            {
                string[] sources = restoreSources.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (!PackageSourcesEqual(sources, expectedSources, Path.GetDirectoryName(entryPath)!))
                {
                    error = "The evaluated NuGet source override does not match the configured sources.";
                    return false;
                }
            }

            if (!root.TryGetProperty("Items", out JsonElement items)
                || !items.TryGetProperty("PackageReference", out JsonElement packageReferences)
                || packageReferences.ValueKind != JsonValueKind.Array
                || packageReferences.GetArrayLength() != expectedPackageReferences.Count)
            {
                error = "The evaluated PackageReference set differs from the input directives.";
                return false;
            }

            foreach (JsonElement packageReference in packageReferences.EnumerateArray())
            {
                string packageId = GetProperty(packageReference, "Identity");
                string version = GetProperty(packageReference, "Version");
                if (!expectedPackageReferences.TryGetValue(packageId, out string? requestedVersion)
                    || !string.Equals(version, $"[{requestedVersion}]", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"The evaluated PackageReference is not an exact input directive: {packageId} {version}";
                    return false;
                }

                HashSet<string> expectedMetadata = new(StringComparer.Ordinal)
                {
                    "Identity", "Version", "FullPath", "RootDir", "Filename", "Extension", "RelativeDir",
                    "Directory", "RecursiveDir", "ModifiedTime", "CreatedTime", "AccessedTime",
                    "DefiningProjectFullPath", "DefiningProjectDirectory", "DefiningProjectName", "DefiningProjectExtension",
                };
                if (packageReference.EnumerateObject().Any(property => !expectedMetadata.Contains(property.Name)))
                {
                    error = $"The evaluated PackageReference contains unsupported metadata: {packageId}";
                    return false;
                }
            }

            if (expectedSourcesToCompile is not null
                && (!items.TryGetProperty("Compile", out JsonElement compile)
                    || !CompileItemsMatch(compile, expectedSourcesToCompile)))
            {
                error = "The evaluated Compile set differs from the entry file and its explicit includes.";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or NotSupportedException or IOException)
        {
            error = $"The SDK did not return verifiable effective project data: {exception.Message}";
            return false;
        }
    }

    /// <summary>SDKがコンパイルに使うファイルと、検査済みの入力を照合します。</summary>
    private static bool CompileItemsMatch(JsonElement compile, IReadOnlyList<CsFileInputPreflight.SourceInput> sources)
    {
        if (compile.ValueKind != JsonValueKind.Array || compile.GetArrayLength() != sources.Count)
        {
            return false;
        }

        HashSet<string> paths = new(sources.Select(source => source.FullPath), CsFileInputPreflight.SourcePathComparer);
        foreach (JsonElement item in compile.EnumerateArray())
        {
            string fullPath = GetProperty(item, "FullPath");
            if (!Path.IsPathFullyQualified(fullPath) || !paths.Remove(Path.GetFullPath(fullPath)))
            {
                return false;
            }
        }

        return paths.Count == 0;
    }

    /// <summary>
    /// build failure が C# compiler diagnostic を含む場合は専用診断へ分類します。
    /// </summary>
    internal static string ClassifyBuildFailure(FileBasedSdkProcessResult result)
    {
        string output = result.StandardError + Environment.NewLine + result.StandardOutput;
        return Regex.IsMatch(output, @"\berror\s+CS\d{4,6}\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            ? WorkflowErrorCodes.ScriptCompileFailed
            : WorkflowErrorCodes.ScriptBuildFailed;
    }

    /// <summary>
    /// SDK 10.0.404 以上かつ同じ 10.0.4xx feature band か判定します。
    /// </summary>
    internal static bool IsSupportedSdkVersion(string value)
    {
        return Version.TryParse(value, out Version? version)
            && version.Major == 10
            && version.Minor == 0
            && version.Build is >= 404 and <= 499;
    }

    /// <summary>
    /// SDK metadata の property 値を string として取得します。
    /// </summary>
    private static string GetProperty(JsonElement container, string name)
    {
        return container.TryGetProperty(name, out JsonElement value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString()
            : "";
    }

    /// <summary>
    /// SDK restore と build に要求専用 NuGet package cache を指定します。
    /// </summary>
    /// <param name="runContext">現在の SDK 要求の所有領域。</param>
    /// <returns>MSBuild の RestorePackagesPath 指定。</returns>
    private static string RestorePackagesPathArgument(FileBasedSdkRunContext runContext) =>
        $"-p:RestorePackagesPath={runContext.NuGetPackagesDirectory}";

    /// <summary>
    /// project property が true として指定されているか判定します。
    /// </summary>
    private static bool IsEnabled(string value) => bool.TryParse(value, out bool enabled) && enabled;

    /// <summary>
    /// 固定された CLI 表示言語で得た `dotnet --info` から選択 SDK の installation path を取得します。
    /// </summary>
    internal static bool TryGetSdkSdksPath(string sdkInfo, string selectedSdkVersion, out string sdkSdksPath)
    {
        sdkSdksPath = "";
        foreach (string line in sdkInfo.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            const string prefix = "Base Path:";
            if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string basePath = trimmed[prefix.Length..].Trim();
            if (!Path.IsPathRooted(basePath))
            {
                return false;
            }
            string normalizedBasePath;
            try
            {
                normalizedBasePath = Path.GetFullPath(basePath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
            {
                return false;
            }
            if (!string.Equals(
                    Path.GetFileName(Path.TrimEndingDirectorySeparator(normalizedBasePath)),
                    selectedSdkVersion,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            sdkSdksPath = Path.GetFullPath(Path.Combine(normalizedBasePath, "Sdks"));
            return true;
        }

        return false;
    }

    /// <summary>
    /// SDK の各工程前後で選択版と SDK 配置先が初回選択と一致するか確認します。
    /// </summary>
    private static bool TryVerifySdkSelection(
        IFileBasedSdkRunner sdkRunner,
        string workingDirectory,
        CancellationToken cancellationToken,
        FileBasedSdkRunContext runContext,
        string expectedVersion,
        string expectedSdksPath,
        string phase,
        out string error)
    {
        error = "";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileBasedSdkProcessResult versionResult = sdkRunner.Run(
                ["--version"], workingDirectory, cancellationToken, runContext);
            string actualVersion = versionResult.StandardOutput.Trim();
            if (!versionResult.Succeeded
                || !string.Equals(actualVersion, expectedVersion, StringComparison.Ordinal))
            {
                error = $"The selected SDK version changed before or after {phase}: expected {expectedVersion}, found {actualVersion}.";
                return false;
            }

            FileBasedSdkProcessResult infoResult = sdkRunner.Run(
                ["--info"], workingDirectory, cancellationToken, runContext);
            if (!infoResult.Succeeded
                || !TryGetSdkSdksPath(infoResult.StandardOutput, actualVersion, out string actualSdksPath)
                || !PathsEqual(actualSdksPath, expectedSdksPath))
            {
                error = $"The SDK installation path changed before or after {phase}; the selected SDK path no longer matches {expectedSdksPath}.";
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            error = $"The SDK version and installation path could not be checked for {phase}: {exception.Message}";
            return false;
        }
    }

    /// <summary>
    /// 実行する MSBuild 工程へ、同じ process が使用した SDK の記録先を渡します。
    /// </summary>
    private static string[] WithSdkIdentityCapture(
        IReadOnlyList<string> arguments,
        string targetsPath,
        string recordPath) =>
        [
            .. arguments,
            $"-p:CustomAfterMicrosoftCommonTargets={targetsPath}",
            $"-p:Devo6SdkIdentityRecordPath={recordPath}",
        ];

    /// <summary>
    /// 一回の SDK 工程で使う版と SDK 配置先の記録接頭辞を返します。
    /// </summary>
    private static string GetSdkIdentityRecordPath(FileBasedSdkRunContext runContext, string phase) =>
        Path.Combine(runContext.SessionDirectory, $"sdk-identity-{phase}");

    /// <summary>
    /// SDK 工程が版または配置先の記録のいずれかを書き出したか確認します。
    /// </summary>
    private static bool HasSdkIdentityRecord(string recordPath) =>
        File.Exists(recordPath + ".version")
        || File.Exists(recordPath + ".sdks")
        || File.Exists(recordPath + ".extensions");

    /// <summary>
    /// restore/build process が実際に使った SDK 版と MSBuild path を照合します。
    /// </summary>
    private static bool TryValidateSdkProcessIdentity(
        string recordPath,
        string phase,
        string expectedVersion,
        string expectedSdkSdksPath,
        out string error)
    {
        error = "";
        try
        {
            string actualVersion = File.ReadAllText(recordPath + ".version").Trim();
            string actualSdkSdksPath = File.ReadAllText(recordPath + ".sdks").TrimEnd('\r', '\n');
            string actualExtensionsPath = File.ReadAllText(recordPath + ".extensions").TrimEnd('\r', '\n');
            string expectedExtensionsPath = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(expectedSdkSdksPath)) ?? "";
            if (!string.Equals(actualVersion, expectedVersion, StringComparison.Ordinal)
                || !PathsEqual(actualSdkSdksPath, expectedSdkSdksPath)
                || !PathsEqual(actualExtensionsPath, expectedExtensionsPath))
            {
                error = $"The {phase} process used a different SDK than the selected SDK: version {actualVersion}, SDK path {actualSdkSdksPath}, extensions path {actualExtensionsPath}.";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = $"The {phase} process did not provide a verifiable SDK identity: {exception.Message}";
            return false;
        }
    }

    /// <summary>
    /// SDK paths を OS の file-system comparison で比較します。
    /// </summary>
    private static bool PathsEqual(string left, string right)
    {
        return Path.IsPathRooted(left)
            && Path.IsPathRooted(right)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>
    /// 有効な NuGet package source を読み取ります。
    /// </summary>
    private static IReadOnlyList<string> ReadPackageSources(string workingDirectory)
    {
        ISettings settings = NuGet.Configuration.Settings.LoadDefaultSettings(workingDirectory);
        return new PackageSourceProvider(settings)
            .LoadPackageSources()
            .Where(source => source.IsEnabled)
            .Select(source => source.Source)
            .OrderBy(source => source, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// NuGet source URLs compare by URI authority and case-sensitive path; local paths use OS path casing.
    /// </summary>
    internal static bool PackageSourcesEqual(IEnumerable<string> left, IEnumerable<string> right, string baseDirectory)
    {
        return PackageSourcesEqual(left, right, baseDirectory, OperatingSystem.IsWindows());
    }

    /// <summary>
    /// 指定した OS の path 規則で NuGet package source の集合が一致するか判定します。
    /// </summary>
    /// <param name="left">比較する左側の package source。</param>
    /// <param name="right">比較する右側の package source。</param>
    /// <param name="baseDirectory">相対 path を解決する基準 directory。</param>
    /// <param name="isWindows">Windows の path 比較規則を使う場合は <see langword="true"/>。</param>
    /// <returns>正規化後の source 集合が一致する場合は <see langword="true"/>。</returns>
    internal static bool PackageSourcesEqual(
        IEnumerable<string> left,
        IEnumerable<string> right,
        string baseDirectory,
        bool isWindows)
    {
        string[] normalizedLeft = left.Select(source => NormalizePackageSource(source, baseDirectory, isWindows)).ToArray();
        string[] normalizedRight = right.Select(source => NormalizePackageSource(source, baseDirectory, isWindows)).ToArray();
        return new HashSet<string>(normalizedLeft, StringComparer.Ordinal).SetEquals(normalizedRight);
    }

    /// <summary>
    /// source URI または相対 path を比較用の platform identity に正規化します。
    /// </summary>
    /// <param name="source">元の NuGet package source。</param>
    /// <param name="baseDirectory">相対 path を解決する基準 directory。</param>
    /// <returns>source の比較用 identity。</returns>
    private static string NormalizePackageSource(string source, string baseDirectory, bool isWindows)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) && !uri.IsFile)
        {
            int schemeSeparator = source.IndexOf("://", StringComparison.Ordinal);
            if (schemeSeparator < 0)
            {
                int colon = source.IndexOf(':');
                return $"uri:{uri.Scheme.ToLowerInvariant()}:{source[(colon + 1)..]}";
            }

            int authorityStart = schemeSeparator + 3;
            int suffixStart = source.IndexOfAny(['/', '\\', '?', '#'], authorityStart);
            string rawAuthority = suffixStart < 0 ? source[authorityStart..] : source[authorityStart..suffixStart];
            int userInfoSeparator = rawAuthority.LastIndexOf('@');
            string userInfo = userInfoSeparator < 0 ? "" : rawAuthority[..(userInfoSeparator + 1)];
            string host = uri.HostNameType == UriHostNameType.IPv6
                ? $"[{uri.IdnHost.ToLowerInvariant()}]"
                : uri.IdnHost.ToLowerInvariant();
            string port = uri.IsDefaultPort ? "" : $":{uri.Port}";
            string suffix = suffixStart < 0 ? "/" : source[suffixStart..];
            if (suffix[0] is '?' or '#')
            {
                suffix = "/" + suffix;
            }

            return $"uri:{uri.Scheme.ToLowerInvariant()}://{userInfo}{host}{port}{suffix}";
        }

        string localPath = Uri.TryCreate(source, UriKind.Absolute, out uri) && uri.IsFile
            ? uri.LocalPath
            : source;
        string normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(localPath, baseDirectory));
        if (isWindows)
        {
            normalizedPath = normalizedPath.ToUpperInvariant();
        }

        return $"path:{normalizedPath}";
    }

    /// <summary>
    /// 入力 file に対応する SDK runfile assets file を探します。
    /// </summary>
    internal static string? FindAssetsFile(string entryPath, string runFileRoot)
    {
        string artifactsDirectory = GetSdkArtifactsDirectory(entryPath, runFileRoot);
        string assetsPath = Path.GetFullPath(Path.Combine(artifactsDirectory, "obj", "project.assets.json"));
        if (!File.Exists(assetsPath))
        {
            return null;
        }

        string expectedProjectPath = Path.GetFullPath(entryPath) + ".csproj";
        StringComparison pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(assetsPath));
            string projectPath = document.RootElement.GetProperty("project").GetProperty("restore").GetProperty("projectPath").GetString() ?? "";
            if (string.Equals(Path.GetFullPath(projectPath), expectedProjectPath, pathComparison))
            {
                return assetsPath;
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
        }

        return null;
    }

    /// <summary>
    /// SDK runfile のデータ root を取得します。
    /// </summary>
    internal static string GetSdkRunFileRoot(bool isWindows, string tempPath, string localApplicationDataPath)
    {
        string root = isWindows ? tempPath : localApplicationDataPath;
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new InvalidOperationException("The platform did not provide an SDK file-based artifact root.");
        }

        return Path.GetFullPath(Path.Combine(root, "dotnet", "runfile"));
    }

    /// <summary>
    /// Current process platform に対応する SDK runfile root を取得します。
    /// </summary>
    private static string GetCurrentSdkRunFileRoot() => GetSdkRunFileRoot(
        OperatingSystem.IsWindows(),
        Path.GetTempPath(),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>
    /// SDK と同じ path casing normalization を適用した runfile artifact directory を返します。
    /// </summary>
    internal static string GetSdkArtifactsDirectory(string entryPath, string? runFileRoot = null)
    {
        string fullEntryPath = Path.GetFullPath(entryPath);
        string fileName = Path.GetFileNameWithoutExtension(fullEntryPath);
        string normalizedPath = fullEntryPath.ToUpperInvariant();
        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
        string hash = Convert.ToHexString(hashBytes).ToLowerInvariant();
        return Path.Combine(runFileRoot ?? GetCurrentSdkRunFileRoot(), $"{fileName}-{hash}");
    }

    /// <summary>
    /// file-based SDK output root 内の workflow assembly path を返します。
    /// </summary>
    internal static string GetSdkOutputAssemblyPath(string entryPath, string runFileRoot)
    {
        string artifactsDirectory = GetSdkArtifactsDirectory(entryPath, runFileRoot);
        return Path.Combine(
            artifactsDirectory,
            "bin",
            "debug",
            Path.GetFileNameWithoutExtension(entryPath) + ".dll");
    }

    /// <summary>
    /// 入力パスに対応する SDK 出力 lock を取得します。
    /// </summary>
    private static FileStream AcquireFileBasedOutputLock(
        string entryPath,
        string runFileRoot,
        CancellationToken cancellationToken,
        Action<string>? outputLockContentionObserver)
    {
        string artifactsDirectory = GetSdkArtifactsDirectory(entryPath, runFileRoot);
        string lockPath = GetFileBasedOutputLockPath(runFileRoot, artifactsDirectory, OperatingSystem.IsWindows());
        string lockRoot = Path.GetDirectoryName(lockPath)!;
        Directory.CreateDirectory(lockRoot);
        DateTime deadline = DateTime.UtcNow.AddMinutes(2);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                outputLockContentionObserver?.Invoke(lockPath);
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>
    /// SDK artifact directory と同じ platform path identity に対応する排他 lock path を返します。
    /// </summary>
    internal static string GetFileBasedOutputLockPath(string runFileRoot, string artifactsDirectory, bool isWindows)
    {
        string lockKey = isWindows ? artifactsDirectory.ToUpperInvariant() : artifactsDirectory;
        string lockName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lockKey))).ToLowerInvariant() + ".lock";
        return Path.Combine(runFileRoot, ".devo6-locks", lockName);
    }

    /// <summary>
    /// ファイル内容の SHA-256 hash を計算します。
    /// </summary>
    private static string ComputeFileHash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// SDK 選択、NuGet 設定、固定 lock と継承される MSBuild 設定の内容を記録します。
    /// </summary>
    private static Dictionary<string, string?> CaptureSdkSettings(string entryPath, string lockPath)
    {
        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<string> paths = new(pathComparer) { Path.GetFullPath(lockPath) };
        string[] inheritedFileNames =
        [
            "global.json", "NuGet.Config", "nuget.config", "Directory.Build.rsp", "MSBuild.rsp",
            "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
        ];
        for (DirectoryInfo? directory = new(Path.GetDirectoryName(Path.GetFullPath(entryPath))!);
             directory is not null;
             directory = directory.Parent)
        {
            foreach (string fileName in inheritedFileNames)
            {
                paths.Add(Path.Combine(directory.FullName, fileName));
            }
        }

        ISettings settings = NuGet.Configuration.Settings.LoadDefaultSettings(Path.GetDirectoryName(Path.GetFullPath(entryPath))!);
        foreach (string path in settings.GetConfigFilePaths())
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                paths.Add(Path.GetFullPath(path));
            }
        }

        return paths.ToDictionary(
            path => path,
            path => pathComparer.Equals(path, lockPath)
                ? ReadOptionalLockFingerprint(path)
                : File.Exists(path) ? ComputeFileHash(path) : null,
            pathComparer);
    }

    /// <summary>未配置のロックだけを許容し、配置済みのロックは内容を照合します。</summary>
    private static string? ReadOptionalLockFingerprint(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (FileNotFoundException) when (new FileInfo(path).LinkTarget is null)
        {
            return null;
        }

        if ((attributes & FileAttributes.Directory) != 0 || !File.Exists(path))
        {
            throw new IOException($"NuGet lock path is not a readable file: {path}");
        }

        return ComputeFileHash(path);
    }

    /// <summary>
    /// 初回前提検査時と SDK 各工程後の設定・lock 内容が一致するか確認します。
    /// </summary>
    private static bool SdkSettingsMatch(
        IReadOnlyDictionary<string, string?> expected,
        string entryPath,
        string lockPath,
        out string error)
    {
        try
        {
            Dictionary<string, string?> current = CaptureSdkSettings(entryPath, lockPath);
            if (expected.Count == current.Count
                && expected.All(pair => current.TryGetValue(pair.Key, out string? hash)
                    && string.Equals(pair.Value, hash, StringComparison.Ordinal)))
            {
                error = "";
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            error = $"The SDK and NuGet configuration could not be re-read: {exception.Message}";
            return false;
        }

        error = "SDK selection, NuGet configuration, or fixed package inputs changed during the SDK request.";
        return false;
    }

    /// <summary>
    /// NuGet package version が固定形式か判定します。
    /// </summary>
    private static bool IsExactPackageVersion(string? version)
    {
        return !string.IsNullOrWhiteSpace(version)
            && Regex.IsMatch(version, @"^\d+(?:\.\d+){2,3}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// ファイルが指定ディレクトリ内にあるか判定します。
    /// </summary>
    private static bool IsInsideDirectory(string path, string directory)
    {
        string normalizedPath = Path.GetFullPath(path);
        string normalizedRoot = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(normalizedRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>
    /// SDK process の標準エラーと標準出力を整形します。
    /// </summary>
    private static string FormatProcessFailure(FileBasedSdkProcessResult result)
    {
        return string.Join(Environment.NewLine, new[] { result.StandardError.Trim(), result.StandardOutput.Trim() }.Where(value => value.Length > 0));
    }

    private sealed class FileBasedNuGetLock
    {
        /// <summary>
        /// 要求された lock format version を取得します。
        /// </summary>
        public int Version { get; set; }
        /// <summary>
        /// lock が対象とする target framework を取得します。
        /// </summary>
        public string TargetFramework { get; set; } = "";
        /// <summary>
        /// lock が対象とする runtime identifier を取得します。
        /// </summary>
        public string? RuntimeIdentifier { get; set; }
        /// <summary>
        /// lock で package source verification を有効にするか取得します。
        /// </summary>
        public bool VerifyPackageSources { get; set; }
        /// <summary>
        /// lock に記録された package source を取得します。
        /// </summary>
        public List<string> PackageSources { get; set; } = [];
        /// <summary>
        /// 入力から直接指定された package references を取得します。
        /// </summary>
        public List<FileBasedLockedPackage> DirectReferences { get; set; } = [];
        /// <summary>
        /// lock に記録された解決済み依存を取得します。
        /// </summary>
        public List<FileBasedLockedPackage> ResolvedDependencies { get; set; } = [];
    }

    private sealed class FileBasedLockedPackage
    {
        /// <summary>
        /// lock 内の NuGet package identifier を取得します。
        /// </summary>
        public string PackageId { get; set; } = "";
        /// <summary>
        /// 要求された lock format version を取得します。
        /// </summary>
        public string Version { get; set; } = "";
        [YamlDotNet.Serialization.YamlMember(Alias = "direct")]
        /// <summary>
        /// package が入力から直接参照されたか取得します。
        /// </summary>
        public bool Direct { get; set; }
    }
}

/// <summary>
/// file-based SDK が実行した restore / build の結果を表します。
/// </summary>
public sealed record FileBasedCsBuildResult(
    bool Succeeded,
    string ErrorCode,
    string ErrorMessage,
    string? AssemblyPath,
    string? AssetsPath,
    string? SdkVersion) : IDisposable
{
    private FileBasedSdkRunContext? ownedRunContext;

    /// <summary>
    /// 正常完了後に成果物を所有する一時 directory。失敗時は診断用 directory です。
    /// </summary>
    public string? TemporaryDirectory { get; private init; }

    /// <summary>
    /// SDK build の成功結果を作成します。
    /// </summary>
    internal static FileBasedCsBuildResult Success(
        string assemblyPath,
        string assetsPath,
        string sdkVersion,
        FileBasedSdkRunContext runContext) =>
        new(true, "", "", assemblyPath, assetsPath, sdkVersion)
        {
            TemporaryDirectory = runContext.SessionDirectory,
            ownedRunContext = runContext,
        };

    /// <summary>
    /// workflow 検証または実行の失敗結果を作成します。
    /// </summary>
    internal static FileBasedCsBuildResult Failure(string code, string message, string? diagnosticDirectory = null) =>
        new(false, code, message, null, null, null)
        {
            TemporaryDirectory = diagnosticDirectory,
        };

    /// <summary>
    /// 成功した Build の利用後に、この要求が所有する一時資材を回収します。
    /// 失敗・取消の診断領域は保持します。
    /// </summary>
    public void Dispose()
    {
        if (Succeeded)
        {
            ownedRunContext?.CleanupAfterSuccessfulUse();
        }
    }
}

internal interface IFileBasedSdkRunner
{
    /// <summary>
    /// SDK の file-based restore または build process を実行します。
    /// </summary>
    /// <param name="arguments">SDK process に渡す引数。</param>
    /// <param name="workingDirectory">SDK process の作業ディレクトリ。</param>
    /// <param name="cancellationToken">SDK process の終了を要求する token。</param>
    /// <param name="runContext">要求ごとに分離した SDK 出力・cache context。</param>
    /// <returns>SDK process の終了コードと出力。</returns>
    FileBasedSdkProcessResult Run(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken,
        FileBasedSdkRunContext? runContext = null);
}

/// <summary>
/// 一回の SDK 要求専用の出力先とキャッシュ先を保持します。
/// </summary>
/// <param name="SessionDirectory">この要求だけが所有する一時 directory。</param>
/// <param name="SessionParentDirectory">要求専用 directory を作成した root。</param>
/// <param name="RunFileRoot">SDK の file-based assets と成果物を保存する root。</param>
/// <param name="DataDirectory">要求専用の platform data home。</param>
/// <param name="RuntimeDirectory">要求専用の runtime scratch directory。</param>
/// <param name="TemporaryDirectory">要求専用の temporary directory。</param>
/// <param name="NuGetPackagesDirectory">要求専用の NuGet package cache。</param>
/// <param name="NuGetHttpCacheDirectory">要求専用の NuGet HTTP cache。</param>
internal sealed record FileBasedSdkRunContext(
    string SessionDirectory,
    string SessionParentDirectory,
    string RunFileRoot,
    string DataDirectory,
    string RuntimeDirectory,
    string TemporaryDirectory,
    string NuGetPackagesDirectory,
    string NuGetHttpCacheDirectory)
{
    private int cleanupStarted;

    /// <summary>
    /// SDK runfile、NuGet cache、temporary data が要求間で共有されない path を作成します。
    /// </summary>
    /// <param name="baseRunFileRoot">隔離 directory を置く application-owned root。</param>
    /// <returns>今回だけ使用する SDK process context。</returns>
    internal static FileBasedSdkRunContext Create(string baseRunFileRoot)
    {
        string sessionDirectory = Path.Combine(Path.GetFullPath(baseRunFileRoot), $"devo6-sdk-{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(sessionDirectory);
        }
        else
        {
            Directory.CreateDirectory(
                sessionDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string dataDirectory = Path.Combine(sessionDirectory, "data");
        string runtimeDirectory = Path.Combine(sessionDirectory, "runtime");
        string temporaryDirectory = Path.Combine(sessionDirectory, "temp");
        string nugetDirectory = Path.Combine(sessionDirectory, "nuget");
        string nugetPackagesDirectory = Path.Combine(nugetDirectory, "packages");
        string nugetHttpCacheDirectory = Path.Combine(nugetDirectory, "http-cache");
        string runFileRoot = OperatingSystem.IsWindows()
            ? Path.Combine(temporaryDirectory, "dotnet", "runfile")
            : Path.Combine(dataDirectory, "dotnet", "runfile");

        foreach (string directory in new[]
        {
            dataDirectory,
            runtimeDirectory,
            temporaryDirectory,
            nugetPackagesDirectory,
            nugetHttpCacheDirectory,
        })
        {
            Directory.CreateDirectory(directory);
        }

        return new FileBasedSdkRunContext(
            sessionDirectory,
            Path.GetFullPath(baseRunFileRoot),
            runFileRoot,
            dataDirectory,
            runtimeDirectory,
            temporaryDirectory,
            nugetPackagesDirectory,
            nugetHttpCacheDirectory);
    }

    /// <summary>
    /// 要求専用 directory だけを、正常な成果物利用完了後に削除します。
    /// </summary>
    internal void CleanupAfterSuccessfulUse()
    {
        if (Interlocked.Exchange(ref cleanupStarted, 1) != 0)
        {
            return;
        }

        string fullSessionDirectory = Path.GetFullPath(SessionDirectory);
        string fullParentDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(SessionParentDirectory));
        string sessionName = Path.GetFileName(fullSessionDirectory);
        if (!string.Equals(Path.GetDirectoryName(fullSessionDirectory), fullParentDirectory, PathComparison)
            || !sessionName.StartsWith("devo6-sdk-", StringComparison.Ordinal)
            || !Guid.TryParseExact(sessionName["devo6-sdk-".Length..], "N", out _)
            || !Directory.Exists(fullSessionDirectory))
        {
            return;
        }

        try
        {
            FileAttributes attributes = File.GetAttributes(fullSessionDirectory);
            if ((attributes & FileAttributes.ReparsePoint) == 0)
            {
                Directory.Delete(fullSessionDirectory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Preserve a session that could not be safely removed for later diagnostics.
        }
    }

    /// <summary>
    /// 現在の OS で path を比較する際の大文字小文字の規則を返します。
    /// </summary>
    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>
    /// SDK 子 process に要求専用のデータ領域を適用します。
    /// </summary>
    /// <param name="environment">起動する process の環境変数。</param>
    internal void ApplyTo(IDictionary<string, string?> environment)
    {
        environment["NUGET_PACKAGES"] = NuGetPackagesDirectory;
        environment["NUGET_HTTP_CACHE_PATH"] = NuGetHttpCacheDirectory;
        if (OperatingSystem.IsWindows())
        {
            environment["TEMP"] = TemporaryDirectory;
            environment["TMP"] = TemporaryDirectory;
        }
        else
        {
            environment["XDG_DATA_HOME"] = DataDirectory;
            environment["XDG_RUNTIME_DIR"] = RuntimeDirectory;
            environment["TMPDIR"] = TemporaryDirectory;
        }
    }
}

/// <summary>
/// SDK process の実行結果を保持します。
/// </summary>
internal sealed record FileBasedSdkProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>
    /// SDK process が成功したか取得します。
    /// </summary>
    internal bool Succeeded => ExitCode == 0;
}

internal sealed class DotnetFileBasedSdkRunner : IFileBasedSdkRunner
{
    private readonly string? executablePath;

    /// <summary>
    /// SDK process host を指定して runner を作成します。
    /// </summary>
    internal DotnetFileBasedSdkRunner(string? executablePath = null)
    {
        this.executablePath = executablePath;
    }

    /// <summary>
    /// SDK の file-based restore または build process を実行します。
    /// </summary>
    /// <param name="arguments">SDK process に渡す引数。</param>
    /// <param name="workingDirectory">SDK process の作業ディレクトリ。</param>
    /// <param name="cancellationToken">SDK process の終了を要求する token。</param>
    /// <param name="runContext">要求ごとに分離した SDK 出力・cache context。</param>
    /// <returns>SDK process の終了コードと標準出力・標準エラー。</returns>
    public FileBasedSdkProcessResult Run(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        CancellationToken cancellationToken,
        FileBasedSdkRunContext? runContext = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath ?? Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        runContext?.ApplyTo(startInfo.Environment);
        if (arguments.Count == 1 && arguments[0] == "--info")
        {
            startInfo.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        }
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start dotnet SDK process.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        try
        {
            process.WaitForExitAsync(cancellationToken).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Exception? killFailure = null;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
            }
            catch (Exception exception)
            {
                killFailure = exception;
            }

            // Keep the caller's output lock until the SDK process and inherited output pipes have closed.
            process.WaitForExitAsync().GetAwaiter().GetResult();
            Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
            if (killFailure is not null)
            {
                throw new InvalidOperationException("The cancelled SDK process tree could not be stopped safely.", killFailure);
            }

            throw;
        }

        Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();
        return new FileBasedSdkProcessResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }
}
#endif
