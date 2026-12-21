# 子フローを親からも単独でも実行する

`flow.cs` の `#:include Greeting.cs` は、子フローの C# 型を親のライブラリに含める。親は既存の `CompositeStep` で子を実行する。子の `.cs` は独自の実行入口も持つため、別プロセスの起動やコピーなしで、同じファイルを `engine run` の入力にできる。

## 実行と検証

- 親: `engine run ./flow.cs --workflow-config appsettings.yaml`。親の処理の中で子フローを一度実行する。
- 子: `engine run ./Greeting.cs --entry Greeting --workflow-config appsettings.yaml`。子フローだけを実行する。
- 検証だけ行うときは、同じ引数のまま `run` を `validate` に替える。

取り込まれる子のビルド指定は、親のパッケージやビルド設定を変更しない。親に書かれたものと一致する許可済みプロパティ・固定パッケージ指定だけを子に書ける。パッケージのバージョン、ロック、読み込めるソースの範囲は従来どおり検証する。子の `#:include` の再帰展開はこの変更に含めない。
