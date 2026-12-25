# 子フローを親からも単独でも実行する

`flow.cs` の `#:include Greeting.cs` は、子フローの C# 型を親のライブラリに含める。親は既存の `CompositeStep` で子を実行する。子の `.cs` は独自の実行入口も持つため、別プロセスの起動やコピーなしで、同じファイルを `engine run` の入力にできる。

## 実行と検証

- 親: `engine run ./flow.cs --workflow-config appsettings.yaml`。親の処理の中で子フローを一度実行する。
- 子: `engine run ./Greeting.cs --entry Greeting --workflow-config appsettings.yaml`。子フローだけを実行する。
- 検証だけ行うときは、同じ引数のまま `run` を `validate` に替える。

取り込まれる子には親と同一の許可済みプロパティと、その子が必要とする固定版の `#:package` を記述できる。親の実行時の直接参照は親と全 include 先の和集合となる。子単独の実行では子自身の直接参照を復元する。同じパッケージ ID の同版は一つにまとめ、異版は復元前エラーとする。指定された許可一覧も全直接参照に適用する。依存関係ロックは任意とし、存在する場合は実行入口から見た直接参照と推移依存を照合する。子の `#:include` の再帰展開は対象外とする。
