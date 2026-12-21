using System.Security.AccessControl;
using System.Security.Principal;
using Devo6.WorkFlow.Abstractions;
using Devo6.WorkFlow.Cli;
using Devo6.WorkFlow.Engine;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Devo6.WorkFlow.Tests;

/// <summary>
/// Engine と CLI logger provider の実行階層ログを検証します。
/// </summary>
public sealed class EngineLoggingHierarchyTests
{
    /// <summary>
    /// workflow の Engine ログと Step 本体ログに Entry、Step、試行番号が表示されることを検証します。
    /// </summary>
    [Fact(DisplayName = "workflow の Engine と Step ログに実行中 Step 名と試行番号が表示される")]
    public void WorkflowLogsIncludeEntryStepAndAttempt()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string content;
            {
                var loggingOptions = new EngineLoggingOptions
                {
                    ConsoleEnabled = false,
                    FileEnabled = true,
                    FileDirectory = directory,
                    FileNameFormat = "{RootStepName}.log",
                    FileFormat = EngineLoggingFormat.Text,
                };
                using var loggerFactory = new EngineLoggerFactory(loggingOptions, null);
                CompositeStep<string> workflow = CompositeStep
                    .Define("Main")
                    .Run<LoggingStep, string>()
                        .StoreAs();

                WorkflowResult result = workflow.ExecuteWorkflow(new WorkflowExecutionOptions(loggerFactory));

                Assert.True(result.Succeeded);
            }

