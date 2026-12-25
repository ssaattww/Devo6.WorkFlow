# `Devo6.WorkFlow`

[![検査](https://github.com/ssaattww/Devo6.WorkFlow/actions/workflows/pr-xunit-tests.yml/badge.svg)](https://github.com/ssaattww/Devo6.WorkFlow/actions/workflows/pr-xunit-tests.yml)
[![公開](https://github.com/ssaattww/Devo6.WorkFlow/actions/workflows/publish-nuget.yml/badge.svg)](https://github.com/ssaattww/Devo6.WorkFlow/actions/workflows/publish-nuget.yml)

**CLI ツール用パッケージ**
[![NuGet 版](https://img.shields.io/nuget/v/Devo6.WorkFlow.Cli)](https://www.nuget.org/packages/Devo6.WorkFlow.Cli/)
[![NuGet 導入数](https://img.shields.io/nuget/dt/Devo6.WorkFlow.Cli)](https://www.nuget.org/packages/Devo6.WorkFlow.Cli/)

**参照用パッケージ**
[![NuGet 版](https://img.shields.io/nuget/v/Devo6.WorkFlow.Engine)](https://www.nuget.org/packages/Devo6.WorkFlow.Engine/)
[![NuGet 導入数](https://img.shields.io/nuget/dt/Devo6.WorkFlow.Engine)](https://www.nuget.org/packages/Devo6.WorkFlow.Engine/)

---

`Devo6.WorkFlow` は、C# でワークフローを定義して実行するエンジンです。.NET 10 では、ファイルベースの `.cs` に Step と実行入口を定義します。実行時の設定は YAML で渡します。

Step は `IStep<TOut>` または `IAsyncStep<TOut>` を実装します。Step 間の値は `Produce` や `StoreAs` で明示的に渡し、Step は必要な値を `StepInput` から取得します。Step の設定は、対象 Step の実行直前に `StepContext` に登録されます。

- **.NET 10 で始める**：[C# ファイルだけで実行する](#net-10-でファイルベースのフローを実行する)／[YAML を使って親フローと子フローを実行する](#net-10-で-yaml-設定を読むファイルベースのフローを実行する)
- **既存の `.csx` を使う**：[複数フォルダのサンプル](samples/multi-folder-composite/README.md)
- **実行条件を確認する**：[制約](#制約)

## 必要な環境

公開版の CLI で `.csx` を使う場合は .NET SDK 8 以降を用意します。リポジトリからパッケージを作成する場合は .NET 10 SDK を使います。ファイルベースの `.cs` の条件は[ファイルベースの制約](#ファイルベースの制約)を参照してください。

NuGet を利用する場合は、パッケージ参照元に接続できる環境を用意します。

## 導入

リポジトリからパッケージを作る場合は、CLI ツールと参照用パッケージをそれぞれ作成します。

```bash
dotnet pack src/Devo6.WorkFlow.Cli/Devo6.WorkFlow.Cli.csproj -c Release -o ./artifacts/packages
dotnet pack src/Devo6.WorkFlow.Engine/Devo6.WorkFlow.Engine.csproj -c Release -o ./artifacts/packages
```

CLI ツールを別の端末で使う場合は、配置先ディレクトリをパッケージ参照元として指定します。

```bash
dotnet tool install --global Devo6.WorkFlow.Cli --add-source ./artifacts/packages
```

導入後は `engine` コマンドを使います。実行方法は[.NET 10 のサンプル](#net-10-で-yaml-設定を読むファイルベースのフローを実行する)を参照してください。

更新する場合は同じパッケージ参照元を指定します。

```bash
dotnet tool update --global Devo6.WorkFlow.Cli --add-source ./artifacts/packages
```

公開 API を利用するプロジェクトでは、参照用パッケージを追加します。このパッケージには Engine と `Abstractions` が含まれます。

```bash
dotnet add package Devo6.WorkFlow.Engine --source ./artifacts/packages
```

NuGet.org の安定版は、次のコマンドで導入します。

```bash
dotnet tool install --global Devo6.WorkFlow.Cli
dotnet add package Devo6.WorkFlow.Engine
```

## .NET 10 でファイルベースのフローを実行する

最小構成は `flow.cs` 1ファイルです。CLI と同じ版を `#:package` で参照します。以下は本機能を含む版の例です。この版を導入します。CLI が導入済みなら同じ版に更新します。

```bash
dotnet tool install --global Devo6.WorkFlow.Cli --version 0.3.2-pre --framework net10.0
# 導入済みの場合
dotnet tool update --global Devo6.WorkFlow.Cli --version 0.3.2-pre --framework net10.0
```

```csharp
#:property OutputType=Library
#:property TargetFramework=net10.0
#:property PublishAot=false
#:package Devo6.WorkFlow.Engine@[0.3.2-pre]

using Devo6.WorkFlow.Engine;

[WorkflowEntry("Main")]
public sealed class MainWorkflow : IWorkflowEntryProvider
{
    public IWorkflowEntry Create() =>
        CompositeStep.Define("Main").Run<int>("Hello", _ =>
        {
            System.Console.WriteLine("Hello");
            return 0;
        });
}
```

```bash
engine validate flow.cs
engine run flow.cs
```

SDK と CLI を導入済みなら、通常起動にはロックファイル、`NuGet.Config`、`global.json`、YAML 設定の作成は不要です。NuGet は通常の参照元を使います。SDK の版や取得元を固定したい場合、必要に応じて設定を追加します。

## .NET 10 で YAML 設定を読むファイルベースのフローを実行する

[サンプル](samples/file-based-include/)では、親の [`flow.cs`](samples/file-based-include/flow.cs) が `#:include Greeting.cs` で[子フロー](samples/file-based-include/Greeting.cs)を読み込みます。親から子を呼ぶときも子だけを起動するときも、同じ [`appsettings.yaml`](samples/file-based-include/appsettings.yaml) を使います。

```yaml
Message: hello from YAML
```

[対象 SDK](#ファイルベースの制約) を用意し、リポジトリ直下から次を実行します。一時フォルダにコピーして、リポジトリのビルド設定と分けます。サンプルが参照する Engine と同じ版の CLI を導入します。

```bash
sample=$(mktemp -d)
cp -R samples/file-based-include/. "$sample/"
cd "$sample"
dotnet tool install Devo6.WorkFlow.Cli --version 0.3.2-pre --framework net10.0 --tool-path ./tool
```

**親から子を呼ぶ**

```bash
./tool/engine validate flow.cs --workflow-config appsettings.yaml
./tool/engine run flow.cs --workflow-config appsettings.yaml
```

子が `hello from YAML` を表示し、親が `Main received: hello from YAML` を表示します。

**子だけを呼ぶ**

```bash
./tool/engine validate Greeting.cs --entry Greeting --workflow-config appsettings.yaml
./tool/engine run Greeting.cs --entry Greeting --workflow-config appsettings.yaml
```

子の挨拶だけを表示します。子に固有の NuGet パッケージは、子自身に `#:package PackageId@[Version]` を記述します。親から呼ぶ場合も、子を単独で実行する場合も、子の指定が復元対象になります。親子で同一 ID を使う場合は同じ版を指定します。たとえば YAML の `Message` を `こんにちは` に書き換えると、どちらの起動方法でも子の挨拶が `こんにちは` に変わります。選んだ入口の `WithConfig<GreetingSettings>()` が設定の型を指定し、子は `input.Context.Get<GreetingSettings>().Message` を読みます。

## 既存の `.csx` の参考例

以下の `engine` コマンドは、[導入](#導入)の手順で CLI をグローバルに導入してから実行します。

### 複数フォルダに分ける

`samples/multi-folder-composite/main.csx` は、参照用 NuGet パッケージを `#r "nuget: Devo6.WorkFlow.Engine, 0.1.0"`、YAML 解析器を `#r "nuget: YamlDotNet, 16.3.0"` で参照し、別フォルダにある Step を `#load` します。内側 `CompositeStep` は YAML 前付け付き文書を読み込み、付加情報と本文の分離、本文整形、統計作成、保存内容作成を担当します。外側 `CompositeStep` は内側の結果を受け取り、保存 Step を呼びます。

```text
samples/multi-folder-composite/
  main.csx
  appsettings.yaml
  input/source.txt
  shared/contracts.csx
  steps/load/appsettings.yaml
  steps/load/load-text-step.csx
  steps/parse/appsettings.yaml
  steps/parse/parse-document-step.csx
  steps/normalize/appsettings.yaml
  steps/normalize/normalize-text-step.csx
  steps/analyze/appsettings.yaml
  steps/analyze/analyze-text-step.csx
  steps/report/appsettings.yaml
  steps/report/build-report-step.csx
  steps/save/appsettings.yaml
  steps/save/save-text-step.csx
  engine.yaml
  README.md
```

```bash
engine run samples/multi-folder-composite/main.csx --workflow-config appsettings.yaml --engine-config engine.yaml
```

入口ファイルは、次のように絶対パスでも指定できます。

```bash
ENTRY=$(pwd)/samples/multi-folder-composite/main.csx
engine run "$ENTRY" --workflow-config appsettings.yaml --engine-config engine.yaml
```

この例では、外側 `CompositeStep` が `Pipeline.*` と `Save` の境界 Config を読み込み、同じ `StepInput` と `StepContext` を使って内側 `CompositeStep` を実行します。各 `steps/*/appsettings.yaml` を Step 側の既定 Config として読み、最上位の `appsettings.yaml` は `Pipeline.Load.Path`、`Pipeline.Normalize.Uppercase`、`Pipeline.Report.*`、`Save.Path` を部分上書きします。CLI からは `--wset Pipeline.Normalize.Uppercase=false` や `--wset Pipeline.Report.Heading=...` のように上書きできます。

設定とログ出力は[複数フォルダのサンプル取説](samples/multi-folder-composite/README.md)を参照してください。標準出力には `Entry started`、`Loading source text from input/source.txt`、`Building report with heading Composite sample report`、`Saving report text to output/result.txt`、`Entry succeeded` などが出るため、処理の進捗表示として確認できます。`--wset` でワークフロー設定、`--eset` でエンジン設定を上書きできます。

この例は、通常の NuGet 設定で `Devo6.WorkFlow.Engine` 0.1.0 と `YamlDotNet` 16.3.0 を取得します。通常の依存関係の解決を示す例です。依存先を固定する方法は[NuGet の依存関係を固定する](#nuget-の依存関係を固定する)を参照してください。

### Step ごとに設定を割り当てる

`main.csx`:

```csharp
using Devo6.WorkFlow.Abstractions;
using Devo6.WorkFlow.Engine;
using System.Collections.Generic;
using System.IO;

public sealed class MainConfig
{
    public LoadStep.Config Load { get; set; } = new();

    public ConvertStep.Config Convert { get; set; } = new();

    public SaveStep.Config Save { get; set; } = new();
}

public sealed record LoadResult(string Text);

public sealed record ConvertInput(string Text);

public sealed record ConvertResult(string ConvertedText);

public sealed record SaveInput(string Content);

public sealed class LoadStep : IStep<LoadResult>
{
    public sealed class Config
    {
        public string Path { get; set; } = "";
    }

    public LoadResult Execute(StepInput input)
    {
        Config config = input.Context.Get<Config>();

        return new LoadResult(File.ReadAllText(config.Path));
    }
}

public sealed class ConvertStep : IStep<ConvertResult>
{
    public sealed class Config
    {
        public bool ToUpper { get; set; }

        /// <summary>
        /// 変換に付与するタグを取得または設定します。
        /// </summary>
        public List<string> Tags { get; set; } = new();

        /// <summary>
        /// 変換対象の一覧を取得または設定します。
        /// </summary>
        public List<Target> Targets { get; set; } = new();
    }

    /// <summary>
    /// 変換対象を表します。
    /// </summary>
    public sealed class Target
    {
        /// <summary>
        /// 対象名を取得または設定します。
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// 変換対象を有効にするかどうかを取得または設定します。
        /// </summary>
        public bool Enabled { get; set; }
    }

    public ConvertResult Execute(StepInput input)
    {
        Config config = input.Context.Get<Config>();
        ConvertInput convertInput = input.Get<ConvertInput>();
        string text = config.ToUpper
            ? convertInput.Text.ToUpperInvariant()
            : convertInput.Text;

        return new ConvertResult(text);
    }
}

public sealed class SaveStep : IStep<Unit>
{
    public sealed class Config
    {
        public string Path { get; set; } = "";
    }

    public Unit Execute(StepInput input)
    {
        Config config = input.Context.Get<Config>();
        SaveInput saveInput = input.Get<SaveInput>();
        File.WriteAllText(config.Path, saveInput.Content);

        return Unit.Value;
    }
}

var Main = CompositeStep.Define("Main")
    .Run<LoadStep, LoadResult>()
        .WithConfig<MainConfig>()
        .WithConfig<LoadStep.Config>("Load")
        .Produce<ConvertInput>(x => new ConvertInput(x.Text))
    .Run<ConvertStep, ConvertResult>()
        .WithConfig<ConvertStep.Config>("Convert")
        .Produce<SaveInput>(x => new SaveInput(x.ConvertedText))
    .Run<SaveStep, Unit>()
        .WithConfig<SaveStep.Config>("Save")
        .Discard();
```

`appsettings.yaml`:

```yaml
Load:
  Path: ./input.txt

Convert:
  ToUpper: true
  Tags: [default, document]
  Targets: [{Name: guide, Enabled: true}]

Save:
  Path: ./output.txt
```

`MainConfig` は CompositeStep 境界 Config 型です。`Load`、`Convert`、`Save` は境界 Config 型上のプロパティのパス です。`WithConfig<MainConfig>()` で境界 Config 型を宣言し、`WithConfig<LoadStep.Config>("Load")` のように Step ごとの Config 型と境界 Config 型上のプロパティのパス を対応させます。

実行時は、Step 側の既定 Config YAML、最上位の設定ファイルの該当区画、CLI `--workflow-set` または `--wset` の順に値を重ねてから `MainConfig` へ変換します。その後、対象 Step の実行直前に `MainConfig.Load` を `StepContext.Set<LoadStep.Config>()` へ登録します。`Convert` と `Save` も同じ規則です。

## 条件付き実行

`CompositeStep` では現在値を見て後続 Step を選べます。`RunIf` は条件が true の場合だけ値を返す Step を実行し、false の場合は現在値または指定した代替値を使います。`TapIf` は条件が true の場合だけ `Unit` Step を実行し、現在値は変えません。`If` は真側または偽側の分岐、`Switch` は選択値に一致する分岐または既定分岐を実行します。

```csharp
var Main = CompositeStep.Define("Main")
    .Run<LoadStep, Document>()
        .Produce<Document>(x => x)
    .RunIf<NormalizeStep>(x => x.NeedsNormalize)
    .TapIf<ValidateStep>(x => x.Category == "guide")
    .If(
        "DocumentLength",
        x => x.WordCount >= 10,
        thenFlow => thenFlow.Run("KeepDetailedDocument", x => x),
        elseFlow => elseFlow.Run("MarkShortDocument", x => x with { IsShort = true }))
    .Switch<DocumentKind, Document>(
        "DocumentKind",
        x => x.Kind,
        cases => cases
            .Case(DocumentKind.Guide, branch => branch.Run("UseGuideReport", x => x))
            .Case(DocumentKind.Reference, branch => branch.Run("UseReferenceReport", x => x))
            .Default(branch => branch.Run("UseDefaultReport", x => x)));
```

分岐の中でも `Run`、`RunIf`、`TapIf`、`If`、`Switch`、`Produce`、`StoreAs`、`Discard` を使えます。実行記録には、選んだ分岐で実行した Step が残ります。

## エンジン設定の初期生成

ログ出力などの既定値を変えたいときは、[.NET 10 のサンプル](#net-10-で-yaml-設定を読むファイルベースのフローを実行する)をコピーして CLI を導入したフォルダで、次を実行します。`init` は CLI に同梱された `config/engine.defaults.yaml` と同じ内容の `engine.yaml` を生成します。フローの実行は `run` が担当します。

```bash
./tool/engine init
# engine.yaml を編集してから、同じフォルダの親フローを実行
./tool/engine run ./flow.cs --workflow-config appsettings.yaml --engine-config ./engine.yaml
```

別の場所に生成するには `./tool/engine init --directory ./workflow` のように指定します。`--directory` は現在の作業フォルダを基準にします。生成先は、ハードリンクに対応した既存フォルダです。既存の `engine.yaml` は上書きしません。

生成した設定を使うには、実行時に `--engine-config` で指定します。省略すると CLI 同梱の既定設定を使います。

| `engine init` の終了コード | 意味 |
| --- | --- |
| 0 | 設定を生成しました。 |
| 1 | 同名のファイル、リンク、フォルダがあるか、読込み・書込みなどに失敗しました。 |
| 2 | 引数が不正です。 |

## 実行と検証

既定の Entry 名は `Main` です。親と子の実行・検証コマンドは[.NET 10 のサンプル](#net-10-で-yaml-設定を読むファイルベースのフローを実行する)を参照してください。

`run` は指定した Entry を読み込み、設定値の型変換・上書き・検証を行ってから Step を実行します。Config API を使う場合は Step の既定設定と `--workflow-config` で設定を用意します。必要な設定を揃えられない場合は、最初の Step より前に失敗します。

`validate` は実行前の確認に使います。設定ファイルについてはパスの存在を確認し、設定値の確認は `run` が行います。たとえば `.csx` では、入口ファイル、Entry、`#load`、参照、コンパイルも確認します。

`--workflow-config` と `--engine-config` の相対パスは、Entry のあるフォルダを基準にします。Entry を絶対パスで指定した場合も同様です。

Config の一部は `--workflow-set` または短縮名の `--wset` で上書きできます。以下は、[既存の `.csx` の参考例](#既存の-csx-の参考例)で複数の Step に設定を割り当てた場合の指定です。

```bash
engine run main.csx --workflow-config appsettings.yaml --workflow-set Convert.ToUpper=false
```

Step 登録単位 Config では、`--workflow-set` または `--wset` のキーは CompositeStep 境界 Config 型上のプロパティのパス です。`Convert.ToUpper=false` は `MainConfig.Convert.ToUpper` への上書きとして扱われます。

`ConvertStep.Config` の `Tags` と `Targets` は YAML のインライン配列でコレクション全体を置換できます。空白を含む断片やオブジェクト配列は、`Key=value` 全体を引用します。

PowerShell と Bash では同じ書式を使えます。

```text
engine run main.csx --workflow-config appsettings.yaml --workflow-set 'Convert.Tags=[release, urgent]'
engine run main.csx --workflow-config appsettings.yaml --wset 'Convert.Targets=[{Name: guide, Enabled: true}, {Name: api, Enabled: false}]'
engine run main.csx --workflow-config appsettings.yaml --wset 'Convert.Tags=[]'
```

既存の `.csx` で Entry を明示する場合も `--entry` を使います。

```bash
engine run main.csx --entry Build
engine validate main.csx --entry Deploy.Build
```

名前空間付き Entry は次のように定義します。

```csharp
var DeployBuild = CompositeStep.Define("Build", namespaceName: "Deploy")
    .Run<DeployBuildStep, Unit>();
```

この Entry は `--entry Deploy.Build` で指定します。短い `Build` が複数の名前空間にある場合は曖昧なので、完全修飾名を指定してください。

## 既存の `.csx` の `#load` と参照

ローカル `.csx` は `#load` で分割できます。

```csharp
#load "./steps/load-step.csx"
#load "./shared/common.csx"
```

ローカル `#load` の相対パスは、その行を書いた `.csx` のディレクトリを基準に指定します。読み込める場所は[`.csx` の読み込みの制約](#csx-の読み込みの制約)を参照してください。

入口の `.csx` とローカル `#load` は絶対パスでも指定できます。`EngineArguments.EntryPath` には解決済みの入口パスが入ります。

次は `#r` の書式例です。アセンブリ名とファイルは、ホストで明示的に許可した参照を指定します。NuGet パッケージには固定バージョンを指定します。

```csharp
#r "System.Text.Json"
#r "./lib/custom-helper.dll"
#r "nuget: CsvHelper, 33.0.1"
```

NuGet script パッケージは `dotnet-script` 互換の形式で読み込めます。

```csharp
#load "nuget: Simple.Targets.Csx, 6.0.0"
```

### NuGet の依存関係を固定する

参照元には通常の NuGet 設定を使います。直接参照するパッケージを限定する場合は `--allow-nuget PackageId,Version` を指定します。

既定ではロックファイルを用意せずに実行できます。ワークフローの入口と同じフォルダに `devo6.nuget.lock.yaml` を置くと、依存関係を照合します。NuGet 参照のあるフローでロックファイルを必須にするには `--locked` を指定します。ファイルベースでは親の `#:package` と include 先の `#:package` の和集合を直接参照として照合します。子を単独で起動するときはその子の参照を照合します。

ロックファイルには、直接参照、解決済み依存関係、`targetFramework`、実行時識別子、`Dotnet.Script.Core` の版を記録します。`verifyPackageSources: true` を指定すると、`packageSources` と実際の参照元を順序によらず照合します。

## 制約

### ファイルベースの制約

| 項目 | 条件 |
| --- | --- |
| SDK | このサンプルは .NET SDK 10.0.404 以降の 10.0.4xx が対象です。 |
| `#:include` のパス | 入口ファイルからの相対パスを `/` 区切りで指定します。空白、ワイルドカード、上位ディレクトリの指定は対象外です。 |
| 子ファイル | `#:include` は入口だけに記述します。子に記述する `#:property` は親と同じ内容に揃えます。子固有の `#:package` を指定できます。同一 ID は同じ固定版に揃えます。 |
| パッケージ | Engine の参照版は CLI と同じ固定版にします。ロックを使う場合は `verifyPackageSources: true` を指定し、入口と include 先の直接参照、推移依存、取得元を記録します。 |

### `.csx` の読み込みの制約

| 項目 | 条件 |
| --- | --- |
| ローカル `#load` | 相対パス・絶対パスともにワークフローのルート配下が対象です。循環読み込みは検証エラーです。 |
| アセンブリとファイル参照 | 明示的に許可した参照が対象です。 |

### 対応していない機能

- YAML ワークフロー定義
- Step 専用 Config 引数
- Step 型への Config 自動注入
- 任意の複数 `--workflow-config` 指定
- Config 型自動推論
- CLI の timeout オプション
- CLI の retry オプション
- Config による retry 指定

## ライセンス

このリポジトリは [MIT](LICENSE) ライセンスで公開します。

詳細な動作とエラー条件は[ワークフローエンジン仕様](doc/workflow_engine_spec.md)を参照してください。
