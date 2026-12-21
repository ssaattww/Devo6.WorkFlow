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

`Devo6.WorkFlow` は、C# でワークフローを定義して実行するエンジンです。従来の `.csx` に加え、.NET 10 のファイルベースの `.cs` でも Step と実行入口を定義できます。実行時の設定は YAML で渡します。

Step は `IStep<TOut>` または `IAsyncStep<TOut>` を実装します。Step 間の値は `Produce` や `StoreAs` で明示的に渡し、Step は必要な値を `StepInput` から取得します。Step の設定は、対象 Step の実行直前に `StepContext` に登録されます。

- **`.cs` で始める**：[親フローと子フローを実行する例](#ファイルベースのワークフローを複数ファイルに分ける)
- **公開版の CLI を試す**：[.NET 10 で公開版を試す](#net-10-で公開版を試す)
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

導入後は `engine` コマンドを使います。

```bash
engine run main.csx --workflow-config appsettings.yaml
engine validate main.csx --workflow-config appsettings.yaml
```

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

### .NET 10 で公開版を試す

.NET 10 SDK を使います。以下では NuGet.org のプレリリース版 `0.2.16-pre` を導入します。

ファイルベースの `.cs` で新しく始める場合は、[親フローと子フローをそれぞれ実行する例](#ファイルベースのワークフローを複数ファイルに分ける)へ進んでください。親から子を呼ぶ場合も、子だけを起動する場合も `engine run` を使います。

**CLI で既存形式の `.csx` を実行する**

空のフォルダに [最小例](#最小例) の `main.csx` と `appsettings.yaml` を保存し、`input.txt` に `hello` と書きます。同じフォルダで次を実行します。

```bash
dotnet new tool-manifest
dotnet tool install Devo6.WorkFlow.Cli --version 0.2.16-pre
dotnet tool run engine -- validate main.csx --workflow-config appsettings.yaml
dotnet tool run engine -- run main.csx --workflow-config appsettings.yaml
```

検証に成功すると `Validation succeeded.` が表示されます。実行後の `output.txt` には `HELLO` が入ります。

**C# プロジェクトから Engine を参照する**

アプリから公開 API を使う場合は、コンソールプロジェクトに参照用パッケージを追加します。

```bash
dotnet new console -n Demo -f net10.0
dotnet package add Devo6.WorkFlow.Engine --version 0.2.16-pre --project Demo/Demo.csproj
```

`Demo/Program.cs` を次の内容に置き換えます。

```csharp
using Devo6.WorkFlow.Engine;

Console.WriteLine(typeof(CompositeStep).FullName);
```

`dotnet run --project Demo/Demo.csproj` でサンプルの C# プロジェクトを実行します。`Devo6.WorkFlow.Engine.CompositeStep` と表示されれば、参照できています。

## ファイルベースのワークフローを複数ファイルに分ける

[サンプル](samples/file-based-include/)は、親フロー [`flow.cs`](samples/file-based-include/flow.cs) と、挨拶を作って表示する子フロー [`Greeting.cs`](samples/file-based-include/Greeting.cs) に分かれています。親は次の1行で子の定義を読み込み、子フローの結果を受け取ります。同じ `Greeting.cs` を直接指定すると、子フローだけを実行できます。

```csharp
#:include Greeting.cs
```

3つ以上のファイルに分ける場合も、含めるファイルを入口に1行ずつ並べます。子を単独で起動する場合は、親と同じ `#:property` と `#:package` の行を子にも書きます。

### サンプルを動かす

[ファイルベースの制約](#ファイルベースの制約)にある SDK を用意し、リポジトリ直下で次のコマンドを実行します。サンプルは、親ディレクトリのビルド設定から切り離すため、一時ディレクトリへコピーします。

```bash
sample=$(mktemp -d)
cp -R samples/file-based-include/. "$sample/"
mkdir -p "$sample/packages"
dotnet pack src/Devo6.WorkFlow.Engine/Devo6.WorkFlow.Engine.csproj -c Release -o "$sample/packages"
dotnet pack src/Devo6.WorkFlow.Cli/Devo6.WorkFlow.Cli.csproj -c Release -o "$sample/packages"
dotnet tool install Devo6.WorkFlow.Cli --version 0.1.0 --framework net10.0 \
  --tool-path "$sample/tool" --source "$sample/packages"
cd "$sample"
./tool/engine validate flow.cs
./tool/engine run flow.cs
./tool/engine validate Greeting.cs --entry Greeting
./tool/engine run Greeting.cs --entry Greeting
```

`validate` で実行前に定義を検証し、`run` で処理を実行します。親を `run` すると、子が `hello from file-based workflow` を表示した後、親が `Main received: hello from file-based workflow` を表示します。子を直接 `run` すると、最初の1行だけを表示します。

この例の `0.1.0` は、このリポジトリから作成するローカルパッケージの版です。

## 複数フォルダの例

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

この例は、通常の NuGet 設定で `Devo6.WorkFlow.Engine` 0.1.0 と `YamlDotNet` 16.3.0 を取得します。通常の依存関係の解決を示す例です。依存先を固定する方法は[読み込みと NuGet の制約](#読み込みと-nuget-の制約)を参照してください。

## 最小例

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

ログ出力などの既定値を変えたいときは、作業フォルダで `engine init` を実行します。CLI に同梱された `config/engine.defaults.yaml` と同じ内容の `engine.yaml` を生成します。

```bash
engine init
# engine.yaml を編集してから、同じフォルダの main.csx を実行
engine run ./main.csx --engine-config ./engine.yaml
```

別の場所に生成するには `engine init --directory ./workflow` のように、既存のフォルダを指定します。`--directory` は現在の作業フォルダ、`--engine-config` は Entry のあるフォルダを基準にします。実行時は、生成したファイルを `--engine-config` に明示します。

生成先の条件は[実行と設定の制約](#実行と設定の制約)を参照してください。

| `engine init` の終了コード | 意味 |
| --- | --- |
| 0 | 設定を生成しました。 |
| 1 | 同名のファイル、リンク、フォルダがあるか、読込み・書込みなどに失敗しました。 |
| 2 | 引数が不正です。 |

## 実行と検証

既定の Entry 名は `Main` です。

```bash
engine run main.csx --workflow-config appsettings.yaml
engine validate main.csx --workflow-config appsettings.yaml
```

`run` は指定した Entry を読み込み、Step を実行します。Config API を使う場合は、Step の既定設定と `--workflow-config` で実行時の設定を用意します。

`validate` は実行前の確認に使います。たとえば `.csx` では、入口ファイル、Entry、`#load`、参照、コンパイル、設定パスを確認します。設定値は `run` でワークフローを実行する際に検証します。

Config の一部は `--workflow-set` または短縮名の `--wset` で上書きできます。

```bash
engine run main.csx --workflow-config appsettings.yaml --workflow-set Convert.ToUpper=false
```

Step 登録単位 Config では、`--workflow-set` または `--wset` のキーは CompositeStep 境界 Config 型上のプロパティのパス です。`Convert.ToUpper=false` は `MainConfig.Convert.ToUpper` への上書きとして扱われます。

`ConvertStep.Config` の `Tags` と `Targets` は YAML のインライン配列でコレクション全体を置換できます。空白を含む断片やオブジェクト配列は、`Key=value` 全体を引用します。

`PowerShell`:

```powershell
engine run main.csx --workflow-config appsettings.yaml --workflow-set 'Convert.Tags=[release, urgent]'
engine run main.csx --workflow-config appsettings.yaml --wset 'Convert.Targets=[{Name: guide, Enabled: true}, {Name: api, Enabled: false}]'
engine run main.csx --workflow-config appsettings.yaml --wset 'Convert.Tags=[]'
```

`Bash`:

```bash
engine run main.csx --workflow-config appsettings.yaml --workflow-set 'Convert.Tags=[release, urgent]'
engine run main.csx --workflow-config appsettings.yaml --wset 'Convert.Targets=[{Name: guide, Enabled: true}, {Name: api, Enabled: false}]'
engine run main.csx --workflow-config appsettings.yaml --wset 'Convert.Tags=[]'
```

Entry を明示する場合は `--entry` を使います。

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

## `#load` と参照

ローカル `.csx` は `#load` で分割できます。

```csharp
#load "./steps/load-step.csx"
#load "./shared/common.csx"
```

ローカル `#load` の相対パスは、その行を書いた `.csx` のディレクトリを基準に指定します。読み込める場所は[読み込みと NuGet の制約](#読み込みと-nuget-の制約)を参照してください。

入口の `.csx` とローカル `#load` は絶対パスでも指定できます。`--workflow-config` と `--engine-config` の相対パスは、入口を絶対パスで指定した場合も、その入口のディレクトリが基準です。`EngineArguments.EntryPath` には解決済みの入口パスが入ります。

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

NuGet を参照する `.csx` の依存関係を固定する場合は、ワークフローのルートに `devo6.nuget.lock.yaml` を置き、`--locked` を指定します。ロックファイルには、直接参照、解決済み依存関係、`targetFramework`、実行時識別子、`Dotnet.Script.Core` のバージョンを記録します。

## 制約

### ファイルベースの制約

| 項目 | 条件 |
| --- | --- |
| SDK | このサンプルは .NET SDK 10.0.404 以降の 10.0.4xx が対象です。 |
| 起動 | 親・子ともにワークフローの起動には `engine run` を使います。 |
| `#:include` のパス | 入口ファイルからの相対パスを `/` 区切りで指定します。空白、ワイルドカード、上位ディレクトリの指定は対象外です。 |
| 子ファイル | `#:include` は入口だけに記述します。子に記述する `#:property` と `#:package` は、親と同じ行に揃えます。 |
| パッケージ | 入口と同じフォルダに `devo6.nuget.lock.yaml` を置き、`verifyPackageSources: true` を指定します。版や参照元を変える場合は、CLI・入口のパッケージ指定・ロックファイル・`NuGet.Config` を揃えます。 |

### 実行と設定の制約

| 項目 | 条件 |
| --- | --- |
| 設定ファイル | YAML の用途は実行時の設定です。ワークフローは C# で定義し、Step は `StepContext` から設定を取得します。 |
| `engine init` | 設定ファイルの生成専用です。生成先はハードリンクに対応した既存フォルダを指定します。既存の `engine.yaml` は上書き対象外です。 |
| エンジン設定の読み込み | `--engine-config` を省略すると CLI 同梱の既定設定を使います。`engine init` で生成したファイルは、`--engine-config` に明示して読み込みます。相対パスの基準は入口のディレクトリです。 |
| ワークフロー設定 | 既定の YAML で設定を構成できない Entry では `--workflow-config` が必要です。設定が不足すると最初の Step より前に失敗します。 |
| `validate` と `run` | `validate` は設定パスの存在まで確認します。設定値の型変換、CLI からの上書き、値の検証は `run` が担当します。 |

### 読み込みと NuGet の制約

| 項目 | 条件 |
| --- | --- |
| ローカル `#load` | 相対パス・絶対パスともにワークフローのルート配下が対象です。循環読み込みは検証エラーです。 |
| アセンブリとファイル参照 | 明示的に許可した参照が対象です。 |
| NuGet 参照元 | `NuGet.config` などの通常の NuGet 設定を使います。`--allow-nuget PackageId,Version` を指定すると、直接参照を指定一覧に限定します。 |
| `.csx` の NuGet ロック | `#r "nuget: ..."` と `#load "nuget: ..."` はロックファイルがある場合に照合します。差異があれば検証・実行前に失敗します。NuGet を参照する `.csx` に `--locked` を指定すると、ロックファイルが必須です。 |
| `.csx` の参照元の照合 | `verifyPackageSources: true` を指定した場合は、`packageSources` と実際の参照元を順序によらず照合します。 |

### 現行契約外

以下は現行契約外、または未採用です。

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
