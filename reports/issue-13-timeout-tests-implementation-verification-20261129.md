# Issue #13 timeout 検査の実装・ローカル検証

## 対象と境界

- 対象: [Issue #13](https://github.com/ssaattww/Devo6.WorkFlow/issues/13) の Skip 中だった timeout 検査3件。
- 基点: `master` / `eea67fc4cc76e1fb68f1aa95c4fe2132b161b560`。作業開始時に clean を確認した。
- 実行環境: 指定 checkout `/workspace/scratch/6585c0993635/devo6-issue13-cloud.Q81MAm/Devo6.WorkFlow`。ローカル実行可能。
- 制約: 公開 API、timeout 値、CI、配布設定は変更しない。push、PR、CI 起動、merge は行わない。
- 設計影響: 実行時の公開契約や設定値を変えない内部テスト用時計注入であり、設計書変更は不要と判断した。

## 実装

- `WorkflowExecutionOptions` に非公開 `TimeProvider` を追加し、既定値を `TimeProvider.System` とした。option の内部コピーでも同じ時計を維持する。
- Step timeout の `CancellationTokenSource` を指定時計で作成するようにし、通常利用時は従来どおりシステム時計で動作する。
- `ManualTimeProvider` をテスト用に追加した。対象 Step の開始通知を受けてから仮想時計を進めるため、timeout 発火に実時間の sleep を使わない。
- 次の Skip を解除し、timeout エラーと後続 Step の未実行を確認する検査にした。
  - `RunIfAsync supports execution timeout` (`RunIfAsyncSupportsExecutionTimeout`)
  - `async lambda step receives cancellation token and returns timeout` (`LambdaStepAsyncReceivesCancellationTokenAndReturnsTimeout`)
  - `Selected branch steps keep timeout behavior` (`SelectedBranchStepsKeepTimeoutBehavior`)

## 検証

固定 SDK は .NET SDK `10.0.404`、ランタイムは `8.0.34` と `10.0.15`。実行には checkout 専用 SDK の絶対パスを使った。CI の workflow に合わせて restore 後、Release 構成で `net8.0`、`net10.0` を別々に全件実行した。MSBuild worker の named pipe が環境で拒否されるため、外側の test コマンドには `-m:1 -nodeReuse:false` を追加した。

| Target | Total | Passed | Failed | Skipped | Test duration | TRX |
| --- | ---: | ---: | ---: | ---: | --- | --- |
| `net8.0` | 356 | 356 | 0 | 0 | 1分4秒 | `TestResults/net8.0/net8.0.trx` |
| `net10.0` | 491 | 491 | 0 | 0 | 1分5秒 | `TestResults/net10.0/net10.0.trx` |

全件実行で見つかった T31 違反は追加した primary constructor と小さな通知 factory の XML コメント不足で、コメントを補って解消した。2件の package 検査はテスト内部から起動する子 `dotnet pack` が pipe 制限に当たった。`dotnet pack` 単独で同じ失敗を再現し、単一 node 指定では成功することを確認した。ローカル全件再実行中だけ `ProjectSkeletonTests.PackEnginePackage` の子プロセスへ同じ単一 node 引数を一時追加し、その検査を通した。テストヘルパーのこの一時変更は全件実行後に戻しており、最終差分に含まれない。従って package 検査も含め全件を実行したが、CI と同一環境の package 子プロセス条件だけはこのローカル制約に合わせている。

対象3件と既存 `STEP_CANCELED` 契約検査を合わせた選択セットは両 target で成功した。

| Target | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| `net8.0` | 7 | 0 | 0 |
| `net10.0` | 7 | 0 | 0 |

既定 `TimeProvider.System` を使用する `TimeoutCancellationContractTests` も両 target で実行し、各11件成功・失敗0・skip 0。

一時的な package テスト補助を取り除いた最終ソースでも、対象3件と `CSharpDeclarationsFollowT31CodingStandards` を各 target で再実行し、4/4成功・失敗0・skip 0を確認した。

実行コマンド（target は `net8.0` と `net10.0` に置換して各1回実行）:

```sh
dotnet test tests/Devo6.WorkFlow.Tests/Devo6.WorkFlow.Tests.csproj \
  --framework <net8.0|net10.0> \
  --filter "FullyQualifiedName~RunIfAsyncSupportsExecutionTimeout|FullyQualifiedName~LambdaStepAsyncReceivesCancellationTokenAndReturnsTimeout|FullyQualifiedName~SelectedBranchStepsKeepTimeoutBehavior|FullyQualifiedName~TapIfAsyncSupportsExternalCancellation|FullyQualifiedName~LambdaStepAsyncExternalCancellationReturnsStepCanceled|FullyQualifiedName~IfConditionCancellationExceptionUsesExternalTokenState" \
  --logger "console;verbosity=minimal" -m:1 -nodeReuse:false
```

変更した6つの C# ファイルに対して `dotnet format whitespace . --folder --verify-no-changes` を実行し、成功した。`git diff --check` と `npm run lint:md` も成功した。Node の lockfile 依存関係は `npm ci` で作業 checkout 内に復元し、固定 Skill のパスと作業専用 `TMPDIR` を指定した。CI と同じ solution mode の `dotnet format Devo6.WorkFlow.sln --verify-no-changes --no-restore` は Roslyn build host の named pipe 接続が `SocketException (13): Permission denied`、build host exit 137 で失敗した。folder mode の検証で変更対象 C# ファイルの whitespace は確認済みだが、solution 全体の formatter は未確認。PR を開けば CI workflow が通常環境で formatter と正規条件のテストを実行する。

最初の .NET 8 実行は並列 MSBuild worker 起動時の named pipe 制限で失敗した。単一 node に切り替えて再実行すると restore、build、テストが成功した。初回の実装検査では RunIf trace に seed の trace も含まれることが分かり、timeout trace の検索を狭めて修正後に再検証した。

## 変更ファイル

- `src/Devo6.WorkFlow.Engine/WorkflowExecutionOptions.cs`
- `src/Devo6.WorkFlow.Engine/CompositeStep.cs`
- `tests/Devo6.WorkFlow.Tests/ManualTimeProvider.cs`
- `tests/Devo6.WorkFlow.Tests/RunIfTapIfContractTests.cs`
- `tests/Devo6.WorkFlow.Tests/LambdaStepContractTests.cs`
- `tests/Devo6.WorkFlow.Tests/IfBranchContractTests.cs`
- `tasks-status.md`
- `phases-status.md`
- 本報告

## 状態

- 基点と公開時確認の `origin/master` は `eea67fc4cc76e1fb68f1aa95c4fe2132b161b560`。Issue 用の非 main ブランチで準備した。
- 両 target の solution 全件テストと対象検査が成功した。全体 formatter はローカル build-host 制限により未確認で、変更 C# ファイルの代替書式検査は成功した。
- 報告は実装とローカル検証の根拠を保持する。公開状態と最終 HEAD は公開担当が別途記録する。
- 通常レビュー、独立レビュー、Windows 実機、PR 上の自動 CI は未確認。merge、手動 CI、release は行わない。