            content = File.ReadAllText(Path.Combine(directory, "Main.log"));
            Assert.Contains(
                "Devo6.WorkFlow.Engine [Main > LoggingStep] [attempt=1] Step started for attempt 1",
                content,
                StringComparison.Ordinal);
            Assert.Contains(
                "Devo6.WorkFlow.Step [Main > LoggingStep] [attempt=1] step-body",
                content,
                StringComparison.Ordinal);
            Assert.Contains(
                "Devo6.WorkFlow.Engine [Main > LoggingStep] [attempt=1] Step succeeded on attempt 1",
                content,
                StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// 選択された If branch の子 Step が親制御 Step を含む実行 path を持つことを検証します。
    /// </summary>
    [Fact(DisplayName = "If branch のログは親制御 Step と選択された子 Step の階層を表示する")]
    public void IfBranchLogsIncludeControlAndSelectedStep()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string content;
            {
                var loggingOptions = new EngineLoggingOptions
                {
                    ConsoleEnabled = false,
                    FileEnabled = true,
                    FileDirectory = directory,
                    FileNameFormat = "workflow.log",
                    FileFormat = EngineLoggingFormat.Text,
                };
                using var loggerFactory = new EngineLoggerFactory(loggingOptions, null);
                CompositeStep<string> workflow = CompositeStep
                    .Define("Main")
                    .Run("Seed", _ => "seed")
                    .If(
                        "Choice",
                        _ => true,
                        thenFlow => thenFlow.Run("ThenStep", current => current),
                        elseFlow => elseFlow.Run("ElseStep", current => current));

                WorkflowResult result = workflow.ExecuteWorkflow(new WorkflowExecutionOptions(loggerFactory));

                Assert.True(result.Succeeded);
            }

            content = File.ReadAllText(Path.Combine(directory, "workflow.log"));
            Assert.Contains("[Main > Choice > then > ThenStep] [attempt=1]", content, StringComparison.Ordinal);
            Assert.DoesNotContain("ElseStep", content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// retry の各試行に同じ Step 名と対応する試行番号が表示されることを検証します。
    /// </summary>
    [Fact(DisplayName = "retry ログは実行中 Step 名と各試行番号を表示する")]
    public void RetryLogsIncludeAttemptForCurrentStep()
    {
        string directory = CreateTemporaryDirectory();
        RetryLoggingStep.Reset();
        try
        {
            string content;
            {
                var loggingOptions = new EngineLoggingOptions
                {
                    ConsoleEnabled = false,
                    FileEnabled = true,
                    FileDirectory = directory,
                    FileNameFormat = "workflow.log",
                    FileFormat = EngineLoggingFormat.Text,
                };
                using var loggerFactory = new EngineLoggerFactory(loggingOptions, null);
                CompositeStep<string> workflow = CompositeStep
                    .Define("Main")
                    .Run<RetryLoggingStep, string>()
                        .StoreAs();
                var executionOptions = new WorkflowExecutionOptions(loggerFactory)
                {
                    Retry = new RetryOptions
                    {
                        MaxAttempts = 2,
                    },
                };

                WorkflowResult result = workflow.ExecuteWorkflow(executionOptions);

                Assert.True(result.Succeeded);
            }

            content = File.ReadAllText(Path.Combine(directory, "workflow.log"));
            Assert.Contains(
                "[Main > RetryLoggingStep] [attempt=1] Step attempt 1 failed",
                content,
                StringComparison.Ordinal);
            Assert.Contains(
                "[Main > RetryLoggingStep] [attempt=2] Step started for attempt 2",
                content,
                StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// JSON ログが実行 path を配列として保持し、scope 破棄後に子情報を漏らさないことを検証します。
    /// </summary>
    [Fact(DisplayName = "JSON ログは構造化実行 path を保持し scope 破棄後に子情報を漏らさない")]
    public void JsonLogsContainStructuredPathWithoutScopeLeak()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string[] lines;
            {
                var loggingOptions = new EngineLoggingOptions
                {
                    ConsoleEnabled = false,
                    FileEnabled = true,
                    FileDirectory = directory,
                    FileNameFormat = "scope.jsonl",
                    FileFormat = EngineLoggingFormat.Json,
                };
                using var provider = new EngineLoggingProvider(
                    loggingOptions,
                    null,
                    () => new DateTimeOffset(2026, 7, 18, 12, 0, 0, TimeSpan.Zero));
                ILogger logger = provider.CreateLogger("Test.Category");

                using (logger.BeginScope(new Dictionary<string, object?>
                {
                    ["EntryName"] = "Main",
                }))
                {
                    using (logger.BeginScope(new Dictionary<string, object?>
                    {
                        ["StepName"] = "Choice",
                        ["Attempt"] = 1,
                    }))
                    using (logger.BeginScope(new Dictionary<string, object?>
                    {
                        ["BranchName"] = "then",
                    }))
                    using (logger.BeginScope(new Dictionary<string, object?>
                    {
                        ["StepName"] = "ThenStep",
                        ["Attempt"] = 2,
                    }))
                    {
                        logger.LogInformation("branch-body");
                    }

                    logger.LogInformation("entry-body");
                }

            }

            lines = File.ReadAllLines(Path.Combine(directory, "scope.jsonl"));
            Assert.Equal(3, lines.Length);
            using JsonDocument headerDocument = JsonDocument.Parse(lines[0]);
            Assert.Equal(lines.Length - 1, headerDocument.RootElement.GetProperty("BodyLineCount").GetInt64());

            using JsonDocument branchDocument = JsonDocument.Parse(lines[1]);
            JsonElement branchRoot = branchDocument.RootElement;
            Assert.Equal("Main", branchRoot.GetProperty("EntryName").GetString());
            Assert.Equal("ThenStep", branchRoot.GetProperty("StepName").GetString());
            Assert.Equal("then", branchRoot.GetProperty("BranchName").GetString());
            Assert.Equal(2, branchRoot.GetProperty("Attempt").GetInt32());
            Assert.Equal(
                new[] { "Main", "Choice", "then", "ThenStep" },
                branchRoot.GetProperty("ExecutionPath").EnumerateArray().Select(element => element.GetString()!).ToArray());

            using JsonDocument entryDocument = JsonDocument.Parse(lines[2]);
            JsonElement entryRoot = entryDocument.RootElement;
            Assert.Equal("Main", entryRoot.GetProperty("EntryName").GetString());
            Assert.Equal(JsonValueKind.Null, entryRoot.GetProperty("StepName").ValueKind);
            Assert.Equal(JsonValueKind.Null, entryRoot.GetProperty("BranchName").ValueKind);
            Assert.Equal(JsonValueKind.Null, entryRoot.GetProperty("Attempt").ValueKind);
            Assert.Equal(
                new[] { "Main" },
                entryRoot.GetProperty("ExecutionPath").EnumerateArray().Select(element => element.GetString()!).ToArray());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>保存ログの先頭行を除く実際の本文行数が、追記後にも一致することを確認します。</summary>
    /// <param name="json">JSON形式で検証する場合は true。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedLogHeaderTracksPhysicalLinesAcrossAppends(bool json)
    {
        string directory = CreateTemporaryDirectory();
        string path = Path.Combine(directory, "lines.log");
        var options = new EngineLoggingOptions
        {
            ConsoleEnabled = false,
            FileEnabled = true,
            FileDirectory = directory,
            FileNameFormat = "lines.log",
            FileFormat = json ? EngineLoggingFormat.Json : EngineLoggingFormat.Text,
        };

        try
        {
            File.WriteAllText(path, json ? "{\"Message\":\"old\"}" : "old", new System.Text.UTF8Encoding(true));
            const UnixFileMode restricted = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            string? originalDacl = null;
            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                var info = new FileInfo(path);
                var acl = new FileSecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
                // This extra ACE distinguishes the old log from the owner-only staging file.
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    FileSystemRights.Read, AccessControlType.Allow));
                info.SetAccessControl(acl);
                originalDacl = info.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            }
            else
            {
                File.SetUnixFileMode(path, restricted);
            }

            using (var provider = new EngineLoggingProvider(options, null))
            {
                provider.CreateLogger("test").LogError(new InvalidOperationException("cause"), "first\r\nsecond");
                using var live = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                Assert.Contains("null", live.ReadLine()!);
            }

            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(originalDacl, new FileInfo(path).GetAccessControl(AccessControlSections.Access)
                    .GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            }
            else
            {
                Assert.Equal(restricted, File.GetUnixFileMode(path));
            }

            string[] first = File.ReadAllLines(path);
            Assert.Equal(json ? 3 : 5, first.Length);
            Assert.Equal(json ? "{\"Message\":\"old\"}" : "old", first[1]);
            using (var provider = new EngineLoggingProvider(options, null))
            {
                Parallel.For(0, 10, i => provider.CreateLogger("test").LogInformation("entry {Index}", i));
            }

            string[] all = File.ReadAllLines(path);
            long declared = json
                ? JsonDocument.Parse(all[0]).RootElement.GetProperty("BodyLineCount").GetInt64()
                : long.Parse(all[0].Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(all.Length - 1, declared);
            Assert.Equal(first.Skip(1), all.Skip(1).Take(first.Length - 1));
            Assert.Equal(first.Length + 10, all.Length);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// 検査ごとに独立した一時ディレクトリを作成します。
    /// </summary>
    /// <returns>作成した一時ディレクトリの絶対 path。</returns>
    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "devo6-logging-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    /// Step 本体ログを出力する検査用 Step です。
    /// </summary>
    private sealed class LoggingStep : IStep<string>
    {
        /// <summary>
        /// Step 本体ログを出力して固定値を返します。
        /// </summary>
        /// <param name="input">logger を含む Step 入力。</param>
        /// <returns>固定文字列。</returns>
        public string Execute(StepInput input)
        {
            input.Context.Logger.LogInformation("step-body");
            return "ok";
        }
    }

    /// <summary>
    /// 最初の試行だけ失敗する検査用 Step です。
    /// </summary>
    private sealed class RetryLoggingStep : IStep<string>
    {
        private static int attempts;

        /// <summary>
        /// 試行回数を初期化します。
        /// </summary>
        public static void Reset()
        {
            Interlocked.Exchange(ref attempts, 0);
        }

        /// <summary>
        /// 最初の試行だけ例外を送出し、2 回目は固定値を返します。
        /// </summary>
        /// <param name="input">未使用の Step 入力。</param>
        /// <returns>成功時の固定文字列。</returns>
        public string Execute(StepInput input)
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                throw new InvalidOperationException("retry once");
            }

            return "ok";
        }
    }
}
